using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace FweMeitou;

/// <summary>
/// Where a suit of the player's power armour is: empty, its pilot walking to it, getting in, in it, getting out.
/// </summary>
internal enum SuitPhase : byte
{
    Empty,
    Approach,
    Entering,
    Inside,
    Exiting,
}

/// <summary>
/// What a character is to the combat and experience filters (several may hold for one: a pilot's suit that has no core is Driven and NoCore).
/// </summary>
[Flags]
internal enum Role : byte
{
    None = 0,

    /// <summary>A player's suit nobody is in (or whose pilot is still walking to it): it does not move or fight.</summary>
    EmptySuit = 1,

    /// <summary>A player's suit with its pilot inside.</summary>
    Driven = 2,

    /// <summary>A driven suit without a charged fusion core: it walks, it does not fight.</summary>
    NoCore = 4,

    /// <summary>A player's suit its pilot is getting into or out of: it does not move or fight.</summary>
    Busy = 8,

    /// <summary>A suit of another faction (the original's NPC power armour: its pilot is part of the suit).</summary>
    NpcSuit = 16,

    /// <summary>A pilot held inside a suit (also while getting in and out): not fought, not hurt, does not fight.</summary>
    Held = 32,
}

/// <summary>
/// Choosing "Enter power armour" on an empty suit: the pilot walks behind it and climbs in (Instant: in at once, the console's test aid).
/// </summary>
internal sealed record EnterSuit(CharacterId Pilot, CharacterId Suit, bool Instant = false) : SimCommand;

/// <summary>
/// Every pilot paired with a suit (the Commonwealth start, the recruited patrol) gets into their own suit if both are free.
/// </summary>
internal sealed record EnterPaired(bool Instant) : SimCommand;

/// <summary>
/// The pilot gets out of the suit (Suit none: of every suit); also stops a pilot walking to it.
/// </summary>
internal sealed record ExitSuit(CharacterId Suit, bool Instant = false) : SimCommand;

/// <summary>
/// Switches a suit's headlamp (Suit none: every driven suit).
/// </summary>
internal sealed record SuitLamp(CharacterId Suit, bool On) : SimCommand;

/// <summary>
/// One suit of the player's power armour in the window thread's view (menu rows, headlamps).
/// </summary>
internal sealed record SuitInfo(SuitPhase Phase, string Name, string PilotName, bool Lamp, bool Powered, CharacterId Paired, string PairedName,
    bool PairedFree, string Detail = "");

/// <summary>
/// What the window thread reads (published by the tick thread, replaced whole).
/// </summary>
internal sealed record PilotingView(IReadOnlyDictionary<CharacterId, SuitInfo> Suits, IReadOnlyDictionary<CharacterId, string> FreePilots,
    IReadOnlySet<CharacterId> Lamps, bool On)
{
    internal static readonly PilotingView None = new(new Dictionary<CharacterId, SuitInfo>(), new Dictionary<CharacterId, string>(),
        new HashSet<CharacterId>(), false);
}

/// <summary>
/// What the filters read: who is what, the pilot in each driven suit and the suit of each held pilot. Made in a serial step and never changed
/// after, so the filters may read it on any thread.
/// </summary>
internal sealed class FilterView(Dictionary<CharacterId, Role> roles, Dictionary<CharacterId, CharacterId> pilotOf,
    Dictionary<CharacterId, CharacterId> suitOf)
{
    internal static readonly FilterView None = new([], [], []);

    internal Role RoleOf(CharacterId id) => roles.Count > 0 && roles.TryGetValue(id, out var r) ? r : Role.None;

    internal bool PilotOf(CharacterId suit, out CharacterId pilot) => pilotOf.TryGetValue(suit, out pilot);

    internal bool SuitOf(CharacterId pilot, out CharacterId suit) => suitOf.TryGetValue(pilot, out suit);

    internal bool Any => roles.Count > 0;

    internal bool AnyHeld => suitOf.Count > 0;
}

/// <summary>
/// Port of the original's power armour piloting (T45Pilot-placement.dll, "PowerArmor:" in its log lines): a pilot gets into a suit and the suit
/// becomes theirs to drive. The suits are the characters of the original's seven power armour races (T-45 to Hellfire); a suit of the player's
/// faction nobody is in stands open (its own <c>t45_runtime_empty</c> clip) and does not move or fight.
/// </summary>
/// <remarks>
/// <para>Getting in (a right-click row on an empty suit, or <c>fwe enter</c>): the pilot walks behind the suit, the suit plays its own enter clip
/// (<c>t45_runtime_enter_left</c>, 8.4 s) while the pilot steps into it, and the pilot is then held inside (<c>CharacterCold.ModHold</c>
/// <see cref="Sink"/> under the suit's place every tick, where it is neither seen nor in the suit's way). Getting out plays the suit's exit clip (4 s) and puts the
/// pilot down behind it. The original also draws the pilot moving inside the open frame with its own clips (<c>t45_runtime_driver_enter</c> on
/// a 30-bone pilot skeleton); Meitou has no way to draw one character in another's pose, so the port does not (an engine request).</para>
/// <para>While a pilot is in it (the original's rules, read from its DLL's strings and the fusion core's own description): the suit fights with
/// the better of its own and the pilot's combat skills (stat modifiers: the pilot's trained level where it is higher than the suit's), the experience the suit earns in those skills
/// goes to the pilot and the suit's own stats stay fixed ("fixed base stats", the XP hooks), a power armour's blows cannot be blocked
/// ("unblockable melee") and a hit never staggers it ("fleet hit stagger immunity"). The pilot is sealed in: no harm from blows, bolts, acid,
/// fire, gas, dust or rain ("six cockpit environmental protections"), not fought and not fighting. A suit runs on a charged fusion core it
/// carries (the port moves one into its belt slot, from the suit's or the pilot's inventory): a full core gives ten game days of activity
/// (walking or fighting), and without one the suit can only walk and does not fight (the core's description). A headlamp (a spotlight at the
/// helmet, by night) is switched from the suit's menu.</para>
/// <para>Threads: <see cref="Command"/>, <see cref="Tick"/>, <see cref="Ready"/> and the order taker run serially on the tick thread; the
/// filters run on any thread and read only <see cref="Filters"/>, which a serial step replaces whole.</para>
/// </remarks>
internal sealed class Piloting(FweMeitouSystem owner)
{
    /// <summary>
    /// The ANIMATION records the data phase adds, by name (<see cref="CharacterCold.ModClip"/> plays an ANIMATION record by its name).
    /// </summary>
    internal const string EmptyClip = "FweMeitou PA empty", EnterClip = "FweMeitou PA enter", ExitClip = "FweMeitou PA exit";

    /// <summary>
    /// The suits' clips in their race's animation file (pa_t45_actions.skeleton, 5100038), with their lengths there.
    /// </summary>
    static readonly (string Record, string Id, string Anim, bool Loop)[] Clips =
    [
        (EmptyClip, "3855611-FweMeitou.mod", "t45_runtime_empty", true),
        (EnterClip, "3855612-FweMeitou.mod", "t45_runtime_enter_left", false),
        (ExitClip, "3855613-FweMeitou.mod", "t45_runtime_exit", false),
    ];

