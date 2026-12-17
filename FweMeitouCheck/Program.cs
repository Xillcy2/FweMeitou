using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Modding;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using FweMeitou;

// Offline checks of Wasteland Expedition Port against the game it was built for (see FweMeitouCheck.csproj). Exit code = the number of failures.
string gameDir = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GameDir")?.Value ?? "";
Console.WriteLine($"game: {gameDir}");

// The game DLLs this check references are copied beside it; anything they need in turn (Silk.NET, Bepu...) comes from the game folder.
AppDomain.CurrentDomain.AssemblyResolve += (_, e) => FromGame(gameDir, e.Name);

int failures = 0;
string mode = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? "all";

// The original's folder for the model checks: the game's own lookup, else --original=<folder> (a scratch install's Workshop copy).
string? originalFolder = Original.Folder
                         ?? args.FirstOrDefault(a => a.StartsWith("--original=", StringComparison.Ordinal))?["--original=".Length..];

if (mode is "all" or "hooks") CheckHooks();
if (mode is "all" or "settings") CheckSettings();
if (mode is "all" or "save") CheckSave();
if (mode is "all" or "armour") CheckArmour();
if (mode is "all" or "ids") CheckIds();
if (mode is "all" or "clothing") CheckClothing();
if (mode is "all" or "piloting") CheckPiloting();
if (mode is "all" or "climb") CheckClimb();
if (mode is "all" or "suits") CheckSuitPoses();
if (mode is "all" or "paf") CheckPowerArmorPack();
if (mode is "all" or "vertibird") CheckVertibird();
if (mode is "all" or "shootdown") CheckShootDown();
if (mode is "all" or "sounds") CheckSounds();
if (mode is "all" or "lasers") CheckLasers();
if (mode is "all" or "fixes12") CheckFixes12();
if (mode is "all" or "fixes131") CheckFixes131();
if (mode is "all" or "retarget") CheckRetarget();
if (mode is "all" or "shootpose") CheckShootPose();
if (mode is "all" or "heavypace") CheckHeavyPace();
if (mode is "all" or "blend") CheckBlend();
if (mode is "all" or "hold") CheckHold();
if (mode is "all" or "fixes133") CheckFixes133();
if (mode is "all" or "fixes14") CheckFixes14();
if (mode is "clipprobe") ProbeClips();
if (mode is "handprobe") ProbeHands();
if (mode is "gunprobe") ProbeGuns();
if (mode is "meshprobe") ProbeMeshes();
if (mode is "skelprobe") ProbeSkeletons();
if (mode is "bonecmp") ProbeBoneCompare();
if (mode is "cliptracks") ProbeClipTracks();
if (mode is "shootprobe") ProbeShootClips();
if (mode is "refprobe") ProbeRefClips();
if (mode is "holdprobe") ProbeHolds();
if (mode is "handsprobe") ProbeHoldPoint();
if (mode is "gripprobe") ProbeGrips();
if (mode is "gaitprobe") ProbeGaits();

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures;

void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok) failures++;
}

void CheckHooks()
{
    var harmony = new Harmony("fwemeitou.check");
    foreach (var hook in Hooks.All)
    {
        string? problem = Hooks.Problem(hook);
        Check(problem is null, $"{hook.Name}: {problem ?? Describe(hook.Find()!)}");
        if (problem is not null) continue;

        try
        {
            harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
            Check(true, $"{hook.Name}: patch applied");
            if (hook.Name == "armour quality") CheckPatchedCreate();
        }
        catch (Exception e)
        {
            Check(false, $"{hook.Name}: patch refused: {e.GetBaseException().Message}");
        }
    }

    harmony.UnpatchAll("fwemeitou.check");
}

void CheckPatchedCreate()
{
    // The game's own ArmourPiece.Create, patched, on a table record at level 50 (graded): the postfix's values come back.
    var data = new Meitou.Data.Gameplay.Combat.ArmourData { StringId = "5300009-FO4Equipment.mod", Name = "check" };
    ArmourQuality.On = true;
    var on = Meitou.Simulation.Combat.ArmourPiece.Create(data, 0.5f, true);
    ArmourQuality.On = false;
    var off = Meitou.Simulation.Combat.ArmourPiece.Create(data, 0.5f, true);
    float t = ArmourQuality.FactorOfLevel(50);
    Check(Near(on.CutDefence, t * 0.62f) && Near(on.PierceDefence, t * 56f),
        $"armour quality: the patched game method returns the port's values (cut {on.CutDefence:0.000}, pierce {on.PierceDefence:0.0}; game's own {off.CutDefence:0.000}, {off.PierceDefence:0.0})");
}

void CheckSettings()
{
    // The game builds the group with an internal constructor (ModSettingsGroup(modId, name, target)); it throws on a setting it refuses.
    try
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object?[] arguments = ["FweMeitou", "Wasteland Expedition Port", new FweMeitouSettings()];
        var group = (ModSettingsGroup)Activator.CreateInstance(typeof(ModSettingsGroup), flags, null, arguments, null)!;
        var shown = group.Settings.Select(s => $"{s.Label} [{s.Kind}]");
        Check(true, $"settings: {group.Settings.Count} accepted: {string.Join(" | ", shown)}");
    }
    catch (Exception e)
    {
        Check(false, $"settings refused: {e.GetBaseException().Message}");
    }
}

void CheckSave()
{
    var system = FweMeitouSystem.ForTest(true, (0x1234_0000_0000_0001UL, 0x1234_0000_0000_0002UL), (7UL, 8UL));
    system.Piloting.AddForTest(0x1234_0000_0000_0002UL, 0x1234_0000_0000_0001UL, true);
    system.Piloting.AddForTest(8UL, 0, true);
    system.Piloting.AddForTest(99UL, 0, false);
    system.AshForTest(0x5555_0000_0000_0001UL, 123_456);
    system.AshForTest(42UL, 7);
    byte[] first = Bytes(system);
    var loaded = new FweMeitouSystem();
    loaded.Read(new MemoryStream(first));
    Check(first.AsSpan().SequenceEqual(Bytes(loaded)), $"save: write, read, write gives the same {first.Length} bytes");
    var suits = loaded.Piloting.ForTest().OrderBy(x => x.Suit).ToList();
    Check(loaded.Ashed.Count == 2 && loaded.Ashed[new Meitou.Simulation.LastingId(42UL)] == 7, $"save: the laser-ashed are kept ({loaded.Ashed.Count})");
    var four = new FweMeitouSystem();
    four.Read(new MemoryStream([4, .. first[1..]]));
    Check(Bytes(four).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())), "save: 1.3.3's format 4 starts the mod's state fresh without throwing");
    Check(suits.Count == 2 && suits[0] == (8UL, 0UL, true, SuitPhase.Empty) && suits[1] == (0x1234_0000_0000_0002UL, 0x1234_0000_0000_0001UL, true, SuitPhase.Inside),
        $"save: a pilot inside and a lamp kept, an empty suit without a lamp not saved ({string.Join(", ", suits)})");

    var old = new FweMeitouSystem();
    old.Read(new MemoryStream([1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0]));
    Check(Bytes(old).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())), "save: session 1's format 1 starts the mod's state fresh");

    var cut = new FweMeitouSystem();
    cut.Read(new MemoryStream(first[..^5]));
    Check(Bytes(cut).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())) && cut.ForTestState() == (false, 0),
        "save: format 3 cut off starts everything fresh without throwing");

    var two = new FweMeitouSystem();
    two.Read(new MemoryStream([2, 1, 0, 0, 0, 0, 0, 0, 0, 0]));
    Check(Bytes(two).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())) && two.ForTestState() == (false, 0), "save: session 2's format 2 starts the mod's state fresh");

    var newer = new FweMeitouSystem();
    newer.Read(new MemoryStream([255]));
    Check(Bytes(newer).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())), "save: a newer format starts fresh without throwing");

    var junk = new FweMeitouSystem();
    junk.Read(new MemoryStream([1, 1, 5, 0, 0, 0, 9]));
    Check(Bytes(junk).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())), "save: cut-off data starts fresh without throwing");
}

void CheckArmour()
{
    // The DLL's factor: level 5 and below 0.75, 95 and up 1, linear between.
    Check(Math.Abs(ArmourQuality.FactorOfLevel(0) - 0.75f) < 1e-6 && Math.Abs(ArmourQuality.FactorOfLevel(5) - 0.75f) < 1e-6, "armour: t(0) = t(5) = 0.75");
    Check(Math.Abs(ArmourQuality.FactorOfLevel(50) - (0.75f + 45 * 0.25f / 90)) < 1e-6, "armour: t(50) = 0.875");
    Check(Math.Abs(ArmourQuality.FactorOfLevel(95) - 1f) < 1e-6 && Math.Abs(ArmourQuality.FactorOfLevel(100) - 1f) < 1e-6, "armour: t(95) = t(100) = 1");
    Check(ArmourQuality.Table.Count == 161, $"armour: {ArmourQuality.Table.Count} records in the table (the DLL has 161)");

    // One record worked by hand from the DLL (5300009: cut 0.62, 1 - stun 0.88, blunt 0.42, pierce 56) at level 50.
    var data = new Meitou.Data.Gameplay.Combat.ArmourData { StringId = "5300009-FO4Equipment.mod", Name = "check" };
    var piece = new Meitou.Simulation.Combat.ArmourPiece(data, 0.5f, 0.1f, 0.1f, 1f, 0.5f, 0.7f, 0.9f, 1f);
    float t = ArmourQuality.FactorOfLevel(50);
    var got = ArmourQuality.Apply(piece, t);
    Check(Near(got.CutDefence, t * 0.62f) && Near(got.BluntDefence, t * 0.42f) && Near(got.PierceDefence, t * 56f) && Near(got.CutIntoStun, 1 - t * 0.88f),
        $"armour: 5300009 at level 50: cut {got.CutDefence:0.000} blunt {got.BluntDefence:0.000} pierce {got.PierceDefence:0.00} stun {got.CutIntoStun:0.000}");
    Check(Near(got.Stealth, 0.7f) && Near(got.Athletics, 0.9f), "armour: 5300009 has no stealth/athletics entry: the game's values stay");

    // A bonus above 1 scales; a penalty stays (5300054 dodge 1.04, 5300063 stealth 0.95).
    Check(Near(ArmourQuality.Scaled(1.04f, 0.75f), 1.03f) && Near(ArmourQuality.Scaled(0.95f, 0.75f), 0.95f), "armour: bonus scaled, penalty kept");
    var other = ArmourQuality.Apply(piece with { Data = data with { StringId = "not-in-table" } }, t);
    Check(other == piece with { Data = data with { StringId = "not-in-table" } }, "armour: a record not in the table is unchanged");
}

void CheckIds()
{
    // Every armour id of the DLL's table is in the record table, and the named records are there.
    var ids = RecordIds.Table.Select(e => e.Id).ToHashSet();
    Check(ArmourQuality.Table.Keys.All(ids.Contains), "ids: every armour record of the DLL's table is checked at load");
    Check(RecordIds.Table.Count(e => e.Part != "armour") == 34, $"ids: {RecordIds.Table.Count(e => e.Part != "armour")} named records");
    Check(Piloting.SuitRaces.Count == 7 && Piloting.SuitRaces.All(ids.Contains), "ids: the seven power armour races are checked at load");
    Check(RecordIds.Table.Select(e => e.Id).Distinct().Count() == RecordIds.Table.Length, "ids: no id twice");
}

void CheckClothing()
{
    Check(Clothing.Table.Count == 166, $"clothing: {Clothing.Table.Count} refits (the DLL has 166)");
    Check(Clothing.RefitOf(".\\data\\items\\armour\\meshes\\Samurai6 Armor_F.mesh", true) == ".\\mods\\FO4Commonwealth\\FO4VE_female_Samurai6 Armor_F_14679ee282.mesh",
        $"clothing: Holy Chest Plate (female) -> {Clothing.RefitOf(".\\data\\items\\armour\\meshes\\Samurai6 Armor_F.mesh", true)}");
    Check(Clothing.RefitOf("x\\Samurai6 Armor_F.mesh", false) is null, "clothing: a female mesh is not refit for a male body");
    Check(Clothing.Races.Count == 5, "clothing: five Fallout races");
}

void CheckPiloting()
{
    var system = new FweMeitouSystem();
    var p = system.Piloting;
    CharacterId Id(int n) => new(n, 1);
    var (suit, nocore, empty, busy, npc, pilot, other, enemy) = (Id(1), Id(2), Id(3), Id(4), Id(5), Id(6), Id(7), Id(8));
    p.Filters = new FilterView(
        new() { [suit] = Role.Driven, [nocore] = Role.Driven | Role.NoCore, [empty] = Role.EmptySuit, [busy] = Role.Busy, [npc] = Role.NpcSuit, [pilot] = Role.Held },
        new() { [suit] = pilot },
        new() { [pilot] = suit });
    EngageAsk Ask(CharacterId a, CharacterId t, bool picked = false) => new(1, a, t, EngageKind.Choice, picked, false);

    Check(p.Allows(Ask(suit, enemy)) && p.Allows(Ask(enemy, suit)) && p.Allows(Ask(npc, enemy)), "piloting: a driven suit fights and is fought");
    Check(!p.Allows(Ask(nocore, enemy)) && p.Allows(Ask(enemy, nocore)), "piloting: a suit without a core does not start a fight, but can be attacked");
    Check(!p.Allows(Ask(empty, enemy)) && p.Allows(Ask(enemy, empty)) && !p.Allows(Ask(busy, enemy)) && !p.Allows(Ask(enemy, busy))
          && p.Allows(Ask(enemy, busy, picked: true)),
        "piloting: an empty or busy suit does not fight; a parked empty suit may be attacked; a busy one only by the player's own pick");
    Check(!p.Allows(Ask(pilot, enemy)) && !p.Allows(Ask(enemy, pilot)) && !p.Allows(Ask(enemy, pilot, picked: true)), "piloting: a pilot inside neither fights nor is fought");

    var onPilot = new PendingHit { Source = CombatHitSource.Melee, Attacker = enemy, Victim = pilot };
    p.HitLanding(ref onPilot);
    var byNoCore = new PendingHit { Source = CombatHitSource.Melee, Attacker = nocore, Victim = enemy };
    p.HitLanding(ref byNoCore);
    var bySuit = new PendingHit { Source = CombatHitSource.Melee, Attacker = suit, Victim = enemy };
    p.HitLanding(ref bySuit);
    Check(onPilot.Cancelled && byNoCore.Cancelled && !bySuit.Cancelled, "piloting: no hit lands on a pilot inside, a coreless suit lands no blow, a driven suit does");

    BlowReactionAsk Blow(CharacterId v) => new(1, CombatHitSource.Melee, enemy, v, 0, 0, default, 50, 10, BlowReactionKind.Heavy);
    Check(p.Reaction(Blow(suit)) == BlowReactionKind.None && p.Reaction(Blow(npc)) == BlowReactionKind.None && p.Reaction(Blow(empty)) == BlowReactionKind.None
          && p.Reaction(Blow(enemy)) == BlowReactionKind.Heavy, "piloting: power armour is never staggered, anyone else is as the game says");

    Check(p.Gain(new ExperienceGain(1, suit, StatsEnumerated.MeleeAttack, 3, ExperienceSource.Other)) == 0
          && p.Gain(new ExperienceGain(1, suit, StatsEnumerated.Toughness, 3, ExperienceSource.Other)) == 0
          && p.Gain(new ExperienceGain(1, empty, StatsEnumerated.Athletics, 3, ExperienceSource.Other)) == 0
          && p.Gain(new ExperienceGain(1, npc, StatsEnumerated.MeleeAttack, 3, ExperienceSource.Other)) == 3
          && p.Gain(new ExperienceGain(1, pilot, StatsEnumerated.MeleeAttack, 3, ExperienceSource.Other)) == 3,
        "piloting: the player's suits keep their stats; an NPC suit and the pilot's own gains are left alone");
    Check(p.QueuedForTest() == 2, $"piloting: both of a driven suit's gains (melee attack, toughness) wait for its pilot ({p.QueuedForTest()} queued)");

    Check(p.Defence(new DefenceChoiceAsk(1, enemy, suit, 0, 0, 0, false, 0.5f, 0.5f, -1)) == -1, "piloting: no defence picked stays none");
    Check(Piloting.PilotSkills.Length == 26 && Piloting.PilotSkills.Distinct().Count() == 26 && Piloting.PilotSkills.Contains(StatsEnumerated.Medic)
          && Piloting.PilotSkills.Contains(StatsEnumerated.Robotics) && !Piloting.PilotSkills.Contains(StatsEnumerated.Strength)
          && !Piloting.PilotSkills.Contains(StatsEnumerated.Toughness) && !Piloting.PilotSkills.Contains(StatsEnumerated.Athletics),
        "piloting: the pilot drives with 15 combat and 11 work skills (first aid, robotics...); the suit keeps its strength, toughness, athletics");
    Check(Math.Abs(Piloting.ChargesPerHour * 240 - 500) < 1e-9, "piloting: a full fusion core (500) lasts 240 game hours of activity");
    p.Filters = FilterView.None;
    Check(p.Allows(Ask(pilot, enemy)) && p.Reaction(Blow(suit)) == BlowReactionKind.Heavy, "piloting: with nothing known, every filter leaves the game alone");
}

