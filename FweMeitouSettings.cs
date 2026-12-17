using Meitou.Modding;

namespace FweMeitou;

/// <summary>
/// The settings group on Esc > Settings > Mods (docs/modding.md "Settings"). The player's values live in meitou.user.json, so a Workshop update
/// keeps them; the values below are the defaults. The page sets a property on the window thread and raises Changed.
/// </summary>
public sealed class FweMeitouSettings
{
    /// <summary>
    /// The whole mod on or off.
    /// </summary>
    [Setting("Wasteland Expedition Port", Hint = "Off: the port does nothing (it stays loaded); the original's data still loads.")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The start's signal kit.
    /// </summary>
    [Setting("Commonwealth start kit", Hint = "A new game from the Commonwealth start gives Nora the signal pistol and five flares.")]
    public bool StartKit { get; set; } = true;

    /// <summary>
    /// Group recruitment.
    /// </summary>
    [Setting("Recruit the whole patrol", Hint = "Answering the Hub patrol's quiz brings all ten (five pilots, five T-45s) as a new squad. Off: only the speaker joins.")]
    public bool GroupRecruit { get; set; } = true;

    /// <summary>
    /// The armour values.
    /// </summary>
    [Setting("Fallout armour values", Hint = "The Fallout armour uses the original's fixed defences, scaled by quality (75% at the lowest quality, full at 95 and up).")]
    public bool ArmourQuality { get; set; } = true;

    /// <summary>
    /// The clothing refits.
    /// </summary>
    [Setting("Fallout clothing fit", Hint = "Nora, Piper, Cait and Danse wear the original's refits of vanilla clothes made for their bodies.")]
    public bool ClothingFit { get; set; } = true;

    /// <summary>
    /// Getting in and out of power armour.
    /// </summary>
    [Setting("Power armour piloting", Hint = "Your power armour needs a pilot: an empty suit stands open and does not move or fight. Right-click it with a character selected to get in.")]
    public bool Piloting { get; set; } = true;

    /// <summary>
    /// A driven suit's powered idle (1.1).
    /// </summary>
    [Setting("Power armour powered idle", Hint = "A suit with a pilot inside stands powered up (the pilot's head turns inside the helmet) instead of in the empty frame's slumped pose.")]
    public bool PoweredIdle { get; set; } = true;

    /// <summary>
    /// A driven suit's rated top speed (1.1).
    /// </summary>
    [Setting("Power armour heavy pace", Hint = "A driven suit is heavy: it walks slower than a person and runs no faster than about 8.5 mph, in a fight too. Off: it walks and runs as its race and athletics allow.")]
    public bool RatedSpeed { get; set; } = true;

    /// <summary>
    /// The suits' Fallout gun poses (1.1).
    /// </summary>
    [Setting("Power armour gun poses", Hint = "A suit with its gun out holds it as in Fallout 4 (the original's own rifle clips): aiming, firing, reloading and running with it, instead of the melee swing the suit's skeleton has under Kenshi's aiming clip.")]
    public bool GunPoses { get; set; } = true;

    /// <summary>
    /// The heavy guns' own clips (1.4).
    /// </summary>
    [Setting("Power armour heavy gun clips", Hint = "A suit holds, fires, reloads and carries the minigun and the gatling laser with the original's own heavy-gun clips (read from its T45Pilot-placement.dll). Off: the rifle clips, as before 1.4. Takes effect for suits drawn after the change.")]
    public bool HeavyClips { get; set; } = true;

    /// <summary>
    /// The gatling laser's and minigun's spinning barrels (1.4).
    /// </summary>
    [Setting("Spinning barrels", Hint = "The gatling laser's and the minigun's barrels spin up while they fire and run down after.")]
    public bool SpinningBarrels { get; set; } = true;

    /// <summary>
    /// The gatling laser's rate of fire (1.4).
    /// </summary>
    [Setting("Gatling laser fire rate", Hint = "Shots a second of the gatling laser in a burst (the game fires every crossbow 2.5 times a second; Fallout 4's gatling laser fires about 6.7).", Min = 2.5f, Max = 10f, Step = 0.5f)]
    public float GatlingRate { get; set; } = 6.5f;

    /// <summary>
    /// Laser disintegration (1.4).
    /// </summary>
    [Setting("Lasers turn the dead to ash", Hint = "A character killed by a laser bolt flares bright red and burns away into smoke and a heap of ash. The body is not destroyed: its gear stays in the heap (click it to loot). Off: they fall as the game has them.")]
    public bool LaserAsh { get; set; } = true;

    /// <summary>
    /// The suits keep their gun in their hands out of combat (1.3).
    /// </summary>
    [Setting("Power armour gun in hands", Hint = "Out of combat a driven suit holds its gun lowered in its hands and stands in Fallout 4's relaxed rifle idle, as in the original. Off: Kenshi puts the gun on its back.")]
    public bool GunInHands { get; set; } = true;

    /// <summary>
    /// The fusion core's drain.
    /// </summary>
    [Setting("Fusion cores run down", Hint = "A driven suit uses its fusion core while it walks or fights (a full core: ten game days). Without a charged core it only walks. Off: cores never run down (a suit still needs one).")]
    public bool CoreDrain { get; set; } = true;

    /// <summary>
    /// No stagger.
    /// </summary>
    [Setting("Power armour is not staggered", Hint = "No hit makes a suit of power armour stagger.")]
    public bool NoStagger { get; set; } = true;

    /// <summary>
    /// Unblockable blows.
    /// </summary>
    [Setting("Power armour blows cannot be blocked", Hint = "A defender facing a suit of power armour cannot block its blows (it can still dodge).")]
    public bool Unblockable { get; set; } = true;

    /// <summary>
    /// The Vertibird. Off by hand in meitou.user.json: "modSettings": { "FweMeitou": { "Vertibird": "false" } }.
    /// </summary>
    [Setting("Vertibird", Hint = "A green flare (right-click the holder of the signal pistol, or its portrait, and choose Fire a green flare; or right-click a flare in the inventory) calls a Vertibird that flies your squad to a drop-off you pick on the map. Off: no Vertibird, flares do nothing.")]
    public bool Vertibird { get; set; } = true;

    /// <summary>
    /// The Vertibird's door gun.
    /// </summary>
    [Setting("Vertibird door gun", Hint = "The first person aboard works the left door's minigun while the Vertibird is on or near the ground.")]
    public bool VertibirdDoorGun { get; set; } = true;

    /// <summary>
    /// The Vertibird can be shot down (owner's choice, 2026-12-16).
    /// </summary>
    [Setting("Vertibird can be shot down", Hint = "Enemies may shoot at the people aboard (on the ground, fight them too): the shots strike its hull. With no hull left it crashes and everyone aboard is thrown out hurt. Off: nobody aboard can be attacked.")]
    public bool VertibirdShootDown { get; set; } = true;

    /// <summary>
    /// The laser guns' beams and flashes.
    /// </summary>
    [Setting("Laser beams", Hint = "The AER9 laser rifle and the gatling laser fire red beams with a flash at the muzzle and where they strike.")]
    public bool LaserBeams { get; set; } = true;

    /// <summary>
    /// Shots need a clear line (1.3.3).
    /// </summary>
    [Setting("Ranged fighters need a clear shot", Hint = "Nobody shoots through a hill or ridge, or into a dead or downed body lying between them and their target: they move for a clear line, as they do for a wall. For every ranged fighter. Off: the game's own line of fire.")]
    public bool ClearShots { get; set; } = true;

    /// <summary>
    /// The original's sounds (read from its Workshop folder).
    /// </summary>
    [Setting("Sounds", Hint = "The Vertibird's engine, landing, take-off and doors, and the power armour's footsteps, read from the original's own sound file.")]
    public bool Sounds { get; set; } = true;

    /// <summary>
    /// The camera follows the Vertibird in flight.
    /// </summary>
    [Setting("Camera follows the Vertibird", Hint = "While your people fly in it, the camera stays with the Vertibird (zoom and turn as usual).")]
    public bool VertibirdCamera { get; set; } = true;

    /// <summary>
    /// The settings as the mod reads them.
    /// </summary>
    internal Options ToOptions() => new()
    {
        Enabled = Enabled, StartKit = StartKit, GroupRecruit = GroupRecruit, ArmourQuality = ArmourQuality, ClothingFit = ClothingFit,
        Piloting = Piloting, PoweredIdle = PoweredIdle, RatedSpeed = RatedSpeed, GunPoses = GunPoses, GunInHands = GunInHands, CoreDrain = CoreDrain, NoStagger = NoStagger, Unblockable = Unblockable, Vertibird = Vertibird,
        VertibirdDoorGun = VertibirdDoorGun, VertibirdCamera = VertibirdCamera, VertibirdShootDown = VertibirdShootDown, LaserBeams = LaserBeams,
        ClearShots = ClearShots, Sounds = Sounds, HeavyClips = HeavyClips, SpinningBarrels = SpinningBarrels, GatlingRate = GatlingRate, LaserAsh = LaserAsh,
    };
}

/// <summary>
/// The settings as the mod reads them: one immutable object, replaced whole when a setting changes, read anywhere through <see cref="Current"/>.
/// </summary>
internal sealed record Options
{
    /// <summary>
    /// The settings now (set at Initialize and on every change).
    /// </summary>
    internal static volatile Options Current = new();

