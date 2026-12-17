using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// 1.4: lasers turn the dead to ash (tester report 2026-12-17: "an enemy, when hit by a laser weapon projectile, dissolves into ash and smoke
/// with a bright red flare"), as Fallout 4's laser kills do. The simulation (<see cref="FweMeitouSystem"/>, a hit observer) marks a character
/// killed by a laser (any CROSSBOW whose bolt is the original's laser pulse: the AER9 and the gatling laser): dead from the bolt's hit, or, since
/// Kenshi knocks a fighter out long before it kills and shooters leave the downed alone, dead of its wounds while still down from a laser bolt
/// that was the last blow it took (bled out, or finished by a cause that is no blow). It keeps the mark in the save (by lasting id) and
/// publishes the marked with the tick they died. Everything else is display only and costs nothing while no one is
/// ashed: at the kill a bright red flare (a big red lamp, fading), sparks, embers and smoke, and the body glowing red-hot; over
/// <see cref="Burn"/> seconds the body sinks into the ground in the smoke while a heap of ash grows where it lies; then the body is no longer
/// drawn and the heap stays. The body itself is kept: its gear stays on it, and the heap is clicked to loot it (picking falls back to the body's
/// place when its mesh is not hit). A body carried off is not drawn and leaves no heap. Off (the setting): no new marks, and marked bodies are
/// drawn as usual.
/// </summary>
internal static class LaserAsh
{
    /// <summary>
    /// The guns whose shots ash the dead (CROSSBOW records whose <c>live ammo</c> is the laser pulse; found in Initialize).
    /// </summary>
    internal static IReadOnlySet<string> LaserGuns = new HashSet<string>();

    /// <summary>
    /// The ashed characters and the tick each died (published by the simulation after each step; replaced whole).
    /// </summary>
    internal static volatile IReadOnlyDictionary<CharacterId, long> Ashed = new Dictionary<CharacterId, long>();

    /// <summary>
    /// Seconds from the kill to ash, how deep the body sinks in that time (units), and how long the smoke goes on after.
    /// </summary>
    internal const double Burn = 1.4, SmokeAfter = 4;

    internal const float Sink = 4.5f;

    /// <summary>
    /// A burnt body is posed again every frame until this share of the burn (about 2 seconds past it), so its hidden pose is drawn even when
    /// its ragdoll has come to rest.
    /// </summary>
    internal const float ReposeShare = 2.5f;

    /// <summary>
    /// One mesh of the heap: a base-game mesh drawn without its terrain texture (plain matte, as ash is), its scale, its place on the heap (the
    /// body's frame) and its colour.
    /// </summary>
    internal readonly record struct Layer(string Mesh, Vector3 Scale, Vector3 At, Vector3 Tint);

    /// <summary>
    /// The heap: a low gravel mound (data/newland/Assets/Rocks/Gravel-Pile02.mesh, a map feature 876 units across, textured by the ground
    /// under it) made about 8 by 7 units and 1 high, ash grey, with a scatter of darker stones on it (Mesa_Zone_ScreeStones01.mesh) as cinders.
    /// </summary>
    internal static readonly Layer[] Heap =
    [
        new("Gravel-Pile02.mesh", new(0.0095f, 0.009f, 0.008f), Vector3.Zero, new(0.2f, 0.195f, 0.19f)),
        new("Mesa_Zone_ScreeStones01.mesh", new(0.012f, 0.012f, 0.011f), new(0, 0.25f, 0), new(0.09f, 0.085f, 0.08f)),
    ];

    internal static readonly Vector3 Ash = new(0.2f, 0.195f, 0.19f);

    static readonly Vector3 Red = new(1f, 0.2f, 0.12f), Ember = new(2.2f, 0.6f, 0.15f);

    static int s_world = -1;

    /// <summary>
    /// The ashings whose flare was thrown this session (a kill seen again after a load is not lit again).
    /// </summary>
    static readonly HashSet<CharacterId> s_lit = [];

    /// <summary>
    /// For the pose workers: each ashed character's share of the burn (0 at the kill, 1 burnt; up to <see cref="ReposeShare"/>, after which the
    /// body is left in the last pose drawn, hidden), set by <see cref="Frame"/>.
    /// </summary>
    static volatile IReadOnlyDictionary<CharacterId, float> s_burnt = new Dictionary<CharacterId, float>();

    static readonly List<ModMesh> s_one = [default];
    static readonly List<WorldLight> s_lamps = [];