void CheckClimb()
{
    // The pilot's own clips, in the two skeletons of the original's "Nora locomotion" animation file: present, as long as the port times them,
    // turned as the walk clip turns (so the pilot stands upright, not head down as a clip of another skeleton did in session 1), and carrying the
    // pilot from about a body length behind the suit into its place (in) and back (out).
    if (originalFolder is not { } folder || !Directory.Exists(folder))
    {
        Check(false, $"climb: the original's folder was not found ({Original.Why}; give --original=<folder>)");
        return;
    }

    foreach (string file in new[] { "VanillaNoraLocomotion.skeleton", "VanillaVaultMaleMotion.skeleton" })
    {
        string path = Path.Combine(folder, file);
        if (!File.Exists(path))
        {
            Check(false, $"climb: {file} not found in the original's folder");
            continue;
        }

        var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(path));
        Meitou.Data.Ogre.OgreAnimation? Anim(string n) => skel.Animations.FirstOrDefault(a => a.Name == n);
        var (enter, exit, walk) = (Anim("t45_runtime_driver_enter"), Anim("t45_runtime_driver_exit"), Anim("walk lower"));
        Check(enter is not null && MathF.Abs(enter.Length * 30 - Piloting.EnterTicks) < 2 && exit is not null && MathF.Abs(exit.Length * 30 - Piloting.PilotExitTicks) < 2,
            $"climb: {file} holds the pilot's clips at the port's lengths (in {enter?.Length:0.##} s, out {exit?.Length:0.##} s)");
        if (enter is null || exit is null || walk is null || skel.Bones.FirstOrDefault(b => b.Name == "root") is not { } root) continue;

        Meitou.Data.Ogre.OgreAnimationTrack? Track(Meitou.Data.Ogre.OgreAnimation a) => a.Tracks.FirstOrDefault(t => t.Bone == root.Handle && t.KeyFrames.Count > 0);
        if (Track(enter) is not { } inTrack || Track(exit) is not { } outTrack || Track(walk) is not { } walkTrack)
        {
            Check(false, $"climb: {file}: a clip has no root track");
            continue;
        }

        var upright = walkTrack.KeyFrames[0].Rotation;
        bool turned = inTrack.KeyFrames.Concat(outTrack.KeyFrames).All(k => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(k.Rotation), Quaternion.Normalize(upright))) > 0.9998f);
        var (inStart, inEnd) = (inTrack.KeyFrames[0].Translation, inTrack.KeyFrames[^1].Translation);
        var (outStart, outEnd) = (outTrack.KeyFrames[0].Translation, outTrack.KeyFrames[^1].Translation);
        Check(turned, $"climb: {file}: the pilot's clips turn the body as the walk clip does");
        Check(MathF.Abs(inStart.Length() - Piloting.Behind) < 2 && MathF.Abs(inStart.Y) < 0.5f && inEnd.Length() < 0.5f
              && outStart.Length() < 0.5f && Vector3.Distance(outEnd, inStart) < 0.5f,
            $"climb: {file}: climbing in starts {inStart.Length():0.#} units from the suit's place and ends on it; climbing out goes back");
    }
}

void CheckSuitPoses()
{
    // 1.1 (tester report 2026-12-16): the suits' clips the port plays are in both suit skeletons, and the grip turn points a held gun ahead with
    // its grip down in the rifle clip (the original's hands point holds it barrel up: the "uppercut").
    if (originalFolder is not { } folder || !Directory.Exists(folder))
    {
        Check(false, $"suits: the original's folder was not found ({Original.Why}; give --original=<folder>)");
        return;
    }

    string[] clips = [GunPose.ReadyClip, GunPose.FireSingleClip, GunPose.FireAutoClip, GunPose.ReloadClip, GunPose.RelaxedIdleClip, GunPose.RelaxedHoldClip, "t45_runtime_occupied_left"];
    Meitou.Data.Ogre.OgreSkeleton? actions = null;
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
    {
        string path = Path.Combine(folder, "character", "meshes", file, file + ".skeleton");
        if (!File.Exists(path))
        {
            Check(false, $"suits: {file}.skeleton not found in the original's folder");
            continue;
        }
        var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(path));
        actions ??= skel;
        var missing = clips.Where(c => skel.Animations.All(a => a.Name != c)).ToList();
        Check(missing.Count == 0, $"suits: {file}.skeleton has the clips the port plays ({(missing.Count == 0 ? string.Join(", ", clips) : "missing " + string.Join(", ", missing))})");
    }

    string phs = Path.Combine(folder, "character", "meshes", "pa_modules", "pa_melee.phs");
    if (actions is null || !File.Exists(phs))
    {
        Check(false, "suits: the suit skeleton or pa_melee.phs is missing: the grip is not checked");
        return;
    }

    var hands = Meitou.Data.Characters.PhysicsAttachmentFile.ReadFile(phs).Actors.FirstOrDefault(a => a.Name == "hands");
    var clip = actions.Animations.FirstOrDefault(a => a.Name == GunPose.ReadyClip);
    if (hands is null || hands.Points.Count == 0 || clip is null || actions.Bones.FirstOrDefault(b => b.Name == "tag_righthand") is not { } hand)
    {
        Check(false, "suits: no hands point, ready clip or tag_righthand: the grip is not checked");
        return;
    }

    // The hand bone's model rotation at the clip's first key (Ogre: local = bind * key, model = parent * local).
    Quaternion Model(Meitou.Data.Ogre.OgreBone bone)
    {
        var key = clip.Tracks.FirstOrDefault(t => t.Bone == bone.Handle && t.KeyFrames.Count > 0)?.KeyFrames[0].Rotation ?? Quaternion.Identity;
        var local = bone.Orientation * key;
        return bone.Parent is { } p && actions.Bones.FirstOrDefault(b => b.Handle == p) is { } parent ? Model(parent) * local : local;
    }

    var (_, held) = hands.Offset(hands.Points[0]);
    var gun = Quaternion.Normalize(Model(hand) * GunPose.GripTurn * held);
    var (ahead, down) = (Vector3.Transform(Vector3.UnitY, gun), Vector3.Transform(Vector3.UnitX, gun));
    Check(ahead.Z > 0.95f && down.Y < -0.9f,
        $"suits: in {GunPose.ReadyClip} the grip turn holds a gun barrel ahead ({ahead.X:0.00} {ahead.Y:0.00} {ahead.Z:0.00}) and grip down ({down.Y:0.00})");
    var raw = Vector3.Transform(Vector3.UnitY, Quaternion.Normalize(Model(hand) * held));
    Check(raw.Y > 0.9f, $"suits: without the turn the barrel points up ({raw.Y:0.00}): the turn is still needed");
}

void CheckPowerArmorPack()
{
    // 1.1: the pack for Power Armor Framework (powerarmor.json beside FweMeitou.mod), held to the framework's own load rules (formatVersion 1; a
    // torso is a body ARMOUR record, slot 5, each once; a piece's power is from another ARMOUR record, 1 to 1000; grids 1..8; power 0..1000;
    // strength 0..100) against the original's records: one bad entry and the framework rejects the whole file.
    string pack = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "powerarmor.json");
    if (!File.Exists(pack) || originalFolder is not { } folder || !File.Exists(Path.Combine(folder, "FO4Commonwealth.mod")))
    {
        Check(false, "paf: powerarmor.json or the original's FO4Commonwealth.mod not found");
        return;
    }

    var records = Meitou.Data.Fcs.FcsReader.ReadFile(Path.Combine(folder, "FO4Commonwealth.mod")).Records
        .GroupBy(r => r.StringId).ToDictionary(g => g.Key, g => g.Last());
    int? Slot(string id) => records.TryGetValue(id, out var r) && r.RecordType == Meitou.Data.Fcs.FcsRecordType.Armour
        ? (r.Ints.TryGetValue("slot", out int v) ? v : 0) : null;

    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pack));
    var root = doc.RootElement;
    var armours = root.GetProperty("armours").EnumerateArray().ToList();
    var torsos = armours.Select(a => a.GetProperty("torso").GetString()!).ToList();
    var problems = new List<string>();
    if (root.GetProperty("formatVersion").GetInt32() != 1 || root.GetProperty("modules").GetArrayLength() != 0) problems.Add("format");
    foreach (var a in armours)
    {
        string torso = a.GetProperty("torso").GetString()!;
        if (Slot(torso) != 5) problems.Add($"{torso} is not a body armour record");
        if (a.GetProperty("gridWidth").GetInt32() is < 1 or > 8 || a.GetProperty("gridHeight").GetInt32() is < 1 or > 8
            || a.GetProperty("energyCapacity").GetInt32() is < 0 or > 1000) problems.Add($"{torso}: grid or power out of range");
        foreach (var piece in a.GetProperty("pieceEnergy").EnumerateObject())
            if (Slot(piece.Name) is null or 5 || piece.Value.GetInt32() is < 1 or > 1000) problems.Add($"{piece.Name}: not an armour piece");
    }
    Check(armours.Count == 7 && torsos.Distinct().Count() == 7 && problems.Count == 0,
        $"paf: the pack registers the seven suits' torsos with their helmets, arms and legs ({(problems.Count == 0 ? "all records found" : string.Join("; ", problems))})");
}

void CheckVertibird()
{
    // The owner's rule (session 3): a driven suit fights with the better of its own and its pilot's level, skill by skill.
    Check(Piloting.SkillBonus(30, 50) == 20 && Piloting.SkillBonus(60, 50) == 0 && Piloting.SkillBonus(50, 50) == 0,
        "piloting: a suit gets its pilot's level only where it is higher (30 vs 50: +20; 60 vs 50: +0)");

    // Saving in flight: the aircraft, its drop-off and its passengers come back as they were.
    var system = new FweMeitouSystem();
    system.Vertibird.SetForTest(VbPhase.Cruise, new Vector3(1000.5f, 2500, -3000), 1.25f, new Vector2(52000, -81000), (0x55UL, 1), (0x56UL, 7), (0x57UL, 0));
    byte[] first = Bytes(system);
    var loaded = new FweMeitouSystem();
    loaded.Read(new MemoryStream(first));
    Check(first.AsSpan().SequenceEqual(Bytes(loaded)), $"vertibird: a save in flight writes, reads and writes the same {first.Length} bytes");
    var st = loaded.Vertibird.ForTest();
    Check(st.Phase == VbPhase.Cruise && st.Pos == new Vector3(1000.5f, 2500, -3000) && Near(st.Yaw, 1.25f) && st.PhaseTicks == 77 && st.ClipTicks == 123
          && st.HasDropoff && st.Dropoff == new Vector2(52000, -81000) && st.Riders.SequenceEqual([(0x55UL, 1), (0x56UL, 7), (0x57UL, 0)]),
        $"vertibird: phase, place, facing, clocks, drop-off and three passengers read back ({st.Phase}, {st.Pos}, {st.Riders.Length} aboard)");
    var cut = new FweMeitouSystem();
    cut.Read(new MemoryStream(first[..^6]));
    Check(cut.Vertibird.ForTest().Phase == VbPhase.None && cut.ForTestState() == (false, 0), "vertibird: a save cut off in its passengers starts fresh");
    var none = new FweMeitouSystem();
    var noneBack = new FweMeitouSystem();
    noneBack.Read(new MemoryStream(Bytes(none)));
    Check(Bytes(noneBack).AsSpan().SequenceEqual(Bytes(none)) && noneBack.Vertibird.ForTest().Phase == VbPhase.None && !noneBack.Vertibird.ForTest().HasDropoff,
        $"vertibird: none called is saved and read back as none ({Bytes(none).Length} bytes in all)");

    // The aircraft's place: the model's nose (-Z) goes the way the yaw faces, (sin yaw, cos yaw).
    var w = Vertibird.AircraftWorld(new Vector3(5, 6, 7), 0.7f);
    var nose = Vector3.TransformNormal(-Vector3.UnitZ, w);
    Check(Vector3.Distance(nose, new Vector3(MathF.Sin(0.7f), 0, MathF.Cos(0.7f))) < 1e-5f && Vector3.Transform(Vector3.Zero, w) == new Vector3(5, 6, 7),
        "vertibird: the nose points the way it faces, the model's ground point is its place");

    // The cabin: six seats, the gunner at the left door, two places for power armour, all inside; the door point outside the right door.
    var spots = Vertibird.Spots;
    Check(spots.Length == 9 && spots.Count(s => s.Seated) == 6 && spots.Count(s => s.ForSuit) == 2 && spots.Count(s => s.Gunner) == 1
          && spots.All(s => MathF.Abs(s.At.X) < 20 && s.At.Z is > -18 and < 6 && Near(s.At.Y, 20)) && spots[0].At.X < 0 && spots[0].Facing.X < 0,
        "vertibird: 6 seats, the gunner at the left door facing out, 2 places for power armour, all in the cabin");
    Check(Vertibird.DoorModel.X > 24 && Vertibird.DoorModel.Y == 0, "vertibird: passengers board and get out on the ground outside the right door");

    // The original's model: the skeleton, its clips and the pieces, each on its bone (VBAirPart<n> on bone n % 256).
    if (originalFolder is not { } folder || !Directory.Exists(folder))
    {
        Check(false, $"vertibird: the original's folder was not found ({Original.Why}; give --original=<folder>)");
        return;
    }

    var model = VertibirdModel.Load(folder, out string note);
    Check(model is { BoneCount: 78, Parts.Count: 71 }, $"vertibird: model read: {note}");
    if (model is null) return;

    Check(model.Parts.Any(p => p.File == "VBAirPart286.mesh" && p.Bone == model.Bone("LeftDoor"))
          && model.Parts.Any(p => p.File == "VBAirPart288.mesh" && p.Bone == model.Bone("RightDoor"))
          && model.Parts.Any(p => p.File == "VBAirPart257.mesh" && p.Bone == model.Bone("COM"))
          && model.Parts.Any(p => p.File == "VBAirPart06.mesh" && p.Bone == model.Bone("LeftPropeller")),
        "vertibird: pieces 286, 288, 257 and 06 ride the left door, the right door, the body and the left propeller");
    Check(Near1(model.Length(VbClip.Land), 4.5f) && Near1(model.Length(VbClip.Touchdown), 2.333f) && Near1(model.Length(VbClip.Takeoff), 5f)
          && model.Length(VbClip.Ground) > 0 && model.Length(VbClip.Forward) > 0 && model.Length(VbClip.Hover) > 0,
        $"vertibird: clip lengths Land {model.Length(VbClip.Land):0.00}, Touchdown {model.Length(VbClip.Touchdown):0.00}, Takeoff {model.Length(VbClip.Takeoff):0.00} s");

    var g = new Matrix4x4[model.BoneCount];
    bool finite = true;
    foreach (var clip in Enum.GetValues<VbClip>())
    for (float t = 0; t <= model.Length(clip); t += 0.25f)
    {
        model.Pose(clip, t, VbClip.Forward, 1, 0.5f, t, g);
        finite &= g.All(m => float.IsFinite(m.M11) && float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43));
    }
    Check(finite, "vertibird: every clip poses every bone finitely (blended and with the rotors)");

    int door = model.Bone("RightDoor");
    model.Pose(VbClip.Ground, 1, VbClip.Ground, 0, 1, 0, g);
    float open = g[door].M43;
    model.Pose(VbClip.Takeoff, model.Length(VbClip.Takeoff), VbClip.Takeoff, 0, 1, 0, g);
    float shut = g[door].M43;
    Check(open - shut > 15, $"vertibird: the right door stands open on the ground and shuts in the take-off (z {open:0.0} vs {shut:0.0})");
    model.Pose(VbClip.Forward, 2, VbClip.Forward, 0, 1, 0, g);
    var body = model.BodyOffset(g);
    Check(Vector3.Transform(new Vector3(5, 20, -9), body) is var seat && Vector3.Distance(seat, new Vector3(5, 20, -9)) < 0.5f,
        "vertibird: in forward flight the cabin is where it is landed (the body does not move)");
    model.Pose(VbClip.Forward, 1, VbClip.Forward, 0, 1, 0, g);
    var p1 = g[model.Bone("LeftPropeller") + 1];
    model.Pose(VbClip.Forward, 1, VbClip.Forward, 0, 1, 0.5f, g);
    Check(!g[model.Bone("LeftPropeller") + 1].Equals(p1), "vertibird: the rotor loop turns the propeller blades");

    // Landing sites: flat open ground takes the target itself; a hole there moves it out; ground not read waits; the sea never.
    var flat = new FakeGround((x, z) => 500, (x, z) => true, (x, z) => false);
    Check(Vertibird.FindSite(flat, new Vector2(1000, 2000), 0, 1300, Vertibird.FlatRange, out var site, out _, out _) && Near(site.X, 1000) && Near(site.Z, 2000) && Near(site.Y, 500),
        $"vertibird: flat ground lands on the target ({site})");
    var hole = new FakeGround((x, z) => 500, (x, z) => (x - 1000) * (x - 1000) + (z - 2000) * (z - 2000) > 300 * 300, (x, z) => false);
    Check(Vertibird.FindSite(hole, new Vector2(1000, 2000), 0, 1300, Vertibird.FlatRange, out site, out _, out _) && Vector2.Distance(new Vector2(site.X, site.Z), new Vector2(1000, 2000)) > 300 + 119,
        $"vertibird: a blocked target moves the landing out of it ({Vector2.Distance(new Vector2(site.X, site.Z), new Vector2(1000, 2000)):0} away)");
    var flareSite = Vertibird.FindSite(flat, new Vector2(0, 0), 220, 1300, Vertibird.FlatRange, out site, out _, out _);
    Check(flareSite && new Vector2(site.X, site.Z).Length() >= 220 - 0.01f, $"vertibird: near a flare it lands at least 220 away, not on the caller ({new Vector2(site.X, site.Z).Length():0})");
    var streaming = new FakeGround((x, z) => 500, (x, z) => true, (x, z) => true);
    Check(!Vertibird.FindSite(streaming, new Vector2(0, 0), 0, 1300, Vertibird.FlatRange, out _, out bool waiting, out _) && waiting, "vertibird: ground not read yet: no site, waiting");
    var sea = new FakeGround((x, z) => 50, (x, z) => true, (x, z) => false);
    Check(!Vertibird.FindSite(sea, new Vector2(0, 0), 0, 1300, Vertibird.FlatRange, out _, out waiting, out string seaWhy) && !waiting, "vertibird: under the water: no site");
    var slope = new FakeGround((x, z) => 500 + x * 0.5f, (x, z) => true, (x, z) => false);
    Check(!Vertibird.FindSite(slope, new Vector2(0, 0), 0, 3000, Vertibird.RoughRange, out _, out _, out string slopeWhy), $"vertibird: a steep slope (1 in 2) is no site, even rough ({slopeWhy})");
    var gentle = new FakeGround((x, z) => 500 + x * 0.15f, (x, z) => true, (x, z) => false);
    Check(!Vertibird.FindSite(gentle, new Vector2(0, 0), 0, 1300, Vertibird.FlatRange, out _, out _, out _)
          && Vertibird.FindSite(gentle, new Vector2(0, 0), 0, 3000, Vertibird.RoughRange, out _, out _, out _),
        "vertibird: a gentle slope (15 in 100) is too uneven to be flat, fine as rough ground");
    Check(seaWhy.Contains("in the water", StringComparison.Ordinal), $"vertibird: a failed search says why ({seaWhy})");

    // Picking: a ray from above through the fuselage hits it; one beside it misses.
    Check(VertibirdUi.Ray(new Vector3(0, 300, 0), -Vector3.UnitY, new Vector3(-24, 0, -52), new Vector3(24, 50, 70)) is { } t1 && Near(t1, 250)
          && VertibirdUi.Ray(new Vector3(60, 300, 0), -Vector3.UnitY, new Vector3(-24, 0, -52), new Vector3(24, 50, 70)) is null,
        "vertibird: a click on the fuselage picks it, beside it does not");

    // Fights: passengers are nobody's target and fight no one, but the gunner while the gun may fire.
    var vb = new FweMeitouSystem().Vertibird;
    CharacterId Id(int n) => new(n, 1);
    EngageAsk Ask(CharacterId a, CharacterId t) => new(1, a, t, EngageKind.Choice, false, false);
    vb.Filter = new VbFilter([Id(1), Id(2)], Id(1), true);
    Check(!vb.Allows(Ask(Id(9), Id(2)), null, true) && !vb.Allows(Ask(Id(2), Id(9)), null, true) && vb.Allows(Ask(Id(1), Id(9)), null, true)
          && vb.Allows(Ask(Id(8), Id(9)), null, true),
        "vertibird: a passenger is no target and does not fight; the gunner does; others are left alone");
    vb.Filter = new VbFilter([Id(1), Id(2)], Id(1), false);
    var hit = new PendingHit { Source = CombatHitSource.Projectile, Attacker = Id(9), Victim = Id(2) };
    vb.HitLanding(null, ref hit);
    Check(!vb.Allows(Ask(Id(1), Id(9)), null, true) && hit.Cancelled, "vertibird: in fast flight the gunner holds fire; nothing lands on a passenger");
}