    public bool Enabled { get; init; } = true;
    public bool StartKit { get; init; } = true;
    public bool GroupRecruit { get; init; } = true;
    public bool ArmourQuality { get; init; } = true;
    public bool ClothingFit { get; init; } = true;
    public bool Piloting { get; init; } = true;
    public bool PoweredIdle { get; init; } = true;
    public bool RatedSpeed { get; init; } = true;
    public bool GunPoses { get; init; } = true;
    public bool GunInHands { get; init; } = true;
    public bool CoreDrain { get; init; } = true;
    public bool NoStagger { get; init; } = true;
    public bool Unblockable { get; init; } = true;
    public bool Vertibird { get; init; } = true;
    public bool VertibirdDoorGun { get; init; } = true;
    public bool VertibirdCamera { get; init; } = true;
    public bool VertibirdShootDown { get; init; } = true;
    public bool LaserBeams { get; init; } = true;
    public bool ClearShots { get; init; } = true;
    public bool Sounds { get; init; } = true;
    public bool HeavyClips { get; init; } = true;
    public bool SpinningBarrels { get; init; } = true;
    public float GatlingRate { get; init; } = 6.5f;
    public bool LaserAsh { get; init; } = true;

    /// <summary>
    /// One line for the log.
    /// </summary>
    internal string Describe() => !Enabled ? "off"
        : $"on (start kit {OnOff(StartKit)}, whole patrol {OnOff(GroupRecruit)}, armour values {OnOff(ArmourQuality)}, clothing fit {OnOff(ClothingFit)}, piloting {OnOff(Piloting)} (powered idle {OnOff(PoweredIdle)}, rated speed {OnOff(RatedSpeed)}, gun poses {OnOff(GunPoses)}, gun in hands {OnOff(GunInHands)}), "
          + $"core drain {OnOff(CoreDrain)}, no stagger {OnOff(NoStagger)}, unblockable {OnOff(Unblockable)}, vertibird {OnOff(Vertibird)} "
          + $"(door gun {OnOff(VertibirdDoorGun)}, camera {OnOff(VertibirdCamera)}, shot down {OnOff(VertibirdShootDown)}), laser beams {OnOff(LaserBeams)}, clear shots {OnOff(ClearShots)}, "
          + $"sounds {OnOff(Sounds)}, heavy gun clips {OnOff(HeavyClips)}, spinning barrels {OnOff(SpinningBarrels)}, gatling laser {GatlingRate:0.0} shots a second, laser ash {OnOff(LaserAsh)})";

    static string OnOff(bool on) => on ? "on" : "off";
}
