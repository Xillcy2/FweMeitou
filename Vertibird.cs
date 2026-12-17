using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace FweMeitou;

/// <summary>
/// Where the Vertibird is: none, the flare seen, flying in, landing, on the ground, taking off, flying to the drop-off, hovering for a place to
/// land, flying away, shot down and falling, a burning wreck on the ground.
/// </summary>
internal enum VbPhase : byte
{
    None,
    Called,
    Inbound,
    Landing,
    Landed,
    TakingOff,
    Cruise,
    Holding,
    Departing,
    Crashing,
    Wrecked,
}

/// <summary>
/// Where the Vertibird goes next: to pick up (the flare's place), to the drop-off with its passengers, or away.
/// </summary>
internal enum VbGoal : byte
{
    Pickup,
    Dropoff,
    Away,
}

/// <summary>
/// A green flare fired by <c>Caller</c> (none: the first of the player's characters; the console's test aid, no flare needed).
/// </summary>
internal sealed record VbCall(CharacterId Caller) : SimCommand;

/// <summary>
/// The console's test aid for the flare's right click: <c>User</c> uses a green flare from its own inventory or backpack, as the click does.
/// </summary>
internal sealed record VbFlare(CharacterId User) : SimCommand;

/// <summary>
/// These characters board (empty: every character of the player's within 800 units of the landed Vertibird). Instant: seated at once (test aid).
/// </summary>
internal sealed record VbBoard(IReadOnlyList<CharacterId> Who, bool Instant = false) : SimCommand;

/// <summary>
/// Everyone aboard gets out (the Vertibird on the ground).
/// </summary>
internal sealed record VbOut : SimCommand;

/// <summary>
/// The drop-off: a world point (X, Z), or none (Clear).
/// </summary>
internal sealed record VbDropoff(bool Clear, float X, float Z) : SimCommand;

/// <summary>
/// Take off and fly the passengers to the drop-off.
/// </summary>
internal sealed record VbFly : SimCommand;

/// <summary>
/// Send the Vertibird away (on the ground: its passengers get out first).
/// </summary>
internal sealed record VbAway : SimCommand;

/// <summary>
/// The console's test aid for being shot at: the hull takes this much damage, as from hits on the people aboard.
/// </summary>
internal sealed record VbDamage(float Amount) : SimCommand;

/// <summary>
/// What the window thread draws, published with each snapshot (<see cref="ISnapshotSource"/>), so the aircraft is drawn from the same tick as
/// its passengers. Times are seconds into each clip at that tick.
/// </summary>
/// <remarks>Session 4: <c>Pitch</c> and <c>Roll</c> tilt it while it falls and as a wreck; <c>Hull</c> is what is left of its hull (0 to 1);
/// <c>Hits</c> are where shots struck it this tick (the window thread throws sparks there).</remarks>
internal sealed record VbDraw(long Tick, VbPhase Phase, Vector3 Position, float Yaw, VbClip Clip, float ClipSeconds, VbClip From, float FromSeconds,
    float Blend, float RotorSeconds, bool Gun, Vector3? Flare, float FlareSeconds, Vector2? Dropoff, int Riders, bool Follow)
{
    internal float Pitch { get; init; }
    internal float Roll { get; init; }
    internal float Hull { get; init; } = 1;
    internal IReadOnlyList<Vector3> Hits { get; init; } = [];
}

/// <summary>
/// The menus' and panel's view (made by the tick thread, replaced whole).
/// </summary>
internal sealed record VbView(bool On, VbPhase Phase, VbGoal Goal, bool HasDropoff, Vector2 Dropoff, IReadOnlyList<string> Riders, int Walking,
    string Gunner, string Status, string Off)
{
    internal static readonly VbView None = new(false, VbPhase.None, VbGoal.Pickup, false, default, [], 0, "", "not called", "");

    /// <summary>The hull left (0 to 1) and whether it can be shot down (the setting).</summary>
    internal float Hull { get; init; } = 1;
    internal bool ShootDown { get; init; }
}

/// <summary>
/// What the combat filters read (any thread): who is aboard and the door gunner. Made in a serial step, never changed after.
/// </summary>
internal sealed class VbFilter(HashSet<CharacterId> aboard, CharacterId gunner, bool gunLive, bool shootDown = false, bool landed = false)
{
    internal static readonly VbFilter None = new([], CharacterId.None, false);

    internal bool Aboard(CharacterId id) => aboard.Count > 0 && aboard.Contains(id);

    internal bool Any => aboard.Count > 0;

    internal CharacterId Gunner => gunner;

    internal bool GunLive => gunLive;

    /// <summary>The people aboard may be fought (the shots strike the hull): the setting, and the aircraft whole and not falling.</summary>
    internal bool ShootDown => shootDown;

    /// <summary>On the ground: then melee fighters may reach it too.</summary>
    internal bool Landed => landed;
}

/// <summary>
/// Port of the original's Vertibird (VertibirdFlight.dll): a green flare fired from the signal pistol calls a Vertibird, which flies in and lands
/// near the flare; the squad boards it (right-click the aircraft); a drop-off is chosen on the world map; it flies its passengers there, lands,
/// lets them out and leaves. A door gunner (the first person aboard) works the left door's minigun while the aircraft is low and slow.
/// </summary>
/// <remarks>
/// <para>The aircraft is no character and no building: its state lives here (saved with the mod's system), the window thread draws it
/// (<see cref="VertibirdUi"/>) from the original's own pieces posed by its own flight clips (<see cref="VertibirdModel"/>). The flight is the
/// mod's own kinematic path (the clips do not move the aircraft): straight to the target over the terrain at a cruise height, slowing to a stop
/// above the landing site, then the original's Land and Touchdown clips while it sets down.</para>
/// <para>Passengers are held (<see cref="CharacterCold.ModHold"/>, the mod's carrier number 2) at their seats every tick: six jump seats
/// back to back in the cabin (a seated clip), the gunner standing at the left door, and two standing places for power armour. A driven suit
/// boards as itself (its pilot stays inside it). The original seats its passengers with its own cabin clips (posed in code); those come out
/// tumbled through Meitou's clip player (session 1, P4), so the port uses the game's own chair clip.</para>
/// <para>Differences from the original, chosen: a save made in flight goes on flying after the load (the original put its passengers back on
/// the ground); the flare needs the signal pistol carried (equipped or in the bags), and is fired by right-clicking the flare in a character's
/// inventory.</para>
/// <para>Shot down (session 4, the owner's choice): the aircraft has a hull of <see cref="HullMax"/> points. With people aboard, enemies may
/// shoot at them (ranged fighters at any time, melee fighters only while it is on the ground); what would strike a passenger strikes the hull
/// instead (the passengers are not hurt). An empty Vertibird has nobody to aim at, so it cannot be attacked. At zero it falls where it is,
/// spinning; on the ground everyone aboard is thrown out hurt and knocked out (never killed by the crash itself), and the wreck burns for a
/// minute and a half, then is gone. The next flare calls a new Vertibird.</para>
/// </remarks>
internal sealed class Vertibird(FweMeitouSystem owner)
{
    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Numbers (world units: 10 = 1 m; ticks: 30 a second)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    const int TicksPerSecond = 30;
    const float Dt = 1f / TicksPerSecond;

    /// <summary>
    /// Cruise speed (90 m/s), height over the ground in cruise (26 m: low enough to stay in a strategy camera's view, see the first live run),
    /// and the height it slows to over the landing site.
    /// </summary>
    internal const float CruiseSpeed = 900, CruiseHeight = 260, ApproachHeight = 90;

    /// <summary>Speeding up and slowing down (units a second, each second); climbing and sinking (units a second).</summary>
    const float Accel = 160, Decel = 170, ClimbRate = 220;

    /// <summary>How fast it turns to face where it goes (radians a second): at cruise speed, and hovering (1.2: it turns quicker when slow).</summary>
    const float TurnRate = 0.7f, HoverTurnRate = 1.6f;

    /// <summary>
    /// Its flying tilt (1.2, tester report "it moves not like a Vertibird should": it flew level and slid sideways through its turns): nose down
    /// with speed and when it speeds up, nose up when it brakes, banked into its turns; eased towards in this many radians a second. Not saved
    /// (a loaded flight eases in).
    /// </summary>
    const float CruisePitch = -0.12f, AccelPitch = -0.1f, BrakePitch = 0.16f, MaxBank = 0.42f, BankPerTurn = 0.55f, TiltRate = 0.7f;

    /// <summary>How far away it comes from, and how far it flies when it leaves.</summary>
    const float SpawnDistance = 7000, DepartDistance = 7000;

    /// <summary>The flare is seen for this long before the aircraft is on its way.</summary>
    const int CalledTicks = 4 * TicksPerSecond;

    /// <summary>The landing: the descent (the Land clip, 4.5 s) and the touchdown (2.33 s).</summary>
    const int DescendTicks = 135, TouchdownTicks = 70;

    /// <summary>The take-off (the Takeoff clip, 5 s) and the height it reaches in it.</summary>
    const int TakeoffTicks = 150;
    const float TakeoffHeight = 120;

    /// <summary>On the ground with nobody aboard: after a drop-off it leaves after 20 s; called and not boarded, after four minutes.</summary>
    const int DropoffWaitTicks = 20 * TicksPerSecond, EmptyWaitTicks = 4 * 60 * TicksPerSecond;

    /// <summary>A character walking to the door gives up after a minute.</summary>
    const int BoardTicks = 60 * TicksPerSecond;

    /// <summary>Hovering for a place to land gives up after 25 s (then it flies back to where it last landed, or leaves).</summary>
    const int HoldTicks = 25 * TicksPerSecond;

    /// <summary>How near the door a boarding character must come.</summary>
    const float DoorReach = 22;

    /// <summary>
    /// A place to land: within this many units of the drop-off (the flare: from 220 to this) on flat ground; failing that, on rougher ground up to
    /// <see cref="SiteRadiusFar"/> (the first live run's drop-off, Dust King Tower, stands in canyons with no flat spot within 130 m).
    /// </summary>
    const float SiteRadius = 1300, SiteRadiusFar = 3000;

    /// <summary>How uneven a landing site may be (the highest of its 25 points over its lowest): flat, then rough.</summary>
    internal const float FlatRange = 25, RoughRange = 50;

    /// <summary>The landing site is looked for once the aircraft is this near its target.</summary>
    const float SiteSearchDistance = 3500;

    /// <summary>Half the side of the square tested for a landing (the aircraft spans 23 m with its wings).</summary>
    const float SiteHalf = 120;

    /// <summary>The door gun: range, shot speed, damage, a burst's shots (one every 3 ticks) and the pause after it.</summary>
    internal const float GunRange = 650, GunShotSpeed = 1300, GunDamage = 14;
    const int BurstShots = 10, ShotTicks = 3, BurstPauseTicks = 45;

    /// <summary>The minigun's round (the original's own <c>live ammo</c> of its FO4 minigun record).</summary>
    const string RoundMesh = ".\\mods\\FO4Commonwealth\\character\\meshes\\nora\\P10Round.mesh";

    /// <summary>The ANIMATION record the data phase adds for a seated passenger (the game's own chair clip).</summary>
    internal const string SeatClip = "FweMeitou VB seated";
    const string SeatClipId = "3855614-FweMeitou.mod";

    /// <summary>
    /// The hull's points: about 60 crossbow bolts, or 25 hits of the original's laser rifle; a hit takes its cut, blunt and pierce damage off it
    /// (before armour: the aircraft has none of a character's).
    /// </summary>
    internal const float HullMax = 2500;