void CheckShootDown()
{
    // Session 4: with the setting on, an enemy's shot at someone aboard strikes the hull; blows only while it is on the ground.
    CharacterId Id(int n) => new(n, 1);
    EngageAsk Ask(CharacterId a, CharacterId t) => new(1, a, t, EngageKind.Choice, false, false);
    var system = new FweMeitouSystem();
    var vb = system.Vertibird;
    vb.SetForTest(VbPhase.Cruise, new Vector3(0, 2500, 0), 0, new Vector2(0, 0), (1UL, 1), (2UL, 2));
    var (gunner, rider, shooter, brawler) = (Id(1), Id(2), Id(9), Id(8));

    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: true, landed: false);
    Check(vb.Allows(Ask(shooter, rider), null, true) && !vb.Allows(Ask(brawler, rider), null, false) && !vb.Allows(Ask(gunner, rider), null, true),
        "shoot-down: in flight a shooter may aim at someone aboard, a melee fighter may not, nobody aboard at each other");
    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: true, landed: true);
    Check(vb.Allows(Ask(brawler, rider), null, false), "shoot-down: on the ground melee fighters may attack the people aboard too");
    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: false, landed: true);
    Check(!vb.Allows(Ask(shooter, rider), null, true) && !vb.Allows(Ask(brawler, rider), null, false), "shoot-down off: nobody aboard can be attacked");

    float Hull() => vb.ForTestHull().Hull;
    PendingHit Hit(CombatHitSource source, CharacterId attacker, float cut, float blunt, float pierce) =>
        new() { Source = source, Attacker = attacker, Victim = rider, Packet = new DamagePacket(cut, blunt, pierce, 0, 1, 0) };

    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: true, landed: false);
    float before = Hull();
    var bolt = Hit(CombatHitSource.Projectile, shooter, 10, 5, 25);
    vb.HitLanding(null, ref bolt);
    Check(bolt.Cancelled && Near(before - Hull(), 40), $"shoot-down: a bolt at a passenger misses them and takes its 40 damage off the hull ({before:0} -> {Hull():0})");
    var blow = Hit(CombatHitSource.Melee, brawler, 30, 0, 0);
    vb.HitLanding(null, ref blow);
    var own = Hit(CombatHitSource.Projectile, gunner, 0, 0, 50);
    vb.HitLanding(null, ref own);
    Check(blow.Cancelled && own.Cancelled && Near(before - Hull(), 40), "shoot-down: in flight a blow and a passenger's own shot do the hull nothing");
    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: true, landed: true);
    var grounded = Hit(CombatHitSource.Melee, brawler, 30, 0, 0);
    vb.HitLanding(null, ref grounded);
    Check(grounded.Cancelled && Near(before - Hull(), 70), "shoot-down: on the ground a blow strikes the hull");
    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: false, landed: true);
    var off = Hit(CombatHitSource.Projectile, shooter, 0, 0, 500);
    vb.HitLanding(null, ref off);
    Check(off.Cancelled && Near(before - Hull(), 70), "shoot-down off: shots at people aboard are stopped and do the hull nothing");
    vb.Filter = new VbFilter([gunner, rider], gunner, true, shootDown: true, landed: false);
    var huge = Hit(CombatHitSource.Projectile, shooter, 0, 0, 1e6f);
    vb.HitLanding(null, ref huge);
    Check(Hull() == 0, "shoot-down: the hull stops at 0");

    // The hull and the fall are saved.
    vb.SetForTest(VbPhase.Crashing, new Vector3(100, 2000, -50), 0.4f, new Vector2(0, 0), (1UL, 1));
    vb.SetHullForTest(321.5f, -0.3f, 0.45f);
    byte[] first = Bytes(system);
    var loaded = new FweMeitouSystem();
    loaded.Read(new MemoryStream(first));
    Check(first.AsSpan().SequenceEqual(Bytes(loaded)) && loaded.Vertibird.ForTestHull() == (321.5f, -0.3f, 0.45f) && loaded.Vertibird.ForTest().Phase == VbPhase.Crashing,
        $"shoot-down: a save while it falls keeps the phase, hull and tilt ({loaded.Vertibird.ForTestHull()})");
    Check(first[0] == FweMeitouSystem.SaveFormat && FweMeitouSystem.SaveFormat == 5, "save: format 5 (format 4 added the hull and the fall, 5 the laser-ashed)");
    var three = new FweMeitouSystem();
    three.Read(new MemoryStream([3, .. first[1..]]));
    Check(Bytes(three).AsSpan().SequenceEqual(Bytes(new FweMeitouSystem())) && three.Vertibird.ForTest().Phase == VbPhase.None,
        "save: session 3's format 3 starts the mod's state fresh");
    var fresh = new FweMeitouSystem();
    fresh.Vertibird.SetForTest(VbPhase.Crashing, new Vector3(100, 2000, -50), 0.4f, new Vector2(0, 0), (1UL, 1));
    fresh.Vertibird.SetHullForTest(float.NaN, 0, 0);
    var nan = new FweMeitouSystem();
    nan.Read(new MemoryStream(Bytes(fresh)));
    Check(nan.Vertibird.ForTest().Phase == VbPhase.None, "shoot-down: a save with a broken hull value starts fresh");

    // The fall's tilt: no tilt is the plain placement; a nose-down pitch points the nose below the horizon.
    var flat = Vertibird.AircraftWorld(new Vector3(1, 2, 3), 0.7f, 0, 0);
    var tilted = Vertibird.AircraftWorld(new Vector3(1, 2, 3), 0.7f, -0.35f, 0.55f);
    var nose = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, tilted));
    Check(flat.Equals(Vertibird.AircraftWorld(new Vector3(1, 2, 3), 0.7f)) && nose.Y < -0.3f && Vector3.Transform(Vector3.Zero, tilted) == new Vector3(1, 2, 3),
        $"shoot-down: a falling aircraft is drawn nose down and rolled about its own place (nose y {nose.Y:0.00})");
    Check(Vertibird.CrashBlunt > 0 && Vertibird.CrashBlunt < 60 && Vertibird.CrashKnockOutSeconds is > 0 and <= 60,
        $"shoot-down: the crash hurts ({Vertibird.CrashBlunt} blunt, at most to just short of a part's death) and knocks out for {Vertibird.CrashKnockOutSeconds} s");
}

void CheckSounds()
{
    // The table of VBFlight.pcm: contiguous, 16-bit (even byte lengths), covering the whole file, one entry per clip name.
    var table = Sounds.Table;
    bool contiguous = true;
    for (int i = 1; i < table.Length; i++) contiguous &= table[i].Offset == table[i - 1].Offset + table[i - 1].Length;
    Check(table.Length == Enum.GetValues<Sfx>().Length && table.Length == 33 && contiguous && table[0].Offset == 0
          && (long)table[^1].Offset + table[^1].Length == Sounds.FileSize && table.All(t => t.Length % 2 == 0),
        $"sounds: 33 clips end to end, 16-bit, covering {Sounds.FileSize} bytes");

    // Playing: a clip played once ends in silence; a loop wraps round.
    var once = new Sounds.ClipStream([16384, -16384, 8192], false);
    var buf = new float[6];
    once.Read(buf);
    var loop = new Sounds.ClipStream([16384, -16384, 8192], true);
    var buf2 = new float[5];
    loop.Read(buf2);
    Check(Near(buf[0], 0.5f) && Near(buf[1], -0.5f) && Near(buf[2], 0.25f) && buf[3] == 0 && buf[5] == 0 && Near(buf2[3], 0.5f) && Near(buf2[4], -0.5f),
        "sounds: a clip plays once then falls silent; a loop goes round");

    short[] ramp = [.. Enumerable.Range(0, 100).Select(i => (short)(i * 100))];
    var seamless = Sounds.Loop(ramp, 10);
    Check(seamless.Length == 90 && seamless[0] == ramp[10] && Math.Abs(seamless[^1] - ramp[9]) <= 10,
        $"sounds: a loop's end is blended into its start (length {seamless.Length}, last {seamless[^1]} before first {seamless[0]})");

    if (originalFolder is not { } folder || !File.Exists(Path.Combine(folder, Sounds.FileName)))
    {
        Check(false, $"sounds: {Sounds.FileName} not found in the original's folder");
        return;
    }

    var file = new FileInfo(Path.Combine(folder, Sounds.FileName));
    Check(file.Length == Sounds.FileSize, $"sounds: the original's {Sounds.FileName} is {file.Length} bytes, as the table was made for");
    using var stream = file.OpenRead();
    var report = new List<string>();
    bool heard = true;
    foreach (var clip in Sounds.Used)
    {
        var samples = Sounds.Read(stream, clip);
        double rms = Math.Sqrt(samples.Average(x => (double)x * x)) / 32768;
        // Mono, not two channels interleaved: neighbouring samples are closer than samples two apart.
        double lag1 = 0, lag2 = 0;
        for (int i = 2; i < samples.Length; i++)
        {
            lag1 += Math.Abs(samples[i] - samples[i - 1]);
            lag2 += Math.Abs(samples[i] - samples[i - 2]);
        }

        heard &= rms > 0.005 && lag1 < lag2;
        report.Add($"{clip} {samples.Length / (double)Sounds.Rate:0.0}s rms {rms:0.000}");
    }

    Check(heard, $"sounds: the {Sounds.Used.Length} clips the port plays are sound, mono ({string.Join(", ", report)})");
}

void CheckLasers()
{
    Check(LaserFx.IsLaser(".\\mods\\FO4Commonwealth\\character\\meshes\\nora\\LaserPulse.mesh") && LaserFx.IsLaser("x/laserpulse.MESH")
          && !LaserFx.IsLaser(".\\data\\items\\weapons\\crossbow bolt.mesh") && !LaserFx.IsLaser(null) && !LaserFx.IsLaser(""),
        "lasers: the original's LaserPulse bolt is a laser's, a crossbow bolt is not");
    Check(LaserFx.MaxBeams is > 0 and < 64 && LaserFx.Beam.Seconds is > 0 and <= 5 && LaserFx.Beam.Colour.X <= 4 && LaserFx.Beam.Width > 0,
        $"lasers: {LaserFx.MaxBeams} beams at most (Meitou keeps 64 trails for all mods), each point fading in {LaserFx.Beam.Seconds} s");
}

// 1.3.1 (tester report 2026-12-17): no standing/moving flicker, heavy guns held in the ready pose out of combat.
void CheckFixes131()
{
    // 1.3.2: standing or moving from the game's legs. Walking: "walk lower" near 1 (its "walk upper" does not count); setting off and
    // stopping, the walk fades in and out over a few frames and the pose switches once each way, never back and forth.
    var walking = new[] { ("walk lower", 0.99f), ("walk upper", 0.99f), ("aimH", 0.9f), ("breathing noarms", 0.1f) };
    var still = new[] { ("idle_stand_normal", 0.9f), ("walk upper", 0.5f), ("aimH", 0.9f) };
    Check(GunPose.Legs(walking) is > 0.98f and < 1.0f && GunPose.Legs(still) == 0 && GunPose.Legs([("jog lower", 0.4f), ("run lower", 0.3f)]) is > 0.69f and < 0.71f,
        "fixes132: the legs' weight counts the game's lower gait layers only");
    bool standing = true; int flips = 0; bool was = true;
    float[] legs = [0, 0.1f, 0.25f, 0.45f, 0.55f, 0.62f, 0.8f, 0.95f, 0.99f, 0.9f, 0.99f, 0.7f, 0.5f, 0.35f, 0.32f, 0.2f, 0.05f, 0, 0, 0.1f];
    foreach (float w in legs)
    {
        standing = GunPose.Standing(standing, w);
        if (standing != was) flips++;
        was = standing;
    }
    Check(standing && flips == 2, $"fixes132: setting off and stopping switch the pose once each way ({flips} switches)");

    var heavyMoving = GunPose.RelaxedState(true, false, 0, 0);
    var heavyStill = GunPose.RelaxedState(true, true, 0, 0);
    var rifleStill = GunPose.RelaxedState(false, true, 0, 0);
    Check(heavyMoving.Clip == GunPose.ReadyClip && !heavyMoving.WholeBody && heavyStill.Clip == GunPose.ReadyClip && heavyStill.WholeBody,
        "fixes131: a heavy gun out of combat is held in the ready pose (upper body moving, whole body standing)");
    Check(rifleStill.Clip == GunPose.RelaxedIdleClip, "fixes131: a rifle out of combat keeps the relaxed idle");

    // The grip turn equals the original's own rifle socket (T45Pilot-placement.dll PowerArmorRifleLocalSocket, rva 0x2e30: bind-space
    // rotation (w 0.0741, x 0.0358, y 0.7978, z 0.5972) skinned by tag_righthand, whose bind frame is pa_melee.phs's "hands" rotation).
    var phs = Quaternion.Normalize(new Quaternion(0.5895001f, 0.53882986f, 0.47469813f, -0.36988345f));
    var orig = Quaternion.Normalize(new Quaternion(0.0358294f, 0.7978497f, 0.5972095f, 0.0741148f));
    var exact = Quaternion.Conjugate(phs) * orig;
    float angle = 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(exact), GunPose.GripTurn)))) * 180 / MathF.PI;
    Check(angle < 0.5f, $"fixes131: the grip turn is the original's rifle socket ({angle:0.00} deg apart)");
}