    const int TicksPerSecond = 30;

    /// <summary>
    /// The enter clip's length (8.4 s) and how long of it the pilot stands behind the suit, seen, before going in.
    /// </summary>
    const int EnterTicks = 252, EnterOutsideTicks = 45;

    /// <summary>
    /// The exit clip's length (4 s) and when in it the pilot is put down behind the suit.
    /// </summary>
    const int ExitTicks = 120, ExitReleaseTicks = 75;

    /// <summary>
    /// A pilot who has not reached the suit after a game minute gives up.
    /// </summary>
    const int ApproachTicks = 60 * TicksPerSecond;

    /// <summary>
    /// Upkeep (rules, phases, cores, effects, the views) runs every half second; holding the pilots runs every tick.
    /// </summary>
    const int UpkeepTicks = 15;

    /// <summary>
    /// World units (10 = 1 m): where behind the suit the pilot stands, and how near it counts as there.
    /// </summary>
    const float Behind = 12, Reach = 12;

    /// <summary>
    /// How far below its suit a pilot inside is held. Two bodies on one spot push each other apart (the movement system's separation), and a
    /// held pilot is never pushed, so its suit slid away at running speed (seen in the first live run: 32 m in 11 s); the separation and the
    /// "goal taken" test count only bodies within 20 units of height (CombatSteering.FlockHeight), so 30 below takes the pilot out of both. It is
    /// under the ground there, so nothing of it shows through the suit.
    /// </summary>
    internal const float Sink = 30;

    /// <summary>
    /// Where a pilot inside a suit standing at <paramref name="suit"/> is held.
    /// </summary>
    internal static Vector3 InsideOf(Vector3 suit) => suit - new Vector3(0, Sink, 0);

    /// <summary>
    /// A full fusion core (500 charges) lasts ten game days of activity.
    /// </summary>
    internal const double ChargesPerHour = 500.0 / 240.0;

    /// <summary>
    /// A suit without a core walks: the power armour races' walk speed (16.07).
    /// </summary>
    internal const float WalkCap = 16f;

    /// <summary>
    /// Keys of the mod's caps and stat modifiers on a suit.
    /// </summary>
    const string CapKey = "FweMeitou.suit", ModifierKey = "FweMeitou.pilot";

    /// <summary>
    /// The skills a pilot drives a suit with; the suit keeps its own strength, toughness, athletics and the rest.
    /// </summary>
    internal static readonly StatsEnumerated[] PilotSkills =
    [
        StatsEnumerated.MeleeAttack, StatsEnumerated.MeleeDefence, StatsEnumerated.Dodge, StatsEnumerated.Dexterity, StatsEnumerated.Katanas,
        StatsEnumerated.Sabres, StatsEnumerated.Hackers, StatsEnumerated.HeavyWeapons, StatsEnumerated.Blunt, StatsEnumerated.Polearms,
        StatsEnumerated.MartialArts, StatsEnumerated.Crossbows, StatsEnumerated.FriendlyFire, StatsEnumerated.Turrets, StatsEnumerated.Perception,
    ];

    /// <summary>
    /// The suits' races (a character of one is a suit).
    /// </summary>
    internal static readonly HashSet<string> SuitRaces =
    [
        RecordIds.SuitRaceT45, RecordIds.SuitRaceT51, RecordIds.SuitRaceT60, RecordIds.SuitRaceX01, RecordIds.SuitRaceX02,
        RecordIds.SuitRaceRaider, RecordIds.SuitRaceHellfire,
    ];

    /// <summary>
    /// The status effects (registered at Initialize): the pilot's protections, and two states a suit shows on the HUD's State line.
    /// </summary>
    internal static StatusEffect? PilotEffect, EmptyEffect, NoCoreEffect;

    /// <summary>
    /// What the data phase did (the clips), for the log.
    /// </summary>
    internal static string DataNote = "not run";

    /// <summary>
    /// Whether the suits' records were found (record check, part "suits") and the core's (part "core").
    /// </summary>
    internal static volatile bool SuitsOk, CoreOk;

    /// <summary>
    /// The carrier the pilots are held by (the mod's own number 1).
    /// </summary>
    internal static CarrierId Carrier;

    /// <summary>
    /// The filters' view (replaced whole in serial steps).
    /// </summary>
    internal volatile FilterView Filters = FilterView.None;

    /// <summary>
    /// The window thread's view.
    /// </summary>
    internal volatile PilotingView View = PilotingView.None;

    /// <summary>
    /// The suits with a pilot (in, getting in or out, or walking to it) or a headlamp switched on, by the suit's lasting id (ordered, so every run
    /// walks them alike).
    /// </summary>
    readonly SortedDictionary<ulong, Suit> _suits = [];

    /// <summary>
    /// Experience a driven suit earned in its pilot's skills, recorded by the filter (any thread) and given to the pilots in the serial step.
    /// </summary>
    readonly ConcurrentQueue<(CharacterId Pilot, CharacterId Suit, StatsEnumerated Stat, float Amount, float Cap, ExperienceSource Source)> _xp = new();

    readonly List<(CharacterId Pilot, CharacterId Suit, StatsEnumerated Stat, float Amount, float Cap, ExperienceSource Source)> _xpBatch = [];

    long _nextUpkeep;

    /// <summary>
    /// How many of the suits' gains went to their pilots since this world began, and the last one (for the status line; not saved).
    /// </summary>
    int _xpGiven;

    string _xpLast = "";

    bool _wasOn = true;

    string _note = "no suits yet";

    /// <summary>
    /// The techniques of the world's combat system (for the defence filter: is the game's pick a block or a dodge).
    /// </summary>
    IReadOnlyList<Meitou.Data.Gameplay.Combat.CombatTechnique> _techniques = [];

