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
    bool PairedFree, string Detail = "")
{
    /// <summary>The gun the suit fights with (a CROSSBOW string id; empty: none) and whether it fires in bursts (the poses' fire clip).</summary>
    internal string Gun { get; init; } = "";

    /// <summary>Whether the gun fires in bursts (a magazine of 100 or more: the minigun, the gatling laser).</summary>
    internal bool AutoGun { get; init; }

    /// <summary>The ANIMATION record name of the gun's reload (the layer a reload plays), or empty.</summary>
    internal string ReloadAnim { get; init; } = "";
}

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
/// pilot down behind it. A pilot of the Fallout races (whose animation file, the original's "Nora locomotion", holds the original's own
/// <c>t45_runtime_driver_enter</c> and <c>_exit</c>) is seen climbing in and out: held at the suit's own place and facing while it plays the
/// pilot's clip in step with the suit's (the clip carries the pilot from behind the suit into it, and back out), the suit held where it stands
/// meanwhile (else Meitou's body separation pushes it off the pilot). Pilots of other races step in out of sight as before.</para>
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
    /// A driven suit standing at ease (1.1): the original's powered idle, the pilot's head turning inside (t45_runtime_occupied_left, 6.7 s). The
    /// race's own idles are all the empty frame's powered-down pose, which a driven suit showed until 1.1 (tester report, 2026-12-16).
    /// </summary>
    internal const string OccupiedClip = "FweMeitou PA occupied";

    /// <summary>
    /// The pilot's own clips (the original's, in the Fallout races' animation file): climbing in (8.4 s, as long as the suit's enter clip) and
    /// out (3.5 s).
    /// </summary>
    internal const string PilotEnterClip = "FweMeitou PA pilot enter", PilotExitClip = "FweMeitou PA pilot exit";

    /// <summary>
    /// The original's animation file whose skeletons hold the pilot's clips ("Nora locomotion": VanillaNoraLocomotion and
    /// VanillaVaultMaleMotion); a race that lists it can climb in.
    /// </summary>
    internal const string PilotAnimationFile = "5200102-Kenshi_Nora.mod";

    /// <summary>
    /// The races whose pilots are seen climbing in and out (found in the data phase; empty without it: everyone steps in out of sight).
    /// </summary>
    internal static IReadOnlySet<string> ClimbRaces = new HashSet<string>();

    /// <summary>
    /// The suits' clips in their race's animation file (pa_t45_actions.skeleton, 5100038), with their lengths there.
    /// </summary>
    static readonly (string Record, string Id, string Anim, bool Loop)[] Clips =
    [
        (EmptyClip, "3855611-FweMeitou.mod", "t45_runtime_empty", true),
        (EnterClip, "3855612-FweMeitou.mod", "t45_runtime_enter_left", false),
        (ExitClip, "3855613-FweMeitou.mod", "t45_runtime_exit", false),
        (PilotEnterClip, "3855616-FweMeitou.mod", "t45_runtime_driver_enter", false),
        (PilotExitClip, "3855617-FweMeitou.mod", "t45_runtime_driver_exit", false),
        (OccupiedClip, "3855618-FweMeitou.mod", "t45_runtime_occupied_left", true),
    ];

    const int TicksPerSecond = 30;

    /// <summary>
    /// The enter clip's length (8.4 s) and how long of it the pilot stands behind the suit, seen, before going in.
    /// </summary>
    internal const int EnterTicks = 252, EnterOutsideTicks = 45;

    /// <summary>
    /// The exit clip's length (4 s) and when in it the pilot is put down behind the suit.
    /// </summary>
    const int ExitTicks = 120, ExitReleaseTicks = 75;

    /// <summary>
    /// The pilot's climb out (3.5 s): a pilot who climbs is put down behind the suit at its end.
    /// </summary>
    internal const int PilotExitTicks = 105;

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
    internal const float Behind = 12, Reach = 12;

    /// <summary>
    /// A pilot who climbs (<see cref="ClimbRaces"/>) walks to where the pilot's own clip starts, 10.8 units behind the suit's place, and starts
    /// once within <see cref="ClimbReach"/> of it (or once it stops within <see cref="Reach"/>: someone stands on that spot), so the climb begins
    /// where the pilot stands.
    /// </summary>
    internal const float ClimbBehind = 10.8f, ClimbReach = 3;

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
    /// A suit without a core walks: its heavy walk (<see cref="RatedWalk"/>; before 1.3.2 the power armour races' own walk speed, 16.07).
    /// </summary>
    internal const float WalkCap = RatedWalk;

    /// <summary>
    /// Keys of the mod's caps and stat modifiers on a suit.
    /// </summary>
    const string CapKey = "FweMeitou.suit", ModifierKey = "FweMeitou.pilot";

    /// <summary>
    /// The skills a pilot drives a suit with: the 15 combat skills, and since 1.2 the 11 work skills (first aid, robotics, building and the rest:
    /// a driven suit healed, repaired and built with its own near-nothing, tester report 2026-12-16). The suit keeps its own strength, toughness,
    /// athletics, stealth and the rest.
    /// </summary>
    internal static readonly StatsEnumerated[] PilotSkills =
    [
        StatsEnumerated.MeleeAttack, StatsEnumerated.MeleeDefence, StatsEnumerated.Dodge, StatsEnumerated.Dexterity, StatsEnumerated.Katanas,
        StatsEnumerated.Sabres, StatsEnumerated.Hackers, StatsEnumerated.HeavyWeapons, StatsEnumerated.Blunt, StatsEnumerated.Polearms,
        StatsEnumerated.MartialArts, StatsEnumerated.Crossbows, StatsEnumerated.FriendlyFire, StatsEnumerated.Turrets, StatsEnumerated.Perception,
        StatsEnumerated.Medic, StatsEnumerated.Robotics, StatsEnumerated.Engineering, StatsEnumerated.Science, StatsEnumerated.Labouring,
        StatsEnumerated.SmithingWeapon, StatsEnumerated.SmithingArmour, StatsEnumerated.SmithingBow, StatsEnumerated.Farming, StatsEnumerated.Cooking,
        StatsEnumerated.Vet,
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
    internal static StatusEffect? PilotEffect, EmptyEffect, NoCoreEffect, RatedEffect;

    /// <summary>
    /// A driven suit's top speed (units a second). 1.1 used the original's rated run, the speed its run clip's feet move at (t45_runtime_run:
    /// 43 to 44, about 10 mph). 1.3.2 (owner 2026-12-17: "the power armors should have slower walk speeds due to them being heavy"): 33, about
    /// 7.5 mph, under half what a fresh Greenlander runs (70 at athletics 1, race "speed min skill"). The game advances a moving clip by the
    /// distance moved (AnimationSystem: MoveSpeed clips by speed, synced ones by phase), so the slower suit takes slower strides, not sliding ones.
    /// 1.3.3 (tester request 2026-12-17: "nudge movement speed up to 8.5"): 38, 8.5 mph (the HUD's mph = units a second x 0.2237). At 33 and at
    /// 38 alike the legs play the game's "jog lower" (walk lower fades out by 40, run lower starts at 45). The footsteps that sounded out of
    /// step were the port's own power armour steps, which came every 13 units walked whatever the legs did (now on the legs' own footfalls,
    /// <see cref="Sounds.Footsteps"/>).
    /// </summary>
    internal const float RatedRun = 38;

    /// <summary>
    /// A driven suit's walk (units a second; 1.3.2, the same owner ask): 11, three quarters of a person's walk (Greenlander 15). The power
    /// armour races walk at 16.07, faster than a person; the game's walk animation switches to the run above the walk speed plus one.
    /// </summary>
    internal const float RatedWalk = 11;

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

        /// <summary>
        /// Getting in or out now: the pilot is seen climbing (<see cref="ClimbRaces"/>, not aboard the Vertibird), the suit held by the port
        /// meanwhile, and where both stand and face. Not saved (a pilot getting in or out is saved as inside).
        /// </summary>
        internal bool Climbs, SuitHeld;

        /// <summary>
        /// 1.3.1: a climber of another race than the Fallout ones: its clip is carried over to its own rig (<see cref="ClimbRetarget"/>), the
        /// game plays nothing. Not saved.
        /// </summary>
        internal bool Retarget;
        internal Vector3 HoldAt;
        internal float HoldYaw;

        /// <summary>
        /// Where the pilot walking to the suit stood at the last upkeep (a climber that stopped short starts there). Not saved.
        /// </summary>
        internal Vector3 ApproachLast;

        /// <summary>
        /// The climbing pilot's clip: its index in the animation library once known (-1 before), the tick it was set, the pilot's facing then,
        /// whether it has been drawn whole; and whether the climb out has faded out (the pilot is let go). Not saved.
        /// </summary>
        internal int ClipIndex = -1;
        internal long ClipFrom;
        internal float ClimbYaw;
        internal bool ClipFull, ClimbedOut;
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

        // The races that list the animation file holding the pilot's own clips.
        ClimbRaces = c.Data.OfType(FcsRecordType.Race)
            .Where(r => r.GetReferences("animation files").Any(x => x.TargetStringId == PilotAnimationFile))
            .Select(r => r.StringId).ToHashSet();
        DataNote = $"{Clips.Length} clips ({string.Join(", ", Clips.Select(x => x.Anim))}); {ClimbRaces.Count} races climb in";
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
        RatedEffect = c.AddStatusEffect(new StatusEffect("fwe.suit.rated", "Power armour: heavy")
        {
            Description = "A heavy frame: it walks slower than a person and runs no faster than about 8.5 mph, in a fight too. Off in the mod's settings.",
            Tone = StatusEffectTone.Neutral,
            Terms = [new(ModifierTarget.Of(BodyNumber.RunSpeed), ModifierOp.Set, RatedRun), new(ModifierTarget.Of(BodyNumber.WalkSpeed), ModifierOp.Set, RatedWalk)],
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
        else if (PilotHider.Hidden.Count > 0)
        {
            _hideLast.Clear();
            PilotHider.Hidden = new HashSet<CharacterId>();
        }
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
        _hideNow.Clear();
        _retargetNow.Clear();
        foreach (var s in _suits.Values)
        {
            HoldSuit(world, s, s.Climbs && (s.Phase == SuitPhase.Entering || s.Phase == SuitPhase.Exiting && !s.PilotOut));
            if (s.Phase is not (SuitPhase.Entering or SuitPhase.Inside or SuitPhase.Exiting) || s.PilotOut) continue;
            if (!table.TryResolveNext(s.PilotId, out int p) || !table.TryResolveNext(s.SuitId, out int q) || table.Cold(p) is not { } pilot) continue;

            pilot.ModHold ??= new CharacterHold(Carrier);
            ref var at = ref table.Next[p];
            var suit = table.Next[q];

            // Climbing in or out: at the suit's own place and facing, playing the pilot's clip from the tick the suit's starts.
            if (s.Climbs && s.Phase is SuitPhase.Entering or SuitPhase.Exiting)
            {
                var (where, yaw, hidden) = Climb(world, s, pilot, at.Yaw);
                Place(s.PilotId, pilot, ref at, where, yaw, hidden);
                if (s.Phase == SuitPhase.Exiting && s.ClimbedOut) PutOut(world, s, where);
                continue;
            }

            long into = world.Tick - s.Since;
            bool outside = s.Phase == SuitPhase.Entering && into < EnterOutsideTicks;
            bool aboard = owner.Vertibird.IsAboard(s.SuitId);
            // Getting out out of sight: the tick before it is let go it is moved, upside down, to where it is put down, so it appears there.
            bool leaving = s.Phase == SuitPhase.Exiting && into >= ExitReleaseTicks - 1 && !aboard;

            // A suit aboard the Vertibird stands in its cabin, off the ground: its pilot is held at the suit's own place (not under it, which
            // would hang it below the aircraft; held characters do not push each other apart). Hidden there too (1.2: it showed through the suit).
            var place = outside ? s.BehindAt : leaving ? BehindOf(suit.Position, suit.Yaw) : aboard ? suit.Position : InsideOf(suit.Position);
            Place(s.PilotId, pilot, ref at, place, suit.Yaw, hidden: !outside);
        }

        // The climbs carried over to another rig (ClimbRetarget), published every tick one runs (their time moves).
        if (_retargetNow.Count > 0 || ClimbRetarget.Active.Count > 0)
            ClimbRetarget.Active = _retargetNow.Count == 0
                ? new Dictionary<CharacterId, (string, long, long, double)>()
                : new Dictionary<CharacterId, (string, long, long, double)>(_retargetNow);

        // The pilots drawn hidden (PilotHider), published when the set changes.
        if (!_hideNow.SetEquals(_hideLast))
        {
            (_hideLast, _hideNow) = (_hideNow, _hideLast);
            PilotHider.Hidden = new HashSet<CharacterId>(_hideLast);
        }
    }

    /// <summary>
    /// The pilots hidden this tick and the last (<see cref="PilotHider"/>).
    /// </summary>
    HashSet<CharacterId> _hideNow = [], _hideLast = [];

    /// <summary>
    /// The climbs carried over this tick (<see cref="ClimbRetarget"/>).
    /// </summary>
    readonly Dictionary<CharacterId, (string, long, long, double)> _retargetNow = [];

    /// <summary>
    /// Puts a held pilot at <paramref name="where"/> facing <paramref name="yaw"/>, drawn hidden (<see cref="PilotHider"/>) when
    /// <paramref name="hidden"/>, and also for the one tick it comes up from there (it moves that tick: the renderer draws a character between its
    /// last two places, so shown that tick it would be seen rising from under the suit). Upright always (1.1 drew a hidden pilot upside down;
    /// the pose modifier hides it wherever it is).
    /// </summary>
    void Place(CharacterId id, CharacterCold pilot, ref CharacterHot at, Vector3 where, float yaw, bool hidden)
    {
        var hold = pilot.ModHold!;
        bool moves = Vector3.DistanceSquared(at.Position, where) > 1;
        if (hidden || _hideLast.Contains(id) && moves) _hideNow.Add(id);
        hold.Lean = null;
        at.Position = where;
        at.Yaw = yaw;
    }

    /// <summary>
    /// Where a climbing pilot is held this tick, its facing and whether it is drawn hidden; sets its clip. The clips move the pilot themselves
    /// (their root bone): in, from <see cref="ClimbBehind"/> behind the suit's place to that place, out the other way, so the pilot is held at the
    /// suit's place. Meitou blends clips in and out over 0.2 s, read here from the clip's weight this tick (this system runs after the animation's):
    /// climbing in, the part of the clip's move not yet drawn is made up by the pilot's place, so the pilot stays on the spot it walked to and turns
    /// to the suit's facing meanwhile; climbing out, the pilot is hidden until the clip is drawn whole (blended with standing it showed its legs
    /// between the suit's), and once the clip is over it fades out on the spot the clip ended on, where the pilot is let go
    /// (<see cref="Suit.ClimbedOut"/>). Inside the suit when the clip in fades out, it is hidden at once.
    /// </summary>
    (Vector3 Where, float Yaw, bool Hidden) Climb(World world, Suit s, CharacterCold pilot, float yawNow)
    {
        bool entering = s.Phase == SuitPhase.Entering;
        long into = world.Tick - s.Since;
        bool playing = entering || into < PilotExitTicks;
        if (s.Retarget)
        {
            // 1.3.1: the carried-over clip moves the drawn body from behind the suit into it and back out; the pilot stands at the suit's place
            // meanwhile, facing as it does, and is let go behind it once the clip out is over.
            if (pilot.ModClip is { Name: PilotEnterClip or PilotExitClip }) pilot.ModClip = null;
            if (playing)
            {
                _retargetNow[s.PilotId] = (entering ? ClimbRetarget.EnterAnim : ClimbRetarget.ExitAnim, s.Since, world.Tick,
                    System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
                return (s.HoldAt, s.HoldYaw, false);
            }
            s.ClimbedOut = true;
            return (s.HoldAt - Forward(s.HoldYaw) * ClimbBehind, s.HoldYaw, false);
        }
        var anim = pilot.Animation;
        if (playing)
        {
            var clip = entering ? new ModClip(PilotEnterClip, s.Since + EnterTicks) : new ModClip(PilotExitClip, s.Since + PilotExitTicks);
            if (pilot.ModClip != clip)
            {
                if (pilot.ModClip is not (null or { Name: PilotEnterClip or PilotExitClip })) return (s.HoldAt, s.HoldYaw, false);

                pilot.ModClip = clip;
                s.ClipIndex = -1;
                s.ClipFrom = world.Tick;
                s.ClipFull = false;
                s.ClimbYaw = yawNow;
            }
            // From the tick after it is set, the clip the animation holds (reset every update) is this one.
            else if (s.ClipIndex < 0 && world.Tick > s.ClipFrom && anim is { HeldIndex: >= 0 }) s.ClipIndex = anim.HeldIndex;
        }
        else if (pilot.ModClip is { Name: PilotExitClip }) pilot.ModClip = null;

        // Its weight now; a clip never found in the animation is taken as drawn whole once a blend would be over.
        float w = s.ClipIndex >= 0 ? ClipWeight(anim, s.ClipIndex) : world.Tick - s.ClipFrom > BlendTicks ? (playing ? 1 : 0) : 0;
        if (w >= 0.999f) s.ClipFull = true;
        var spot = s.HoldAt - Forward(s.HoldYaw) * ClimbBehind;
        if (entering)
        {
            if (s.ClipFull) return (s.HoldAt, s.HoldYaw, w < 0.999f);

            float yaw = s.ClimbYaw + WrapAngle(s.HoldYaw - s.ClimbYaw) * w;
            return (spot + Forward(yaw) * (ClimbBehind * w), yaw, false);
        }

        if (playing) return (s.HoldAt, s.HoldYaw, !s.ClipFull);

        s.ClimbedOut = w <= 0.001f;
        return (spot + Forward(s.HoldYaw) * (ClimbBehind * w), s.HoldYaw, false);
    }

    /// <summary>
    /// How many ticks a clip takes to blend in or out (0.2 s at Meitou's blend rate) and a little more: the fallback when its weight cannot be read.
    /// </summary>
    const int BlendTicks = 8;

    /// <summary>
    /// The weight of the clip <paramref name="index"/> on <paramref name="anim"/> now (0 when it does not play).
    /// </summary>
    static float ClipWeight(CharacterAnimation? anim, int index)
    {
        if (anim is null || index < 0) return 0;

        for (int k = 0; k < anim.Count; k++)
            if (anim.Layers[k].Definition == index) return Math.Clamp(anim.Layers[k].Weight, 0, 1);
        return 0;
    }

    static Vector3 Forward(float yaw) => new(MathF.Sin(yaw), 0, MathF.Cos(yaw));

    static float WrapAngle(float a)
    {
        a %= MathF.Tau;
        return a > MathF.PI ? a - MathF.Tau : a <= -MathF.PI ? a + MathF.Tau : a;
    }

    /// <summary>
    /// Holds a suit where it stood (<paramref name="want"/>) while its pilot climbs in or out at its place, or lets it go. Held, nothing pushes
    /// it: Meitou's body separation would push it off the pilot standing in it (session 2: 32 m in 11 s). Never takes a suit another mod or the
    /// Vertibird holds.
    /// </summary>
    void HoldSuit(World world, Suit s, bool want)
    {
        if (!want && !s.SuitHeld) return;

        // Boarded in the middle of a climb: the Vertibird's cabin holds it; its pilot goes in out of sight.
        if (want && owner.Vertibird.IsAboard(s.SuitId))
        {
            want = false;
            s.Climbs = false;
        }

        var table = world.Characters;
        if (!table.TryResolveNext(s.SuitId, out int q) || table.Cold(q) is not { } suit)
        {
            s.SuitHeld = false;
            return;
        }

        if (!want)
        {
            if (s.SuitHeld && suit.ModHold?.By == Carrier) suit.ModHold = null;
            s.SuitHeld = false;
            return;
        }

        if (!s.SuitHeld)
        {
            if (suit.ModHold is not null) return;

            suit.ModHold = new CharacterHold(Carrier);
            s.SuitHeld = true;
        }

        ref var at = ref table.Next[q];
        at.Position = s.HoldAt;
        at.Yaw = s.HoldYaw;
    }

    /// <summary>
    /// Whether <paramref name="pilot"/> would be seen climbing into or out of <paramref name="suit"/>: its race has the pilot's clips, the suit is
    /// not aboard the Vertibird (whose cabin holds it) and nobody else holds it.
    /// </summary>
    bool WillClimb(World world, CharacterId pilot, CharacterId suit) =>
        Cold(world, pilot) is { Race: { } race } && (ClimbRaces.Contains(race.StringId) || ClimbRetarget.Donor() is not null)
        && !owner.Vertibird.IsAboard(suit)
        && Cold(world, suit) is { } held && (held.ModHold is null || held.ModHold.By == Carrier);

    /// <summary>
    /// Whether the pilot of <paramref name="s"/> is seen climbing in or out (its race has the clips; not aboard the Vertibird, whose cabin holds
    /// the suit), and where: the suit's place and facing now.
    /// </summary>
    void SetClimb(World world, Suit s)
    {
        var table = world.Characters;
        s.Climbs = WillClimb(world, s.PilotId, s.SuitId);
        s.Retarget = s.Climbs && Cold(world, s.PilotId) is { Race: { } race } && !ClimbRaces.Contains(race.StringId);
        if (!s.Climbs) return;

        table.TryResolveNext(s.SuitId, out int k);
        s.HoldAt = table.Next[k].Position;
        s.HoldYaw = table.Next[k].Yaw;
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
            Apply(world, population, cold, id, s, phase, (CharacterTask)table.Next[slot].Task is CharacterTask.Idle or CharacterTask.Follow
                                                           or CharacterTask.GoTo or CharacterTask.Wander);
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
                Detail(world, cold, s) + Gun(world, id, cold) + $", facing {(table.Next[slot].Yaw * 180 / MathF.PI % 360 + 360) % 360:0}"
                + (cold.Race is { } race && cold.Stats is { } st ? $", walk {table.Next[slot].WalkSpeed:0.#} run {Meitou.Simulation.Bodies.Speed.RunValue(race, st):0.#}" : ""))
            {
                Gun = cold.Fighter?.Crossbow?.Data.StringId ?? "",
                AutoGun = cold.Fighter?.Crossbow?.Data is { } bow && bow.NumShots >= GunPose.AutoShots,
                ReloadAnim = ReloadName(world, cold),
            };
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
    void Apply(World world, PopulationData? population, CharacterCold cold, CharacterId id, Suit? s, SuitPhase phase, bool idleTask)
    {
        bool standing = cold.Medical is not { Incapacitated: true };
        // A hold of the port's left on a suit it is not holding now (a load in the middle of a climb) is let go.
        if (cold.ModHold?.By == Carrier && s is not { SuitHeld: true }) cold.ModHold = null;
        switch (phase)
        {
            case SuitPhase.Empty or SuitPhase.Approach:
                cold.SpeedCaps.Set(CapKey, 0);
                Clip(cold, standing ? new ModClip(EmptyClip, long.MaxValue) : null);
                cold.Stats?.Modifiers.RemoveAll(ModifierKey);
                Effect(world, id, cold, EmptyEffect, true);
                Effect(world, id, cold, NoCoreEffect, false);
                Effect(world, id, cold, RatedEffect, false);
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
                // Standing at ease out of a fight: the powered idle (the animation plays it only while the suit stands still and swings nothing).
                // Aboard the Vertibird always (1.2): held in a moving cabin it otherwise walked and ran on the spot (tester report 2026-12-16).
                bool aboard = owner.Vertibird.IsAboard(id);
                bool atEase = standing && cold.Gunning is null && (aboard || idleTask && !cold.InCombat && Options.Current.PoweredIdle);
                Clip(cold, atEase ? new ModClip(OccupiedClip, long.MaxValue) : null);
                Bar(cold, null, 0);
                Effect(world, id, cold, EmptyEffect, false);
                Skills(world, cold, driven);
                driven.Powered = Core(world, population, cold, driven);
                if (driven.Powered) cold.SpeedCaps.Remove(CapKey);
                else cold.SpeedCaps.Set(CapKey, WalkCap);
                Effect(world, id, cold, NoCoreEffect, !driven.Powered);
                Effect(world, id, cold, RatedEffect, driven.Powered && Options.Current.RatedSpeed);
                break;
            }
            case SuitPhase.Exiting:
                cold.SpeedCaps.Set(CapKey, 0);
                Clip(cold, standing ? new ModClip(ExitClip, s!.Since + ExitTicks) : null);
                cold.Stats?.Modifiers.RemoveAll(ModifierKey);
                Effect(world, id, cold, NoCoreEffect, false);
                Effect(world, id, cold, RatedEffect, false);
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
                    bool climbs = WillClimb(world, s.PilotId, s.SuitId);
                    s.BehindAt = BehindOf(suitAt.Position, suitAt.Yaw, climbs ? ClimbBehind : Behind);
                    var pilotAt = table.Next[p].Position;
                    var d = pilotAt - s.BehindAt;
                    float far = d.X * d.X + d.Z * d.Z;
                    // A climber starts on the spot its clip starts from, or where it stopped short of it (someone stands there).
                    bool stopped = Vector3.DistanceSquared(pilotAt, s.ApproachLast) < 0.25f;
                    s.ApproachLast = pilotAt;
                    if (climbs ? far <= ClimbReach * ClimbReach || stopped && far <= Reach * Reach : far <= Reach * Reach) StartEntering(world, s);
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

                // A climber is let go by the hold once its clip has faded out (Climb); this is the fallback at the end of the suit's clip.
                if (!s.PilotOut && world.Tick - s.Since >= (s.Climbs ? ExitTicks : ExitReleaseTicks))
                    PutOut(world, s, s.Climbs ? BehindOf(s.HoldAt, s.HoldYaw, ClimbBehind) : BehindNow(world, s));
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
        state.BehindAt = BehindOf(table.Next[q].Position, table.Next[q].Yaw, WillClimb(world, pilotId, suitId) ? ClimbBehind : Behind);
        state.ApproachLast = new Vector3(float.MaxValue);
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
        s.ClimbedOut = false;
        SetClimb(world, s);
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
        if (Cold(world, s.PilotId) is { ModClip.Name: PilotEnterClip or PilotExitClip } climber) climber.ModClip = null;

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
                s.ClimbedOut = false;
                SetClimb(world, s);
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
        if (pilot.ModClip is { Name: PilotEnterClip or PilotExitClip }) pilot.ModClip = null;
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
        s.Climbs = false;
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
            Effect(world, id, cold, RatedEffect, false);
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
                    + $"{theirs.Stored(StatsEnumerated.MartialArts):0.###}; first aid {mine[StatsEnumerated.Medic]:0.#} (own {mine.Stored(StatsEnumerated.Medic):0.#}, "
                    + $"pilot {theirs.Stored(StatsEnumerated.Medic):0.###})";
        text += ")";
        if (suit.Inventory is { } inventory)
        {
            var cores = inventory.Items.Where(i => i.Record == RecordIds.FusionCore).Select(i => $"{i.Charges:0.##}{(i.Section == "belt" ? " in belt" : "")}").ToList();
            text += cores.Count == 0 ? ", no fusion core" : $", fusion core {string.Join(" + ", cores)}";
        }

        return text;
    }

    /// <summary>
    /// The suit's gun for <c>fwe suits</c> (a test aid): the crossbow the fight would use, what is drawn, the ranged controller's state, the
    /// ammunition carried and the threats it senses.
    /// </summary>
    static string Gun(World world, CharacterId id, CharacterCold cold)
    {
        if (cold.Fighter?.Crossbow is not { } x)
            return cold.Inventory is { } kit
                ? ", no gun in the fighter; carried: " + string.Join(" ", kit.Items.Where(i => i.Section != "main")
                    .Select(i => $"{i.Record}:{i.Type}@{i.Section}")) + $"; fighter weapon {cold.Fighter?.Weapon?.Data.StringId}"
                : ", no inventory";
        var state = world.SystemOf<CombatSystem>()?.StateOf(id) ?? default;
        int ammo = cold.Inventory?.Items.Where(i => i.Record == x.Data.AmmoId).Sum(i => i.Quantity) ?? -1;
        int threats = world.Characters.TryResolveNext(id, out int slot) && CharacterFacts.Senses(world, slot) is { } senses ? senses.Threats.Count : -1;
        return $", gun {x.Data.StringId} ({(x.AtBack ? "back" : "hip")}), drawn {cold.DrawnWeapon}, ranged mode {cold.RangedCombatMode}, "
               + $"controller {(state.Ranged ? "on" : "off")} state {state.RangedState} dry {state.Dry} loaded {state.Loaded} tech {state.AttackTech}, "
               + $"arms {cold.Medical?.BothArmsWork}, ammo {ammo}, threats {threats}";
    }

    /// <summary>
    /// The ANIMATION record name a suit's gun reloads with (its crossbow's <c>reload anim</c>; the layer the reload plays), or empty.
    /// </summary>
    static string ReloadName(World world, CharacterCold cold) =>
        cold.Fighter?.Crossbow?.Data.ReloadAnimId is { Length: > 0 } id && world.SystemOf<PopulationSystem>()?.Data?.Db.Find(id) is { } anim
            ? anim.Name
            : "";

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
    static Vector3 BehindOf(Vector3 at, float yaw, float back = Behind) => at - new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)) * back;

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
        if (cold.ModClip is { } now && now.Name is not (EmptyClip or EnterClip or ExitClip or OccupiedClip)) return;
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
            hasher.Add(s.Climbs ? 1 : 0);
            hasher.Add(s.Retarget ? 1 : 0);
            hasher.Add(s.HoldAt);
            hasher.Add(s.HoldYaw);
            hasher.Add(s.ClipIndex);
            hasher.Add(s.ClipFrom);
            hasher.Add(s.ClimbYaw);
            hasher.Add(s.ClipFull ? 1 : 0);
            hasher.Add(s.ClimbedOut ? 1 : 0);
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