// 1.3.1: the climb carried over to Kenshi's own skeletons: every carried limb points where Nora's does in the clip, the hips travel.
void CheckRetarget()
{
    if (originalFolder is null) { Check(false, "retarget: the original's folder (--original=)"); return; }
    var donor = ClimbRetarget.Donor(originalFolder);
    Check(donor is not null, $"retarget: Nora's rig and climb clips load ({ClimbRetarget.Note})");
    if (donor is null) return;
    // Kenshi's own skeletons: --kenshi=<the Kenshi folder>, else the Kenshi folder above the original's Workshop folder's library.
    if (KenshiFolder() is not { } kenshiFolder) { Check(false, "retarget: Kenshi's folder (--kenshi=)"); return; }
    string kenshi = Path.Combine(kenshiFolder, "data", "character", "meshes");
    foreach (string skel in new[] { "male_skeleton", "female_skeleton" })
    {
        var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(kenshi, skel, skel + ".skeleton"))));
        Check(ClimbRetarget.Fits(rig), $"retarget: {skel} takes the climb");
        foreach (string clipName in new[] { ClimbRetarget.EnterAnim, ClimbRetarget.ExitAnim })
        {
            var layer = donor.Layer(null!, clipName)!;
            float worst = 0; string worstAt = ""; var hips = new List<Vector3>(); bool finite = true;
            var scratch = donor.Rent();
            for (int step = 0; step <= 20; step++)
            {
                float t = layer.Clip.Length * step / 20f * 0.999f;
                var pose = ClimbRetarget.Pose(rig, donor, layer, t);
                scratch.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(layer, t, 1) });
                // Forward kinematics of the carried chain on the target from the posed rotations.
                var pos = new Dictionary<string, Vector3>(); var rot = new Dictionary<string, Quaternion>();
                foreach (var (bone, child) in ClimbRetarget.Bones)
                {
                    int h = rig.Handle(bone)!.Value;
                    rot[bone] = pose.Rotation[h];
                    finite &= float.IsFinite(pose.Rotation[h].W);
                    int ph = rig.Parent[h];
                    string? pn = ph >= 0 ? rig.ByHandle[ph]?.Name : null;
                    if (pn is not null && pos.ContainsKey(pn))
                    {
                        var local = Vector3.Transform(rig.BindPosition[h] - rig.BindPosition[ph], rig.BindRotationInverse[ph]);
                        pos[bone] = pos[pn] + Vector3.Transform(local, rot[pn]);
                    }
                    else pos[bone] = pose.Set[h] && rig.Parent[h] < 0 ? pose.Position[h] : rig.BindPosition[h];
                }
                hips.Add(pos["Bip01"]);
                foreach (var (bone, child) in ClimbRetarget.Bones)
                {
                    if (child is null || !pos.ContainsKey(child)) continue;
                    var dt = pos[child] - pos[bone];
                    var dd = scratch.DerivedPosition[donor.Handle(child)!.Value] - scratch.DerivedPosition[donor.Handle(bone)!.Value];
                    if (dt.LengthSquared() < 1e-6f || dd.LengthSquared() < 1e-6f) continue;
                    float a = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(dt), Vector3.Normalize(dd)), -1, 1)) * 180 / MathF.PI;
                    if (a > worst) { worst = a; worstAt = $"{bone} at {t:0.0}s"; }
                }
            }
            donor.Return(scratch);
            float travel = Vector3.Distance(new Vector3(hips[0].X, 0, hips[0].Z), new Vector3(hips[^1].X, 0, hips[^1].Z));
            Check(finite && worst < 5, $"retarget: {skel} {clipName}: limbs follow Nora's (worst {worst:0.0} deg, {worstAt})");
            Check(travel > 7 && travel < 15, $"retarget: {skel} {clipName}: the hips travel {travel:0.0} units (the clip's {Piloting.ClimbBehind} behind the suit)");
        }
    }
    donor.Return(donor.Rent());
}

string? KenshiFolder()
{
    if (args.FirstOrDefault(a => a.StartsWith("--kenshi=", StringComparison.Ordinal)) is { } given) return given[9..];
    // The original in <library>\steamapps\workshop\content\233860\<id> or <Kenshi>\mods\<name>: Kenshi is <library>\steamapps\common\Kenshi.
    for (var dir = originalFolder is null ? null : new DirectoryInfo(originalFolder); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "data", "character", "meshes", "male_skeleton", "male_skeleton.skeleton"))) return dir.FullName;
        string common = Path.Combine(dir.FullName, "common", "Kenshi");
        if (dir.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) && Directory.Exists(common)) return common;
    }
    return null;
}

void CheckFixes12()
{
    // 1.2 (tester report 2026-12-16, second round): the core, the headlamp, the hidden pilot, the laser's own sound.
    if (originalFolder is not { } folder || !Directory.Exists(folder))
    {
        Check(false, $"fixes12: the original's folder was not found ({Original.Why}; give --original=<folder>)");
        return;
    }

    // The core's bone is in the suits' skeletons, and the core (the original's numbers, model space) sits on that bone's place in the frame.
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive", "pa_skeleton" })
    {
        string path = Path.Combine(folder, "character", "meshes", file, file + ".skeleton");
        if (!File.Exists(path)) { Check(false, $"fixes12: {file}.skeleton not found"); continue; }
        var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(path)));
        int wheel = rig.Handle(SuitLook.CoreBone) ?? -1, head = rig.Handle("Bip01 Head") ?? -1;
        var core = SuitLook.CorePose.Translation;
        float d = wheel >= 0 ? Vector3.Distance(core, rig.BindPosition[wheel]) : float.NaN;
        Check(wheel >= 0 && d < 2.5f, $"fixes12: {file}: the core's bone {SuitLook.CoreBone} is there and the core sits {d:0.00} units from it");
        var axis = Vector3.TransformNormal(Vector3.UnitY, SuitLook.CorePose);
        Check(Vector3.Distance(axis, Vector3.UnitZ) < 1e-4f, $"fixes12: the core's long axis points forward into the frame ({axis.X:0.##}, {axis.Y:0.##}, {axis.Z:0.##})");
        if (head < 0) { Check(false, $"fixes12: {file}: no Bip01 Head"); continue; }

        // Every helmet's lens is at the head (within 4 units of the head bone, in front of it, above the jaw), and the hidden pose puts the roots
        // 500 m down.
        var far = LensTracker.Helmets.Where(h => Vector3.Distance(h.Value.Lens, rig.BindPosition[head]) > 4 || h.Value.Lens.Z < rig.BindPosition[head].Z - 1)
            .Select(h => h.Value.Name).ToList();
        Check(far.Count == 0, $"fixes12: {file}: the 7 helmets' lenses are at the head ({(far.Count == 0 ? "all" : "not: " + string.Join(", ", far))}; head at {rig.BindPosition[head].Y:0.0} up)");
        var pose = PilotHider.HiddenPose(rig);
        int roots = Enumerable.Range(0, rig.BoneCount).Count(h => pose.Set[h]);
        Check(roots > 0 && Enumerable.Range(0, rig.BoneCount).Where(h => pose.Set[h]).All(h => pose.Position[h].Y < -4000 && rig.Parent[h] < 0),
            $"fixes12: {file}: a hidden pilot's pose sets its {roots} root bone(s) {PilotHider.Depth / 10:0} m down");
    }

    // The lens table against the helmets' own meshes: each lens is on or just in front of its helmet (the mesh's box, 1 unit of slack).
    foreach (var (id, helmet) in LensTracker.Helmets)
    {
        string name = helmet.Name switch { "T-45" => "t45", "T-51b" => "t51", "T-60" => "t60", "X-01" => "x01", "X-02" => "x02", "Raider" => "raider", _ => "hellfire" };
        string path = Path.Combine(folder, "character", "meshes", "pa_modules", $"pa_{name}_Helmet.mesh");
        var box = MeshBounds(path);
        bool on = box is { } b && helmet.Lens.X >= b.Min.X - 1 && helmet.Lens.X <= b.Max.X + 1 && helmet.Lens.Y >= b.Min.Y - 1
                  && helmet.Lens.Y <= b.Max.Y + 1 && helmet.Lens.Z >= b.Min.Z - 1 && helmet.Lens.Z <= b.Max.Z + 1;
        Check(on, $"fixes12: {helmet.Name} ({id}): the lens {helmet.Lens} is on its helmet mesh {(box is { } bb ? $"({bb.Min} to {bb.Max})" : "(not read)")}");
    }

    // The laser shots from the original's DLL: three, mono 32 kHz, sound; a damaged file gives nothing.
    string dll = Path.Combine(folder, LaserSound.FileName);
    var shots = File.Exists(dll) ? LaserSound.Read(File.ReadAllBytes(dll), out string why) : null;
    Check(shots is { Length: 3 } && shots.All(x => Rms(x) > 0.02f && x.Length > LaserSound.Rate),
        $"fixes12: {LaserSound.FileName} gives the 3 AER9 shots ({(shots is null ? "none" : string.Join(", ", shots.Select(x => $"{x.Length / (double)LaserSound.Rate:0.00}s rms {Rms(x):0.000}")))})");
    var junk = new byte[4096];
    new Random(5).NextBytes(junk);
    junk[0] = (byte)'M';
    junk[1] = (byte)'Z';
    Check(LaserSound.Resource(junk, 10, 101) is null && LaserSound.Resource([], 10, 101) is null, "fixes12: a damaged file gives no shot, never an exception");
    Check(LaserSound.ShotSoundTarget() is not null, "fixes12: the game's combat sound player is there (the crossbow sound under a laser shot is left out)");
}

static float Rms(short[] s) => s.Length == 0 ? 0 : (float)Math.Sqrt(s.Average(x => (x / 32768.0) * (x / 32768.0)));

// The bounding box of an Ogre mesh (its M_MESH_BOUNDS chunk: 0x9000, 34 bytes), or null.
static (Vector3 Min, Vector3 Max)? MeshBounds(string path)
{
    if (!File.Exists(path)) return null;
    var d = File.ReadAllBytes(path);
    for (int k = 0; k + 34 <= d.Length; k++)
    {
        if (d[k] != 0x00 || d[k + 1] != 0x90 || BitConverter.ToInt32(d, k + 2) != 34) continue;
        Vector3 V(int at) => new(BitConverter.ToSingle(d, at), BitConverter.ToSingle(d, at + 4), BitConverter.ToSingle(d, at + 8));
        return (V(k + 6), V(k + 18));
    }

    return null;
}

static bool Near(float a, float b) => Math.Abs(a - b) < 1e-5f;

static bool Near1(float a, float b) => Math.Abs(a - b) < 0.02f;

static byte[] Bytes(FweMeitouSystem system)
{
    var stream = new MemoryStream();
    system.Write(stream);
    return stream.ToArray();
}

static string Describe(MethodBase method)
{
    var parameters = method.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}");
    return $"found {method.DeclaringType?.FullName}.{method.Name}({string.Join(", ", parameters)})";
}

static Assembly? FromGame(string gameDir, string name)
{
    string file = Path.Combine(gameDir, new AssemblyName(name).Name + ".dll");
    return File.Exists(file) ? Assembly.LoadFrom(file) : null;
}


/// <summary>
/// Ground for the landing-site checks: its height, where it is walkable, where it is not read yet.
/// </summary>
// Probe: hand/weapon bones and the hands point (session 7).
void ProbeHands()
{
    string folder = originalFolder!;
    var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton")));
    foreach (var b in skel.Bones.Where(b => b.Name.Contains("eapon", StringComparison.OrdinalIgnoreCase) || b.Name.Contains("tag", StringComparison.OrdinalIgnoreCase) || b.Name.Contains("Hand") || b.Name.Contains("Gun") || b.Name.Contains("Camera")))
        Console.WriteLine($"bone {b.Name}#{b.Handle} parent {(b.Parent is { } pp ? skel.Bones.First(x => x.Handle == pp).Name : "-")} pos ({b.Position.X:0.000} {b.Position.Y:0.000} {b.Position.Z:0.000})");
    foreach (var phsName in Directory.GetFiles(Path.Combine(folder, "character", "meshes", "pa_modules"), "*.phs"))
    {
        var f = Meitou.Data.Characters.PhysicsAttachmentFile.ReadFile(phsName);
        foreach (var a in f.Actors)
            foreach (var pt in a.Points)
            {
                var (pos, rot) = a.Offset(pt);
                Console.WriteLine($"phs {Path.GetFileName(phsName)} actor {a.Name} bone {pt} pos ({pos.X:0.000} {pos.Y:0.000} {pos.Z:0.000}) rot {rot}");
            }
    }
}

// Probe: the original's gun records (session 7).
void ProbeGuns()
{
    var f = Meitou.Data.Fcs.FcsReader.ReadFile(Path.Combine(originalFolder!, "FO4Commonwealth.mod"));
    var want = args.Where(a => a.StartsWith("--like=", StringComparison.Ordinal)).Select(a => a[7..]).ToArray();
    foreach (var r in f.Records.Where(r => (args.Contains("--crossbows") && r.RecordType.ToString() == "Crossbow") || want.Any(w => (r.Name ?? "").Contains(w, StringComparison.OrdinalIgnoreCase) || (r.StringId ?? "").Contains(w, StringComparison.OrdinalIgnoreCase))))
    {
        Console.WriteLine($"== {r.StringId} {r.RecordType} \"{r.Name}\"");
        foreach (var kv in r.Strings) if (kv.Value.Length > 0) Console.WriteLine($"   s {kv.Key} = {kv.Value[..Math.Min(80, kv.Value.Length)]}");
        foreach (var kv in r.Filenames) if (kv.Value.Length > 0) Console.WriteLine($"   f {kv.Key} = {kv.Value}");
        foreach (var kv in r.Ints) Console.WriteLine($"   i {kv.Key} = {kv.Value}");
        foreach (var kv in r.Floats) Console.WriteLine($"   x {kv.Key} = {kv.Value}");
        foreach (var kv in r.Bools) Console.WriteLine($"   b {kv.Key} = {kv.Value}");
        foreach (var kv in r.References) Console.WriteLine($"   r {kv.Key} -> {string.Join(", ", kv.Value.Select(x => x.ToString()))}");
    }
}

// Probe: gun mesh bounds (session 7).
void ProbeMeshes()
{
    foreach (var rel in args.Where(a => a.StartsWith("--mesh=", StringComparison.Ordinal)).Select(a => a[7..]))
    {
        string path = Path.Combine(originalFolder!, rel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) { Console.WriteLine($"{rel}: missing"); continue; }
        var m = Meitou.Data.Ogre.OgreMeshReader.Read(File.ReadAllBytes(path));
        Console.WriteLine($"{rel}: bounds {m.Bounds}; skeleton '{m.SkeletonName}'; submeshes {m.SubMeshes.Count}");
    }
}

// Probe (session 8): which bones a clip moves (--skel=, --clip=), Bip01 bones listed by name with how far they turn.
void ProbeClipTracks()
{
    var sk = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(args.First(x => x.StartsWith("--skel=", StringComparison.Ordinal))[7..]));
    string name = args.First(x => x.StartsWith("--clip=", StringComparison.Ordinal))[7..];
    var clip = sk.Animations.First(x => x.Name == name);
    var byHandle = sk.Bones.ToDictionary(x => x.Handle);
    int bip = 0, other = 0; var parts = new List<string>();
    foreach (var t in clip.Tracks.Where(t => t.KeyFrames.Count > 0))
    {
        var b = byHandle[t.Bone];
        var k0 = t.KeyFrames[0];
        float dr = t.KeyFrames.Max(k => 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(k.Rotation), Quaternion.Normalize(k0.Rotation)))))) * 180 / MathF.PI;
        float dp = t.KeyFrames.Max(k => Vector3.Distance(k.Translation, k0.Translation));
        if (b.Name.StartsWith("Bip01")) { bip++; parts.Add($"{b.Name} turn {dr:0} move {dp:0.0}"); } else if (dr > 1 || dp > 0.1f) other++;
    }
    Console.WriteLine($"{name} {clip.Length:0.00}s: {bip} Bip01 tracks, {other} other moving tracks");
    foreach (var p2 in parts) Console.WriteLine("  " + p2);
    var bipBones = sk.Bones.Where(x => x.Name.StartsWith("Bip01")).Select(x => x.Name + "<" + (x.Parent is { } pp ? byHandle[pp].Name : "-")).Take(40);
    Console.WriteLine("Bip01 parents: " + string.Join("; ", bipBones));
}

// Probe (session 8): bone names of skeleton --a= against each --b= (which of a's bones each b lacks; bind offsets of shared bones).
void ProbeBoneCompare()
{
    var a = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(args.First(x => x.StartsWith("--a=", StringComparison.Ordinal))[4..]));
    Console.WriteLine($"a: {a.Bones.Count} bones, {a.Animations.Count} clips");
    foreach (var bp in args.Where(x => x.StartsWith("--b=", StringComparison.Ordinal)).Select(x => x[4..]))
    {
        var b = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(bp));
        var bn = b.Bones.ToDictionary(x => x.Name);
        var missing = a.Bones.Where(x => !bn.ContainsKey(x.Name)).Select(x => x.Name).ToList();
        var sameHandle = a.Bones.Count(x => bn.TryGetValue(x.Name, out var y) && y.Handle == x.Handle);
        float maxOff = a.Bones.Where(x => bn.ContainsKey(x.Name)).Select(x => Vector3.Distance(x.Position, bn[x.Name].Position)).DefaultIfEmpty(0).Max();
        var ra = new Meitou.Data.Characters.SkeletonRig(a); var rb = new Meitou.Data.Characters.SkeletonRig(b);
        foreach (var x in a.Bones.Where(x => x.Name.StartsWith("Bip01") && bn.ContainsKey(x.Name)))
        {
            int ha = ra.Handle(x.Name)!.Value, hb = rb.Handle(x.Name)!.Value;
            var qa = Quaternion.Inverse(ra.BindRotationInverse[ha]); var qb = Quaternion.Inverse(rb.BindRotationInverse[hb]);
            float ang = 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(qa), Quaternion.Normalize(qb))))) * 180 / MathF.PI;
            Console.WriteLine($"   {x.Name}: bind turn apart {ang:0.0} deg; model pos a ({ra.BindPosition[ha].X:0.0} {ra.BindPosition[ha].Y:0.0} {ra.BindPosition[ha].Z:0.0}) b ({rb.BindPosition[hb].X:0.0} {rb.BindPosition[hb].Y:0.0} {rb.BindPosition[hb].Z:0.0})");
        }
        Console.WriteLine($"b {Path.GetFileName(bp)}: {b.Bones.Count} bones; a's bones missing in b {missing.Count}: {string.Join(", ", missing.Take(15))}; same handle {sameHandle}; max bind offset {maxOff:0.00}");
    }
}