    /// <summary>
    /// One suit the mod keeps state for.
    /// </summary>
    internal sealed class Suit
    {
        internal LastingId SuitLid;
        internal LastingId PilotLid;
        internal SuitPhase Phase;
        internal long Since;
        internal Vector3 BehindAt;
        internal bool Lamp;
        internal bool PilotOut;
        internal CharacterId SuitId = CharacterId.None, PilotId = CharacterId.None;
        internal double LastHours = double.NaN;
        internal Vector3 LastAt;
        internal bool Powered;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Data phase and registration
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The data phase: an ANIMATION record for each suit clip the mod plays (the clips are in the power armour races' own animation file).
    /// </summary>
    internal static void EditData(ModDataContext c)
    {
        foreach (var (name, id, anim, loop) in Clips)
        {
            var r = c.Add(id, FcsRecordType.Animation, name);
            r.Strings["anim name"] = anim;
            r.Strings["layer"] = "all";
            r.Strings["slave anim"] = "";
            r.Bools["loop"] = loop;
            r.Bools["is action"] = true;
            r.Bools["idle"] = false;
            r.Floats["play speed"] = 1;
            r.Ints["chance"] = 100;
            r.Ints["has weapon R"] = 2;
            r.Ints["is combat mode"] = 2;
            r.Ints["stealth mode"] = 2;
        }

        DataNote = $"{Clips.Length} suit clips ({string.Join(", ", Clips.Select(x => x.Anim))})";
    }

    /// <summary>
    /// Registers the status effects (Initialize).
    /// </summary>
    internal static void Register(ModContext c)
    {
        Carrier = c.Carrier(1);
        PilotEffect = c.AddStatusEffect(new StatusEffect("fwe.pilot", "In power armour")
        {
            Description = "Sealed in a suit of power armour: no harm from blows, bolts, acid, fire, gas, dust or rain. Select the suit to move it.",
            Tone = StatusEffectTone.Good,
            Terms =
            [
                new(ModifierTarget.ImmuneTo(WeatherAffecting.DustStorm), ModifierOp.Set, 1),
                new(ModifierTarget.ImmuneTo(WeatherAffecting.Acid), ModifierOp.Set, 1),
                new(ModifierTarget.ImmuneTo(WeatherAffecting.Burning), ModifierOp.Set, 1),
                new(ModifierTarget.ImmuneTo(WeatherAffecting.Gas), ModifierOp.Set, 1),
                new(ModifierTarget.ImmuneTo(WeatherAffecting.Rain), ModifierOp.Set, 1),
                new(ModifierTarget.Of(BodyNumber.DamageTaken), ModifierOp.Multiply, 0),
            ],
            Tags = ["fwe", "power-armour"],
        });
        EmptyEffect = c.AddStatusEffect(new StatusEffect("fwe.suit.empty", "Empty power armour")
        {
            Description = "Nobody is inside: it cannot move or fight. Select a character, right-click the suit and choose Enter power armour.",
            Tone = StatusEffectTone.Neutral,
            Tags = ["fwe", "power-armour"],
        });
        NoCoreEffect = c.AddStatusEffect(new StatusEffect("fwe.suit.nocore", "No fusion core")
        {
            Description = "No charged fusion core: the suit can only walk and does not fight. Put a fusion core in its inventory.",
            Tone = StatusEffectTone.Bad,
            Tags = ["fwe", "power-armour"],
        });
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Tick thread
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether piloting runs now (settings and record check).
    /// </summary>
    static bool On => Options.Current is { Enabled: true, Piloting: true } && SuitsOk;

    /// <summary>
    /// The world is ready: held pilots are held again (the hold is not saved), the cores' clocks start, and the rules apply on the first tick.
    /// </summary>
    internal void Ready(World world, bool fromSave)
    {
        _techniques = world.SystemOf<CombatSystem>()?.Techniques ?? [];
        _nextUpkeep = world.Tick;
        Resolve(world);
        if (!On) return;

        var table = world.Characters;
        foreach (var s in _suits.Values)
        {
            if (s.Phase is SuitPhase.Inside && Cold(world, s.PilotId) is { } pilot && Cold(world, s.SuitId) is not null)
            {
                pilot.ModHold = new CharacterHold(Carrier);
                if (table.TryResolveNext(s.PilotId, out int p) && table.TryResolveNext(s.SuitId, out int q)) table.Next[p].Position = InsideOf(table.Next[q].Position);
            }
        }

        Upkeep(world);
    }

    /// <summary>
    /// A command of the mod's (Inputs, serial).
    /// </summary>
    internal void Command(World world, SimCommand command)
    {
        if (!On) return;

        // What a command changes shows at once (the view is made again on the next tick, not after the half-second upkeep).
        _nextUpkeep = Math.Min(_nextUpkeep, world.Tick + 1);

        switch (command)
        {
            case EnterSuit e:
                Enter(world, e.Pilot, e.Suit, e.Instant, tell: true);
                break;
            case EnterPaired e:
                EnterPairs(world, e.Instant);
                break;
            case ExitSuit e:
                foreach (var s in _suits.Values.ToList())
                {
                    if (!e.Suit.IsNone && s.SuitId != e.Suit) continue;

                    if (owner.Vertibird.IsAboard(s.SuitId))
                    {
                        if (!e.Suit.IsNone) world.Post($"{world.Characters.NameOf(s.PilotId)} cannot get out of power armour aboard the Vertibird.");
                        continue;
                    }

                    Exit(world, s, e.Instant);
                }

                break;
            case SuitLamp l:
                foreach (var s in _suits.Values)
                    if ((l.Suit.IsNone && s.Phase == SuitPhase.Inside) || s.SuitId == l.Suit) s.Lamp = l.On;
                if (!l.Suit.IsNone && l.On && !_suits.Values.Any(s => s.SuitId == l.Suit) && Cold(world, l.Suit) is { } cold && IsPlayerSuit(cold))
                    Add(world, l.Suit).Lamp = true;
                break;
        }
    }

    /// <summary>
    /// Every tick (SlowWorld, after every system moved): the held pilots go where their suits are; every half second the upkeep; the experience
    /// the suits earned goes to their pilots.
    /// </summary>
    internal void Tick(World world)
    {
        if (On) Hold(world);
        GiveExperience(world);
        if (world.Tick < _nextUpkeep) return;

        _nextUpkeep = world.Tick + UpkeepTicks;
        Upkeep(world);
    }

    /// <summary>
    /// A move, follow, attack or shoot order given to a pilot inside a suit goes to the suit (the order taker; a carrier mod's way to drive); one
    /// given to an empty suit, or to one a pilot is getting into or out of, is dropped for it (it would wait in its queue and run the moment a
    /// pilot got in: seen in a live run, an empty suit ordered away walked off with its new pilot).
    /// </summary>
    internal IReadOnlyList<SimCommand> Take(World world, IReadOnlyList<SimCommand> commands)
    {
        var view = Filters;
        if (!view.Any) return commands;

        List<SimCommand>? changed = null;
        for (int i = 0; i < commands.Count; i++)
        {
            var c = commands[i];
            if (c is not (MoveOrder or FollowOrder or AttackOrder or ShootAtOrder) || OrderGiver.Ordered(c) is not { } named) continue;

            var who = world.Ordered(c, named);
            if (!who.Any(id => view.SuitOf(id, out _) || (view.RoleOf(id) & (Role.EmptySuit | Role.Busy)) != 0)) continue;

            var keep = new List<CharacterId>(who.Count);
            foreach (var id in named.Count == 0 ? who.Reverse() : who)
            {
                if ((view.RoleOf(id) & (Role.EmptySuit | Role.Busy)) != 0) continue;

                var drive = view.SuitOf(id, out var suit) ? suit : id;
                if (!keep.Contains(drive)) keep.Add(drive);
            }

            // An empty list would mean "the selection" again: an order left for nobody is dropped.
            changed ??= [.. commands];
            changed[i] = keep.Count == 0 ? null! : OrderGiver.With(c, keep) ?? c;
        }

        return changed is null ? commands : changed.Where(x => x is not null).ToList();
    }

    /// <summary>
    /// Puts the pilots inside their suits (every tick: the hold stops the pilot's own steps, the mod places it).
    /// </summary>
    void Hold(World world)
    {
        var table = world.Characters;
        foreach (var s in _suits.Values)
        {
            if (s.Phase is not (SuitPhase.Entering or SuitPhase.Inside or SuitPhase.Exiting) || s.PilotOut) continue;
            if (!table.TryResolveNext(s.PilotId, out int p) || !table.TryResolveNext(s.SuitId, out int q) || table.Cold(p) is not { } pilot) continue;

            pilot.ModHold ??= new CharacterHold(Carrier);
            ref var at = ref table.Next[p];
            var suit = table.Next[q];
            bool outside = s.Phase == SuitPhase.Entering && world.Tick - s.Since < EnterOutsideTicks;

            // A suit aboard the Vertibird stands in its cabin, off the ground: its pilot is held at the suit's own place (not under it, which
            // would hang it below the aircraft; held characters do not push each other apart).
            at.Position = outside ? s.BehindAt : owner.Vertibird.IsAboard(s.SuitId) ? suit.Position : InsideOf(suit.Position);
            at.Yaw = suit.Yaw;
        }
    }

    /// <summary>
    /// Gives the pilots what their suits earned (in a fixed order, so the run is the same on any number of threads).
    /// </summary>
    void GiveExperience(World world)
    {
        if (_xp.IsEmpty) return;

        _xpBatch.Clear();
        while (_xp.TryDequeue(out var g)) _xpBatch.Add(g);
        _xpBatch.Sort((a, b) =>
        {
            int c = a.Pilot.Slot.CompareTo(b.Pilot.Slot);
            if (c == 0) c = a.Pilot.Generation.CompareTo(b.Pilot.Generation);
            if (c == 0) c = a.Suit.Slot.CompareTo(b.Suit.Slot);
            if (c == 0) c = a.Stat.CompareTo(b.Stat);
            if (c == 0) c = a.Amount.CompareTo(b.Amount);
            if (c == 0) c = a.Cap.CompareTo(b.Cap);
            return c != 0 ? c : a.Source.CompareTo(b.Source);
        });
        foreach (var g in _xpBatch)
        {
            if (Cold(world, g.Pilot) is not { Stats: { } stats, DiedTick: < 0 }) continue;

            // The filter saw the suit's gain after the suit's XP rate (Squad XP settings); the pilot's Gain applies the pilot's own rate, so the
            // suit's comes off first (a capped or skipped rating is left as it is: a small difference only off the default rates).
            float amount = g.Amount;
            float rate = Cold(world, g.Suit)?.Stats is { } suitStats ? RateOf(suitStats, g.Stat) : 1;
            if (rate > 0 && rate != 1 && amount * 1.0001f < 20) amount /= rate;
            float before = stats.Stored(g.Stat);
            stats.Gain(g.Stat, amount, g.Cap, g.Source);
            _xpGiven++;
            _xpLast = $"{g.Stat} {before:0.###} -> {stats.Stored(g.Stat):0.###}";
        }

        _xpBatch.Clear();
    }

    /// <summary>
    /// The rules, every half second: phases move on, pilots who must come out do, the suits get their caps, clips, skills, effects and cores, and
    /// the views are made again.
    /// </summary>
    void Upkeep(World world)
    {
        Resolve(world);
        if (!On)
        {
            if (_wasOn) ShutDown(world);
            _wasOn = false;
            Filters = FilterView.None;
            View = PilotingView.None;
            _note = Options.Current is { Enabled: true, Piloting: true } ? "suit records missing: piloting off" : "piloting switched off";
            return;
        }

        _wasOn = true;
        foreach (var s in _suits.Values.ToList()) Step(world, s);
        foreach (var key in _suits.Where(kv => kv.Value is { Phase: SuitPhase.Empty, Lamp: false } || kv.Value.SuitId.IsNone && kv.Value.Phase == SuitPhase.Empty)
                     .Select(kv => kv.Key).ToList())
            _suits.Remove(key);

        var byCharacter = new Dictionary<CharacterId, Suit>();
        foreach (var s in _suits.Values)
            if (!s.SuitId.IsNone) byCharacter[s.SuitId] = s;

        var roles = new Dictionary<CharacterId, Role>();
        var pilotOf = new Dictionary<CharacterId, CharacterId>();
        var suitOf = new Dictionary<CharacterId, CharacterId>();
        var suits = new Dictionary<CharacterId, SuitInfo>();
        var free = new Dictionary<CharacterId, string>();
        var lamps = new HashSet<CharacterId>();
        var busy = new HashSet<CharacterId>();
        foreach (var s in _suits.Values)
            if (!s.PilotId.IsNone && s.Phase != SuitPhase.Empty && !s.PilotOut) busy.Add(s.PilotId);

        var pairs = PairsByCharacter(world);
        var table = world.Characters;
        var population = world.SystemOf<PopulationSystem>()?.Data;
        int driven = 0, empty = 0, npc = 0, noCore = 0;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { } cold) continue;

            var id = table.IdOf(slot);
            if (!IsSuit(cold))
            {
                if (CanPilot(cold) && !busy.Contains(id)) free[id] = cold.Name;
                continue;
            }

            if (cold.DiedTick >= 0) continue;

            if (!cold.IsPlayer)
            {
                roles[id] = Role.NpcSuit;
                npc++;
                continue;
            }

            byCharacter.TryGetValue(id, out var s);
            var phase = s?.Phase ?? SuitPhase.Empty;
            Apply(world, population, cold, id, s, phase);
            var role = phase switch
            {
                SuitPhase.Inside => Role.Driven | (s!.Powered ? Role.None : Role.NoCore),
                SuitPhase.Entering or SuitPhase.Exiting => Role.Busy,
                _ => Role.EmptySuit,
            };
            roles[id] = role;
            if (phase == SuitPhase.Inside)
            {
                driven++;
                if (!s!.Powered) noCore++;
                pilotOf[id] = s.PilotId;
                if (s.Lamp) lamps.Add(id);
            }
            else if (phase is SuitPhase.Empty or SuitPhase.Approach) empty++;

            pairs.TryGetValue(id, out var paired);
            suits[id] = new SuitInfo(phase, cold.Name, s is null ? "" : table.NameOf(s.PilotId), s?.Lamp == true, s?.Powered == true,
                paired, paired.IsNone ? "" : table.NameOf(paired), !paired.IsNone && free.ContainsKey(paired) || IsFreeLater(world, paired, busy),
                Detail(world, cold, s));
        }

        foreach (var s in _suits.Values)
        {
            if (s.Phase is SuitPhase.Entering or SuitPhase.Inside or SuitPhase.Exiting && !s.PilotOut && !s.PilotId.IsNone)
            {
                roles[s.PilotId] = Role.Held;
                if (!s.SuitId.IsNone) suitOf[s.PilotId] = s.SuitId;
            }
        }

        // A pilot found free before its suit in the scan is free; one found after it was checked by IsFreeLater.
        Filters = new FilterView(roles, pilotOf, suitOf);
        View = new PilotingView(suits, free, lamps, true);
        _note = $"{driven} suits driven ({noCore} without a core), {empty} empty, {npc} of other factions"
                + (_xpGiven > 0 ? $"; {_xpGiven} gains passed to pilots (last: {_xpLast})" : "");
    }

