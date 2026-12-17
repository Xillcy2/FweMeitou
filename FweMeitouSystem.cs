using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace FweMeitou;

/// <summary>
/// The port's state for one world: which pilot belongs to which power armour (by lasting id, saved), and whether the Commonwealth start's kit was
/// given. Also runs the start rules once the world is ready.
/// </summary>
/// <remarks>
/// Threads: Inputs, SlowWorld, Ready and the dialogue effect run serially on the tick thread, so only there may the mod read or change the world.
/// The window thread (F10 rows, console) reads only <see cref="Published"/>.
/// </remarks>
internal sealed class FweMeitouSystem : ISnapshotSource, IModSaveData, IStateHashed, IWorldReady, IOrderTaker, ICombatEngageFilter, ICombatHitFilter,
    IBlowReactionFilter, ICombatDefenceFilter, IExperienceFilter, ICombatHitObserver
{
    /// <summary>
    /// What the window thread may read.
    /// </summary>
    internal sealed record Snapshot(long Tick, int Pairs, int PairsHere, string Start, bool Enabled);

    /// <summary>
    /// A pilot and the power armour they wear (the start's and the recruited patrol's: the menu offers to call that pilot in).
    /// </summary>
    internal readonly record struct Pair(LastingId Pilot, LastingId Suit);

    /// <summary>
    /// The pilots' and suits' records, in pairs (the original's CHARACTER records: Nora, Piper, Cait, Danse, Nate and their T-45s).
    /// </summary>
    internal static readonly (string Pilot, string Suit)[] RecordPairs =
    [
        (RecordIds.Pilot101, RecordIds.Suit111),
        (RecordIds.Pilot102, RecordIds.Suit112),
        (RecordIds.Pilot103, RecordIds.Suit113),
        (RecordIds.Pilot104, RecordIds.Suit114),
        (RecordIds.Pilot105, RecordIds.Suit115),
    ];

    /// <summary>
    /// Raise when the saved fields change. <see cref="Read"/> reads only this format: any other starts the mod's state fresh (the mod supports only
    /// the newest Meitou and its own newest build; formats 1 to 3 were sessions 1 to 3, never released; 4 adds the Vertibird's hull and fall;
    /// 5 (1.4) the characters lasers turned to ash).
    /// </summary>
    internal const byte SaveFormat = 5;

    /// <summary>
    /// 1.4: the characters a laser bolt left dead (<see cref="LaserAsh"/>), by lasting id, with the tick each died (saved).
    /// </summary>
    readonly Dictionary<LastingId, long> _ashed = [];

    /// <summary>
    /// Laser kills seen by <see cref="HitResolved"/> this step, given lasting ids in <see cref="SlowWorld"/> (a hit observer may not change the world).
    /// </summary>
    readonly List<(CharacterId Victim, long Tick)> _ashing = [];

    /// <summary>
    /// The living whose last blow was a laser bolt, with its tick: a victim who dies while down from it (no other blow since) is ashed, as is one
    /// who dies within <see cref="LaserAsh.KillTicks"/> of it. Kept while the victim is down, for at most <see cref="LaserAsh.WoundTicks"/>; not
    /// saved (a load forgets the wounded, never the ashed).
    /// </summary>
    readonly Dictionary<CharacterId, long> _laserHits = [];

    readonly List<CharacterId> _woundDrop = [];

    bool _ashChanged = true;

    /// <summary>
    /// The system of the world now running (null before the first world).
    /// </summary>
    internal static volatile FweMeitouSystem? Current;

    /// <summary>
    /// Published after each SlowWorld.
    /// </summary>
    internal volatile Snapshot Published = new(0, 0, 0, "not a Commonwealth start", true);

    /// <summary>
    /// The pairs (saved).
    /// </summary>
    readonly List<Pair> _pairs = [];

    /// <summary>
    /// Whether the Commonwealth start's rules ran in this line of saves (saved, so they run once).
    /// </summary>
    bool _startDone;

    /// <summary>
    /// What the start rules did (shown; not saved).
    /// </summary>
    string _startNote = "not a Commonwealth start";

    /// <summary>
    /// Getting in and out of power armour (its own state, saved with the system's).
    /// </summary>
    internal readonly Piloting Piloting;

    /// <summary>
    /// The Vertibird (its own state, saved with the system's).
    /// </summary>
    internal readonly Vertibird Vertibird;

    /// <summary>
    /// Made by the factory registered in Initialize, once per world.
    /// </summary>
    public FweMeitouSystem()
    {
        Piloting = new Piloting(this);
        Vertibird = new Vertibird(this);
        Current = this;
        // A new world's characters: none is a hidden pilot of the last world's.
        PilotHider.Hidden = new HashSet<CharacterId>();
        // A new world's ashed are its own (published once it is ready).
        LaserAsh.Ashed = new Dictionary<CharacterId, long>();
        // A new world's bolts are numbered from the start again.
        LaserFx.ResetSim();
    }

    /// <summary>
    /// Step 1, serial: the mod's commands (getting in and out, headlamps).
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is EnterSuit or EnterPaired or ExitSuit or SuitLamp) Piloting.Command(world, command);
            else if (command is VbCall or VbFlare or VbBoard or VbOut or VbDropoff or VbFly or VbAway or VbDamage) Vertibird.Command(world, command);
        }
    }

    /// <summary>
    /// Step 7, serial: the Vertibird (it seats its passengers first, so a boarded suit's pilot is then held at the suit), piloting's every-tick
    /// work, then the snapshot for the window thread.
    /// </summary>
    public void SlowWorld(World world)
    {
        Vertibird.Tick(world);
        Piloting.Tick(world);
        LaserFx.SimTick(world);
        AshStep(world);
        int here = _pairs.Count(p => !world.LastingIds.Find(p.Pilot).IsNone && !world.LastingIds.Find(p.Suit).IsNone);
        Published = new Snapshot(world.Tick, _pairs.Count, here, _startNote, Options.Current.Enabled);
    }

    /// <summary>
    /// 1.4 (serial, the tick thread): a laser bolt's hit that left its victim dead marks the victim for ash; one that left it alive (Kenshi knocks
    /// out long before it kills, and a shooter does not fire at the downed) is remembered as its last blow, which any other blow forgets.
    /// </summary>
    public void HitResolved(World world, in CombatHit hit)
    {
        if (!Options.Current.Enabled || !Options.Current.LaserAsh || hit.Victim.IsNone) return;
        if (!LaserAsh.LaserHit(world, hit))
        {
            if (_laserHits.Count > 0) _laserHits.Remove(hit.Victim);
            return;
        }

        if (LaserAsh.Dead(world, hit.Victim)) _ashing.Add((hit.Victim, world.Tick));
        else _laserHits[hit.Victim] = world.Tick;
    }

    /// <summary>
    /// The new ashings get lasting ids; every 10 seconds the ashed who are gone for good are dropped; the ashed are published (by character id)
    /// when that changed.
    /// </summary>
    void AshStep(World world)
    {
        if (_laserHits.Count > 0)
        {
            // The laser-wounded: dead now (of the bolt or, down since, of its wounds) -> ash; up again, or down too long -> forgotten.
            _woundDrop.Clear();
            foreach (var (victim, tick) in _laserHits)
            {
                long age = world.Tick - tick;
                if (LaserAsh.DeadOfWounds(world, victim)) _ashing.Add((victim, world.Tick));
                else if (LaserAsh.Dead(world, victim)) { }
                else if (age <= LaserAsh.KillTicks || (age <= LaserAsh.WoundTicks && LaserAsh.Down(world, victim))) continue;
                _woundDrop.Add(victim);
            }

            foreach (var victim in _woundDrop) _laserHits.Remove(victim);
        }

        foreach (var (victim, tick) in _ashing)
        {
            if (!world.Characters.TryResolveNext(victim, out _)) continue;
            var lid = world.LastingIds.GetOrGive(victim);
            if (_ashed.TryAdd(lid, tick)) _ashChanged = true;
        }
        _ashing.Clear();

        if (world.Tick % 300 == 0 && _ashed.Count > 0)
        {
            foreach (var lid in _ashed.Keys.Where(l => world.LastingIds.Find(l).IsNone).ToList()) _ashed.Remove(lid);
            _ashChanged = true;
        }

        if (!_ashChanged) return;
        _ashChanged = false;
        var shown = new Dictionary<CharacterId, long>(_ashed.Count);
        foreach (var (lid, tick) in _ashed)
            if (world.LastingIds.Find(lid) is { IsNone: false } id) shown[id] = tick;
        LaserAsh.Ashed = shown;
    }

    /// <summary>
    /// The ashed now (FweMeitouCheck).
    /// </summary>
    internal IReadOnlyDictionary<LastingId, long> Ashed => _ashed;

    /// <summary>
    /// Orders given to a pilot inside a suit go to the suit (before any system sees them).
    /// </summary>
    public IReadOnlyList<SimCommand> Take(World world, IReadOnlyList<SimCommand> commands) =>
        Options.Current.Enabled ? Vertibird.Take(world, Piloting.Take(world, commands)) : commands;

    /// <summary>
    /// What the window thread draws of the Vertibird, with each snapshot.
    /// </summary>
    public object? Publish(World world) => Vertibird.Drawn;

    /// <summary>Fights (any thread): see <see cref="Piloting.Allows"/> and <see cref="Vertibird.Allows"/>.</summary>
    public bool Allows(World world, in EngageAsk ask) => Piloting.Allows(ask) && Vertibird.Allows(world, ask);

    /// <summary>Hits (serial): see <see cref="Piloting.HitLanding"/> and <see cref="Vertibird.HitLanding"/>.</summary>
    public void HitLanding(World world, ref PendingHit hit)
    {
        Piloting.HitLanding(ref hit);
        if (!hit.Cancelled) Vertibird.HitLanding(world, ref hit);
    }

    /// <summary>Staggers (serial): see <see cref="Piloting.Reaction"/>.</summary>
    public BlowReactionKind Reaction(World world, in BlowReactionAsk ask) => Piloting.Reaction(ask);

    /// <summary>Blocks (any thread): see <see cref="Piloting.Defence"/>.</summary>
    public int Defence(World world, in DefenceChoiceAsk ask) => Piloting.Defence(ask);

    /// <summary>Experience (any thread): see <see cref="Piloting.Gain"/>.</summary>
    public float Gain(World world, in ExperienceGain gain) => Piloting.Gain(gain);

    /// <summary>
    /// The world is ready: on a new game from the Commonwealth start, the start rules; after a load, pairs of characters gone for good dropped.
    /// </summary>
    public void Ready(World world, bool fromSave)
    {
        StartReady(world, fromSave);
        _ashChanged = true;
        Vertibird.Ready(world, fromSave);
        Piloting.Ready(world, fromSave);
    }

    void StartReady(World world, bool fromSave)
    {
        if (fromSave)
        {
            var kept = world.LastingIds.KeptIds();
            int before = _pairs.Count;
            _pairs.RemoveAll(p => !kept.Contains(p.Pilot) || !kept.Contains(p.Suit));
            if (_pairs.Count != before) FweMeitouMod.Context?.Log($"pairs: {before - _pairs.Count} dropped (pilot or suit gone for good)");
            _startNote = _startDone ? "Commonwealth start (rules ran when it began)" : "not a Commonwealth start";
            return;
        }

        if (_startDone || world.Players.StartId != RecordIds.Start) return;

        _startDone = true;
        var options = Options.Current;
        var check = RecordCheck.Last;
        if (!options.Enabled)
        {
            _startNote = "Commonwealth start: the mod is switched off, no start rules";
            return;
        }

        var player = SquadManagement.PlayerSquads(world).SelectMany(s => s.Members).ToList();
        var notes = new List<string>();
        notes.Add(options.StartKit && check?.PartOk("start") == true ? GiveSignalKit(world, player) : "signal kit off");
        notes.Add(check?.PartOk("pairs") == true ? $"{PairUp(world, player)} pairs" : "pairs off (records missing)");
        if (check?.PartOk("core") == true) notes.Add(FillStartCores(world, player));
        notes.Add(RelationNote(world));
        _startNote = "Commonwealth start: " + string.Join("; ", notes);
        FweMeitouMod.Context?.Log(_startNote);
    }

    /// <summary>
    /// The original's "stored Nora's signal pistol and five flares": into Nora's inventory, or onto the ground at her feet when it is full.
    /// </summary>
    static string GiveSignalKit(World world, List<CharacterId> player)
    {
        var table = world.Characters;
        if (world.SystemOf<PopulationSystem>() is not { } population) return "signal kit: no population";

        foreach (var id in player)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { RecordId: RecordIds.Pilot101, Inventory: { } inventory } nora)
                continue;

            var given = new List<string>();
            foreach (var (record, quantity) in new[] { (RecordIds.SignalPistol, 1), (RecordIds.Flare, 5) })
            {
                if (population.Data.Items.Create(record, quantity) is not { } item) return $"signal kit: {record} could not be made";

                if (inventory.Add(item, InventoryCommands.MainClosed(nora)))
                {
                    given.Add($"{quantity} x {item.Name}");
                    continue;
                }

                world.GroundItems.Drop(item, table.Next[slot].Position, 0);
                world.Post($"No room in {nora.Name}'s inventory: the {item.Name} is on the ground at her feet.");
                given.Add($"{quantity} x {item.Name} (on the ground)");
            }

            return "signal kit to " + nora.Name + ": " + string.Join(", ", given);
        }

        return "signal kit: Nora is not in the squad";
    }

    /// <summary>
    /// The original set the Commonwealth faction's relation to the player in code; Meitou's start applies the start's <c>faction relations</c>
    /// itself, so this only reports it.
    /// </summary>
    static string RelationNote(World world)
    {
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data) return "relation: no population";

        var relations = data.Relations;
        int faction = relations.IndexOf(RecordIds.Faction);
        return faction < 0 ? "relation: faction 131 unknown" : $"relation to the player {relations.Get(faction, relations.PlayerFaction):0}";
    }

    /// <summary>
    /// Owner's choice (2026-12-16): the start's suits come with full fusion cores (the game makes multi-charge items part-used at random).
    /// </summary>
    static string FillStartCores(World world, List<CharacterId> player)
    {
        var table = world.Characters;
        int filled = 0;
        foreach (var id in player)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { Inventory: { } inventory }) continue;
            foreach (var item in inventory.All())
            {
                if (item.Record != RecordIds.FusionCore || item.MaxCharges <= 0 || item.Charges >= item.MaxCharges) continue;
                item.Charges = item.MaxCharges;
                filled++;
            }
        }

        return $"{filled} fusion cores filled";
    }

    /// <summary>
    /// Pairs each pilot among <paramref name="characters"/> with the suit of the matching record among them (a character already paired is
    /// left as it is). Serial phases only (gives lasting ids). Returns how many pairs were made.
    /// </summary>
    internal int PairUp(World world, IReadOnlyList<CharacterId> characters)
    {
        var table = world.Characters;
        var byRecord = new Dictionary<string, List<CharacterId>>(StringComparer.Ordinal);
        foreach (var id in characters)
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) continue;
            if (!byRecord.TryGetValue(cold.RecordId, out var list)) byRecord[cold.RecordId] = list = [];
            list.Add(id);
        }

        int made = 0;
        foreach (var (pilotRecord, suitRecord) in RecordPairs)
        {
            if (!byRecord.TryGetValue(pilotRecord, out var pilots) || !byRecord.TryGetValue(suitRecord, out var suits)) continue;

            for (int i = 0; i < Math.Min(pilots.Count, suits.Count); i++)
            {
                var pilot = world.LastingIds.GetOrGive(pilots[i]);
                var suit = world.LastingIds.GetOrGive(suits[i]);
                if (_pairs.Any(p => p.Pilot == pilot || p.Suit == suit)) continue;

                _pairs.Add(new Pair(pilot, suit));
                made++;
            }
        }

        return made;
    }

    /// <summary>
    /// The pairs now (serial phases).
    /// </summary>
    internal IReadOnlyList<Pair> Pairs => _pairs;

    /// <summary>
    /// The F10 / console status line.
    /// </summary>
    internal string Status()
    {
        var s = Published;
        return $"Wasteland Expedition Port {(s.Enabled ? "on" : "OFF")}: tick {s.Tick}; {s.Pairs} pilot/suit pairs ({s.PairsHere} in the world); {s.Start}; "
               + $"power armour: {Piloting.Note}; {Vertibird.Status()}";
    }

    /// <summary>
    /// Into the save's sidecar file (meitou-mods/&lt;id&gt;.dat), between ticks. Reads lasting ids without giving any.
    /// </summary>
    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(SaveFormat);
        w.Write(_startDone);
        w.Write(_pairs.Count);
        foreach (var p in _pairs)
        {
            w.Write(p.Pilot.Value);
            w.Write(p.Suit.Value);
        }

        Piloting.Write(w);
        Vertibird.Write(w);
        w.Write(_ashed.Count);
        foreach (var (lid, tick) in _ashed.OrderBy(a => a.Key.Value))
        {
            w.Write(lid.Value);
            w.Write(tick);
        }
    }

    /// <summary>
    /// Called only when the save has data for this system. Never throws: an unreadable or newer save starts the mod fresh with a log line.
    /// </summary>
    public void Read(Stream stream)
    {
        try
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            byte format = r.ReadByte();
            if (format != SaveFormat)
            {
                FweMeitouMod.Context?.LogError($"save data format {format}, this build reads {SaveFormat}: starting the mod's state fresh");
                return;
            }

            bool done = r.ReadBoolean();
            int count = r.ReadInt32();
            if (count is < 0 or > 10_000) throw new InvalidDataException($"{count} pairs");

            var pairs = new List<Pair>(count);
            for (int i = 0; i < count; i++) pairs.Add(new Pair(new LastingId(r.ReadUInt64()), new LastingId(r.ReadUInt64())));
            Piloting.Read(r);
            Vertibird.Read(r);
            int ashes = r.ReadInt32();
            if (ashes is < 0 or > 1_000_000) throw new InvalidDataException($"{ashes} ashed");
            var ashed = new Dictionary<LastingId, long>(ashes);
            for (int i = 0; i < ashes; i++) ashed[new LastingId(r.ReadUInt64())] = r.ReadInt64();
            _startDone = done;
            _pairs.Clear();
            _pairs.AddRange(pairs);
            _ashed.Clear();
            foreach (var (lid, tick) in ashed) _ashed[lid] = tick;
            _laserHits.Clear();
            _ashChanged = true;
        }
        catch (Exception e)
        {
            _startDone = false;
            _pairs.Clear();
            _ashed.Clear();
            Piloting.Reset();
            Vertibird.Reset();
            FweMeitouMod.Context?.LogError($"save data unreadable ({e.GetType().Name}: {e.Message}): starting fresh");
        }
    }

    /// <summary>
    /// The saved state goes into the world's state hash (the determinism check compares it).
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_startDone ? 1 : 0);
        hasher.Add(_pairs.Count);
        foreach (var p in _pairs)
        {
            hasher.Add((long)p.Pilot.Value);
            hasher.Add((long)p.Suit.Value);
        }

        Piloting.Hash(ref hasher);
        Vertibird.Hash(ref hasher);
        hasher.Add(_ashed.Count);
        foreach (var (lid, tick) in _ashed.OrderBy(a => a.Key.Value))
        {
            hasher.Add((long)lid.Value);
            hasher.Add(tick);
        }

        hasher.Add(_laserHits.Count);
        foreach (var (id, tick) in _laserHits.OrderBy(h => h.Key.Slot).ThenBy(h => h.Key.Generation))
        {
            hasher.Add(id.Slot);
            hasher.Add(tick);
        }
    }

    /// <summary>
    /// For FweMeitouCheck's save round trip: an ashing.
    /// </summary>
    internal void AshForTest(ulong lid, long tick) => _ashed[new LastingId(lid)] = tick;

    /// <summary>
    /// For FweMeitouCheck's save round trip.
    /// </summary>
    internal static FweMeitouSystem ForTest(bool startDone, params (ulong Pilot, ulong Suit)[] pairs)
    {
        var s = new FweMeitouSystem { _startDone = startDone };
        foreach (var (pilot, suit) in pairs) s._pairs.Add(new Pair(new LastingId(pilot), new LastingId(suit)));
        return s;
    }

    /// <summary>
    /// For FweMeitouCheck: the start flag and the pairs, as read.
    /// </summary>
    internal (bool StartDone, int Pairs) ForTestState() => (_startDone, _pairs.Count);
}