// Probe: clip names of any skeleton under character/meshes matching a filter (session 7).
void ProbeSkeletons()
{
    string filter = args.FirstOrDefault(a => a.StartsWith("--clip=", StringComparison.Ordinal))?[7..] ?? "";
    foreach (var path in Directory.GetFiles(Path.Combine(originalFolder!, "character"), "*.skeleton", SearchOption.AllDirectories))
    {
        try
        {
            var sk = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(path));
            var hits = sk.Animations.Where(a => a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).Select(a => a.Name).ToList();
            Console.WriteLine($"{Path.GetFileName(path)}: {sk.Animations.Count} clips, {hits.Count} match: {string.Join(" ", hits.Take(40))}");
        }
        catch (Exception e) { Console.WriteLine($"{Path.GetFileName(path)}: {e.GetType().Name}"); }
    }
}

// Probe (not a check): how far each clip moves the root, pelvis and spine bones from its first key, and the clip names (session 7).
void ProbeClips()
{
    string folder = originalFolder!;
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
    {
        var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", file, file + ".skeleton")));
        Console.WriteLine($"== {file}: {skel.Animations.Count} clips");
        Console.WriteLine("clips: " + string.Join(" | ", skel.Animations.Select(a => a.Name + "(" + a.Length.ToString("0.00") + ")")));
        var bones = skel.Bones.Where(b => b.Parent is null || b.Name.Contains("Pelvis") || b.Name is "Bip01" or "Bip01 Spine" or "Bip01 Spine1" or "Bip01 Spine2" or "COM" or "Root").ToList();
        Console.WriteLine("bones probed: " + string.Join(", ", bones.Select(b => b.Name + "#" + b.Handle + (b.Parent is null ? "(root)" : ""))));
        foreach (var a in skel.Animations.Where(a => a.Name.StartsWith("pa_rifle", StringComparison.Ordinal) || a.Name.Contains("idle", StringComparison.OrdinalIgnoreCase)))
        {
            var parts = new List<string>();
            foreach (var b in bones)
            {
                var t = a.Tracks.FirstOrDefault(x => x.Bone == b.Handle && x.KeyFrames.Count > 0);
                if (t is null) continue;
                var k0 = t.KeyFrames[0];
                float dp = t.KeyFrames.Max(k => Vector3.Distance(k.Translation, k0.Translation));
                float dr = t.KeyFrames.Max(k => 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(k.Rotation), Quaternion.Normalize(k0.Rotation)))))) * 180 / MathF.PI;
                parts.Add($"{b.Name}: move {dp:0.000} turn {dr:0.0}deg at0 ({k0.Translation.X:0.00} {k0.Translation.Y:0.00} {k0.Translation.Z:0.00})");
            }
            Console.WriteLine($"  {a.Name} ({a.Length:0.00}s): " + string.Join("; ", parts));
        }
    }
}

// Probe (1.3.3, not a check): how the Fallout moving clips line up with the game's own leg clips in the suits' skeleton (the best shift of the
// Fallout clip's phase by the leg joints' turns), and where each foot is lowest in the game's leg clips (against the footstep events' places).
void ProbeGaits()
{
    var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(originalFolder!, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton"))));
    string[] legs = ["Bip01 L Thigh", "Bip01 L Calf", "Bip01 R Thigh", "Bip01 R Calf", "Bip01 L Foot", "Bip01 R Foot"];
    int[] h = legs.Select(n => rig.Handle(n) ?? -1).ToArray();
    Console.WriteLine("leg bones: " + string.Join(", ", legs.Zip(h, (n, x) => $"{n}#{x}")));

    Quaternion[] Locals(string clip, float fraction)
    {
        var layer = rig.Layer(null, clip)!;
        var sc = rig.Rent();
        try
        {
            float t = (fraction - MathF.Floor(fraction)) * layer.Clip.Length;
            sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(layer, Math.Min(t, layer.Clip.Length - 0.0001f), 1) });
            return h.Select(b => Quaternion.Normalize(Quaternion.Inverse(sc.DerivedRotation[rig.Parent[b]]) * sc.DerivedRotation[b])).ToArray();
        }
        finally { rig.Return(sc); }
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(a, b)))) * 180 / MathF.PI;

    // The two suit skeletons: the T-45 frame and its armour modules (pa_t45_actions) and the other suits' meshes (pa_t45_drive). A part skinned
    // to the body's skeleton takes the body rig's bones by index, so a part made on the other skeleton must have the same bones in the same places.
    var drive = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(originalFolder!, "character", "meshes", "pa_t45_drive", "pa_t45_drive.skeleton"))));
    var actionsSk = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(originalFolder!, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton")));
    var driveSk = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(originalFolder!, "character", "meshes", "pa_t45_drive", "pa_t45_drive.skeleton")));
    int named = 0, moved = 0, turned = 0;
    float worstAt = 0, worstTurn = 0; string worstAtBone = "", worstTurnBone = "";
    foreach (var b in actionsSk.Bones)
    {
        var o = driveSk.Bones.FirstOrDefault(x => x.Handle == b.Handle);
        if (o is null || o.Name != b.Name) { named++; if (named <= 5) Console.WriteLine($"skeletons: bone {b.Handle} is {b.Name} in actions, {o?.Name ?? "missing"} in drive"); continue; }
        float dAt = Vector3.Distance(rig.BindPosition[b.Handle], drive.BindPosition[b.Handle]);
        float dTurn = Angle(rig.BindRotationInverse[b.Handle], drive.BindRotationInverse[b.Handle]);
        if (dAt > 0.05f) moved++;
        if (dTurn > 0.5f) turned++;
        if (dAt > worstAt) (worstAt, worstAtBone) = (dAt, b.Name);
        if (dTurn > worstTurn) (worstTurn, worstTurnBone) = (dTurn, b.Name);
    }
    // Each bone's parent chain, and whether it lies under Bip01 Spine (the upper-body mask of the gun poses).
    int spine = rig.Handle("Bip01 Spine") ?? -1;
    foreach (int hb in rig.Order)
    {
        var chain = new List<string>();
        bool under = false;
        for (int x = hb; x >= 0; x = rig.Parent[x])
        {
            chain.Add(actionsSk.Bones.First(bb => bb.Handle == x).Name);
            if (x == spine) under = true;
        }
        Console.WriteLine($"  bone {hb,2} {(under ? "upper" : "     ")} {string.Join(" < ", chain)}");
    }
    // The left arm's two upper-arm bones: which meshes hang on each, and how far apart each clip turns them (their skin rotations).
    int armPa = rig.Handle("Bip01 L UpperArm_PA") ?? -1, armBip = rig.Handle("Bip01 L UpperArm") ?? -1;
    string meshes = Path.Combine(originalFolder!, "character", "meshes");
    foreach (var m in new[] { "pa_t45_actions/pa_t45_actions.mesh", "pa_t45_drive/pa_t45_drive.mesh", "powerarmor_t51/powerarmor_t51.mesh", "pa_modules/pa_t45_frame.mesh", "pa_modules/pa_t45_Arms.mesh", "pa_modules/pa_t45_Body.mesh", "pa_modules/pa_t60_frame.mesh", "pa_modules/pa_t60_Arms.mesh" })
    {
        var mesh = Meitou.Data.Ogre.OgreMeshReader.ReadFile(Path.Combine(meshes, m));
        var all = mesh.BoneAssignments.Concat(mesh.SubMeshes.SelectMany(x => x.BoneAssignments)).ToList();
        float onPa = all.Where(a => a.BoneIndex == armPa).Sum(a => a.Weight), onBip = all.Where(a => a.BoneIndex == armBip).Sum(a => a.Weight);
        Console.WriteLine($"  {m}: left upper arm weight on UpperArm_PA {onPa:0}, on UpperArm {onBip:0}");
    }
    foreach (var clip in new[] { GunPose.ReadyClip, GunPose.RelaxedIdleClip, GunPose.RelaxedHoldClip, GunPose.WalkRelaxedClip, GunPose.RunRelaxedClip, GunPose.WalkReadyClip, GunPose.RunReadyClip, GunPose.FireSingleClip, GunPose.FireAutoClip, GunPose.ReloadClip,
                 "walk lower", "walk upper", "jog upper", "run upper", "t45_runtime_walk", "t45_runtime_empty", "t45_runtime_occupied_left", "idle", "aimshoot" })
    {
        if (rig.Layer(null, clip) is not { } cl) { Console.WriteLine($"  {clip}: not in the skeleton"); continue; }
        float worst = 0, mean = 0;
        for (int i = 0; i < 20; i++)
        {
            var sc = rig.Rent();
            sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(cl, i / 20f * cl.Clip.Length, 1) });
            float a = Angle(sc.DerivedRotation[armPa] * rig.BindRotationInverse[armPa], sc.DerivedRotation[armBip] * rig.BindRotationInverse[armBip]);
            worst = Math.Max(worst, a); mean += a / 20;
            rig.Return(sc);
        }
        Console.WriteLine($"  {clip}: the two left upper arms apart by {mean:0.0} deg on average, {worst:0.0} at most");
    }
    // The pelvis: an upper-body gun pose turns the spine in model space as its own clip has it, over the pelvis the game's legs give.
    int pelvis = rig.Handle("Bip01 Pelvis") ?? -1;
    var idleNames = actionsSk.Animations.Select(a => a.Name).Where(n => n.Contains("idle", StringComparison.OrdinalIgnoreCase) || n.Contains("stand", StringComparison.OrdinalIgnoreCase) || n.Contains("breath", StringComparison.OrdinalIgnoreCase)).Take(30).ToList();
    Console.WriteLine("  idle-like clips: " + string.Join(", ", idleNames));
    Quaternion PelvisOf(string clip, float f)
    {
        var sc = rig.Rent();
        try { var l = rig.Layer(null, clip)!; sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(l, f * l.Clip.Length, 1) }); return sc.DerivedRotation[pelvis]; }
        finally { rig.Return(sc); }
    }
    foreach (var fo in new[] { GunPose.ReadyClip, GunPose.RelaxedHoldClip, GunPose.WalkRelaxedClip, GunPose.RunRelaxedClip, GunPose.WalkReadyClip, GunPose.RunReadyClip })
        foreach (var gm in idleNames.Take(6).Concat(new[] { "t45_runtime_occupied_left", "walk lower", "jog lower" }))
        {
            if (rig.Layer(null, gm) is null || rig.Layer(null, fo) is null) continue;
            float mean = 0, worst = 0;
            for (int i = 0; i < 20; i++) { float a = Angle(PelvisOf(fo, i / 20f), PelvisOf(gm, i / 20f)); mean += a / 20; worst = Math.Max(worst, a); }
            Console.WriteLine($"  pelvis {fo} vs {gm}: {mean:0.0} deg on average, {worst:0.0} at most");
        }
    Console.WriteLine($"skeletons: actions {actionsSk.Bones.Count} bones, drive {driveSk.Bones.Count}; {named} differ by name or handle; bind poses: {moved} bones placed differently (worst {worstAt:0.00} units, {worstAtBone}), {turned} turned differently (worst {worstTurn:0.0} deg, {worstTurnBone})");
    foreach (var clip in new[] { GunPose.WalkRelaxedClip, GunPose.RunRelaxedClip, GunPose.WalkReadyClip, GunPose.RunReadyClip, GunPose.ReadyClip, GunPose.RelaxedIdleClip, GunPose.RelaxedHoldClip, "walk lower", "jog lower", "run lower" })
        Console.WriteLine($"  {clip}: actions {(rig.Layer(null, clip) is { } a ? $"{a.Clip.Length:0.00}s" : "MISSING")}, drive {(drive.Layer(null, clip) is { } d ? $"{d.Clip.Length:0.00}s" : "MISSING")}");

    string[] game = ["walk lower", "jog lower", "run lower", "strafe lower", "t45_runtime_walk", "t45_runtime_jog", "t45_runtime_run"];
    string[] fallout = [GunPose.WalkRelaxedClip, GunPose.WalkReadyClip, GunPose.RunRelaxedClip, GunPose.RunReadyClip];
    foreach (var g in game)
    {
        if (rig.Layer(null, g) is not { } gl) { Console.WriteLine($"{g}: not in the skeleton"); continue; }
        var gs = Enumerable.Range(0, 50).Select(i => Locals(g, i / 50f)).ToArray();
        foreach (var f in fallout)
        {
            if (rig.Layer(null, f) is not { } fl) { Console.WriteLine($"  {f}: not in the skeleton"); continue; }
            var fs = Enumerable.Range(0, 100).Select(i => Locals(f, i / 100f)).ToArray();
            float Err(int shift) => (float)Enumerable.Range(0, 50).Average(i => Enumerable.Range(0, h.Length).Sum(b => Angle(gs[i][b], fs[(i * 2 + shift) % 100][b])) / h.Length);
            var errs = Enumerable.Range(0, 100).Select(Err).ToArray();
            int best = Array.IndexOf(errs, errs.Min());
            Console.WriteLine($"  {g} ({gl.Clip.Length:0.00}s) vs {f} ({fl.Clip.Length:0.00}s): best shift {best / 100f:0.00} (mean {errs[best]:0.0} deg a joint), at 0: {errs[0]:0.0}, half a cycle on: {errs[(best + 50) % 100]:0.0}");
        }

        // The lowest place of each foot over the clip.
        var sc = rig.Rent();
        try
        {
            int lf = rig.Handle("Bip01 L Foot") ?? -1, rf = rig.Handle("Bip01 R Foot") ?? -1;
            (float L, float R) low = (float.MaxValue, float.MaxValue); (float L, float R) at = (0, 0);
            for (int i = 0; i < 100; i++)
            {
                sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(gl, i / 100f * gl.Clip.Length, 1) });
                if (sc.DerivedPosition[lf].Y < low.L) { low.L = sc.DerivedPosition[lf].Y; at.L = i / 100f; }
                if (sc.DerivedPosition[rf].Y < low.R) { low.R = sc.DerivedPosition[rf].Y; at.R = i / 100f; }
            }
            Console.WriteLine($"  {g}: left foot lowest at {at.L:0.00}, right foot at {at.R:0.00}");
        }
        finally { rig.Return(sc); }
    }
}

// 1.3.2: power armour is heavy (owner 2026-12-17): a driven suit walks slower than a person and runs at under half a fresh person's run.
void CheckHeavyPace()
{
    // Greenlander (17-gamedata.quack): walk speed 15, run 70 at athletics 1 (speed min skill) to 120.
    Check(Piloting.RatedWalk < 15 && Piloting.RatedWalk > Meitou.Simulation.Bodies.Speed.StayingLowSpeed,
        $"heavypace: a suit walks at {Piloting.RatedWalk} (a person 15, the suits' race 16.07; above crouching 7)");
    Check(Piloting.RatedRun < 70 * 0.6f && Piloting.RatedRun > Meitou.Simulation.Bodies.Speed.Minimum,
        $"heavypace: a suit runs at {Piloting.RatedRun} (a fresh person 70; the game's floor 11)");
    // 1.3.3 (tester: "nudge movement speed up to 8.5"): the HUD's mph is units a second x 0.2237.
    float mph = Piloting.RatedRun * 0.22369362f;
    Check(MathF.Abs(mph - 8.5f) < 0.05f, $"heavypace: a suit runs at {mph:0.00} mph (asked 8.5)");
    Check(Piloting.WalkCap == Piloting.RatedWalk, $"heavypace: a suit without a core walks at the heavy walk ({Piloting.WalkCap})");
    Check(Piloting.RatedRun > Piloting.RatedWalk + 1, "heavypace: the run is above the walk (the game plays the run clip above walk + 1)");
}