    /// <summary>Falling: gravity (units a second, each second), the spin (radians a second), and the longest fall before it counts as down.</summary>
    const float Gravity = 98, CrashSpin = 1.6f;
    const int CrashTicksMax = 12 * TicksPerSecond;

    /// <summary>The wreck burns this long, then is gone.</summary>
    const int WreckTicks = 90 * TicksPerSecond;

    /// <summary>
    /// What the crash does to each passenger: blunt damage to the torso and to one more part (cut short so that the crash itself never destroys
    /// a part: nobody dies of it or loses a limb), and how long a person is knocked out (a suit of power armour is only hurt).
    /// </summary>
    internal const float CrashBlunt = 34, CrashKnockOutSeconds = 30;

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // The cabin (model space: Y up, nose -Z, right wing +X; the ground at Y 0 when landed)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A place in the cabin: where the character's feet are, which way it faces, whether it sits (a jump seat), whether it is for power armour,
    /// whether it is the door gunner's.
    /// </summary>
    internal readonly record struct Spot(Vector3 At, Vector3 Facing, bool Seated, bool ForSuit, bool Gunner);

    /// <summary>
    /// The cabin's places: 0 the gunner at the left door, 1 to 6 jump seats back to back facing out, 7 and 8 for power armour. The cabin floor is
    /// at Y 20; the doors open on both sides (X ±20), the cabin runs from Z -18 to +6.
    /// </summary>
    internal static readonly Spot[] Spots =
    [
        new(new Vector3(-13, 20, -14.7f), -Vector3.UnitX, false, false, true),
        new(new Vector3(5, 20, -9), Vector3.UnitX, true, false, false),
        new(new Vector3(5, 20, -3), Vector3.UnitX, true, false, false),
        new(new Vector3(5, 20, 3), Vector3.UnitX, true, false, false),
        new(new Vector3(-5, 20, -9), -Vector3.UnitX, true, false, false),
        new(new Vector3(-5, 20, -3), -Vector3.UnitX, true, false, false),
        new(new Vector3(-5, 20, 3), -Vector3.UnitX, true, false, false),
        new(new Vector3(12, 20, -14), Vector3.UnitX, false, true, false),
        new(new Vector3(0, 20, -16), -Vector3.UnitZ, false, true, false),
    ];

    /// <summary>
    /// Where the passengers board and get out: on the ground outside the right door.
    /// </summary>
    internal static readonly Vector3 DoorModel = new(32, 0, -6);

    /// <summary>
    /// The door gun's muzzle (the end of <c>VBDoorGun.mesh</c>'s barrels) and the way it points.
    /// </summary>
    internal static readonly Vector3 MuzzleModel = new(-30, 26, -14.7f);

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // State (saved: see Write)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One passenger: its lasting id, its place, whether it is aboard (else walking to the door) and its clock in that state.
    /// </summary>
    internal sealed class Rider
    {
        internal LastingId Lid;
        internal CharacterId Id = CharacterId.None;
        internal int Spot;
        internal bool Aboard;
        internal int Ticks;
    }

    VbPhase _phase;
    VbGoal _goal;
    int _phaseTicks;
    Vector3 _pos;
    float _yaw;
    float _speed;

    /// <summary>The landing site (valid when <see cref="_siteFound"/>), where the last landing was (to go back to), the flare's place.</summary>
    Vector3 _site, _home, _flare;
    bool _siteFound, _hasHome;

    bool _hasDropoff;
    Vector2 _dropoff;

    /// <summary>The clip playing and its clock, the one blended from and its clock, the blend's clock and length.</summary>
    VbClip _clip = VbClip.Forward, _from = VbClip.Forward;
    int _clipTicks, _fromTicks, _blendTicks, _blendLength;

    /// <summary>Where the landing or take-off began.</summary>
    Vector3 _moveFrom;

    /// <summary>Ticks on the ground with nobody aboard; whether the last landing was a drop-off.</summary>
    int _emptyTicks;
    bool _dropped;

    readonly List<Rider> _riders = [];

    /// <summary>The hull's points left; the fall's speed and tilt; the hull warnings given (1: half gone, 2: a quarter left).</summary>
    float _hull = HullMax;
    Vector3 _vel;
    float _pitch, _roll;

    /// <summary>The flying tilt (<see cref="CruisePitch"/>), not saved.</summary>
    float _flyPitch, _flyRoll;
    byte _warned;

    // Not saved: the rotor's and the flare's clocks, the door gun's state, the site search's pace, what was told, the hits of this tick.
    readonly List<Vector3> _hits = [];
    int _rotorTicks, _flareTicks = 1 << 20;
    CharacterId _gunTarget = CharacterId.None;
    int _gunShots, _gunPause, _gunClock;
    int _searchTicks, _searchRough;
    bool _toldNoSite;

    /// <summary>The filters' view (replaced whole in serial steps).</summary>
    internal volatile VbFilter Filter = VbFilter.None;

    /// <summary>The menus' view.</summary>
    internal volatile VbView View = VbView.None;

    /// <summary>What the window thread draws (published with each snapshot).</summary>
    internal volatile VbDraw? Drawn;

    /// <summary>Whether the records it needs (signal pistol, flare) were found.</summary>
    internal static volatile bool RecordsOk;

    /// <summary>The carrier passengers are held by (the mod's number 2).</summary>
    internal static CarrierId Carrier;

    /// <summary>What the data phase did, for the log.</summary>
    internal static string DataNote = "not run";

    bool _wasOn = true;

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Data phase and registration
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The data phase: the seated passenger's clip, an ANIMATION record playing the game's own <c>sitting chair</c> animation (set by the mod
    /// with <see cref="CharacterCold.ModClip"/>; weapon, combat and stealth modes "any").
    /// </summary>
    internal static void EditData(ModDataContext c)
    {
        var r = c.Add(SeatClipId, FcsRecordType.Animation, SeatClip);
        r.Strings["anim name"] = "sitting chair";
        r.Strings["layer"] = "all";
        r.Strings["slave anim"] = "";
        r.Bools["loop"] = true;
        r.Bools["is action"] = true;
        r.Bools["idle"] = false;
        r.Floats["play speed"] = 1;
        r.Ints["chance"] = 100;
        r.Ints["has weapon R"] = 2;
        r.Ints["is combat mode"] = 2;
        r.Ints["stealth mode"] = 2;
        DataNote = "seated clip (sitting chair)";
    }

    /// <summary>
    /// Whether the Vertibird works now: the settings, the records and the original's model.
    /// </summary>
    internal static bool On => Options.Current is { Enabled: true, Vertibird: true } && RecordsOk && VertibirdModel.Shared is not null;

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Tick thread
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The world is ready: passengers aboard are held again (a hold is not saved).
    /// </summary>
    internal void Ready(World world, bool fromSave)
    {
        Resolve(world);
        if (!On)
        {
            if (_phase != VbPhase.None) ShutDown(world, "switched off");
            Publish(world);
            return;
        }

        _riders.RemoveAll(r => r.Id.IsNone);
        foreach (var r in _riders.Where(r => r.Aboard))
            if (Cold(world, r.Id) is { } cold) Seat(cold, r);
        Hold(world);
        Publish(world);
    }

    /// <summary>
    /// A command of the mod's (Inputs, serial).
    /// </summary>
    internal void Command(World world, SimCommand command)
    {
        if (!On)
        {
            world.Post("The Vertibird is switched off (Esc > Settings > Mods > Wasteland Expedition Port).");
            return;
        }

        if (_phase is VbPhase.Crashing or VbPhase.Wrecked && command is VbBoard or VbOut or VbFly or VbAway)
        {
            world.Post(_phase == VbPhase.Crashing ? "The Vertibird is going down." : "The Vertibird is a wreck. Fire another flare for a new one.");
            Publish(world);
            return;
        }

        switch (command)
        {
            case VbCall c:
                Call(world, c.Caller.IsNone ? FirstPlayer(world) : c.Caller);
                break;
            case VbFlare f:
                FlareTest(world, f.User.IsNone ? FirstPlayer(world) : f.User);
                break;
            case VbBoard b:
                Board(world, b.Who, b.Instant);
                break;
            case VbOut:
                if (_phase == VbPhase.Landed) Unload(world, tell: true);
                else world.Post("The Vertibird must be on the ground to let its passengers out.");
                break;
            case VbDropoff d:
                SetDropoff(world, d);
                break;
            case VbFly:
                Fly(world);
                break;
            case VbAway:
                Away(world);
                break;
            case VbDamage d:
                if (_phase is VbPhase.None or VbPhase.Called or VbPhase.Crashing or VbPhase.Wrecked) world.Post("No Vertibird in the air or on the ground to damage.");
                else TakeDamage(d.Amount, null);
                break;
        }

        Publish(world);
    }

    /// <summary>
    /// A right click on a green flare in a player character's inventory (a serial step): fires it when the character carries the signal pistol
    /// and no Vertibird is on its way. Returns true when the click was the flare's (the flare used, or a reason told).
    /// </summary>
    internal bool UseFlare(ItemUse use)
    {
        if (!On) return false;

        var world = use.World;
        if (Cold(world, use.User) is not { IsPlayer: true } user) return false;

        bool pistol = user.Inventory is { } inventory && inventory.All().Any(i => i.Record == RecordIds.SignalPistol);
        if (!pistol)
        {
            world.Post($"{user.Name} needs the signal pistol to fire a flare.");
            return true;
        }

        if (_phase is not (VbPhase.None or VbPhase.Departing or VbPhase.Wrecked))
        {
            world.Post(Busy());
            return true;
        }

        if (!use.Inventory.RemoveOne(use.Item))
        {
            world.Post("The flare could not be fired.");
            return true;
        }

        FweMeitouMod.Context?.Log($"vertibird: {user.Name} fired a green flare (one used)");
        Call(world, use.User);
        Publish(world);
        return true;
    }

    /// <summary>
    /// The player's characters who carry the signal pistol and a green flare (anywhere in their inventory or backpack): the window thread's menu
    /// offers them "Fire a green flare" (1.1: the pistol's description sends the player to the holder's right-click menu, which had no such row).
    /// Replaced whole every half second.
    /// </summary>
    internal volatile IReadOnlySet<CharacterId> FlareHolders = new HashSet<CharacterId>();

    void FindFlareHolders(World world)
    {
        if (!On)
        {
            if (FlareHolders.Count > 0) FlareHolders = new HashSet<CharacterId>();
            return;
        }

        HashSet<CharacterId>? holders = null;
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { IsPlayer: true, DiedTick: < 0, Inventory: { } inventory }) continue;

            bool pistol = false, flare = false;
            foreach (var item in inventory.All())
            {
                pistol |= item.Record == RecordIds.SignalPistol;
                flare |= item.Record == RecordIds.Flare;
                if (pistol && flare) break;
            }

            if (pistol && flare) (holders ??= []).Add(table.IdOf(slot));
        }