    /// <summary>
    /// The rules for one of the player's suits by its phase.
    /// </summary>
    void Apply(World world, PopulationData? population, CharacterCold cold, CharacterId id, Suit? s, SuitPhase phase)
    {
        bool standing = cold.Medical is not { Incapacitated: true };
        switch (phase)
        {
            case SuitPhase.Empty or SuitPhase.Approach:
                cold.SpeedCaps.Set(CapKey, 0);
                Clip(cold, standing ? new ModClip(EmptyClip, long.MaxValue) : null);
                cold.Stats?.Modifiers.RemoveAll(ModifierKey);
                Effect(world, id, cold, EmptyEffect, true);
                Effect(world, id, cold, NoCoreEffect, false);
                Bar(cold, phase == SuitPhase.Approach && s is not null ? $"Waiting for {world.Characters.NameOf(s.PilotId)}" : null, 0);
                break;
            case SuitPhase.Entering:
                cold.SpeedCaps.Set(CapKey, 0);
                Clip(cold, standing ? new ModClip(EnterClip, s!.Since + EnterTicks) : null);
                Effect(world, id, cold, EmptyEffect, false);
                Bar(cold, "Getting in", Math.Clamp((world.Tick - s!.Since) / (float)EnterTicks, 0, 1));
                break;
            case SuitPhase.Inside:
            {
                var driven = s!;
                Clip(cold, null);
                Bar(cold, null, 0);
                Effect(world, id, cold, EmptyEffect, false);
                Skills(world, cold, driven);
                driven.Powered = Core(world, population, cold, driven);
                if (driven.Powered) cold.SpeedCaps.Remove(CapKey);
                else cold.SpeedCaps.Set(CapKey, WalkCap);
                Effect(world, id, cold, NoCoreEffect, !driven.Powered);
                break;
            }
            case SuitPhase.Exiting:
                cold.SpeedCaps.Set(CapKey, 0);
                Clip(cold, standing ? new ModClip(ExitClip, s!.Since + ExitTicks) : null);
                cold.Stats?.Modifiers.RemoveAll(ModifierKey);
                Effect(world, id, cold, NoCoreEffect, false);
                Bar(cold, "Getting out", Math.Clamp((world.Tick - s!.Since) / (float)ExitTicks, 0, 1));
                break;
        }
    }