// 1.3.2: the suit no longer jolts and gyrates while it shoots (owner 2026-12-17). Run through the game's own pose code (PoseScratch with the
// suit's skeleton): a pose modifier's override sets the hips' turn but not their place (only a root bone's), so the game's own layer under it
// carried them. Before: the game's aimshoot (a melee power swing in the suits' skeleton) and reload 1 under the shot pose. After: the pose's
// own base layer (GunPose.BasePose), the hips where the Fallout clip has them, still through a shot.
void CheckShootPose()
{
    string folder = originalFolder!;
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
    {
        var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", file, file + ".skeleton"))));
        int hip = rig.Handle("Bip01") ?? -1;
        if (hip < 0 || rig.Parent[hip] < 0) { Check(false, $"shootpose: {file}: Bip01 is not under a root bone"); continue; }
        var id = new Meitou.Simulation.CharacterId(9, 3);
        long key = ((long)id.Slot << 32 | (uint)id.Generation) + 1;
        Check(GunPose.IdOf(key) == id, "shootpose: the draw key maps back to the suit");
        var ctx = new Meitou.Modding.PoseModifierContext { CharacterKey = key, Rig = rig };
        var modifier = new GunPose();
        double now = 1000;
        GunPose.ForgetForCheck();
        GunPose.SetClockForCheck(now);

        Vector3 Hip(Meitou.Data.Characters.LayerDef? layer, float time, Meitou.Data.Characters.BonePose? over)
        {
            var scratch = rig.Rent();
            try
            {
                scratch.PoseDerived(null, layer is null ? [] : new[] { new Meitou.Data.Characters.ActiveLayer(layer, time, 1) }, over);
                return scratch.DerivedPosition[hip];
            }
            finally { rig.Return(scratch); }
        }

        static float Spread(List<Vector3> at) => at.Max(a => at.Max(b => Vector3.Distance(a, b)));

        foreach (var (game, kind) in new[] { ("aimshoot", GunPose.Kind.Fire), ("reload 1", GunPose.Kind.Reload) })
        {
            var gameLayer = rig.Layer(null, game);
            if (gameLayer is null) { Check(false, $"shootpose: {file}: no {game} clip"); continue; }
            var state = kind == GunPose.Kind.Fire
                ? new GunPose.State(kind, GunPose.FireSingleClip, now - 0.3, false, null, true, now - 5)
                : new GunPose.State(kind, GunPose.ReloadClip, now - 1, false, 0.4f, true, now - 5);
            GunPose.PutForCheck(id, state);
            var over = modifier.ResolveBonePose(ctx, null);
            if (over is null || !over.Set[hip]) { Check(false, $"shootpose: {file}: the gun pose sets the hips' turn"); continue; }
            Check(!over.Set[hip] || rig.Parent[hip] >= 0, $"shootpose: {file}: the hips are not a root (their place comes from the base layer)");

            // Before: the game's clip under the override, over its length.
            var before = new List<Vector3>();
            for (float t = 0; t < gameLayer.Clip.Length; t += 0.05f) before.Add(Hip(gameLayer, t, over));
            float bad = Spread(before);
            Check(bad > 1.5f, $"shootpose: {file}: under the shot pose the game's {game} would carry the hips {bad:0.00} units (the jolt)");

            // After: the base the suit is drawn on.
            var basePose = GunPose.BasePose(state, now);
            var baseLayer = basePose is { } bp ? rig.Layer(null, bp.Animation) : null;
            if (baseLayer is null) { Check(false, $"shootpose: {file}: {kind}: a base layer"); continue; }
            var fixedHip = Hip(baseLayer, basePose!.Value.Time, over);
            var clipHip = Hip(baseLayer, basePose.Value.Time, null);
            Check(Vector3.Distance(fixedHip, clipHip) < 0.01f, $"shootpose: {file}: {kind}: the hips sit where the Fallout clip puts them ({Vector3.Distance(fixedHip, clipHip):0.000} apart)");

            // Through a whole shot (the fire clip running 0..1 s with the steady base moving on), the hips stay within the ready clip's own breath.
            var through = new List<Vector3>();
            for (double dt = 0; dt < 1.0; dt += 0.05)
            {
                var s2 = state with { Start = now - dt, Begin = now - 5 - dt };
                GunPose.PutForCheck(id, s2);
                var o2 = modifier.ResolveBonePose(ctx, null);
                var b2 = GunPose.BasePose(s2, now)!.Value;
                through.Add(Hip(rig.Layer(null, b2.Animation), b2.Time, o2));
            }
            float good = Spread(through);
            Check(good < 0.5f, $"shootpose: {file}: {kind}: through a shot the hips move {good:0.00} units (was {bad:0.00})");
        }

        // Moving with only the upper body posed, the game's legs stay (no base replaced).
        Check(GunPose.BasePose(new GunPose.State(GunPose.Kind.Ready, GunPose.ReadyClip, now, true, null, false, now), now) is null,
            $"shootpose: {file}: an upper-body pose keeps the game's own layers");
    }
}

// 1.3.2 (tester report 2026-12-17: "jerks into the reference pose", "do not flow into each other"): a switch between two gun poses blends
// from the pose last drawn, read back from the skin, with no jump in any bone or in the hips, and lands on the new pose.
void CheckBlend()
{
    string folder = originalFolder!;
    var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton"))));
    var id = new Meitou.Simulation.CharacterId(7, 2);
    long key = ((long)id.Slot << 32 | (uint)id.Generation) + 1;
    var ctx = new Meitou.Modding.PoseModifierContext { CharacterKey = key, Rig = rig };
    var modifier = new GunPose();
    int hip = rig.Handle("Bip01") ?? -1;
    var palette = new Matrix4x4[rig.BoneCount];
    var game = new[] { new Meitou.Game.Rendering.Frame.CharacterPose("walk lower", 0.4f, 1), new Meitou.Game.Rendering.Frame.CharacterPose("walk upper", 0.4f, 1) };

    // One frame as the renderer draws it: the base (the gun pose's own for a whole-body pose, else the game's layers), the override, the skin.
    (Quaternion[] Rot, Vector3[] At) Draw(GunPose.State state, double t)
    {
        GunPose.SetClockForCheck(t);
        GunPose.PutForCheck(id, state);
        var over = modifier.ResolveBonePose(ctx, null);
        var basePose = GunPose.BasePose(state, t);
        var layers = basePose is { } bp ? new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, bp.Animation)!, bp.Time, 1) }
            : game.Select(g => new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, g.Animation)!, g.Time, g.Weight)).ToArray();
        var scratch = rig.Rent();
        try
        {
            scratch.Pose(null, layers, palette, over);
            modifier.ModifyPalette(ctx, palette);
            return (scratch.DerivedRotation.Take(rig.BoneCount).ToArray(), scratch.DerivedPosition.Take(rig.BoneCount).ToArray());
        }
        finally { rig.Return(scratch); }
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / MathF.PI;

    GunPose.ForgetForCheck();
    GunPose.WatchForCheck(id);
    GunPose.PutGameForCheck(id, game);
    double t0 = 500;
    var aim = new GunPose.State(GunPose.Kind.Aim, GunPose.ReadyClip, t0 - 3, true, null, true, t0 - 10);
    var shot = new GunPose.State(GunPose.Kind.Fire, GunPose.FireSingleClip, t0 - 0.4, false, null, true, t0 - 10);
    var relaxed = GunPose.RelaxedState(false, true, t0 - 5, t0 - 10);
    var walking = GunPose.RelaxedState(false, false, t0, t0 - 10);

    // The read-back equals what was drawn.
    var (r0, p0) = Draw(shot, t0 - 1 / 60.0);
    var live = GunPose.LiveForCheck(id);
    float readRot = 0, readAt = 0;
    for (int h = 0; h < rig.BoneCount; h++)
    {
        readRot = Math.Max(readRot, Angle(live!.Drawn[h], r0[h]));
        readAt = Math.Max(readAt, Vector3.Distance(live.DrawnAt[h], p0[h]));
    }
    Check(live is { HasDrawn: true } && readRot < 0.2f && readAt < 0.01f, $"blend: the pose read back from the skin is the pose drawn ({readRot:0.000} deg, {readAt:0.0000} units)");

    // The end of a fight, frame by frame as Frame decides it: a shot, then the gun lowered (the ready-to-relaxed clip), then the idle.
    {
        var length = rig.Layer(null, GunPose.RelaxedHoldClip)?.Clip.Length ?? 0;
        Check(Math.Abs(length - GunPose.LowerSeconds) < 0.02, $"blend: the lowering lasts its clip ({length:0.00} s)");
        GunPose.ForgetForCheck();
        GunPose.WatchForCheck(id);
        GunPose.PutGameForCheck(id, game);
        (Quaternion[] Rot, Vector3[] At) last = ([], []);
        for (int i = 0; i < 6; i++) last = Draw(shot, t0 - (6 - i) / 60.0);
        float worst = 0, worstHip = 0; var clips = new List<string>();
        for (int i = 0; i <= 90; i++)
        {
            double t = t0 + i / 60.0;
            var state = GunPose.RelaxedState(false, true, t0, t0 - 10, t0, t);
            if (clips.Count == 0 || clips[^1] != state.Clip) clips.Add(state.Clip);
            var now = Draw(state, t);
            for (int h = 0; h < rig.BoneCount; h++) worst = Math.Max(worst, Angle(now.Rot[h], last.Rot[h]));
            worstHip = Math.Max(worstHip, Vector3.Distance(now.At[hip], last.At[hip]));
            last = now;
        }
        Check(clips.SequenceEqual([GunPose.RelaxedHoldClip, GunPose.RelaxedIdleClip]) && worst < 8 && worstHip < 0.35f,
            $"blend: after a fight the gun is lowered, then the idle starts ({string.Join(" then ", clips)}; at most {worst:0.0} deg and {worstHip:0.00} units a frame)");
    }

    foreach (var (name, before, after) in new[] { ("shot to relaxed (the end of a fight)", shot, relaxed), ("relaxed to walking (setting off)", relaxed, walking),
                 ("walking to relaxed (stopping)", walking, relaxed), ("relaxed to aim", relaxed, aim) })
    {
        GunPose.ForgetForCheck();
        GunPose.WatchForCheck(id);
        GunPose.PutGameForCheck(id, game);
        // A few frames of the old pose, then the switch, then 0.4 s of frames at 60 a second.
        (Quaternion[] Rot, Vector3[] At) last = ([], []);
        for (int i = 0; i < 6; i++) last = Draw(before, t0 - (6 - i) / 60.0);
        float worstStep = 0, worstHip = 0;
        for (int i = 0; i <= 24; i++)
        {
            var now = Draw(after, t0 + i / 60.0);
            for (int h = 0; h < rig.BoneCount; h++) worstStep = Math.Max(worstStep, Angle(now.Rot[h], last.Rot[h]));
            worstHip = Math.Max(worstHip, Vector3.Distance(now.At[hip], last.At[hip]));
            last = now;
        }
        // The old way: the new pose faded in from the game's own pose (weight 0 at the switch).
        float oldJump = 0;
        {
            GunPose.ForgetForCheck();
            GunPose.SetClockForCheck(t0);
            GunPose.PutForCheck(id, before);
            var o = modifier.ResolveBonePose(ctx, null);
            var a = rig.Rent(); var b = rig.Rent();
            a.PoseDerived(null, GunPose.BasePose(before, t0) is { } fb ? new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, fb.Animation)!, fb.Time, 1) } : [], o);
            b.PoseDerived(null, game.Select(g => new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, g.Animation)!, g.Time, g.Weight)).ToArray());
            for (int h = 0; h < rig.BoneCount; h++) oldJump = Math.Max(oldJump, Angle(a.DerivedRotation[h], b.DerivedRotation[h]));
            rig.Return(a); rig.Return(b);
        }
        // Landing: after the blend, the pose is the new one's own.
        GunPose.ForgetForCheck();
        GunPose.PutGameForCheck(id, game);
        var pure = Draw(after, t0 + 0.4);
        float landed = 0;
        for (int h = 0; h < rig.BoneCount; h++) landed = Math.Max(landed, Angle(pure.Rot[h], last.Rot[h]));
        Check(worstStep < 8 && worstHip < 0.35f && landed < 2,
            $"blend: {name}: no bone turns more than {worstStep:0.0} deg in a frame (fading from the game's pose: {oldJump:0} deg at once), the hips move {worstHip:0.00} units a frame at most, and it lands on the new pose ({landed:0.0} deg off)");
    }
}

// 1.3.2 (tester: the laser rifle "under the hands rather than in them"): the AER9 is lifted in its own frame, which is straight up in the
// suits' rifle clips; with no shift the place is Meitou's own (AttachToBone), so no other gun moves.
void CheckHold()
{
    string folder = originalFolder!;
    var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton"))));
    var rot = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)); var at = new Vector3(0.5f, -1, 2); var local = Matrix4x4.CreateScale(1.1f);
    var meitou = local * (Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(at));
    var none = GunPose.HeldOffset(rot, at, local, Vector3.Zero);
    float d = 0; for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) d = Math.Max(d, MathF.Abs(meitou[i, j] - none[i, j]));
    Check(d < 1e-5f, "hold: with no shift a gun hangs where Meitou puts it");
    Check(GunPose.HoldShift.Count == 1 && GunPose.HoldShift.ContainsKey("5200112-Kenshi_Nora.mod"), "hold: only the AER9 laser rifle is lifted");

    int hand = rig.Handle("tag_righthand") ?? -1;
    foreach (var clip in new[] { GunPose.ReadyClip, GunPose.RelaxedIdleClip })
    {
        var sc = rig.Rent();
        sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, clip)!, 0, 1) });
        var bone = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(sc.DerivedRotation[hand] * GunPose.GripTurn)) * Matrix4x4.CreateTranslation(sc.DerivedPosition[hand]);
        var shift = GunPose.HoldShift["5200112-Kenshi_Nora.mod"];
        var before = (GunPose.HeldOffset(Quaternion.Identity, Vector3.Zero, null, Vector3.Zero) * bone).Translation;
        var after = (GunPose.HeldOffset(Quaternion.Identity, Vector3.Zero, null, shift) * bone).Translation;
        var move = after - before;
        Check(move.Y > 0.6f * shift.Length() && MathF.Abs(move.Length() - shift.Length()) < 0.01f,
            $"hold: {clip}: the AER9 moves {move.Length():0.00} units, {move.Y:0.00} of them up");
        rig.Return(sc);
    }
}