    /// <summary>
    /// Ashings shown, heaps drawn now, bodies hidden by the pose (the status line).
    /// </summary>
    internal static long Flares, Hidden;
    static int s_heaps;

    internal static void Register(ModContext c) => c.AddPoseModifier(new Pose());

    /// <summary>
    /// Once a frame on the host's thread: the flares of new ashings, the burn's share of each, and the heaps.
    /// </summary>
    internal static void Frame(ModFrame frame, ModContext c)
    {
        var ashed = Ashed;
        if (frame.WorldNumber != s_world)
        {
            s_world = frame.WorldNumber;
            s_lit.Clear();
        }

        if (ashed.Count == 0 || !Options.Current.Enabled || !Options.Current.LaserAsh)
        {
            if (s_burnt.Count > 0) s_burnt = new Dictionary<CharacterId, float>();
            s_heaps = 0;
            return;
        }

        double now = (frame.Snapshot.Tick + Math.Clamp(frame.Alpha, 0, 1)) * GunPose.TickSeconds;
        var burnt = new Dictionary<CharacterId, float>(ashed.Count);
        s_lamps.Clear();
        int heaps = 0;
        foreach (var ch in frame.Snapshot.Characters)
        {
            if (!ashed.TryGetValue(ch.Id, out long tick)) continue;
            double age = now - tick * GunPose.TickSeconds;
            float share = (float)Math.Clamp(age / Burn, 0, 1);
            burnt[ch.Id] = (float)Math.Clamp(age / Burn, 0, ReposeShare);
            var at = ch.Position;
            var body = at + new Vector3(0, 2.5f, 0);

            // The kill: flare, sparks, embers and smoke, the body red-hot (once; not for an ashing long past, as after a load).
            if (age < Burn && s_lit.Add(ch.Id))
            {
                Fx.Play(c, Fx.Sparks, EffectAnchor.At(body).Scaled(2.2f), 0.6f, new Vector3(2.4f, 0.3f, 0.15f));
                Fx.Play(c, Fx.Fire, EffectAnchor.At(body).Scaled(1.6f), (float)Burn, Ember);
                Fx.Play(c, Fx.Smoke, EffectAnchor.At(body).Scaled(3.5f).Lit(), (float)(Burn + SmokeAfter), new Vector3(0.35f, 0.33f, 0.32f));
                Fx.Play(c, Fx.Dust, EffectAnchor.At(at).Scaled(1.4f), (float)Burn, Ash * 2.5f);
                c.Glow(GlowTarget.Character(ch.Id), Ember, (float)Burn, 3f);
                Flares++;
            }

            // The flare: a big red light at the body, fading over the first half second, and a softer glow while it burns.
            if (age < Burn)
            {
                float flare = (float)Math.Clamp(1 - age / 0.5, 0, 1);
                float glow = 1 - share;
                if (s_lamps.Count < 8)
                    s_lamps.Add(new WorldLight(body + new Vector3(0, 3, 0), Red, 9f * flare + 2.5f * glow, 320 * flare + 90, WorldLightType.Point, -Vector3.UnitY,
                        0, 0, 1, WorldLightEffect.None, WorldLightRule.WhenBuildingOn, false, 0, "fwe-ash", "", $"fwe-ash/{ch.Id.Slot}.{ch.Id.Generation}"));
            }

            // The heap grows over the second half of the burn; none for a body carried off.
            if (share > 0.4f && ch.CarriedBy.IsNone)
            {
                float grow = Math.Clamp((share - 0.4f) / 0.6f, 0.05f, 1);
                DrawHeap(c, $"ash/{ch.Id.Slot}.{ch.Id.Generation}", at, ch.Yaw, grow, Heap);
                heaps++;
            }
        }

        s_burnt = burnt;
        s_heaps = heaps;
        if (s_lamps.Count > 0) c.Meshes.Lamps(s_lamps);
    }

    /// <summary>
    /// The heap at <paramref name="at"/> turned as the body (<paramref name="yaw"/>), <paramref name="grow"/> of its full size (its height grows,
    /// its width from 60 %): one key per layer.
    /// </summary>
    static void DrawHeap(ModContext c, string key, Vector3 at, float yaw, float grow, Layer[] layers)
    {
        var frame = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
        float wide = 0.6f + 0.4f * grow;
        var size = new Vector3(wide, grow, wide);
        for (int k = 0; k < layers.Length; k++)
        {
            var layer = layers[k];
            s_one[0] = new ModMesh(layer.Mesh, Matrix4x4.CreateScale(layer.Scale * size) * Matrix4x4.CreateTranslation(layer.At * size) * frame);
            c.Meshes.Draw(k == 0 ? key : $"{key}/{k}", s_one, layer.Tint);
        }
    }