    /// <summary>
    /// Moves one suit's phase on: arrival, the end of a clip, and the pilot coming out when the suit or the pilot can no longer go on.
    /// </summary>
    void Step(World world, Suit s)
    {
        var table = world.Characters;
        var suit = Cold(world, s.SuitId);
        var pilot = Cold(world, s.PilotId);
        bool suitOk = suit is { DiedTick: < 0, IsPlayer: true } && IsSuit(suit);
        bool pilotAlive = pilot is { DiedTick: < 0 };
        bool pilotUp = pilotAlive && pilot!.Medical is not { Incapacitated: true } && pilot.IsPlayer;
        string suitName = suit?.Name ?? "the suit";
        string pilotName = pilot?.Name ?? "The pilot";
        switch (s.Phase)
        {
            case SuitPhase.Approach:
                if (!suitOk || suit!.Medical is { Incapacitated: true } || !pilotUp || pilot!.ModHold is not null || world.Tick - s.Since > ApproachTicks)
                {
                    if (pilotUp && world.Tick - s.Since > ApproachTicks) world.Post($"{pilotName} could not reach {suitName}.");
                    Clear(s);
                    return;
                }

                if (table.TryResolveNext(s.PilotId, out int p) && table.TryResolveNext(s.SuitId, out int q))
                {
                    var suitAt = table.Next[q];
                    s.BehindAt = BehindOf(suitAt.Position, suitAt.Yaw);
                    var d = table.Next[p].Position - s.BehindAt;
                    if (d.X * d.X + d.Z * d.Z <= Reach * Reach) StartEntering(world, s);
                }
                break;
            case SuitPhase.Entering:
            case SuitPhase.Inside:
                if (!pilotAlive)
                {
                    if (pilot is not null) pilot.ModHold = null;
                    Effect(world, s.PilotId, pilot, PilotEffect, false);
                    if (suitOk) world.Post($"{pilotName} died inside {suitName}.");
                    Clear(s);
                    return;
                }

                if (!suitOk || !pilotUp)
                {
                    PutOut(world, s, suit is null ? null : At(world, s.SuitId));
                    world.Post(!suitOk ? $"{pilotName} climbed out of {suitName}." : $"{pilotName} was pulled out of {suitName}.");
                    Clear(s);
                    return;
                }

                if (s.Phase == SuitPhase.Entering && world.Tick - s.Since >= EnterTicks) Inside(world, s);
                break;
            case SuitPhase.Exiting:
                if (!suitOk || !pilotAlive)
                {
                    if (!s.PilotOut && pilotAlive) PutOut(world, s, At(world, s.SuitId));
                    else if (pilot is not null) pilot.ModHold = null;
                    Clear(s);
                    return;
                }

                if (!s.PilotOut && world.Tick - s.Since >= ExitReleaseTicks) PutOut(world, s, BehindNow(world, s));
                if (world.Tick - s.Since >= ExitTicks) Clear(s);
                break;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Getting in and out
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Starts <paramref name="pilotId"/> getting into the empty suit <paramref name="suitId"/>: a walk to its back, or at once.
    /// </summary>
    bool Enter(World world, CharacterId pilotId, CharacterId suitId, bool instant, bool tell)
    {
        if (Cold(world, suitId) is not { } suit || !IsPlayerSuit(suit) || suit.DiedTick >= 0 || suit.Medical is { Incapacitated: true })
            return false;

        var pilot = Cold(world, pilotId);
        if (pilot is null || !CanPilot(pilot))
        {
            if (tell && pilot is not null) world.Post($"{pilot.Name} cannot get into power armour now.");
            return false;
        }

        if (_suits.Values.Any(s => s.PilotId == pilotId && s.Phase != SuitPhase.Empty)) return false;

        var state = _suits.Values.FirstOrDefault(s => s.SuitId == suitId);
        if (state is not null && state.Phase != SuitPhase.Empty)
        {
            if (tell) world.Post($"{suit.Name} is not empty.");
            return false;
        }

        state ??= Add(world, suitId);
        state.PilotLid = world.LastingIds.GetOrGive(pilotId);
        state.PilotId = pilotId;
        state.PilotOut = false;
        var table = world.Characters;
        table.TryResolveNext(suitId, out int q);
        state.BehindAt = BehindOf(table.Next[q].Position, table.Next[q].Yaw);
        if (instant)
        {
            Inside(world, state);
            if (table.TryResolveNext(pilotId, out int p)) table.Next[p].Position = InsideOf(table.Next[q].Position);
            pilot.ModHold = new CharacterHold(Carrier);
            return true;
        }

        state.Phase = SuitPhase.Approach;
        state.Since = world.Tick;
        world.GiveOrder(pilotId, TaskType.MoveCusOrdered, point: state.BehindAt);
        return true;
    }

    /// <summary>
    /// Every free paired pilot into their own empty suit.
    /// </summary>
    void EnterPairs(World world, bool instant)
    {
        int n = 0;
        foreach (var pair in owner.Pairs)
        {
            var pilot = world.LastingIds.Find(pair.Pilot);
            var suit = world.LastingIds.Find(pair.Suit);
            if (!pilot.IsNone && !suit.IsNone && Enter(world, pilot, suit, instant, tell: false)) n++;
        }

        FweMeitouMod.Context?.Log($"enter paired: {n} pilots {(instant ? "in" : "on their way")}");
    }

    /// <summary>
    /// The pilot reached the suit's back: the suit plays its enter clip, the pilot is held behind it, then inside.
    /// </summary>
    void StartEntering(World world, Suit s)
    {
        s.Phase = SuitPhase.Entering;
        s.Since = world.Tick;
        _nextUpkeep = Math.Min(_nextUpkeep, world.Tick + 1);
        if (Cold(world, s.PilotId) is { } pilot) pilot.ModHold = new CharacterHold(Carrier);
    }

    /// <summary>
    /// The pilot is in: protections on, the suit's skills and core from the next upkeep.
    /// </summary>
    void Inside(World world, Suit s)
    {
        s.Phase = SuitPhase.Inside;
        s.Since = world.Tick;

        // The suit starts from where it stands: an order it was given while empty (by its squad's AI) is replaced.
        if (At(world, s.SuitId) is { } here) world.GiveOrder(s.SuitId, TaskType.MoveCusOrdered, point: here);
        s.LastHours = world.GameHours;
        s.LastAt = At(world, s.SuitId) ?? default;
        Effect(world, s.PilotId, Cold(world, s.PilotId), PilotEffect, true);
        _nextUpkeep = Math.Min(_nextUpkeep, world.Tick + 1);
    }

    /// <summary>
    /// Starts the pilot getting out (or at once), or stops a pilot walking to the suit.
    /// </summary>
    void Exit(World world, Suit s, bool instant)
    {
        switch (s.Phase)
        {
            case SuitPhase.Approach:
                Clear(s);
                break;
            case SuitPhase.Entering or SuitPhase.Inside:
                if (instant)
                {
                    PutOut(world, s, BehindNow(world, s));
                    Clear(s);
                    break;
                }

                s.Phase = SuitPhase.Exiting;
                s.Since = world.Tick;
                s.PilotOut = false;
                _nextUpkeep = Math.Min(_nextUpkeep, world.Tick + 1);
                break;
        }
    }

    /// <summary>
    /// Lets the pilot go and puts it down at <paramref name="at"/> (where it is, when null), protections off.
    /// </summary>
    void PutOut(World world, Suit s, Vector3? at)
    {
        s.PilotOut = true;
        if (Cold(world, s.PilotId) is not { } pilot) return;

        pilot.ModHold = null;
        Effect(world, s.PilotId, pilot, PilotEffect, false);
        // Without a place given (the suit is gone), where the pilot is, back up from under the ground.
        var where = at ?? (At(world, s.PilotId) is { } own ? own + new Vector3(0, Sink, 0) : null);
        if (pilot.DiedTick < 0 && where is { } put) CharacterPlacement.Place(world, [s.PilotId], put);
    }

    /// <summary>
    /// The suit is empty again (its rules apply at the next upkeep); a suit with a headlamp kept switched on keeps its state.
    /// </summary>
    static void Clear(Suit s)
    {
        s.Phase = SuitPhase.Empty;
        s.PilotLid = default;
        s.PilotId = CharacterId.None;
        s.PilotOut = false;
    }

    /// <summary>
    /// Piloting switched off (setting, or the original's records gone): every pilot comes out at once, every suit is as without the mod.
    /// </summary>
    void ShutDown(World world)
    {
        foreach (var s in _suits.Values)
        {
            if (s.Phase is SuitPhase.Entering or SuitPhase.Inside or SuitPhase.Exiting && !s.PilotOut) PutOut(world, s, BehindNow(world, s));
            Clear(s);
        }

        _suits.Clear();
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { } cold) continue;

            var id = table.IdOf(slot);
            Effect(world, id, cold, PilotEffect, false);
            if (cold.ModHold?.By == Carrier) cold.ModHold = null;
            if (!IsSuit(cold)) continue;

            cold.SpeedCaps.Remove(CapKey);
            Clip(cold, null);
            Bar(cold, null, 0);
            cold.Stats?.Modifiers.RemoveAll(ModifierKey);
            Effect(world, id, cold, EmptyEffect, false);
            Effect(world, id, cold, NoCoreEffect, false);
        }

        FweMeitouMod.Context?.Log("piloting off: every pilot out, the suits' rules taken off");
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // A driven suit: skills and core
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What a suit's skill gets from its pilot: the pilot's trained level over the suit's own, never below it.
    /// </summary>
    internal static float SkillBonus(float suit, float pilot) => MathF.Max(0, pilot - suit);

    /// <summary>
    /// The suit fights with the better of its own and its pilot's trained skills: a modifier of (pilot's level - suit's level) per skill where
    /// the pilot's is higher, none where the suit's is.
    /// </summary>
    void Skills(World world, CharacterCold suit, Suit s)
    {
        if (suit.Stats is not { } mine || Cold(world, s.PilotId)?.Stats is not { } theirs) return;

        // The better of the two per skill (owner's rule, session 3): the pilot's level where it is higher, else the suit's own.
        foreach (var stat in PilotSkills) mine.Modifiers.Set(ModifierKey, stat, SkillBonus(mine.Stored(stat), theirs.Stored(stat)));
    }

    /// <summary>
    /// Whether the suit has a charged fusion core (moving one into its belt slot when it has none there), and the core's drain since the last
    /// upkeep while the suit walked or fought.
    /// </summary>
    bool Core(World world, PopulationData? population, CharacterCold suit, Suit s)
    {
        double hours = world.GameHours - (double.IsNaN(s.LastHours) ? world.GameHours : s.LastHours);
        s.LastHours = world.GameHours;
        var at = At(world, s.SuitId) ?? s.LastAt;
        var moved = at - s.LastAt;
        s.LastAt = at;
        if (!CoreOk) return true;
        if (suit.Inventory is not { } inventory) return false;

        bool changed = false;
        for (int i = inventory.Items.Count - 1; i >= 0; i--)
        {
            var item = inventory.Items[i];
            if (item.Record != RecordIds.FusionCore || item.Section != "belt" || item.Charges > 0.0001f) continue;

            inventory.Remove(item);
            changed = true;
            world.Post($"{suit.Name}: fusion core spent.");
        }

        var core = Belt(inventory);
        if (core is null && FindCore(inventory) is { } spare && MoveToBelt(inventory, inventory, spare) is { } moved1)
            (core, changed) = (moved1, true);
        if (core is null && Cold(world, s.PilotId)?.Inventory is { } pilotItems && FindCore(pilotItems) is { } carried
            && MoveToBelt(pilotItems, inventory, carried) is { } moved2)
            (core, changed) = (moved2, true);
        core ??= FindCore(inventory);
        if (changed && population is not null) CharacterRefresh.Refresh(population, suit, CharacterRefreshKind.Equipment);
        if (core is null) return false;

        bool active = suit.InCombat || moved.X * moved.X + moved.Z * moved.Z > 4;
        if (active && hours > 0 && hours < 24 && Options.Current.CoreDrain)
            core.Charges = (float)Math.Max(0, core.Charges - hours * ChargesPerHour);
        return core.Charges > 0.0001f;
    }

    /// <summary>
    /// What <paramref name="stat"/>'s gains are multiplied by for these stats (as CharacterStats.RateOf: the skill's own Squad XP rate, else the
    /// general one).
    /// </summary>
    static float RateOf(CharacterStats stats, StatsEnumerated stat)
    {
        int s = (int)StatsInfo.StorageOf(stat);
        return stats.SkillXpRates is { } rates && s > 0 && s < rates.Count && rates[s] >= 0 ? rates[s] : stats.XpRate;
    }

    /// <summary>
    /// The numbers the console's <c>fwe suits</c> shows for a suit: its melee attack as it fights (and the pilot's own), its fusion core.
    /// </summary>
    static string Detail(World world, CharacterCold suit, Suit? s)
    {
        if (suit.Stats is not { } mine) return "";

        string text = $"melee attack {mine[StatsEnumerated.MeleeAttack]:0.#} (own {mine.Stored(StatsEnumerated.MeleeAttack):0.#}";
        if (s is { Phase: SuitPhase.Inside } && Cold(world, s.PilotId)?.Stats is { } theirs)
            text += $", pilot {theirs.Stored(StatsEnumerated.MeleeAttack):0.###}; martial arts {mine[StatsEnumerated.MartialArts]:0.#}, pilot "
                    + $"{theirs.Stored(StatsEnumerated.MartialArts):0.###}";
        text += ")";
        if (suit.Inventory is { } inventory)
        {
            var cores = inventory.Items.Where(i => i.Record == RecordIds.FusionCore).Select(i => $"{i.Charges:0.##}{(i.Section == "belt" ? " in belt" : "")}").ToList();
            text += cores.Count == 0 ? ", no fusion core" : $", fusion core {string.Join(" + ", cores)}";
        }

        return text;
    }

    static ItemInstance? Belt(Inventory inventory) =>
        inventory.Items.Find(i => i.Record == RecordIds.FusionCore && i.Section == "belt" && i.Charges > 0.0001f);

    static ItemInstance? FindCore(Inventory inventory) =>
        inventory.Items.Find(i => i.Record == RecordIds.FusionCore && i.Section != "belt" && i.Charges > 0.0001f);

    /// <summary>
    /// One unit of <paramref name="item"/> from <paramref name="from"/> into the belt slot of <paramref name="to"/>, or null when it does not go.
    /// </summary>
    static ItemInstance? MoveToBelt(Inventory from, Inventory to, ItemInstance item)
    {
        var one = item.Quantity > 1 ? item.WithQuantity(1) : item;
        if (!to.HasRoomIn("belt", one)) return null;

        if (one == item) from.Remove(item);
        else from.RemoveOne(item);
        if (to.AddTo("belt", one)) return one;

        from.Add(one);
        return null;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Filters (any thread; read only Filters)
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Fights: held pilots, empty and busy suits and suits without a core take no part; held pilots and suits a pilot is getting in or out of
    /// are nobody's target (but the player's own pick). A parked empty suit may be attacked (owner's choice, 2026-12-16).
    /// </summary>
    internal bool Allows(in EngageAsk ask)
    {
        var view = Filters;
        if (!view.Any) return true;

        var a = view.RoleOf(ask.Attacker);
        if ((a & (Role.Held | Role.EmptySuit | Role.Busy | Role.NoCore)) != 0) return false;

        var t = view.RoleOf(ask.Target);
        if ((t & Role.Held) != 0) return false;
        return (t & Role.Busy) == 0 || ask.Picked;
    }

    /// <summary>
    /// Hits: nothing lands on or comes from a held pilot; a suit that may not fight lands no blow.
    /// </summary>
    internal void HitLanding(ref PendingHit hit)
    {
        var view = Filters;
        if (!view.Any) return;

        if ((view.RoleOf(hit.Victim) & Role.Held) != 0 || (view.RoleOf(hit.Attacker) & Role.Held) != 0)
        {
            hit.Cancelled = true;
            return;
        }

        if (hit.Source == CombatHitSource.Melee && (view.RoleOf(hit.Attacker) & (Role.EmptySuit | Role.Busy | Role.NoCore)) != 0) hit.Cancelled = true;
    }

    /// <summary>
    /// No hit staggers power armour.
    /// </summary>
    internal BlowReactionKind Reaction(in BlowReactionAsk ask)
    {
        var view = Filters;
        return view.Any && Options.Current.NoStagger && view.RoleOf(ask.Victim) != Role.None && (view.RoleOf(ask.Victim) & Role.Held) == 0
            ? BlowReactionKind.None
            : ask.Kind;
    }

    /// <summary>
    /// A driven suit's (or another faction's suit's) blow cannot be blocked: a defender that would block it does not (a dodge stays a dodge).
    /// </summary>
    internal int Defence(in DefenceChoiceAsk ask)
    {
        var view = Filters;
        if (!view.Any || !Options.Current.Unblockable || ask.Technique < 0) return ask.Technique;
        if ((view.RoleOf(ask.Attacker) & (Role.Driven | Role.NpcSuit)) == 0) return ask.Technique;

        var techniques = _techniques;
        if (ask.Technique >= techniques.Count) return ask.Technique;
        var t = techniques[ask.Technique];
        return t.IsBlock && !t.IsDodge ? -1 : ask.Technique;
    }

    /// <summary>
    /// The player's suits keep their own stats; everything a driven suit earns goes to its pilot (given in the serial step): the original hooks
    /// every experience path of the suit (melee, dodge, toughness, training, general, first aid, engineering, lockpicking) for its pilot.
    /// </summary>
    internal float Gain(in ExperienceGain gain)
    {
        var view = Filters;
        if (!view.Any) return gain.Amount;

        var role = view.RoleOf(gain.Character);
        if ((role & (Role.EmptySuit | Role.Driven | Role.Busy)) == 0) return gain.Amount;

        if ((role & Role.Driven) != 0 && view.PilotOf(gain.Character, out var pilot))
            _xp.Enqueue((pilot, gain.Character, gain.Skill, gain.Amount, gain.Cap, gain.Source));
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether a character is a suit (one of the power armour races).
    /// </summary>
    internal static bool IsSuit(CharacterCold cold) => cold.Race is { } race && SuitRaces.Contains(race.StringId);

    static bool IsPlayerSuit(CharacterCold cold) => cold.IsPlayer && IsSuit(cold);

    /// <summary>
    /// Whether a character may get into a suit now: the player's, a person (no animal, no suit), alive, on its feet, free.
    /// </summary>
    internal static bool CanPilot(CharacterCold cold) =>
        cold.IsPlayer && cold.DiedTick < 0 && cold.Medical is not { Incapacitated: true } && !IsSuit(cold) && !CharacterFacts.Animal(cold)
        && cold.ModHold is null && cold.CarriedBy.IsNone && cold.InSomething == Meitou.Simulation.Locks.HeldState.None;

    bool IsFreeLater(World world, CharacterId id, HashSet<CharacterId> busy) =>
        !id.IsNone && !busy.Contains(id) && Cold(world, id) is { } c && CanPilot(c);

    /// <summary>
    /// Each suit of a pair, by character, with its pilot.
    /// </summary>
    Dictionary<CharacterId, CharacterId> PairsByCharacter(World world)
    {
        var map = new Dictionary<CharacterId, CharacterId>();
        foreach (var p in owner.Pairs)
        {
            var suit = world.LastingIds.Find(p.Suit);
            var pilot = world.LastingIds.Find(p.Pilot);
            if (!suit.IsNone && !pilot.IsNone) map[suit] = pilot;
        }

        return map;
    }

    static CharacterCold? Cold(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null;

    static Vector3? At(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Next[slot].Position : null;

    /// <summary>
    /// The point behind a suit standing at <paramref name="at"/> facing <paramref name="yaw"/> (forward is (sin yaw, cos yaw)).
    /// </summary>
    static Vector3 BehindOf(Vector3 at, float yaw) => at - new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)) * Behind;

    Vector3? BehindNow(World world, Suit s) =>
        world.Characters.TryResolveNext(s.SuitId, out int q) ? BehindOf(world.Characters.Next[q].Position, world.Characters.Next[q].Yaw) : null;

    Suit Add(World world, CharacterId suit)
    {
        var lid = world.LastingIds.GetOrGive(suit);
        if (!_suits.TryGetValue(lid.Value, out var s)) _suits[lid.Value] = s = new Suit { SuitLid = lid, SuitId = suit };
        return s;
    }

    void Resolve(World world)
    {
        foreach (var s in _suits.Values)
        {
            s.SuitId = world.LastingIds.Find(s.SuitLid);
            s.PilotId = s.PilotLid.IsNone ? CharacterId.None : world.LastingIds.Find(s.PilotLid);
        }
    }

    /// <summary>
    /// Sets one of the mod's clips on a suit (null: none), never replacing another mod's clip.
    /// </summary>
    static void Clip(CharacterCold cold, ModClip? clip)
    {
        if (cold.ModClip is { } now && now.Name is not (EmptyClip or EnterClip or ExitClip)) return;
        if (cold.ModClip != clip) cold.ModClip = clip;
    }

    /// <summary>
    /// The task bar over a suit getting a pilot (null: none), never replacing another mod's bar.
    /// </summary>
    static void Bar(CharacterCold cold, string? text, float progress)
    {
        if (cold.ModTaskBar is { } now && now.Text is not ("Getting in" or "Getting out") && !now.Text.StartsWith("Waiting for ", StringComparison.Ordinal))
            return;
        cold.ModTaskBar = text is null ? null : new TaskBar(text, progress);
    }

    /// <summary>
    /// Puts a status effect on (until taken off) or takes it off, only when that changes something.
    /// </summary>
    static void Effect(World world, CharacterId id, CharacterCold? cold, StatusEffect? effect, bool on)
    {
        if (effect is null || cold?.Stats is not { } stats) return;

        bool has = effect.On(stats) is not null;
        if (on && !has) effect.Apply(world, id, double.PositiveInfinity);
        else if (!on && has) effect.Remove(world, id);
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Save and hash
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The state for the save: each suit kept, its pilot (a pilot getting in or out is saved as in) and its headlamp. Reads lasting ids only.
    /// </summary>
    internal void Write(BinaryWriter w)
    {
        var kept = _suits.Values.Where(s => s.Phase is SuitPhase.Entering or SuitPhase.Inside or SuitPhase.Exiting && !s.PilotOut || s.Lamp).ToList();
        w.Write(kept.Count);
        foreach (var s in kept)
        {
            bool inside = s.Phase is SuitPhase.Entering or SuitPhase.Inside or SuitPhase.Exiting && !s.PilotOut;
            w.Write(s.SuitLid.Value);
            w.Write(inside ? s.PilotLid.Value : 0UL);
            w.Write(s.Lamp);
        }
    }

    /// <summary>
    /// The saved state (format 2 of the system's save).
    /// </summary>
    internal void Read(BinaryReader r)
    {
        int count = r.ReadInt32();
        if (count is < 0 or > 10_000) throw new InvalidDataException($"{count} suits");

        var read = new List<Suit>(count);
        for (int i = 0; i < count; i++)
        {
            var s = new Suit { SuitLid = new LastingId(r.ReadUInt64()), PilotLid = new LastingId(r.ReadUInt64()), Lamp = r.ReadBoolean() };
            if (s.SuitLid.IsNone) throw new InvalidDataException("a suit without an id");
            s.Phase = s.PilotLid.IsNone ? SuitPhase.Empty : SuitPhase.Inside;
            read.Add(s);
        }

        _suits.Clear();
        foreach (var s in read) _suits[s.SuitLid.Value] = s;
    }

    internal void Reset() => _suits.Clear();

    /// <summary>
    /// For FweMeitouCheck: how many gains wait for the serial step.
    /// </summary>
    internal int QueuedForTest() => _xp.Count;

    /// <summary>
    /// For FweMeitouCheck: a suit with a pilot inside (0: none) and its headlamp.
    /// </summary>
    internal void AddForTest(ulong suit, ulong pilot, bool lamp) =>
        _suits[suit] = new Suit
        {
            SuitLid = new LastingId(suit), PilotLid = new LastingId(pilot), Lamp = lamp, Phase = pilot == 0 ? SuitPhase.Empty : SuitPhase.Inside,
        };

    /// <summary>
    /// For FweMeitouCheck: the suits kept, as (suit, pilot, lamp, phase).
    /// </summary>
    internal IEnumerable<(ulong Suit, ulong Pilot, bool Lamp, SuitPhase Phase)> ForTest() =>
        _suits.Values.Select(s => (s.SuitLid.Value, s.PilotLid.Value, s.Lamp, s.Phase));

    /// <summary>
    /// The state in the world's hash (phases, pilots, lamps, clocks of the phases).
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(_suits.Count);
        foreach (var s in _suits.Values)
        {
            hasher.Add((long)s.SuitLid.Value);
            hasher.Add((long)s.PilotLid.Value);
            hasher.Add((int)s.Phase);
            hasher.Add(s.Since);
            hasher.Add(s.Lamp ? 1 : 0);
            hasher.Add(s.PilotOut ? 1 : 0);
        }
    }

    /// <summary>
    /// One line for the status (window thread: reads only the published note).
    /// </summary>
    internal string Note => _note;

    /// <summary>
    /// The suits now, one line each (the console's <c>fwe suits</c>; window thread: reads the published view).
    /// </summary>
    internal string Describe()
    {
        var view = View;
        if (!view.On) return "piloting: " + _note;

        var lines = view.Suits.OrderBy(kv => kv.Key.Slot).Select(kv =>
            $"{kv.Value.Name} [c:{kv.Key.Slot}.{kv.Key.Generation}]: {kv.Value.Phase}"
            + (kv.Value.PilotName.Length > 0 ? $" ({kv.Value.PilotName})" : "")
            + (kv.Value.Phase == SuitPhase.Inside ? kv.Value.Powered ? ", core" : ", NO CORE" : "")
            + (kv.Value.Lamp ? ", lamp on" : "")
            + (kv.Value.PairedName.Length > 0 ? $", paired with {kv.Value.PairedName}{(kv.Value.PairedFree ? " (free)" : "")}" : "")
            + (kv.Value.Detail.Length > 0 ? "; " + kv.Value.Detail : ""));
        return $"piloting: {_note}; {view.FreePilots.Count} free pilots" + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }
}