// 1.3.3 (tester report 2026-12-17): the suits' moving clips in step with the legs, whole-body standing and moving poses (the frame and the
// armour no longer split at the waist), the AER9 0.2 lower in the relaxed idle, footsteps on the legs' footfalls, the door gun letting go of the
// fallen, laser beams ending where the bolt ends, and the line of fire blocked by the ground and by bodies on it.
void CheckFixes133()
{
    // Gaits: the forward walk, jog and run layers of the legs, not their upper halves, strafing or aiming while walking.
    Check(GunPose.GaitWalks("walk lower") == true && GunPose.GaitWalks("t45_runtime_walk") == true && GunPose.GaitWalks("jog lower") == false
          && GunPose.GaitWalks("run lower") == false && GunPose.GaitWalks("walk upper") is null && GunPose.GaitWalks("strafe lower") is null
          && GunPose.GaitWalks("aimwalk lower") is null && GunPose.GaitWalks("idle_stand_normal") is null,
        "fixes133: the forward gaits are walk, jog and run lower");
    Check(GunPose.MovingClip(false, [("walk lower", 0.9f), ("walk upper", 0.9f), ("jog lower", 0.1f)], null) == GunPose.WalkRelaxedClip
          && GunPose.MovingClip(false, [("walk lower", 0.1f), ("jog lower", 0.9f)], null) == GunPose.RunRelaxedClip
          && GunPose.MovingClip(true, [("walk lower", 0.9f)], null) == GunPose.WalkReadyClip
          && GunPose.MovingClip(true, [("jog lower", 0.9f)], null) == GunPose.RunReadyClip
          && GunPose.MovingClip(false, [("strafe lower", 1f)], null) is null,
        "fixes133: walking plays the original's walk, jogging and running its run (relaxed or ready); strafing none");
    Check(GunPose.MovingClip(false, [("walk lower", 0.45f), ("jog lower", 0.55f)], GunPose.WalkRelaxedClip) == GunPose.WalkRelaxedClip
          && GunPose.MovingClip(false, [("walk lower", 0.3f), ("jog lower", 0.7f)], GunPose.WalkRelaxedClip) == GunPose.RunRelaxedClip
          && GunPose.MovingClip(false, [("walk lower", 0.55f), ("jog lower", 0.45f)], GunPose.RunRelaxedClip) == GunPose.RunRelaxedClip,
        "fixes133: where the gaits cross the clip holds until the other clearly leads");

    // In step: the share of the heaviest gait layer's cycle; the run lands 0.04 of a cycle before the jog.
    float LengthOf(string name) => name switch { "walk lower" => 1.6f, "jog lower" => 1.2f, "run lower" => 1f, _ => 0 };
    var walkShare = GunPose.SyncedShare([("walk lower", 0.8f, 0.9f), ("walk upper", 0.1f, 0.9f)], LengthOf, GunPose.WalkRelaxedClip);
    var jogShare = GunPose.SyncedShare([("jog lower", 0.6f, 0.8f), ("walk lower", 0.2f, 0.2f)], LengthOf, GunPose.RunRelaxedClip);
    var wrapShare = GunPose.SyncedShare([("jog lower", 0.024f, 1f)], LengthOf, GunPose.RunReadyClip);
    Check(walkShare is { } w && MathF.Abs(w - 0.5f) < 1e-4f && jogShare is { } j && MathF.Abs(j - (0.5f - GunPose.JogLead)) < 1e-4f
          && wrapShare is { } r && MathF.Abs(r - (1 + 0.02f - GunPose.JogLead)) < 1e-4f
          && GunPose.SyncedShare([("strafe lower", 0.3f, 1f)], LengthOf, GunPose.WalkRelaxedClip) is null,
        $"fixes133: the moving clip stands where the legs are in their step (walk {walkShare:0.000}, jog {jogShare:0.000}, past the loop {wrapShare:0.000})");

    // The moving clips' lengths in both suit skeletons.
    if (originalFolder is { } folder)
        foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
        {
            var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", file, file + ".skeleton"))));
            foreach (var clip in new[] { GunPose.WalkRelaxedClip, GunPose.RunRelaxedClip, GunPose.WalkReadyClip, GunPose.RunReadyClip })
            {
                float length = rig.Layer(null, clip)?.Clip.Length ?? -1;
                Check(MathF.Abs(length - GunPose.MovingLength(clip)) < 0.02f, $"fixes133: {file}: {clip} lasts {length:0.00} s");
            }
        }

    // Moving forward the whole body plays the moving clip in step (no Fallout torso twisted on the game's hips); lowering the gun on the move
    // and other ways of moving keep the upper-body hold; standing with the gun ready takes the whole body.
    var moving = GunPose.RelaxedState(false, false, 0, 0, double.NegativeInfinity, 10, GunPose.WalkRelaxedClip);
    var lowering = GunPose.RelaxedState(false, false, 9.5, 0, 9.5, 10, GunPose.WalkRelaxedClip);
    var strafing = GunPose.RelaxedState(false, false, 0, 0, double.NegativeInfinity, 10, null);
    var heavy = GunPose.RelaxedState(true, false, 0, 0, double.NegativeInfinity, 10, GunPose.RunReadyClip);
    Check(moving is { Clip: GunPose.WalkRelaxedClip, WholeBody: true, Synced: true } && lowering is { Clip: GunPose.RelaxedHoldClip, WholeBody: false, Synced: false }
          && strafing is { Clip: GunPose.RelaxedHoldClip, Synced: false } && heavy is { Clip: GunPose.RunReadyClip, WholeBody: true, Synced: true },
        "fixes133: moving forward plays the walk or run in step over the whole body; lowering on the move and strafing keep the hold");
    var basePose = GunPose.BasePose(moving, 100, 0.25f);
    Check(basePose is { } bp && bp.Animation == GunPose.WalkRelaxedClip && MathF.Abs(bp.Time - 0.4f) < 1e-4f,
        $"fixes133: the base layer under a moving pose is its clip at the legs' share ({basePose?.Time:0.000} s)");

    // The AER9 sits 0.2 lower in the relaxed idle, and eases between the two holds as the pose crossfades.
    Check(GunPose.IdleShift.Keys.SequenceEqual(GunPose.HoldShift.Keys) && GunPose.IdleShift.Keys.All(k => Vector3.Distance(GunPose.IdleShift[k], GunPose.HoldShift[k] + new Vector3(0.2f, 0, 0)) < 1e-5f),
        "fixes133: in the relaxed idle the laser rifle sits 0.2 lower than its lifted hold (its +x is down)");
    var who = new Meitou.Simulation.CharacterId(77, 1);
    List<GunPose.Lifted> none = [];
    float e0 = GunPose.Ease(who, none, false, 10), e1 = GunPose.Ease(who, none, true, 10 + GunPose.CrossFade / 2), e2 = GunPose.Ease(who, none, true, 10 + GunPose.CrossFade * 2),
          e3 = GunPose.Ease(who, none, false, 10 + GunPose.CrossFade * 2 + GunPose.CrossFade / 4);
    Check(e0 == 0 && MathF.Abs(e1 - 0.5f) < 0.01f && e2 == 1 && MathF.Abs(e3 - 0.75f) < 0.01f, $"fixes133: the hold eases over the crossfade ({e0:0.00}, {e1:0.00}, {e2:0.00}, {e3:0.00})");
    var high = GunPose.HeldOffset(Quaternion.Identity, Vector3.Zero, null, GunPose.HoldShift["5200112-Kenshi_Nora.mod"]);
    var low = GunPose.HeldOffset(Quaternion.Identity, Vector3.Zero, null, GunPose.IdleShift["5200112-Kenshi_Nora.mod"]);
    var half = Matrix4x4.Lerp(high, low, 0.5f);
    Check(Vector3.Distance(half.Translation, (high.Translation + low.Translation) / 2) < 1e-5f, "fixes133: half way between the holds is half the shift");

    // Footsteps on the legs' footfalls: the shares passed between two frames, across the loop too, at most two.
    float[] falls = [0.28f, 0.8f];
    Check(Sounds.Passed(falls, 0.2f, 0.3f) == 1 && Sounds.Passed(falls, 0.3f, 0.7f) == 0 && Sounds.Passed(falls, 0.7f, 0.29f) == 2
          && Sounds.Passed(falls, 0.9f, 0.1f) == 0 && Sounds.Passed(falls, 0.28f, 0.28f) == 0 && Sounds.Passed(falls, 0.79f, 0.8f) == 1,
        "fixes133: a footstep sounds when the legs pass a footfall");
    Check(Sounds.Footfalls(null).Count == 0, "fixes133: no data, no footfalls (the old stride stands)");

    // The door gun lets go of the fallen.
    Check(Vertibird.Down(null), "fixes133: a missing target is down");

    // The ground blocks a shot when met nearer than the target by more than the margin.
    var me = Vector3.Zero; var them = new Vector3(0, 0, 300);
    Check(LineOfFire.GroundBlocks(me, them, new Vector3(0, 20, 150)) && !LineOfFire.GroundBlocks(me, them, new Vector3(0, 5, 290))
          && !LineOfFire.GroundBlocks(me, them, new Vector3(0, 5, 400)),
        "fixes133: a ridge half way blocks the shot; the slope at the target's feet and the ground behind it do not");
    Check(LineOfFire.Target() is not null, "fixes133: the game's line of fire (CombatSystem.FireDecision) is there to patch");

    // The beam's hull test is the game's own.
    var hitHull = HarmonyLib.AccessTools.Method(typeof(Meitou.Simulation.Combat.CombatSystem), "HitHull");
    int agree = 0, cases = 0;
    var rng = new Random(133);
    for (int i = 0; i < 2000 && hitHull is not null; i++)
    {
        var from = new Vector3(rng.NextSingle() * 200 - 100, rng.NextSingle() * 30, rng.NextSingle() * 200 - 100);
        var seg = new Vector3(rng.NextSingle() * 400 - 200, rng.NextSingle() * 20 - 10, rng.NextSingle() * 400 - 200);
        var feet = new Vector3(rng.NextSingle() * 100 - 50, 0, rng.NextSingle() * 100 - 50);
        var hh = new Vector3(4 + rng.NextSingle() * 6, 4 + rng.NextSingle() * 6, 4 + rng.NextSingle() * 6);
        object?[] argsHit = [from, seg, feet, hh, 0f];
        bool theirs = (bool)hitHull.Invoke(null, argsHit)!;
        bool ours = LaserFx.HitHull(from, seg, feet, hh, out float t);
        cases++;
        if (theirs == ours && (!ours || MathF.Abs(t - (float)argsHit[4]!) < 1e-6f)) agree++;
    }
    Check(hitHull is not null && agree == cases, $"fixes133: the beam's body test agrees with the game's ({agree} of {cases})");
}

// 1.3.2 investigation: each gun's grip (the vertices below its barrel line, around the trigger) against the right palm in the ready pose.
void ProbeGrips()
{
    string folder = originalFolder!;
    var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton"))));
    int hand = rig.Handle("tag_righthand") ?? -1, palm = rig.Handle("Bip01 R Hand") ?? -1, lpalm = rig.Handle("Bip01 L Hand") ?? -1;
    int f1 = rig.Handle("Bip01 R Finger1") ?? -1, lf1 = rig.Handle("Bip01 L Finger1") ?? -1;
    foreach (var (clip, at) in new[] { (GunPose.ReadyClip, 0f), (GunPose.RelaxedIdleClip, 0f) })
    {
        var sc = rig.Rent();
        sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, clip)!, at, 1) });
        var tag = Matrix4x4.CreateFromQuaternion(GunPose.GripTurn) * Matrix4x4.CreateFromQuaternion(sc.DerivedRotation[hand]) * Matrix4x4.CreateTranslation(sc.DerivedPosition[hand]);
        Matrix4x4.Invert(tag, out var inv);
        string V(Vector3 v) => $"({v.X:0.00} {v.Y:0.00} {v.Z:0.00})";
        Console.WriteLine($"== {clip}: gun up (mesh +X) -> {V(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, tag)))}, forward (mesh +Y) -> {V(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, tag)))}");
        Console.WriteLine($"   in the gun's frame: right palm {V(Vector3.Transform(sc.DerivedPosition[palm], inv))} right finger1 {V(Vector3.Transform(sc.DerivedPosition[f1], inv))} left palm {V(Vector3.Transform(sc.DerivedPosition[lpalm], inv))} left finger1 {V(Vector3.Transform(sc.DerivedPosition[lf1], inv))}");
        rig.Return(sc);
    }
    string? dump = args.FirstOrDefault(a => a.StartsWith("--dump=", StringComparison.Ordinal))?[7..];
    if (dump is not null)
    {
        Directory.CreateDirectory(dump);
        var sc = rig.Rent();
        sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, GunPose.ReadyClip)!, 0, 1) });
        var tag = Matrix4x4.CreateFromQuaternion(GunPose.GripTurn) * Matrix4x4.CreateFromQuaternion(sc.DerivedRotation[hand]) * Matrix4x4.CreateTranslation(sc.DerivedPosition[hand]);
        Matrix4x4.Invert(tag, out var inv);
        var bones = new List<string>();
        for (int h = 0; h < rig.BoneCount; h++)
        {
            string name = rig.ByHandle[h]?.Name ?? "";
            if (!name.Contains(" R ") && !name.Contains(" L ") && !name.Contains("tag_")) continue;
            if (!(name.Contains("Hand") || name.Contains("Finger") || name.Contains("Forearm") || name.Contains("tag_"))) continue;
            var q = Vector3.Transform(sc.DerivedPosition[h], inv);
            int par = rig.Parent[h];
            var pq = par >= 0 ? Vector3.Transform(sc.DerivedPosition[par], inv) : q;
            bones.Add($"{name},{q.X},{q.Y},{q.Z},{pq.X},{pq.Y},{pq.Z}");
        }
        File.WriteAllLines(Path.Combine(dump, "hands.csv"), bones);
        rig.Return(sc);
    }
    foreach (var rel in new[] { "character/meshes/nora/AER9.mesh", "FO4AssaultRifle.mesh", "FO4Minigun.mesh", "FO4GatlingLaser.mesh", "character/meshes/nora/Pistol10mm.mesh" })
    {
        var m = Meitou.Data.Ogre.OgreMeshReader.Read(File.ReadAllBytes(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar))));
        var v = m.TriangleCorners();
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, Path.GetFileNameWithoutExtension(rel) + ".csv"), v.Select(p => $"{p.X},{p.Y},{p.Z}"));
        // Slices along the barrel (mesh Y): the lowest point (min X) in each, to find where the grips hang down.
        float y0 = v.Min(p => p.Y), y1 = v.Max(p => p.Y);
        var line = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            float a = y0 + (y1 - y0) * i / 12, b = y0 + (y1 - y0) * (i + 1) / 12;
            var sl = v.Where(p => p.Y >= a && p.Y < b).ToArray();
            if (sl.Length == 0) continue;
            line.Add($"y {a:0.0}..{b:0.0}: x {sl.Min(p => p.X):0.00}..{sl.Max(p => p.X):0.00}");
        }
        Console.WriteLine($"{rel}: " + string.Join("; ", line));
    }
}

// 1.3.2 investigation: the suits' hands point (pa_melee.phs) as Meitou reads it, against tag_righthand's bind pose and the right hand.
void ProbeHoldPoint()
{
    string folder = originalFolder!;
    var phs = Meitou.Data.Characters.PhysicsAttachmentFile.ReadFile(Path.Combine(folder, "character", "meshes", "pa_modules", "pa_melee.phs"));
    foreach (var a in phs.Actors)
        foreach (var pt in a.Points)
        {
            var (pos, rot) = a.Offset(pt);
            Console.WriteLine($"actor {a.Name} bone {a.Bone} bonePos ({a.BonePosition.X:0.###} {a.BonePosition.Y:0.###} {a.BonePosition.Z:0.###}) boneRot {a.BoneRotation}; point ({pt.Position.X:0.###} {pt.Position.Y:0.###} {pt.Position.Z:0.###}) rot {pt.Rotation} -> bone-local ({pos.X:0.###} {pos.Y:0.###} {pos.Z:0.###}) |{pos.Length():0.###}| rot {rot}");
        }
    var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton"))));
    foreach (var name in new[] { "tag_righthand", "Bip01 R Hand", "Bip01 R Finger0", "Bip01 R Finger1", "Bip01 L Hand", "Bip01 Prop1", "Bip01 Prop2" })
    {
        int h = rig.Handle(name) ?? -1;
        if (h < 0) { Console.WriteLine($"{name}: none"); continue; }
        var b = rig.BindPosition[h]; var r = Quaternion.Inverse(rig.BindRotationInverse[h]);
        Console.WriteLine($"{name} #{h} parent {rig.Parent[h]} bind ({b.X:0.###} {b.Y:0.###} {b.Z:0.###}) rot {r}");
    }
    // In the ready pose: where the hold point lands, the old way (bone turned) and the new way (gun turned about the point), vs the palm.
    int hand = rig.Handle("tag_righthand") ?? -1, palm = rig.Handle("Bip01 R Hand") ?? -1, lpalm = rig.Handle("Bip01 L Hand") ?? -1;
    var hp = phs.Actors.SelectMany(a => a.Points.Select(p => (a, p))).First(x => x.a.Name == "hands");
    var (pp, pr) = hp.a.Offset(hp.p);
    foreach (var clip in new[] { GunPose.ReadyClip, GunPose.RelaxedIdleClip, GunPose.FireSingleClip })
    {
        var layer = rig.Layer(null, clip)!;
        var sc = rig.Rent();
        sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(layer, 0, 1) });
        var oldTag = Matrix4x4.CreateFromQuaternion(pr) * Matrix4x4.CreateTranslation(pp) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(sc.DerivedRotation[hand] * GunPose.GripTurn)) * Matrix4x4.CreateTranslation(sc.DerivedPosition[hand]);
        var newTag = (Matrix4x4.CreateFromQuaternion(pr) * Matrix4x4.CreateFromQuaternion(GunPose.GripTurn) * Matrix4x4.CreateTranslation(pp)) * Matrix4x4.CreateFromQuaternion(sc.DerivedRotation[hand]) * Matrix4x4.CreateTranslation(sc.DerivedPosition[hand]);
        var o = oldTag.Translation; var n = newTag.Translation; var pa = sc.DerivedPosition[palm]; var lp = sc.DerivedPosition[lpalm];
        var fwdO = Vector3.TransformNormal(Vector3.UnitZ, oldTag); var fwdN = Vector3.TransformNormal(Vector3.UnitZ, newTag);
        Console.WriteLine($"{clip}: palm ({pa.X:0.##} {pa.Y:0.##} {pa.Z:0.##}) left palm ({lp.X:0.##} {lp.Y:0.##} {lp.Z:0.##}); old hold ({o.X:0.##} {o.Y:0.##} {o.Z:0.##}) {Vector3.Distance(o, pa):0.##} from palm; new hold ({n.X:0.##} {n.Y:0.##} {n.Z:0.##}) {Vector3.Distance(n, pa):0.##} from palm; rot equal {MathF.Abs(Quaternion.Dot(Quaternion.CreateFromRotationMatrix(oldTag), Quaternion.CreateFromRotationMatrix(newTag))):0.0000}");
        rig.Return(sc);
    }
}

// 1.3.2 investigation: where the gun hand is and how the forearms point in each hold (is the relaxed hold lowered?).
void ProbeHolds()
{
    string folder = originalFolder!;
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
    {
        var rig = new Meitou.Data.Characters.SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", file, file + ".skeleton"))));
        int hand = rig.Handle("tag_righthand") ?? -1, fore = rig.Handle("Bip01 R Forearm") ?? -1, handR = rig.Handle("Bip01 R Hand") ?? -1, pelvis = rig.Handle("Bip01 Pelvis") ?? -1;
        Console.WriteLine($"== {file}: hand {hand} forearm {fore}");
        foreach (var (clip, frac) in new[] { (GunPose.ReadyClip, 0f), (GunPose.RelaxedHoldClip, 0f), (GunPose.RelaxedHoldClip, 0.5f), (GunPose.RelaxedHoldClip, 1f), (GunPose.RelaxedIdleClip, 0f), (GunPose.RelaxedIdleClip, 0.5f) })
        {
            var layer = rig.Layer(null, clip);
            if (layer is null) { Console.WriteLine($"  {clip}: missing"); continue; }
            var sc = rig.Rent();
            sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(layer, frac * (layer.Clip.Length - 0.001f), 1) });
            var hp = sc.DerivedPosition[handR]; var fp = sc.DerivedPosition[fore]; var pp = sc.DerivedPosition[pelvis];
            var dir = Vector3.Normalize(hp - fp);
            float below = MathF.Asin(-dir.Y) * 180 / MathF.PI;
            Console.WriteLine($"  {clip} at {frac:0.0} of {layer.Clip.Length:0.00}s: right hand ({hp.X:0.0} {hp.Y:0.0} {hp.Z:0.0}) above pelvis {hp.Y - pp.Y:0.0}, ahead {hp.Z - pp.Z:0.0}; forearm points {below:0} deg down");
            rig.Return(sc);
        }
    }
}