        if (holders is null ? FlareHolders.Count > 0 : !holders.SetEquals(FlareHolders)) FlareHolders = holders ?? new HashSet<CharacterId>();
    }

    /// <summary>
    /// The console's flare: the same use as the inventory's right click, on the first green flare the character carries.
    /// </summary>
    void FlareTest(World world, CharacterId user)
    {
        if (Cold(world, user) is not { Inventory: { } inventory } cold)
        {
            world.Post("Nobody to fire a flare.");
            return;
        }

        var holder = inventory.Items.Exists(i => i.Record == RecordIds.Flare) ? inventory : inventory.Backpack?.Contents;
        if (holder?.Items.Find(i => i.Record == RecordIds.Flare) is not { } flare)
        {
            world.Post($"{cold.Name} has no green flare.");
            return;
        }

        UseFlare(new ItemUse(world, user, flare, holder));
    }

    /// <summary>
    /// Every tick (SlowWorld, before piloting holds its pilots): the flight, the passengers' seats, boarding, the door gun.
    /// </summary>
    internal void Tick(World world)
    {
        if (world.Tick % 15 == 0) FindFlareHolders(world);
        if (!On)
        {
            if (_wasOn && _phase != VbPhase.None) ShutDown(world, "switched off");
            _wasOn = false;
            if (Drawn is { Phase: not VbPhase.None } || View.On) Publish(world);
            return;
        }

        _wasOn = true;
        if (_phase == VbPhase.None)
        {
            if (Drawn is { Phase: not VbPhase.None } || !View.On) Publish(world);
            return;
        }

        Resolve(world);
        _phaseTicks++;
        _clipTicks++;
        _fromTicks++;
        if (_blendTicks < _blendLength) _blendTicks++;
        _rotorTicks++;
        if (_flareTicks < 1 << 20) _flareTicks++;
        if (_hull <= 0 && _phase is not (VbPhase.Crashing or VbPhase.Wrecked)) StartCrash(world);
        else Warn(world);
        float yawBefore = _yaw, speedBefore = _speed;
        Step(world, Dt);
        Attitude(yawBefore, speedBefore, Dt);
        Riders(world);
        Hold(world);
        DoorGun(world);
        Publish(world);
        _hits.Clear();
    }

    /// <summary>
    /// Orders given to a passenger aboard are dropped (it sits in the aircraft); an order given to a character walking to the door ends its
    /// boarding (the player sent it elsewhere).
    /// </summary>
    internal IReadOnlyList<SimCommand> Take(World world, IReadOnlyList<SimCommand> commands)
    {
        if (_riders.Count == 0) return commands;

        List<SimCommand>? changed = null;
        for (int i = 0; i < commands.Count; i++)
        {
            var c = commands[i];
            if (c is not (MoveOrder or FollowOrder or AttackOrder or ShootAtOrder) || OrderGiver.Ordered(c) is not { } named) continue;

            var who = world.Ordered(c, named);
            if (!who.Any(id => _riders.Any(r => r.Id == id))) continue;

            foreach (var id in who)
                if (_riders.Find(r => r.Id == id && !r.Aboard) is { } walker) _riders.Remove(walker);

            var keep = who.Where(id => !_riders.Any(r => r.Id == id && r.Aboard)).ToList();
            if (keep.Count == who.Count) continue;

            changed ??= [.. commands];
            changed[i] = keep.Count == 0 ? null! : OrderGiver.With(c, keep) ?? c;
        }

        return changed is null ? commands : changed.Where(x => x is not null).ToList();
    }

    /// <summary>
    /// Whether <paramref name="id"/> is a passenger aboard (piloting holds a boarded suit's pilot at the suit, not under it). Serial phases.
    /// </summary>
    internal bool IsAboard(CharacterId id) => !id.IsNone && _riders.Any(r => r.Aboard && r.Id == id);

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Calling, boarding, the drop-off
    // -------------------------------------------------------------------------------------------------------------------------------------------

    void Call(World world, CharacterId caller)
    {
        if (_phase is not (VbPhase.None or VbPhase.Departing or VbPhase.Wrecked))
        {
            world.Post(Busy());
            return;
        }

        if (At(world, caller) is not { } at)
        {
            world.Post("Nobody to call the Vertibird to.");
            return;
        }

        // One flying away is turned back: its passengers (none) and its place are dropped. A wreck is gone: this is a new aircraft, its hull whole.
        _riders.Clear();
        _hull = HullMax;
        _warned = 0;
        _pitch = _roll = 0;
        _flare = at;
        _flareTicks = 0;
        _phase = VbPhase.Called;
        _phaseTicks = 0;
        _goal = VbGoal.Pickup;
        _siteFound = false;
        _toldNoSite = false;
        _emptyTicks = 0;
        _dropped = false;
        world.Post($"{world.Characters.NameOf(caller)} fires a green flare. A Vertibird is on its way.");
    }

    /// <summary>
    /// Why no new Vertibird can be called now.
    /// </summary>
    string Busy() => _phase switch
    {
        VbPhase.Landed => "The Vertibird is already here.",
        VbPhase.Crashing => "The Vertibird is going down.",
        _ => "A Vertibird is already on its way.",
    };

    /// <summary>
    /// Boards <paramref name="who"/> (the landed aircraft): each to its own place, walking to the door (or at once).
    /// </summary>
    void Board(World world, IReadOnlyList<CharacterId> who, bool instant)
    {
        if (_phase != VbPhase.Landed)
        {
            world.Post("The Vertibird must be on the ground to board it.");
            return;
        }

        var door = DoorWorld(world);
        bool tell = who.Count > 0;
        var list = tell ? who : NearPlayers(world, _pos, 800);
        var piloting = owner.Piloting.Filters;
        int boarded = 0;
        foreach (var asked in list)
        {
            // A pilot inside a suit boards as the suit.
            var id = piloting.SuitOf(asked, out var suitOf) ? suitOf : asked;
            if (_riders.Any(r => r.Id == id) || Cold(world, id) is not { } cold) continue;
            if (!cold.IsPlayer || cold.DiedTick >= 0 || cold.Medical is { Incapacitated: true }) continue;

            bool suit = Piloting.IsSuit(cold);
            if (suit && (piloting.RoleOf(id) & Role.Driven) == 0)
            {
                if (tell) world.Post($"{cold.Name} is empty: a pilot must be inside to board.");
                continue;
            }

            if (cold.ModHold is not null && !suit || !cold.CarriedBy.IsNone)
            {
                if (tell) world.Post($"{cold.Name} cannot board now.");
                continue;
            }

            int spot = FreeSpot(suit);
            if (spot < 0)
            {
                world.Post($"No room aboard for {cold.Name} (six seats, the door gun and two places for power armour).");
                continue;
            }

            var rider = new Rider { Lid = world.LastingIds.GetOrGive(id), Id = id, Spot = spot };
            _riders.Add(rider);
            boarded++;
            if (instant) Seat(cold, rider);
            else world.GiveOrder(id, TaskType.MoveCusOrdered, point: door);
        }

        _emptyTicks = 0;
        if (boarded > 0) FweMeitouMod.Context?.Log($"vertibird: {boarded} boarding{(instant ? " (at once)" : "")}");
        Hold(world);
    }

    int FreeSpot(bool suit)
    {
        var taken = _riders.Select(r => r.Spot).ToHashSet();
        for (int i = 0; i < Spots.Length; i++)
        {
            var s = Spots[i];
            if (s.ForSuit != suit || taken.Contains(i)) continue;
            if (s.Gunner && !Options.Current.VertibirdDoorGun) continue;
            return i;
        }

        return -1;
    }

    /// <summary>
    /// The passenger is aboard: held at its place, seated or standing.
    /// </summary>
    void Seat(CharacterCold cold, Rider r)
    {
        r.Aboard = true;
        r.Ticks = 0;
        cold.ModHold = new CharacterHold(Carrier);
        SetClip(cold, Spots[r.Spot].Seated ? new ModClip(SeatClip, long.MaxValue) : null);
    }

    /// <summary>
    /// Everyone aboard gets out at the door (walkers stop boarding). A dead passenger is laid at the door.
    /// </summary>
    void Unload(World world, bool tell)
    {
        var door = DoorWorld(world);
        var put = new List<CharacterId>();
        var table = world.Characters;
        foreach (var r in _riders)
        {
            if (!r.Aboard || Cold(world, r.Id) is not { } cold) continue;

            Release(cold);
            if (cold.Medical is { Dead: true })
            {
                if (table.TryResolveNext(r.Id, out int slot)) table.Next[slot].Position = door;
                continue;
            }

            put.Add(r.Id);
        }

        _riders.Clear();
        int placed = put.Count > 0 ? CharacterPlacement.Place(world, put, door) : 0;
        if (placed < put.Count)
        {
            // No walkable spot at the door: put them where the aircraft stands.
            CharacterPlacement.Place(world, put, _pos);
        }

        EndGun(world);
        if (tell && put.Count > 0) world.Post(put.Count == 1 ? $"{table.NameOf(put[0])} left the Vertibird." : $"{put.Count} left the Vertibird.");
        FweMeitouMod.Context?.Log($"vertibird: {put.Count} out at {Fmt(door)}");
    }

    void SetDropoff(World world, VbDropoff d)
    {
        if (d.Clear)
        {
            _hasDropoff = false;
            world.Post("Vertibird drop-off cleared.");
            return;
        }

        const float extent = 147456; // the world map's half side (UiWorldMapView's)
        _dropoff = new Vector2(Math.Clamp(d.X, -extent, extent), Math.Clamp(d.Z, -extent, extent));
        _hasDropoff = true;
        float km = Vector2.Distance(new Vector2(_pos.X, _pos.Z), _dropoff) / 10000f;
        world.Post(_phase == VbPhase.None ? "Vertibird drop-off set." : $"Vertibird drop-off set, {km:0.0} km away.");
        FweMeitouMod.Context?.Log($"vertibird: drop-off ({_dropoff.X:0}, {_dropoff.Y:0})");

        // In flight to an older drop-off: to the new one.
        if (_goal == VbGoal.Dropoff && _phase is VbPhase.Cruise or VbPhase.Holding)
        {
            _siteFound = false;
            _toldNoSite = false;
            if (_phase == VbPhase.Holding) Enter(VbPhase.Cruise, VbClip.Forward, 45);
        }
    }

    void Fly(World world)
    {
        if (_phase != VbPhase.Landed)
        {
            world.Post("The Vertibird must be on the ground to take off.");
            return;
        }

        if (!_riders.Any(r => r.Aboard))
        {
            world.Post("Nobody is aboard the Vertibird.");
            return;
        }

        if (!_hasDropoff)
        {
            world.Post("Choose a drop-off on the map first (right-click the Vertibird).");
            return;
        }

        if (Vector2.Distance(new Vector2(_pos.X, _pos.Z), _dropoff) < 400)
        {
            world.Post("The drop-off is where the Vertibird already is.");
            return;
        }

        _riders.RemoveAll(r => !r.Aboard);
        _goal = VbGoal.Dropoff;
        _home = _pos;
        _hasHome = true;
        _siteFound = false;
        _toldNoSite = false;
        TakeOff();
        world.Post("The Vertibird takes off for the drop-off.");
    }

    void Away(World world)
    {
        switch (_phase)
        {
            case VbPhase.None:
                return;
            case VbPhase.Landed:
                Unload(world, tell: true);
                _goal = VbGoal.Away;
                TakeOff();
                break;
            case VbPhase.Called or VbPhase.Inbound or VbPhase.Holding when !_riders.Any(r => r.Aboard):
            case VbPhase.Cruise or VbPhase.TakingOff when !_riders.Any(r => r.Aboard):
                _riders.Clear();
                Depart();
                break;
            case VbPhase.Departing:
                return;
            default:
                world.Post("The Vertibird has passengers: let it land at the drop-off first.");
                return;
        }

        world.Post("The Vertibird leaves.");
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Flight
    // -------------------------------------------------------------------------------------------------------------------------------------------

    void Step(World world, float dt)
    {
        switch (_phase)
        {
            case VbPhase.Called:
                if (_phaseTicks >= CalledTicks) Spawn(world);
                break;
            case VbPhase.Inbound:
                SearchSite(world, _flare, 220);
                if (Travel(world, _siteFound ? _site : _flare, _siteFound, dt) && _siteFound) StartLanding(world);
                else if (!_siteFound && Horizontal(_pos, _flare) < 250) Enter(VbPhase.Holding, VbClip.Hover, 60);
                break;
            case VbPhase.Cruise:
            {
                var target = DropoffPoint(world);
                SearchSite(world, target, 0);
                if (Travel(world, _siteFound ? _site : target, _siteFound, dt) && _siteFound) StartLanding(world);
                else if (!_siteFound && Horizontal(_pos, target) < 250) Enter(VbPhase.Holding, VbClip.Hover, 60);
                break;
            }
            case VbPhase.Holding:
                Hover(world, dt);
                SearchSite(world, _goal == VbGoal.Dropoff ? DropoffPoint(world) : _flare, _goal == VbGoal.Dropoff ? 0 : 220);
                if (_siteFound) Enter(_goal == VbGoal.Dropoff ? VbPhase.Cruise : VbPhase.Inbound, VbClip.Forward, 45);
                else if (_phaseTicks >= HoldTicks) NoSite(world);
                break;
            case VbPhase.Landing:
                Land(world);
                break;
            case VbPhase.Landed:
                Wait(world);
                break;
            case VbPhase.TakingOff:
                Rise(world);
                break;
            case VbPhase.Departing:
            {
                var away = _moveFrom;
                Travel(world, away, false, dt);
                if (Horizontal(_pos, away) < 60 || _phaseTicks > 60 * TicksPerSecond) Gone(world);
                break;
            }
            case VbPhase.Crashing:
                Fall(world, dt);
                break;
            case VbPhase.Wrecked:
                if (_phaseTicks >= WreckTicks)
                {
                    _phase = VbPhase.None;
                    _phaseTicks = 0;
                    FweMeitouMod.Context?.Log("vertibird: the wreck is gone");
                }

                break;
        }
    }

    /// <summary>
    /// The flare's time is over: the aircraft appears far off and flies in.
    /// </summary>
    void Spawn(World world)
    {
        ulong r = Rng.Mix((ulong)world.Tick ^ 0x5716001UL);
        float a = r % 3600 / 3600f * MathF.Tau;
        var dir = new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
        var at = _flare - dir * SpawnDistance;
        at.Y = FlightFloor(world, at, dir) + CruiseHeight;
        _pos = at;
        _yaw = a;
        _speed = CruiseSpeed;
        _siteFound = false;
        _searchTicks = 0;
        Enter(VbPhase.Inbound, VbClip.Forward, 0);
        FweMeitouMod.Context?.Log($"vertibird: inbound from {Fmt(_pos)} to the flare at {Fmt(_flare)}");
    }

    /// <summary>
    /// One tick towards <paramref name="target"/> (X, Z): turning to face the way, at speed over the terrain, slowing to a stop there when
    /// <paramref name="stopThere"/>, sinking to the approach height over it. Returns true when it is there, stopped, at that height.
    /// </summary>
    bool Travel(World world, Vector3 target, bool stopThere, float dt)
    {
        var d = new Vector2(target.X - _pos.X, target.Z - _pos.Z);
        float dist = d.Length();
        var way = dist > 0.01f ? d / dist : new Vector2(MathF.Sin(_yaw), MathF.Cos(_yaw));

        // Facing turns towards the way, quicker when slow. Fast, it flies where its nose points and slows down to make a sharp turn; slow, it
        // may slip sideways as a hovering aircraft does (1.2; 1.1 slid straight at its target at any speed).
        float fast = Math.Clamp((_speed - 150) / 450, 0, 1);
        if (dist > 4) _yaw = TurnTowards(_yaw, MathF.Atan2(way.X, way.Y), Lerp(HoverTurnRate, TurnRate, fast) * dt);

        float want = stopThere ? MathF.Min(CruiseSpeed, MathF.Sqrt(2 * Decel * MathF.Max(0, dist - 2))) : CruiseSpeed;
        float facingError = MathF.Abs(AngleDiff(_yaw, MathF.Atan2(way.X, way.Y)));
        if (facingError > 0.35f) want = MathF.Min(want, MathF.Max(200, CruiseSpeed * (1 - (facingError - 0.35f) / 1.2f)));
        _speed = want > _speed ? MathF.Min(want, _speed + Accel * dt) : MathF.Max(want, _speed - Decel * 2 * dt);

        // Over the landing site the height is taken from the site's ground alone (no look ahead at the hills beyond it).
        bool near = stopThere && dist < 300;
        float floor = near ? MathF.Max(WorldWater.Height, world.Walkability.TerrainHeight(_pos.X, _pos.Z)) : FlightFloor(world, _pos, new Vector3(way.X, 0, way.Y));
        float height = stopThere ? ApproachHeight + (CruiseHeight - ApproachHeight) * Math.Clamp((dist - 200) / 1800, 0, 1) : CruiseHeight;
        float wantY = MathF.Max(floor + 30, (near ? GroundAt(world, target) : floor) + height);

        // Rising ground ahead: it slows down until it has climbed (never into a hillside at full speed).
        float below = wantY - _pos.Y;
        if (below > 60) _speed = MathF.Min(_speed, MathF.Max(150, CruiseSpeed * (1 - (below - 60) / 300)));

        float step = MathF.Min(_speed * dt, dist);
        var nose = new Vector2(MathF.Sin(_yaw), MathF.Cos(_yaw));
        var move = Vector2.Lerp(way, nose, 0.9f * fast);
        move = move.LengthSquared() > 1e-6f ? Vector2.Normalize(move) : way;
        // Close in, the last of the way is flown straight at the target, so it always arrives.
        if (dist < 3 * step + 20) move = way;
        _pos.X += move.X * step;
        _pos.Z += move.Y * step;
        Climb(wantY, dt, floor + 30);

        return stopThere && dist < 6 && _speed < 40 && MathF.Abs(_pos.Y - wantY) < 12;
    }

    void Climb(float wantY, float dt, float minY)
    {
        float dy = wantY - _pos.Y;
        float rate = ClimbRate * dt;
        _pos.Y += Math.Clamp(dy, -rate, rate * 1.5f);
        if (_pos.Y < minY) _pos.Y = minY;
    }

    /// <summary>
    /// Hovering in place (looking for a place to land): a gentle climb to half the cruise height.
    /// </summary>
    void Hover(World world, float dt)
    {
        _speed = MathF.Max(0, _speed - Decel * 2 * dt);
        float floor = FlightFloor(world, _pos, new Vector3(MathF.Sin(_yaw), 0, MathF.Cos(_yaw)));
        Climb(floor + CruiseHeight * 0.5f, dt, floor + 30);
    }

    void StartLanding(World world)
    {
        _moveFrom = _pos;
        _speed = 0;
        Enter(VbPhase.Landing, VbClip.Land, 12);
        FweMeitouMod.Context?.Log($"vertibird: landing at {Fmt(_site)} ({_goal})");
    }

    /// <summary>
    /// The landing: down to the ground in the Land clip, then the Touchdown clip (the door opens), then on the ground.
    /// </summary>
    void Land(World world)
    {
        float ground = GroundAt(world, _site);
        if (_phaseTicks <= DescendTicks)
        {
            float t = Smooth(_phaseTicks / (float)DescendTicks);
            _pos = new Vector3(Lerp(_moveFrom.X, _site.X, t), Lerp(_moveFrom.Y, ground, t), Lerp(_moveFrom.Z, _site.Z, t));
            if (_phaseTicks == DescendTicks) SetAirClip(VbClip.Touchdown, 3);
            return;
        }

        _pos = new Vector3(_site.X, ground, _site.Z);
        if (_phaseTicks < DescendTicks + TouchdownTicks) return;

        Enter(VbPhase.Landed, VbClip.Ground, 6);
        _home = _pos;
        _hasHome = true;
        _emptyTicks = 0;
        if (_goal == VbGoal.Dropoff)
        {
            int n = _riders.Count(r => r.Aboard);
            Unload(world, tell: false);
            _dropped = true;
            _goal = VbGoal.Pickup;
            world.Post($"The Vertibird landed at the drop-off: {n} out. It leaves in 20 seconds unless someone boards.");
        }
        else
        {
            _dropped = false;
            world.Post("The Vertibird has landed. Select your squad, right-click the Vertibird and choose Board.");
        }

        FweMeitouMod.Context?.Log($"vertibird: landed at {Fmt(_pos)}");
    }

    /// <summary>
    /// On the ground: it leaves when nobody has been aboard for a while.
    /// </summary>
    void Wait(World world)
    {
        _pos.Y = GroundAt(world, _pos);
        if (_riders.Count > 0)
        {
            _emptyTicks = 0;
            return;
        }

        _emptyTicks++;
        if (_emptyTicks < (_dropped ? DropoffWaitTicks : EmptyWaitTicks)) return;

        if (!_dropped) world.Post("Nobody boarded: the Vertibird leaves.");
        _goal = VbGoal.Away;
        TakeOff();
    }

    void TakeOff()
    {
        _moveFrom = _pos;
        _speed = 0;
        Enter(VbPhase.TakingOff, VbClip.Takeoff, 6);
    }

    /// <summary>
    /// The take-off: up to <see cref="TakeoffHeight"/> in the Takeoff clip (the door shuts, the gear folds), then on its way.
    /// </summary>
    void Rise(World world)
    {
        float t = Smooth(Math.Clamp(_phaseTicks / (float)TakeoffTicks, 0, 1));
        _pos.Y = _moveFrom.Y + TakeoffHeight * t;
        if (_phaseTicks < TakeoffTicks) return;

        if (_goal == VbGoal.Dropoff && _riders.Any(r => r.Aboard)) Enter(VbPhase.Cruise, VbClip.Forward, 60);
        else Depart();
    }

    void Depart()
    {
        var dir = new Vector3(MathF.Sin(_yaw), 0, MathF.Cos(_yaw));
        _moveFrom = _pos + dir * DepartDistance;
        _goal = VbGoal.Away;
        Enter(VbPhase.Departing, VbClip.Forward, 60);
    }

    void Gone(World world)
    {
        foreach (var r in _riders.Where(r => r.Aboard))
            if (Cold(world, r.Id) is { } cold) Release(cold);
        if (_riders.Any(r => r.Aboard))
            CharacterPlacement.Place(world, [.. _riders.Where(r => r.Aboard).Select(r => r.Id)], _pos with { Y = GroundAt(world, _pos) });
        _riders.Clear();
        _phase = VbPhase.None;
        _phaseTicks = 0;
        EndGun(world);
        FweMeitouMod.Context?.Log("vertibird: gone");
    }

    /// <summary>
    /// No place to land found: back to where it last landed with its passengers, or away.
    /// </summary>
    void NoSite(World world)
    {
        if (_goal == VbGoal.Dropoff && _hasHome && _riders.Any(r => r.Aboard))
        {
            world.Post("The Vertibird found no place to land at the drop-off and flies back. Choose another drop-off to turn it round.");
            _hasDropoff = true;
            _dropoff = new Vector2(_home.X, _home.Z);
            _site = _home;
            _siteFound = true;
            Enter(VbPhase.Cruise, VbClip.Forward, 45);
            return;
        }

        if (_goal == VbGoal.Dropoff && _riders.Any(r => r.Aboard))
        {
            // Nowhere to go back to: the first walkable place anywhere near.
            _site = _pos with { Y = GroundAt(world, _pos) };
            _siteFound = true;
            Enter(VbPhase.Cruise, VbClip.Forward, 45);
            return;
        }

        world.Post("The Vertibird found no place to land near the flare and leaves.");
        _riders.Clear();
        Depart();
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Shot down
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The hull takes <paramref name="amount"/> (a shot that would have struck someone aboard, or the console's test aid); <paramref name="at"/> is
    /// where, for the sparks. Serial (the hit filter, a command).
    /// </summary>
    void TakeDamage(float amount, Vector3? at)
    {
        if (!(amount > 0) || !float.IsFinite(amount) || _phase is VbPhase.None or VbPhase.Called or VbPhase.Crashing or VbPhase.Wrecked) return;

        _hull = MathF.Max(0, _hull - amount);
        if (at is { } p && _hits.Count < 16) _hits.Add(p);
    }

    /// <summary>
    /// Tells the player when half the hull is gone and when a quarter is left.
    /// </summary>
    void Warn(World world)
    {
        if (_warned < 1 && _hull <= HullMax * 0.5f)
        {
            _warned = 1;
            world.Post("The Vertibird is taking fire: half its hull is gone.");
            FweMeitouMod.Context?.Log($"vertibird: hull {_hull:0} of {HullMax:0}");
        }

        if (_warned < 2 && _hull <= HullMax * 0.25f)
        {
            _warned = 2;
            world.Post("The Vertibird is burning: a quarter of its hull is left. Get it on the ground!");
            FweMeitouMod.Context?.Log($"vertibird: hull {_hull:0} of {HullMax:0}");
        }
    }

    /// <summary>
    /// The hull is gone: it falls where it is (on or near the ground it is wrecked at once). Walkers stop boarding.
    /// </summary>
    void StartCrash(World world)
    {
        EndGun(world);
        _riders.RemoveAll(r => !r.Aboard);
        var forward = new Vector3(MathF.Sin(_yaw), 0, MathF.Cos(_yaw));
        _vel = forward * MathF.Min(_speed, 400) + new Vector3(0, -20, 0);
        _speed = 0;
        _hasHome = false;
        world.Post("The Vertibird is shot down!");
        FweMeitouMod.Context?.Log($"vertibird: shot down at {Fmt(_pos)} ({_phase}), {_riders.Count} aboard");
        if (_pos.Y - GroundAt(world, _pos) < 40)
        {
            Impact(world);
            return;
        }

        Enter(VbPhase.Crashing, VbClip.Hover, 15);
    }

    /// <summary>
    /// One tick of the fall: gravity, the spin, the tilt; down when it reaches the ground (or after twelve seconds).
    /// </summary>
    void Fall(World world, float dt)
    {
        _vel.Y -= Gravity * dt;
        _vel.X *= 0.995f;
        _vel.Z *= 0.995f;
        _yaw += CrashSpin * dt;
        _roll = MathF.Min(0.55f, _roll + 0.35f * dt);
        _pitch = MathF.Max(-0.35f, _pitch - 0.2f * dt);
        _pos += _vel * dt;
        float ground = GroundAt(world, _pos);
        if (_pos.Y <= ground || _phaseTicks >= CrashTicksMax) Impact(world);
    }

    /// <summary>
    /// The crash: everyone aboard is put on the ground there, hurt and knocked out; the aircraft is a wreck.
    /// </summary>
    void Impact(World world)
    {
        _pos.Y = GroundAt(world, _pos);
        _vel = default;
        var table = world.Characters;
        var put = new List<CharacterId>();
        foreach (var r in _riders)
        {
            if (!r.Aboard || Cold(world, r.Id) is not { } cold) continue;

            Release(cold);
            if (cold.Medical is { Dead: true })
            {
                if (table.TryResolveNext(r.Id, out int slot)) table.Next[slot].Position = _pos;
                continue;
            }

            put.Add(r.Id);
        }

        _riders.Clear();
        if (put.Count > 0 && CharacterPlacement.Place(world, put, _pos) < put.Count) CharacterPlacement.Place(world, put, _pos);
        int hurt = put.Count(id => Injure(world, id));
        // It comes to rest slumped nose down on a broken gear, whether it fell or was wrecked on the ground.
        _pitch = Math.Clamp(_pitch, -0.2f, -0.1f);
        _roll = MathF.Max(_roll, 0.35f);
        Enter(VbPhase.Wrecked, VbClip.Ground, 0);
        world.Post(put.Count == 0 ? "The Vertibird crashed." : $"The Vertibird crashed: {put.Count} thrown out, hurt.");
        FweMeitouMod.Context?.Log($"vertibird: crashed at {Fmt(_pos)}; {put.Count} out, {hurt} hurt");
    }

    /// <summary>
    /// A crash's injuries to one passenger (serial): <see cref="CrashBlunt"/> blunt damage to the torso and to one more part chosen from the tick
    /// and the slot, each cut short so that the part stays well away from destroyed (the crash kills nobody and severs nothing); a person is then
    /// knocked out for <see cref="CrashKnockOutSeconds"/> s, a suit of power armour is not. False when nothing could be applied.
    /// </summary>
    internal static bool Injure(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { Medical: { Dead: false } medical, Race: { } race } cold) return false;
        if (world.SystemOf<PopulationSystem>()?.Data is not { } data || medical.Parts.Count == 0) return false;

        var ctx = new MedicalContext(data.Bodies.Constants, data.Bodies.Options, race)
        {
            Toughness = cold.Stats?.ScaledToughness ?? 0,
            Strength = cold.Stats?.Strength ?? 50,
            HasStats = cold.Stats is not null,
            Seed = world.Seed,
            CharacterKey = Rng.Key(id),
        };

        var parts = medical.Parts;
        int torso = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Template.Type != BodyPartType.Torso) continue;
            torso = i;
            break;
        }

        int other = (int)(Rng.Mix((ulong)world.Tick * 977UL ^ (ulong)slot) % (ulong)parts.Count);
        if (other == torso) other = (other + 1) % parts.Count;

        var events = new List<MedicalEvent>();
        foreach (int part in parts.Count > 1 ? new[] { torso, other } : new[] { torso })
        {
            var p = parts[part];
            float room = p.Flesh - p.Stun + p.MaxHp * 0.8f;
            float blunt = MathF.Min(CrashBlunt, MathF.Max(0, room));
            if (blunt > 0) medical.ApplyHit(part, new HitDamage(0, blunt, 0), ctx, events);
        }

        if (!Piloting.IsSuit(cold) && !medical.Incapacitated) medical.KnockOut(CrashKnockOutSeconds, events);
        foreach (var e in events)
        {
            if (e.Kind is not (MedicalEventKind.KnockedOut or MedicalEventKind.Died)) continue;
            TaskStart.Stand(table, slot);
            table.Next[slot].Velocity = Vector3.Zero;
        }

        return true;
    }

    /// <summary>
    /// Whether a fighter fights at range now (a crossbow or gun in hand, or a turret it mans): any thread, a read of its record.
    /// </summary>
    static bool Ranged(World world, CharacterId id)
    {
        var table = world.Characters;
        if (id.IsNone || (uint)id.Slot >= (uint)table.HighWater || table.Cold(id.Slot) is not { } c) return false;
        return c.Fighter?.Crossbow is not null || c.Gunning is not null;
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Landing sites and the ground
    // -------------------------------------------------------------------------------------------------------------------------------------------

    Vector3 DropoffPoint(World world)
    {
        var p = new Vector3(_dropoff.X, 0, _dropoff.Y);
        p.Y = GroundAt(world, p);
        return p;
    }

    /// <summary>
    /// Looks for a landing site near <paramref name="centre"/> once the aircraft is near enough (every half second), from <paramref name="min"/>
    /// out to <see cref="SiteRadius"/>. A site waits while the ground there is not read yet (the navmesh streams in near the player's people).
    /// </summary>
    void SearchSite(World world, Vector3 centre, float min)
    {
        if (_siteFound || Horizontal(_pos, centre) > SiteSearchDistance) return;
        if (_searchTicks-- > 0) return;

        _searchTicks = 15;
        var walk = world.Walkability;
        var c = new Vector2(centre.X, centre.Z);
        bool found = FindSite(walk, c, min, SiteRadius, FlatRange, out var site, out bool waiting, out string why);

        // No flat spot near: rougher ground, farther out (searched every two seconds, the wider search costs more).
        string whyFar = "";
        if (!found && !waiting && _searchRough-- <= 0)
        {
            _searchRough = 3;
            found = FindSite(walk, c, min, SiteRadiusFar, RoughRange, out site, out waiting, out whyFar);
        }

        if (found)
        {
            _site = site;
            _siteFound = true;
            FweMeitouMod.Context?.Log($"vertibird: landing site {Fmt(site)} ({Horizontal(site, centre):0} from the target)");
        }
        else if (!waiting && !_toldNoSite && whyFar.Length > 0)
        {
            _toldNoSite = true;
            FweMeitouMod.Context?.Log($"vertibird: no landing site near {Fmt(centre)} yet: flat within {SiteRadius:0}: {why}; rough within {SiteRadiusFar:0}: {whyFar}");
        }
    }

    /// <summary>
    /// The best landing site within <paramref name="min"/> to <paramref name="max"/> of <paramref name="centre"/>: rings of candidates from the
    /// inside out, each tested on a 5 by 5 grid over <see cref="SiteHalf"/> each way: every point walkable, on the open ground (not a roof or
    /// bridge), above the water, and flat (its highest point less than 25 over its lowest). The first ring with any good site gives the
    /// flattest. False when none; <paramref name="waiting"/> when part of the area is not read yet. Any thread (walkability is thread-safe).
    /// </summary>
    internal static bool FindSite(IWalkability walk, Vector2 centre, float min, float max, float maxRange, out Vector3 site, out bool waiting,
        out string why)
    {
        site = default;
        waiting = false;
        Span<int> reasons = stackalloc int[4];
        var rings = new List<float>();
        if (min <= 0) rings.Add(0);
        for (float r = MathF.Max(min, 160); r <= max; r += 160) rings.Add(r);

        foreach (float r in rings)
        {
            int count = r <= 0 ? 1 : Math.Max(8, (int)(MathF.Tau * r / 160));
            float best = float.MaxValue;
            Vector3 bestAt = default;
            for (int i = 0; i < count; i++)
            {
                float a = i * MathF.Tau / count;
                var c = centre + new Vector2(MathF.Sin(a), MathF.Cos(a)) * r;
                if (walk.AwaitsMesh(c.X, c.Y))
                {
                    waiting = true;
                    continue;
                }

                var score = SiteScore(walk, c, maxRange, out int reason);
                if (score is { } ok && ok.Range < best)
                {
                    best = ok.Range;
                    bestAt = new Vector3(c.X, ok.Height, c.Y);
                }
                else if (score is null) reasons[reason]++;
            }

            if (best < float.MaxValue)
            {
                site = bestAt;
                why = "";
                return true;
            }
        }

        why = $"{reasons[0]} not walkable, {reasons[1]} on a roof or bridge, {reasons[2]} in the water, {reasons[3]} too uneven";
        return false;
    }

    /// <summary>
    /// A candidate site: its ground height at the centre and how uneven it is (null: not a site).
    /// </summary>
    internal static (float Height, float Range)? SiteScore(IWalkability walk, Vector2 c, float maxRange, out int reason)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        reason = 0;
        for (int ix = -2; ix <= 2; ix++)
        for (int iz = -2; iz <= 2; iz++)
        {
            float x = c.X + ix * SiteHalf / 2, z = c.Y + iz * SiteHalf / 2;
            if (!walk.IsWalkable(x, z)) return null;

            float terrain = walk.TerrainHeight(x, z);
            float ground = walk.GroundHeight(x, z, terrain);
            if (MathF.Abs(ground - terrain) > 4)
            {
                reason = 1;
                return null;
            }

            if (ground < WorldWater.Height + 3)
            {
                reason = 2;
                return null;
            }

            lo = MathF.Min(lo, ground);
            hi = MathF.Max(hi, ground);
        }

        if (hi - lo > maxRange)
        {
            reason = 3;
            return null;
        }
        float centreTerrain = walk.TerrainHeight(c.X, c.Y);
        return (walk.GroundHeight(c.X, c.Y, centreTerrain), hi - lo);
    }

    /// <summary>
    /// The height the aircraft keeps clear of: the terrain (or the sea) under it and ahead of it, and the highest floor a building has there
    /// (the walkable surface nearest a point high above: a roof walk or an upper floor), so it climbs over a town.
    /// </summary>
    static float FlightFloor(World world, Vector3 at, Vector3 ahead)
    {
        var walk = world.Walkability;
        float floor = WorldWater.Height;
        foreach (float d in (ReadOnlySpan<float>)[0, 250, 600, 1000, 1500, 2200])
        {
            var p = at + ahead * d;
            float terrain = walk.TerrainHeight(p.X, p.Z);
            floor = MathF.Max(floor, MathF.Max(terrain, walk.GroundHeight(p.X, p.Z, terrain + 5000)));
        }

        return floor;
    }

    /// <summary>
    /// The ground under a point (the terrain where no floor lies over it).
    /// </summary>
    static float GroundAt(World world, Vector3 at)
    {
        var walk = world.Walkability;
        float terrain = walk.TerrainHeight(at.X, at.Z);
        return MathF.Max(walk.GroundHeight(at.X, at.Z, terrain), WorldWater.Height);
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Passengers
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Walkers reaching the door are seated; walkers who cannot are dropped; a passenger who died stays aboard until the landing.
    /// </summary>
    void Riders(World world)
    {
        if (_riders.Count == 0) return;

        var door = DoorWorld(world);
        var table = world.Characters;
        for (int i = _riders.Count - 1; i >= 0; i--)
        {
            var r = _riders[i];
            r.Ticks++;
            var cold = Cold(world, r.Id);
            if (cold is null)
            {
                _riders.RemoveAt(i);
                continue;
            }

            if (r.Aboard) continue;

            bool fit = cold.DiedTick < 0 && cold.Medical is not { Incapacitated: true } && cold.IsPlayer;
            if (_phase != VbPhase.Landed || !fit || r.Ticks > BoardTicks)
            {
                if (fit && r.Ticks > BoardTicks) world.Post($"{cold.Name} could not reach the Vertibird.");
                _riders.RemoveAt(i);
                continue;
            }

            if (!table.TryResolveNext(r.Id, out int slot)) continue;
            var d = table.Next[slot].Position - door;
            if (d.X * d.X + d.Z * d.Z <= DoorReach * DoorReach) Seat(cold, r);
        }
    }

    /// <summary>
    /// Puts each passenger aboard at its place (every tick: the hold stops its own steps, the mod places it).
    /// </summary>
    void Hold(World world)
    {
        if (!_riders.Any(r => r.Aboard)) return;

        var body = BodyWorld();
        var table = world.Characters;
        foreach (var r in _riders)
        {
            if (!r.Aboard || !table.TryResolveNext(r.Id, out int slot) || table.Cold(slot) is not { } cold) continue;

            var spot = Spots[r.Spot];
            cold.ModHold ??= new CharacterHold(Carrier);
            if (spot.Seated && cold.ModClip is not { Name: SeatClip } && cold.DiedTick < 0) SetClip(cold, new ModClip(SeatClip, long.MaxValue));
            ref var at = ref table.Next[slot];
            at.Position = Vector3.Transform(spot.At, body);
            var facing = Vector3.TransformNormal(spot.Facing, body);
            at.Yaw = MathF.Atan2(facing.X, facing.Z);
        }
    }

    /// <summary>
    /// The aircraft's body in the world now (model space to world: the body bone's move in the clip playing, then the aircraft's place).
    /// </summary>
    Matrix4x4 BodyWorld()
    {
        var world = AircraftWorld(_pos, _yaw, _pitch + _flyPitch, _roll + _flyRoll);
        return VertibirdModel.Shared is { } model ? model.BodyOffset(_clip, ClipSeconds(_clipTicks), _from, ClipSeconds(_fromTicks), BlendNow()) * world : world;
    }

    Vector3 DoorWorld(World world)
    {
        var p = Vector3.Transform(DoorModel, AircraftWorld(_pos, _yaw));
        p.Y = GroundAt(world, p);
        return p;
    }

    /// <summary>
    /// The aircraft's model-to-world transform at <paramref name="at"/> facing <paramref name="yaw"/> (forward (sin yaw, cos yaw); the model's
    /// nose is -Z, so it turns half round first).
    /// </summary>
    internal static Matrix4x4 AircraftWorld(Vector3 at, float yaw) => Matrix4x4.CreateRotationY(yaw + MathF.PI) * Matrix4x4.CreateTranslation(at);

    /// <summary>
    /// The same, tilted: <paramref name="pitch"/> about its own side axis (negative: nose down), <paramref name="roll"/> about its length (shot
    /// down and wrecked).
    /// </summary>
    internal static Matrix4x4 AircraftWorld(Vector3 at, float yaw, float pitch, float roll) =>
        pitch == 0 && roll == 0 ? AircraftWorld(at, yaw)
        : Matrix4x4.CreateRotationZ(roll) * Matrix4x4.CreateRotationX(pitch) * Matrix4x4.CreateRotationY(yaw + MathF.PI) * Matrix4x4.CreateTranslation(at);

    static void Release(CharacterCold cold)
    {
        if (cold.ModHold is { } hold && hold.By == Carrier) cold.ModHold = null;
        if (cold.ModClip is { Name: SeatClip }) cold.ModClip = null;
    }

    static void SetClip(CharacterCold cold, ModClip? clip)
    {
        if (cold.ModClip is { } now && now.Name != SeatClip) return;
        if (cold.ModClip != clip) cold.ModClip = clip;
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // The door gun
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether the gun may fire now: on the ground, landing, taking off or hovering (not in fast flight).
    /// </summary>
    bool GunPhase => _phase is VbPhase.Landed or VbPhase.Landing or VbPhase.TakingOff or VbPhase.Holding;

    /// <summary>
    /// The gunner works the left door's minigun as a turret's gunner works its turret (the game's own target choice, aim and line of fire, the
    /// Turrets skill's spread and experience): bursts of <see cref="BurstShots"/> rounds, then a pause.
    /// </summary>
    void DoorGun(World world)
    {
        var gunner = _riders.Find(r => r.Aboard && Spots[r.Spot].Gunner);
        if (gunner is null || !Options.Current.VertibirdDoorGun || !GunPhase || world.SystemOf<CombatSystem>() is not { } combat)
        {
            EndGun(world);
            return;
        }

        var table = world.Characters;
        if (!table.TryResolveNext(gunner.Id, out int g) || table.Cold(g) is not { DiedTick: < 0 } cold || cold.Medical is { Incapacitated: true })
        {
            EndGun(world);
            return;
        }

        var body = BodyWorld();
        var muzzle = Vector3.Transform(MuzzleModel, body);
        var out_ = Vector3.TransformNormal(-Vector3.UnitX, body);
        float yaw = MathF.Atan2(out_.X, out_.Z);
        _gunClock++;

        // 1.3.3 (tester 2026-12-17: "fix AI targeting dead enemies"): a target that died or went down is let go at once and another chosen this
        // tick. The gun looked again only every tenth tick, so a burst ran on into the body for up to ten ticks.
        if (!_gunTarget.IsNone && (!table.TryResolveNext(_gunTarget, out int held) || Down(table.Cold(held))))
        {
            combat.ModShotOver(world, g, _gunTarget);
            _gunTarget = CharacterId.None;
            _gunShots = 0;
        }

        if (_gunClock % 10 == 0 || _gunTarget.IsNone)
        {
            // The turret's own choice reads the gunner's senses (the aggro look's ENEMY tags); a held gunner's look found none for a bandit
            // standing 38 m off the door in the second live run, so the nearest enemy in reach on the gun's side is taken when it finds none.
            int t = combat.GunTarget(world, g, muzzle, yaw, GunRange, _gunTarget);
            if (t >= 0 && Down(table.Cold(t))) t = -1;
            string how = "turret choice";
            if (t < 0)
            {
                t = NearestEnemy(world, combat, g, cold, muzzle, new Vector2(out_.X, out_.Z));
                how = "nearest enemy";
            }

            var next = t >= 0 ? table.IdOf(t) : CharacterId.None;
            if (next != _gunTarget)
            {
                if (!_gunTarget.IsNone) combat.ModShotOver(world, g, _gunTarget);
                _gunTarget = next;
                _gunShots = 0;
                if (t >= 0)
                    FweMeitouMod.Context?.Log($"vertibird: door gun ({cold.Name}) on {table.NameOf(next)} [c:{next.Slot}.{next.Generation}], "
                                              + $"{Vector3.Distance(table.Previous[t].Position, muzzle) / 10:0} m ({how})");
            }
        }

        if (_gunTarget.IsNone || !table.TryResolveNext(_gunTarget, out int target)) return;

        if (_gunPause > 0)
        {
            _gunPause--;
            if (_gunClock % TicksPerSecond == 0) combat.GunXp(world, g, 1, reloading: true);
            return;
        }

        if (_gunClock % TicksPerSecond == 0) combat.GunXp(world, g, 1, reloading: false);
        if (_gunClock % ShotTicks != 0) return;

        if (CombatSystem.GunAim(world, target, muzzle, GunShotSpeed) is not { } aim || !combat.GunLineClear(world, g, target, muzzle, aim, GunRange)) return;

        // The spread narrows with the gunner's Turrets level (7 degrees untrained, half a degree at 100).
        float skill = cold.Stats?.Stored(StatsEnumerated.Turrets) ?? 0;
        float spread = Lerp(0.12f, 0.009f, Math.Clamp(skill / 100, 0, 1));
        ulong h = Rng.Mix((ulong)world.Tick * 31 ^ (ulong)g);
        float du = ((h & 0xFFFF) / 65535f * 2 - 1) * spread, dv = ((h >> 16 & 0xFFFF) / 65535f * 2 - 1) * spread;
        var dir = Vector3.Normalize(aim - muzzle);
        var cross = Vector3.Cross(dir, Vector3.UnitY);
        var side = cross.LengthSquared() > 1e-6f ? Vector3.Normalize(cross) : Vector3.UnitX;
        var up = Vector3.Cross(side, dir);
        dir = Vector3.Normalize(dir + side * du + up * dv);
        combat.ModShot(world, new ModBolt(g, target, muzzle, dir, GunShotSpeed, GunRange, GunDamage) { Mesh = RoundMesh, Turret = true, ShootSound = 0 });
        if (++_gunShots >= BurstShots)
        {
            _gunShots = 0;
            _gunPause = BurstPauseTicks;
        }
    }

    /// <summary>
    /// The nearest character within the gun's reach on its side (within 80 degrees of where it points) whom the gunner regards as an enemy (the
    /// game's one enemy test), alive and on its feet; -1 for none.
    /// </summary>
    static int NearestEnemy(World world, CombatSystem combat, int g, CharacterCold gunner, Vector3 muzzle, Vector2 facing)
    {
        var table = world.Characters;
        var prev = table.Previous;
        var f = facing.LengthSquared() > 1e-6f ? Vector2.Normalize(facing) : Vector2.UnitY;
        int best = -1;
        float bestD = GunRange * GunRange;
        for (int o = 0; o < table.HighWater; o++)
        {
            if (o == g || !prev[o].Alive) continue;

            var d = prev[o].Position - muzzle;
            float h2 = d.X * d.X + d.Z * d.Z;
            if (h2 > bestD || h2 < 1) continue;
            if ((d.X * f.X + d.Z * f.Y) / MathF.Sqrt(h2) < 0.17f) continue;
            if (table.Cold(o) is not { } oc || oc.IsPlayer || Down(oc)) continue;
            if (!CharacterFacts.RegardsEnemy(world, combat.Memory, combat.Relations, g, gunner, o, oc, disguise: true)) continue;

            best = o;
            bestD = h2;
        }

        return best;
    }

    /// <summary>
    /// Dead, or down (knocked out, or too hurt to stand): not a target for the door gun.
    /// </summary>
    internal static bool Down(CharacterCold? cold) => cold is null || cold.DiedTick >= 0 || cold.Medical is { Incapacitated: true };

    void EndGun(World world)
    {
        if (_gunTarget.IsNone) return;

        var gunner = _riders.Find(r => r.Aboard && Spots[r.Spot].Gunner);
        if (gunner is not null && world.SystemOf<CombatSystem>() is { } combat && world.Characters.TryResolveNext(gunner.Id, out int g))
            combat.ModShotOver(world, g, _gunTarget);
        _gunTarget = CharacterId.None;
        _gunShots = 0;
        _gunPause = 0;
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Filters (any thread; read only Filter)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Fights: a passenger aboard fights no one but the door gunner while its gun may fire. Whether a passenger may be fought: with the
    /// shoot-down setting, by fighters at range at any time and by anyone while the aircraft is on the ground (what strikes them strikes the
    /// hull); without it, by nobody.
    /// </summary>
    internal bool Allows(World world, in EngageAsk ask) => Allows(ask, world, false);

    /// <summary>
    /// <see cref="Allows(World, in EngageAsk)"/>, and for FweMeitouCheck without a world: then <paramref name="rangedForTest"/> says whether
    /// the attacker shoots.
    /// </summary>
    internal bool Allows(in EngageAsk ask, World? world, bool rangedForTest)
    {
        var f = Filter;
        if (!f.Any) return true;
        if (f.Aboard(ask.Target))
        {
            if (!f.ShootDown || f.Aboard(ask.Attacker)) return false;
            return f.Landed || (world is null ? rangedForTest : Ranged(world, ask.Attacker));
        }

        return !f.Aboard(ask.Attacker) || f.GunLive && ask.Attacker == f.Gunner;
    }

    /// <summary>
    /// Hits: nothing lands on a passenger aboard, and a passenger's own blows land on nobody (the gunner's rounds do). With the shoot-down setting
    /// an enemy's bolt (or, on the ground, blow) meant for a passenger strikes the hull instead: its cut, blunt and pierce damage come off it.
    /// </summary>
    internal void HitLanding(World? world, ref PendingHit hit)
    {
        var f = Filter;
        if (!f.Any) return;
        if (hit.Source == CombatHitSource.Melee && f.Aboard(hit.Attacker))
        {
            hit.Cancelled = true;
            return;
        }

        if (!f.Aboard(hit.Victim)) return;

        hit.Cancelled = true;
        if (!f.ShootDown || f.Aboard(hit.Attacker) || hit.Source == CombatHitSource.Melee && !f.Landed) return;

        var table = world?.Characters;
        if (table is not null && table.TryResolveNext(hit.Attacker, out int a) && table.Cold(a) is { IsPlayer: true }) return;

        var p = hit.Packet;
        Vector3? at = table is not null && table.TryResolveNext(hit.Victim, out int v) ? table.Next[v].Position + new Vector3(0, 10, 0) : null;
        TakeDamage(p.Cut + p.Blunt + p.Pierce, at);
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Clips
    // -------------------------------------------------------------------------------------------------------------------------------------------

    void Enter(VbPhase phase, VbClip clip, int blend)
    {
        _phase = phase;
        _phaseTicks = 0;
        SetAirClip(clip, blend);
    }

    void SetAirClip(VbClip clip, int blend)
    {
        if (clip == _clip && VertibirdModel.Loops(clip)) return;

        _from = _clip;
        _fromTicks = _clipTicks;
        _clip = clip;
        _clipTicks = 0;
        _blendTicks = 0;
        _blendLength = Math.Max(0, blend);
    }

    float BlendNow() => _blendLength <= 0 ? 1 : Math.Clamp(_blendTicks / (float)_blendLength, 0, 1);

    static float ClipSeconds(int ticks) => ticks / (float)TicksPerSecond;

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Views
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The draw record, the filters' and the menus' views, made whole at the end of each tick and after each command.
    /// </summary>
    void Publish(World world)
    {
        bool on = On;
        if (!on || _phase == VbPhase.None)
        {
            Drawn = new VbDraw(world.Tick, VbPhase.None, default, 0, VbClip.Forward, 0, VbClip.Forward, 0, 1, 0, false, null, 0,
                _hasDropoff ? _dropoff : null, 0, false);
            Filter = VbFilter.None;
            View = new VbView(on, VbPhase.None, VbGoal.Pickup, _hasDropoff, _dropoff, [], 0, "", on ? "not called" : "off", on ? "" : OffReason());
            return;
        }

        int aboard = _riders.Count(r => r.Aboard);
        bool flareShown = _phase is VbPhase.Called or VbPhase.Inbound or VbPhase.Holding && _goal == VbGoal.Pickup;
        bool follow = aboard > 0 && _phase is VbPhase.TakingOff or VbPhase.Cruise or VbPhase.Holding or VbPhase.Landing or VbPhase.Crashing
                      && Options.Current.VertibirdCamera;
        Drawn = new VbDraw(world.Tick, _phase, _pos, _yaw, _clip, ClipSeconds(_clipTicks), _from, ClipSeconds(_fromTicks), BlendNow(),
            ClipSeconds(_rotorTicks), Options.Current.VertibirdDoorGun, flareShown ? _flare : null, ClipSeconds(_flareTicks),
            _hasDropoff ? _dropoff : null, aboard, follow)
        {
            Pitch = _pitch + _flyPitch,
            Roll = _roll + _flyRoll,
            Hull = _phase == VbPhase.Wrecked ? 0 : _hull / HullMax,
            Hits = _hits.Count == 0 ? [] : [.. _hits],
        };

        bool shootDown = Options.Current.VertibirdShootDown && _phase is not (VbPhase.Crashing or VbPhase.Wrecked);
        var aboardIds = _riders.Where(r => r.Aboard && !r.Id.IsNone).Select(r => r.Id).ToHashSet();
        var gunner = _riders.Find(r => r.Aboard && Spots[r.Spot].Gunner);
        Filter = aboardIds.Count == 0 ? VbFilter.None
            : new VbFilter(aboardIds, gunner?.Id ?? CharacterId.None, GunPhase && Options.Current.VertibirdDoorGun, shootDown, _phase == VbPhase.Landed);
        var names = _riders.Where(r => r.Aboard).Select(r => world.Characters.NameOf(r.Id)).ToList();
        View = new VbView(true, _phase, _goal, _hasDropoff, _dropoff, names, _riders.Count(r => !r.Aboard),
            gunner is null ? "" : world.Characters.NameOf(gunner.Id), Describe(world), "")
        {
            Hull = _phase == VbPhase.Wrecked ? 0 : _hull / HullMax,
            ShootDown = Options.Current.VertibirdShootDown,
        };
    }

    string Describe(World world)
    {
        string where = _phase switch
        {
            VbPhase.Called => "flare fired, on its way",
            VbPhase.Inbound => $"flying in, {Horizontal(_pos, _siteFound ? _site : _flare) / 10000f:0.0} km out",
            VbPhase.Landing => "landing",
            VbPhase.Landed => _riders.Count == 0 ? $"on the ground, leaves in {Math.Max(0, (_dropped ? DropoffWaitTicks : EmptyWaitTicks) - _emptyTicks) / TicksPerSecond} s" : "on the ground",
            VbPhase.TakingOff => "taking off",
            VbPhase.Cruise => $"flying to the drop-off, {Horizontal(_pos, new Vector3(_dropoff.X, 0, _dropoff.Y)) / 10000f:0.0} km to go",
            VbPhase.Holding => "looking for a place to land",
            VbPhase.Departing => "leaving",
            VbPhase.Crashing => "shot down, going down",
            VbPhase.Wrecked => $"a burning wreck (gone in {Math.Max(0, WreckTicks - _phaseTicks) / TicksPerSecond} s)",
            _ => "not called",
        };
        return where;
    }

    static string OffReason() =>
        !Options.Current.Enabled ? "the mod is switched off"
        : !Options.Current.Vertibird ? "switched off in the settings"
        : !RecordsOk ? "the signal pistol's or flare's record is missing"
        : VertibirdModel.Shared is null ? VertibirdModel.Note
        : "";

    /// <summary>
    /// The F10 / console line.
    /// </summary>
    internal string Status()
    {
        var v = View;
        if (!v.On) return "Vertibird: off (" + (v.Off.Length > 0 ? v.Off : OffReason()) + ")";

        var d = Drawn;
        string riders = v.Riders.Count == 0 ? "nobody aboard" : $"aboard: {string.Join(", ", v.Riders)}" + (v.Gunner.Length > 0 ? $" (gunner {v.Gunner})" : "");
        return $"Vertibird: {v.Status} [{v.Phase}, goal {v.Goal}]"
               + (v.Phase is not (VbPhase.None or VbPhase.Called or VbPhase.Wrecked)
                   ? $"; hull {v.Hull * HullMax:0}/{HullMax:0}" + (v.ShootDown ? "" : " (cannot be shot down)")
                   : "")
               + (d is { Phase: not VbPhase.None } ? $" at ({d.Position.X:0}, {d.Position.Y:0}, {d.Position.Z:0}) facing {d.Yaw * 180 / MathF.PI:0}, pitch {d.Pitch * 180 / MathF.PI:0.0}, bank {d.Roll * 180 / MathF.PI:0.0}" : "")
               + $"; {riders}" + (v.Walking > 0 ? $"; {v.Walking} walking to the door" : "")
               + $"; drop-off {(v.HasDropoff ? $"({v.Dropoff.X:0}, {v.Dropoff.Y:0})" : "none")}";
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Switching off
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The Vertibird switched off (setting, records or model gone): passengers are put on the ground under it, the aircraft is gone.
    /// </summary>
    void ShutDown(World world, string why)
    {
        var put = new List<CharacterId>();
        foreach (var r in _riders)
        {
            if (!r.Aboard || Cold(world, r.Id) is not { } cold) continue;

            Release(cold);
            if (cold.DiedTick < 0) put.Add(r.Id);
        }

        if (put.Count > 0) CharacterPlacement.Place(world, put, _pos with { Y = GroundAt(world, _pos) });
        if (put.Count > 0) world.Post($"The Vertibird is {why}: its passengers are on the ground below it.");
        EndGun(world);
        _riders.Clear();
        _phase = VbPhase.None;
        _phaseTicks = 0;
        FweMeitouMod.Context?.Log($"vertibird: {why}; {put.Count} passengers put down at {Fmt(_pos)}");
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Save and hash
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The state for the save (format 4 of the system's save; 4 added the hull and the fall): the flight, the drop-off and the passengers aboard (a character walking to the
    /// door is not saved). Reads lasting ids only.
    /// </summary>
    internal void Write(BinaryWriter w)
    {
        w.Write(_hasDropoff);
        w.Write(_dropoff.X);
        w.Write(_dropoff.Y);
        w.Write((byte)_phase);
        if (_phase == VbPhase.None) return;

        w.Write((byte)_goal);
        w.Write(_phaseTicks);
        Write(w, _pos);
        w.Write(_yaw);
        w.Write(_speed);
        Write(w, _site);
        w.Write(_siteFound);
        Write(w, _home);
        w.Write(_hasHome);
        Write(w, _flare);
        Write(w, _moveFrom);
        w.Write((byte)_clip);
        w.Write(_clipTicks);
        w.Write((byte)_from);
        w.Write(_fromTicks);
        w.Write(_blendTicks);
        w.Write(_blendLength);
        w.Write(_emptyTicks);
        w.Write(_dropped);
        w.Write(_hull);
        w.Write(_warned);
        Write(w, _vel);
        w.Write(_pitch);
        w.Write(_roll);
        var aboard = _riders.Where(r => r.Aboard).ToList();
        w.Write(aboard.Count);
        foreach (var r in aboard)
        {
            w.Write(r.Lid.Value);
            w.Write((byte)r.Spot);
        }
    }

    /// <summary>
    /// The saved state. Throws on data it cannot read (the system then starts the mod fresh).
    /// </summary>
    internal void Read(BinaryReader r)
    {
        bool hasDropoff = r.ReadBoolean();
        var dropoff = new Vector2(r.ReadSingle(), r.ReadSingle());
        var phase = (VbPhase)r.ReadByte();
        if (!Enum.IsDefined(phase)) throw new InvalidDataException($"vertibird phase {phase}");

        Reset();
        _hasDropoff = hasDropoff;
        _dropoff = dropoff;
        if (phase == VbPhase.None) return;

        var goal = (VbGoal)r.ReadByte();
        int phaseTicks = r.ReadInt32();
        var pos = ReadV(r);
        float yaw = r.ReadSingle(), speed = r.ReadSingle();
        var site = ReadV(r);
        bool siteFound = r.ReadBoolean();
        var home = ReadV(r);
        bool hasHome = r.ReadBoolean();
        var flare = ReadV(r);
        var moveFrom = ReadV(r);
        var clip = (VbClip)r.ReadByte();
        int clipTicks = r.ReadInt32();
        var from = (VbClip)r.ReadByte();
        int fromTicks = r.ReadInt32(), blendTicks = r.ReadInt32(), blendLength = r.ReadInt32(), emptyTicks = r.ReadInt32();
        bool dropped = r.ReadBoolean();
        float hull = r.ReadSingle();
        byte warned = r.ReadByte();
        var vel = ReadV(r);
        float pitch = r.ReadSingle(), roll = r.ReadSingle();
        int count = r.ReadInt32();
        if (!Enum.IsDefined(goal) || !Enum.IsDefined(clip) || !Enum.IsDefined(from) || count is < 0 or > 64)
            throw new InvalidDataException("vertibird data out of range");
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z) || !float.IsFinite(yaw))
            throw new InvalidDataException("vertibird position not finite");
        if (!float.IsFinite(hull) || hull < 0 || hull > HullMax || !float.IsFinite(vel.X) || !float.IsFinite(vel.Y) || !float.IsFinite(vel.Z)
            || !float.IsFinite(pitch) || !float.IsFinite(roll))
            throw new InvalidDataException("vertibird hull or fall out of range");

        var riders = new List<Rider>(count);
        for (int i = 0; i < count; i++)
        {
            var lid = new LastingId(r.ReadUInt64());
            int spot = r.ReadByte();
            if (lid.IsNone || spot >= Spots.Length) throw new InvalidDataException("vertibird passenger");
            riders.Add(new Rider { Lid = lid, Spot = spot, Aboard = true });
        }

        (_phase, _goal, _phaseTicks, _pos, _yaw, _speed) = (phase, goal, phaseTicks, pos, yaw, speed);
        (_site, _siteFound, _home, _hasHome, _flare, _moveFrom) = (site, siteFound, home, hasHome, flare, moveFrom);
        (_clip, _clipTicks, _from, _fromTicks, _blendTicks, _blendLength) = (clip, clipTicks, from, fromTicks, blendTicks, blendLength);
        (_emptyTicks, _dropped) = (emptyTicks, dropped);
        (_hull, _warned, _vel, _pitch, _roll) = (hull, warned, vel, pitch, roll);
        _riders.AddRange(riders);
    }

    /// <summary>
    /// No Vertibird (a fresh state).
    /// </summary>
    internal void Reset()
    {
        _phase = VbPhase.None;
        _goal = VbGoal.Pickup;
        _phaseTicks = 0;
        _riders.Clear();
        _siteFound = _hasHome = _dropped = false;
        _clip = _from = VbClip.Forward;
        _clipTicks = _fromTicks = _blendTicks = _blendLength = _emptyTicks = 0;
        _gunTarget = CharacterId.None;
        _hasDropoff = false;
        _hull = HullMax;
        _warned = 0;
        _vel = default;
        _pitch = _roll = 0;
        _hits.Clear();
    }

    /// <summary>
    /// The state in the world's hash.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add((int)_phase);
        hasher.Add(_hasDropoff);
        hasher.Add(_dropoff);
        if (_phase == VbPhase.None) return;

        hasher.Add((int)_goal);
        hasher.Add(_phaseTicks);
        hasher.Add(_pos);
        hasher.Add(_yaw);
        hasher.Add(_speed);
        hasher.Add(_site);
        hasher.Add(_siteFound);
        hasher.Add((int)_clip);
        hasher.Add(_clipTicks);
        hasher.Add(_hull);
        hasher.Add(_vel);
        hasher.Add(_pitch);
        hasher.Add(_roll);
        hasher.Add(_riders.Count);
        foreach (var r in _riders)
        {
            hasher.Add((long)r.Lid.Value);
            hasher.Add(r.Spot);
            hasher.Add(r.Aboard);
            hasher.Add(r.Ticks);
        }
    }

    /// <summary>For FweMeitouCheck: a Vertibird in flight with passengers (lasting ids, places).</summary>
    internal void SetForTest(VbPhase phase, Vector3 pos, float yaw, Vector2? dropoff, params (ulong Lid, int Spot)[] riders)
    {
        Reset();
        _phase = phase;
        _goal = VbGoal.Dropoff;
        _pos = pos;
        _yaw = yaw;
        _phaseTicks = 77;
        _clip = VbClip.Forward;
        _clipTicks = 123;
        if (dropoff is { } d)
        {
            _hasDropoff = true;
            _dropoff = d;
        }

        foreach (var (lid, spot) in riders) _riders.Add(new Rider { Lid = new LastingId(lid), Spot = spot, Aboard = true });
    }

    /// <summary>For FweMeitouCheck: the hull's points and the fall's tilt, as read; set them.</summary>
    internal (float Hull, float Pitch, float Roll) ForTestHull() => (_hull, _pitch, _roll);

    internal void SetHullForTest(float hull, float pitch, float roll) => (_hull, _pitch, _roll) = (hull, pitch, roll);

    /// <summary>For FweMeitouCheck: the state as read.</summary>
    internal (VbPhase Phase, Vector3 Pos, float Yaw, int PhaseTicks, int ClipTicks, bool HasDropoff, Vector2 Dropoff, (ulong Lid, int Spot)[] Riders) ForTest() =>
        (_phase, _pos, _yaw, _phaseTicks, _clipTicks, _hasDropoff, _dropoff, [.. _riders.Select(r => (r.Lid.Value, r.Spot))]);

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------------------------------------------------------------------------

    void Resolve(World world)
    {
        foreach (var r in _riders) r.Id = world.LastingIds.Find(r.Lid);
    }

    static CharacterCold? Cold(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null;

    static Vector3? At(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Next[slot].Position : null;

    static CharacterId FirstPlayer(World world) =>
        SquadManagement.PlayerSquads(world).SelectMany(s => s.Members).FirstOrDefault(id => Cold(world, id) is { DiedTick: < 0 }, CharacterId.None);

    static List<CharacterId> NearPlayers(World world, Vector3 at, float within)
    {
        var list = new List<CharacterId>();
        foreach (var id in SquadManagement.PlayerSquads(world).SelectMany(s => s.Members))
            if (At(world, id) is { } p && Horizontal(p, at) <= within) list.Add(id);
        return list;
    }

    static float Horizontal(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    static float Smooth(float t) => t * t * (3 - 2 * t);

    static float AngleDiff(float from, float to)
    {
        float d = (to - from) % MathF.Tau;
        if (d > MathF.PI) d -= MathF.Tau;
        if (d < -MathF.PI) d += MathF.Tau;
        return d;
    }

    static float TurnTowards(float from, float to, float max) => from + Math.Clamp(AngleDiff(from, to), -max, max);

    /// <summary>
    /// The flying tilt after this tick's move (<see cref="CruisePitch"/>): from the speed, its change and the turn, eased; level on the ground,
    /// in the landing's last part and once shot down (the fall's own tilt takes over).
    /// </summary>
    void Attitude(float yawBefore, float speedBefore, float dt)
    {
        float pitch = 0, roll = 0;
        if (_phase is VbPhase.Inbound or VbPhase.Cruise or VbPhase.Holding or VbPhase.Departing)
        {
            float speedShare = Math.Clamp(_speed / CruiseSpeed, 0, 1);
            float accel = (_speed - speedBefore) / dt;
            pitch = CruisePitch * speedShare + (accel > 1 ? AccelPitch * Math.Clamp(accel / Accel, 0, 1) : accel < -1 ? BrakePitch * Math.Clamp(-accel / (Decel * 2), 0, 1) : 0);
            float turn = AngleDiff(yawBefore, _yaw) / dt;
            roll = Math.Clamp(turn * BankPerTurn * (0.3f + 0.7f * speedShare), -MaxBank, MaxBank);
        }

        _flyPitch = TurnTowards(_flyPitch, pitch, TiltRate * dt);
        _flyRoll = TurnTowards(_flyRoll, roll, TiltRate * 1.4f * dt);
        if (!float.IsFinite(_flyPitch) || !float.IsFinite(_flyRoll)) _flyPitch = _flyRoll = 0;
    }

    static void Write(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    static Vector3 ReadV(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    static string Fmt(Vector3 v) => $"({v.X:0}, {v.Y:0}, {v.Z:0})";
}