    internal static string Status() => $"laser ash {(Options.Current.LaserAsh ? "on" : "off")}: {Ashed.Count} ashed in this world, {Flares} flares shown, {s_heaps} heaps drawn now, {Hidden} body poses hidden; {LaserGuns.Count} laser guns";

    /// <summary>
    /// The burning body sinks (its root bones lowered with the burn, under the pose the game gives it, its ragdoll's) and, burnt, is no longer
    /// drawn (its roots far under the ground, as a hidden pilot's).
    /// </summary>
    sealed class Pose : IPoseModifier
    {
        /// <summary>
        /// After the ragdolls and the port's other poses.
        /// </summary>
        public int Priority => 100;

        public bool NeedsRepose(long characterKey)
        {
            var burnt = s_burnt;
            return burnt.Count > 0 && GunPose.IdOf(characterKey) is { } id && burnt.TryGetValue(id, out float share) && share < ReposeShare;
        }

        public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
        {
            var burnt = s_burnt;
            if (burnt.Count == 0 || context.IsPortrait || GunPose.IdOf(context.CharacterKey) is not { } id || !burnt.TryGetValue(id, out float share))
                return current;
            if (share >= 1)
            {
                Interlocked.Increment(ref Hidden);
                return s_hidden.GetValue(context.Rig, PilotHider.HiddenPose);
            }

            if (current is null || share <= 0) return current;
            var rig = context.Rig;
            var pose = new BonePose(rig.BoneCount) { Weight = current.Weight };
            Array.Copy(current.Set, pose.Set, Math.Min(current.Set.Length, pose.Set.Length));
            Array.Copy(current.Rotation, pose.Rotation, Math.Min(current.Rotation.Length, pose.Rotation.Length));
            Array.Copy(current.Position, pose.Position, Math.Min(current.Position.Length, pose.Position.Length));
            var down = new Vector3(0, Sink * share * share, 0);
            for (int h = 0; h < rig.BoneCount && h < rig.Parent.Length; h++)
                if (rig.Parent[h] < 0 && pose.Set[h]) pose.Position[h] -= down;
            return pose;
        }
    }

    static readonly ConditionalWeakTable<SkeletonRig, BonePose> s_hidden = new();

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // The simulation's half (tick thread, called by FweMeitouSystem)
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether a resolved hit is a laser bolt's on a living victim (the shooter's crossbow one of <see cref="LaserGuns"/>).
    /// </summary>
    internal static bool LaserHit(World world, in Meitou.Simulation.Combat.CombatHit hit)
    {
        if (hit.Source != Meitou.Simulation.Combat.CombatHitSource.Projectile || !hit.VictimWasAlive || hit.Victim.IsNone || hit.Attacker.IsNone) return false;
        var table = world.Characters;
        return table.TryResolveNext(hit.Attacker, out int shooter) && table.Cold(shooter)?.Fighter?.Crossbow?.Data.StringId is { } gun && LaserGuns.Contains(gun);
    }

    /// <summary>
    /// Whether <paramref name="id"/> is dead now.
    /// </summary>
    internal static bool Dead(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { Medical: { Dead: true } };

    /// <summary>
    /// Whether <paramref name="id"/> is dead of its wounds (a vital part destroyed or bled out: not starved, butchered or eaten).
    /// </summary>
    internal static bool DeadOfWounds(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot)
        && world.Characters.Cold(slot) is { Medical: { Dead: true, Cause: Meitou.Simulation.Bodies.DeathCause.VitalPart or Meitou.Simulation.Bodies.DeathCause.BloodLoss } };

    /// <summary>
    /// Whether <paramref name="id"/> is down (knocked out or playing dead) and alive.
    /// </summary>
    internal static bool Down(World world, CharacterId id) =>
        world.Characters.TryResolveNext(id, out int slot) && world.Characters.Cold(slot) is { Medical: { Unconscious: true, Dead: false } };

    /// <summary>
    /// A laser hit counts as the kill when the victim is dead within this many ticks of it (the hit itself, or the medical step after it).
    /// </summary>
    internal const int KillTicks = 15;

    /// <summary>
    /// How long a victim down from a laser bolt (no other blow since) is watched for dying of its wounds: 10 minutes of game time at 1x.
    /// </summary>
    internal const int WoundTicks = 18_000;
}