// 1.3.2 investigation: which of the suits' idle clips are the bare reference pose (every track at its bind turn).
void ProbeRefClips()
{
    string folder = originalFolder!;
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
    {
        var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", file, file + ".skeleton")));
        var refs = new List<string>();
        foreach (var a in skel.Animations)
        {
            float most = 0;
            foreach (var t in a.Tracks)
                foreach (var k in t.KeyFrames)
                    most = MathF.Max(most, 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Normalize(k.Rotation).W))) * 180 / MathF.PI);
            if (most < 2f) refs.Add($"{a.Name} ({a.Length:0.00}s, {a.Tracks.Count} tracks)");
        }
        Console.WriteLine($"== {file}: {refs.Count} of {skel.Animations.Count} clips are the reference pose (every turn under 2 deg): " + string.Join(" | ", refs));
    }
}
// 1.4 (tester reports 2026-12-17): the AER9 0.1 lower and the fusion core 0.05 higher, the English text, the item icons from the original's
// folders, the heavy guns' own clips (decoded from the original's DLL), the spinning barrels, the gatling laser's rate, the X-01's lit eyes, and
// lasers turning the dead to ash.
void CheckFixes14()
{
    Check(Near(SuitLook.CorePose.Translation.Y, 15.67f), $"fixes14: the fusion core sits 0.05 higher than the original's 15.62 ({SuitLook.CorePose.Translation.Y:0.00})");
    Check(GunPose.HoldShift["5200112-Kenshi_Nora.mod"] == new Vector3(-0.7f, 0, 0) && GunPose.IdleShift["5200112-Kenshi_Nora.mod"] == new Vector3(-0.5f, 0, 0),
        "fixes14: the AER9 sits 0.1 lower than 1.3.3 (lifted 0.7 in the hands, 0.5 in the relaxed idle)");
    Check(Translation.Hash("T-45 \u5934\u76D4") == 0xA886A4A7u, "fixes14: the text hash is the table maker's (FNV-1a over UTF-16)");
    Check(FireRate.Interval(2.5f, 0, 1 / 30f) == RangedFormulas.SteadyAim && FireRate.Interval(6.5f, 0, 1 / 30f) is > 0.15f and < 0.16f,
        "fixes14: the gatling laser waits 1/6.5 s between shots, the game's 0.4 s at 2.5 or under");
    {
        // 30 seconds of the aim step at 30 ticks a second: the shots come at the set rate on average.
        float steady = 0, dt = 1 / 30f;
        int shots = 0;
        for (int tick = 0; tick < 900; tick++)
        {
            float before = steady;
            if (steady > 0) { steady -= dt; if (steady > 0) continue; }
            shots++;
            steady = FireRate.Interval(6.5f, before, dt);
        }
        Check(Math.Abs(shots - 6.5 * 30) <= 2, $"fixes14: 30 s at 30 ticks a second fire {shots} shots (6.5 a second: 195)");
    }
    var (a1, s1) = Barrels.Step(0, 0, true, 0.25f, 2.5f);
    var (_, s2) = Barrels.Step(a1, 1, false, 0.8f, 2.5f);
    Check(MathF.Abs(s1 - 0.5f) < 1e-4f && MathF.Abs(a1 - 0.3125f) < 1e-4f && MathF.Abs(s2 - 0.5f) < 1e-4f,
        $"fixes14: the barrels spin up in {Barrels.SpinUp} s and run down in {Barrels.RunDown} s ({s1:0.00}, {a1:0.000} turns, {s2:0.00})");

    if (originalFolder is not { } folder || !Directory.Exists(folder))
    {
        Check(false, $"fixes14: the original's folder was not found ({Original.Why}; give --original=<folder>)");
        return;
    }

    var mod = Meitou.Data.Fcs.FcsReader.ReadFile(Path.Combine(folder, "FO4Commonwealth.mod"));
    var byId = new Dictionary<string, Meitou.Data.Fcs.FcsRecord>(StringComparer.Ordinal);
    foreach (var r in mod.Records) if (r.StringId.Length > 0) byId[r.StringId] = r;

    // The English text: every entry's record holds the Chinese it was made from; no Chinese is left in what a player sees.
    int matched = 0, missing = 0, changed = 0;
    var covered = new HashSet<(string, string)>();
    foreach (var (id, field, of, _) in EnglishText.Table)
    {
        covered.Add((id, field));
        if (!byId.TryGetValue(id, out var r)) { missing++; continue; }
        string now = field.Length == 0 ? r.Name : r.Strings.GetValueOrDefault(field) ?? "";
        if (Translation.Matches(now, of, out _)) matched++;
        else changed++;
    }
    Check(matched == EnglishText.Count && missing == 0 && changed == 0, $"fixes14: {matched} of {EnglishText.Count} English strings match the original's Chinese ({missing} records missing, {changed} changed)");
    static bool Chinese(string text) => text.Any(ch => ch is >= '\u3000' and <= '\u9FFF' or >= '\uFF00' and <= '\uFFEF');
    string[] shown = ["Armour", "Crossbow", "Item", "Race", "Character", "Faction", "NewGameStartoff", "SquadTemplate"];
    var left = new List<string>();
    foreach (var r in mod.Records)
    {
        string type = r.RecordType.ToString();
        bool show = shown.Contains(type) || r.Type is 47 or 50 || type == "DialogueLine";
        if (!show || r.StringId.Length == 0) continue;
        if (type != "DialogueLine" && Chinese(r.Name) && !covered.Contains((r.StringId, ""))) left.Add($"{r.StringId} name");
        foreach (var (key, value) in r.Strings)
            if (Chinese(value) && !covered.Contains((r.StringId, key)) && (type != "DialogueLine" || key == "text0")) left.Add($"{r.StringId} {key}");
    }
    Check(left.Count == 0, $"fixes14: no Chinese left in shown records ({(left.Count == 0 ? "none" : left.Count + ": " + string.Join(", ", left.Take(6)))})");

    // The icons: every record of the original whose icon is a file (not drawn from its mesh) finds it in the original's folder.
    IconFiles.Folder = folder;
    IconFiles.Reset();
    int statics = 0, found = 0;
    var notFound = new List<string>();
    foreach (var r in mod.Records)
    {
        string type = r.RecordType.ToString();
        if (type is not ("Armour" or "Crossbow" or "Item")) continue;
        bool renders = r.Bools.GetValueOrDefault("auto icon image", type is "Item" or "Crossbow");
        string icon = r.Filenames.GetValueOrDefault("icon") ?? "";
        if (renders || icon.Trim().Length == 0) continue;
        statics++;
        if (IconFiles.Locate(icon) is { } file && File.Exists(file)) found++;
        else notFound.Add($"{r.StringId} {icon}");
    }
    Check(statics > 500 && found == statics, $"fixes14: {found} of {statics} item icons found in the original's folder{(notFound.Count == 0 ? "" : ": not " + string.Join(", ", notFound.Take(5)))}");

    // Laser guns: the crossbows whose bolt is the laser pulse.
    var lasers = mod.Records.Where(r => r.RecordType.ToString() == "Crossbow" && LaserFx.IsLaser(r.Filenames.GetValueOrDefault("live ammo"))).Select(r => r.StringId).ToHashSet();
    Check(lasers.SetEquals(["5200112-Kenshi_Nora.mod", "110-FO4HeavyWeapons.mod"]), $"fixes14: the laser guns are the AER9 and the gatling laser ({string.Join(", ", lasers)})");

    // The heavy clips: decoded from the DLL, the rifle's own clip decoded the same way matches the skeleton file's (the whole conversion).
    string dll = Path.Combine(folder, HeavyClips.DllPath);
    var wanted = HeavyClips.Guns.SelectMany(g => HeavyClips.Parts.Select(p => HeavyClips.Clip(g.Gun, p))).Append(GunPose.ReadyClip).ToList();
    string why = "missing";
    var clips = File.Exists(dll) ? HeavyClips.ReadClips(dll, wanted, HeavyClips.Bones.Length, out why) : null;
    Check(clips is { Count: 17 }, $"fixes14: {clips?.Count ?? 0} clips read from {HeavyClips.DllPath} ({(clips is null ? "not read: " + why : string.Join(", ", clips.Take(3).Select(c => $"{c.Name} {c.Count} frames {c.Length:0.00} s")))} ...)");
    if (clips is null) return;
    string actionsPath = Path.Combine(folder, "character", "meshes", "pa_t45_actions", "pa_t45_actions.skeleton");
    var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(actionsPath));
    Check(skel.Bones.Count == 61 && HeavyClips.Bones.Select((n, i) => skel.Bones.FirstOrDefault(b => b.Handle == i)?.Name == n).All(x => x),
        "fixes14: the DLL's bone order is pa_t45_actions.skeleton's handles");
    var rifle = clips.First(c => c.Name == GunPose.ReadyClip) with { Name = "fwecheck_rifle" };
    int added = HeavyClips.Add(skel, [.. clips.Where(c => c.Name != GunPose.ReadyClip), rifle]);
    Check(added == 17, $"fixes14: {added} clips added to the suit skeleton");
    var rig = new Meitou.Data.Characters.SkeletonRig(skel);
    float worst = 0, worstAt = 0;
    foreach (float t in new[] { 0f, 1f, 3.3f, 6f })
    {
        var a = rig.Rent(); var b = rig.Rent();
        a.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, GunPose.ReadyClip)!, t, 1) });
        b.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, "fwecheck_rifle")!, t, 1) });
        for (int h = 0; h < rig.BoneCount; h++)
        {
            float deg = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a.DerivedRotation[h]), Quaternion.Normalize(b.DerivedRotation[h]))), 0, 1)) * 180 / MathF.PI;
            if (deg > worst) (worst, worstAt) = (deg, t);
        }
        rig.Return(a); rig.Return(b);
    }
    Check(worst < 1f, $"fixes14: the rifle's ready clip decoded from the DLL matches the skeleton file's within {worst:0.00} deg (worst at {worstAt} s)");
    foreach (var (gun, _) in HeavyClips.Guns)
    {
        var walk = rig.Layer(null, HeavyClips.Clip(gun, "WPNWalkForwardReady"))?.Clip.Length ?? 0;
        var run = rig.Layer(null, HeavyClips.Clip(gun, "WPNRunForwardRelaxed"))?.Clip.Length ?? 0;
        Check(MathF.Abs(walk - GunPose.MovingLength(HeavyClips.Clip(gun, "WPNWalkForwardReady"))) < 0.02f && MathF.Abs(run - GunPose.MovingLength(HeavyClips.Clip(gun, "WPNRunForwardRelaxed"))) < 0.02f,
            $"fixes14: {gun}: the walk ({walk:0.00} s) and run ({run:0.00} s) last as GunPose expects");

        // The grip: with the quarter turn the gun's barrel points ahead in the gun's ready clip, as in the rifle's.
        var sc = rig.Rent();
        sc.PoseDerived(null, new[] { new Meitou.Data.Characters.ActiveLayer(rig.Layer(null, HeavyClips.Clip(gun, "WPNIdleReady"))!, 0, 1) });
        int hand = rig.Handle("tag_righthand") ?? -1;
        var handTurn = sc.DerivedRotation[hand];
        rig.Return(sc);
        var point = Meitou.Data.Characters.PhysicsAttachmentFile.ReadFile(Path.Combine(folder, "character", "meshes", "pa_modules", "pa_melee.phs"))
            .Actors.First(a => a.Name == "hands");
        var (_, held) = point.Offset(point.Points[0]);
        var gunTurn = Quaternion.Normalize(handTurn * GunPose.GripTurn * held);
        var (ahead, down) = (Vector3.Transform(Vector3.UnitY, gunTurn), Vector3.Transform(Vector3.UnitX, gunTurn));
        Check(ahead.Z > 0.8f && down.Y < -0.7f, $"fixes14: {gun}: in its ready clip the hands point holds the gun barrel ahead ({ahead.X:0.00} {ahead.Y:0.00} {ahead.Z:0.00}), grip down ({down.Y:0.00})");
    }

    // The clip sets.
    HeavyClips.Read = clips;
    HeavyClips.On = true;
    var heavy = GunPose.SetFor("110-FO4HeavyWeapons.mod");
    Check(heavy.Heavy && heavy.Ready == "pa_rifle_GatlingLaser_WPNIdleReady" && GunPose.SetFor("5200112-Kenshi_Nora.mod") == GunPose.Rifle
          && GunPose.SetFor("100-FO4HeavyWeapons.mod").Ready == "pa_rifle_Minigun_WPNIdleReady",
        "fixes14: the gatling laser and the minigun take their own sets, the AER9 the rifle's");
    var still = GunPose.RelaxedState(true, true, 0, 0, double.NegativeInfinity, 10, null, heavy);
    var lowering = GunPose.RelaxedState(true, true, 9.5, 0, 9.5, 10, null, heavy);
    var walking = GunPose.RelaxedState(true, false, 0, 0, double.NegativeInfinity, 10, GunPose.MovingClip(false, [("walk lower", 0.9f)], null, heavy), heavy);
    Check(still is { Clip: "pa_rifle_GatlingLaser_WPNIdleReady_to_Relaxed", Loop: false, WholeBody: true } && lowering.Clip == still.Clip && lowering.Start == 9.5
          && walking is { Clip: "pa_rifle_GatlingLaser_WPNWalkForwardRelaxed", Synced: true, WholeBody: true },
        $"fixes14: out of combat a gatling laser is lowered and held lowered ({still.Clip}), and carried walking ({walking.Clip})");
    HeavyClips.On = false;
    HeavyClips.Read = null;

    // The rotors: receiver and rotor (moved by its offset) together are the whole gun's box.
    foreach (var g in Barrels.Guns)
    {
        var whole = MeshBounds(Path.Combine(folder, g.Whole));
        var receiver = MeshBounds(Path.Combine(folder, g.Receiver));
        var rotor = MeshBounds(Path.Combine(folder, g.Rotor));
        bool ok = whole is { } w && receiver is { } rc && rotor is { } ro
                  && Vector3.Distance(Vector3.Min(rc.Min, ro.Min + g.Offset), w.Min) < 0.01f && Vector3.Distance(Vector3.Max(rc.Max, ro.Max + g.Offset), w.Max) < 0.01f
                  && MathF.Abs(ro.Min.X + ro.Max.X) < 0.01f && MathF.Abs(ro.Min.Z + ro.Max.Z) < 0.01f;
        Check(ok, $"fixes14: {g.Whole}: receiver and rotor at its offset make the whole gun, the rotor turning about its own y");
    }

    // The X-01's eyes: on the helmet, one each side, looking out ahead.
    var helmet = MeshBounds(Path.Combine(folder, "character", "meshes", "pa_modules", "pa_x01_Helmet.mesh"));
    var eyes = LensTracker.Eyes["X-01"];
    Check(helmet is { } hb && eyes.Length == 2 && eyes.All(e => e.Centre.X > hb.Min.X && e.Centre.X < hb.Max.X && e.Centre.Y > hb.Min.Y && e.Centre.Y < hb.Max.Y && e.Facing.Z > 0.3f)
          && eyes[0].Centre.X * eyes[1].Centre.X < 0 && LensTracker.Helmets.Values.Any(h => h.Name == "X-01"),
        "fixes14: the X-01's two lit eyes sit on its helmet, one each side, looking out ahead");
}


// 1.3.2 investigation: the clips the game itself plays on a suit while it shoots (aimshoot, shoot and the rest), the hip bone's travel in
// each, and where Bip01 hangs (only a root bone's position is taken from a pose modifier; every other bone keeps the game's own travel).
void ProbeShootClips()
{
    string folder = originalFolder!;
    foreach (string file in new[] { "pa_t45_actions", "pa_t45_drive" })
    {
        var skel = Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(folder, "character", "meshes", file, file + ".skeleton")));
        Console.WriteLine($"== {file}: {skel.Animations.Count} clips, roots: " + string.Join(", ", skel.Bones.Where(b => b.Parent is null).Select(b => b.Name + "#" + b.Handle)));
        foreach (var name in new[] { "Bip01", "Bip01 Pelvis", "Bip01 Spine" })
            if (skel.Bones.FirstOrDefault(b => b.Name == name) is { } bb) Console.WriteLine($"  {name}#{bb.Handle} parent {(bb.Parent is { } ph ? skel.Bones.First(x => x.Handle == ph).Name : "none")}");
        var hip = skel.Bones.FirstOrDefault(b => b.Name == "Bip01");
        foreach (var a in skel.Animations.Where(a => !a.Name.StartsWith("pa_rifle", StringComparison.Ordinal) && !a.Name.StartsWith("t45_", StringComparison.Ordinal)))
        {
            var t = hip is null ? null : a.Tracks.FirstOrDefault(x => x.Bone == hip.Handle && x.KeyFrames.Count > 0);
            if (t is null) { Console.WriteLine($"  {a.Name} ({a.Length:0.00}s): no hip track"); continue; }
            var k0 = t.KeyFrames[0];
            float dp = t.KeyFrames.Max(k => Vector3.Distance(k.Translation, k0.Translation));
            float dr = t.KeyFrames.Max(k => 2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(k.Rotation), Quaternion.Normalize(k0.Rotation)))))) * 180 / MathF.PI;
            Console.WriteLine($"  {a.Name} ({a.Length:0.00}s): hip move {dp:0.00} turn {dr:0.0}deg at0 ({k0.Translation.X:0.00} {k0.Translation.Y:0.00} {k0.Translation.Z:0.00})");
        }
        foreach (var a in skel.Animations.Where(a => a.Name is "aimshoot" or "shoot"))
        {
            var t = a.Tracks.FirstOrDefault(x => x.Bone == hip!.Handle && x.KeyFrames.Count > 0);
            if (t is null) continue;
            Console.WriteLine($"  -- {a.Name} hip keys: " + string.Join(" ", t.KeyFrames.Where((_, i) => i % Math.Max(1, t.KeyFrames.Count / 16) == 0)
                .Select(k => $"[{k.Time:0.00}s ({k.Translation.X:0.0} {k.Translation.Y:0.0} {k.Translation.Z:0.0})]")));
        }
    }
}

sealed class FakeGround(Func<float, float, float> height, Func<float, float, bool> walkable, Func<float, float, bool> awaits) : Meitou.Simulation.IWalkability
{
    public float GroundHeight(float x, float z) => height(x, z);

    public bool IsWalkable(float x, float z) => walkable(x, z) && height(x, z) > 100;

    public Meitou.Simulation.PathResult FindPath(Vector3 from, Vector3 to) => throw new NotSupportedException();

    public bool AwaitsMesh(float x, float z) => awaits(x, z);
}
