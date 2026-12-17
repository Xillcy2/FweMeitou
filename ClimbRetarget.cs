using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// 1.3.1: pilots of Kenshi's own races (Greenlander, Scorchlander, Shek, Hiver, Skeleton, Fishman...) are seen climbing into and out of a suit
/// too. The original's climb clips (<c>t45_runtime_driver_enter</c> / <c>_exit</c>) are only in the Fallout races' animation file
/// (NoraLocomotion.skeleton, read from the original's folder); its rig carries Kenshi's own Bip01 bones beside Fallout 4's, and the clip moves
/// them, so the motion is carried over to the pilot's own rig by bone name. Display only, a pose modifier; the simulation holds the pilot at the
/// suit's place while the clip plays (Piloting.Climb), as for the Fallout races.
/// </summary>
/// <remarks>
/// The two rigs' bones have other axes (about 90 degrees apart) and Nora's arms rest in an A-pose where Kenshi's hang down, so local rotations
/// cannot be copied. Each bone instead gets the clip's turn from rest in model space, after its own rest direction (towards its child) is first
/// swung onto Nora's: target = clip * NoraRest^-1 * Swing(targetDir -> noraDir) * targetRest. The hips (Bip01) also take the clip's place,
/// which carries the pilot from behind the suit into it and back out.
/// </remarks>
internal sealed class ClimbRetarget : IPoseModifier
{
    /// <summary>
    /// The pilots climbing with a carried-over clip now: the clip, its start tick, the tick last seen and the real time then (set by the
    /// simulation's serial step, replaced whole).
    /// </summary>
    internal static volatile IReadOnlyDictionary<CharacterId, (string Clip, long Start, long Tick, double At)> Active =
        new Dictionary<CharacterId, (string, long, long, double)>();

    internal const string EnterAnim = "t45_runtime_driver_enter", ExitAnim = "t45_runtime_driver_exit";

    /// <summary>
    /// The bones carried over, each with the child its rest direction is measured to (null: keeps its parent's swing).
    /// </summary>
    internal static readonly (string Bone, string? Child)[] Bones =
    [
        ("Bip01", null), ("Bip01 Pelvis", null),
        ("Bip01 Spine", "Bip01 Spine1"), ("Bip01 Spine1", "Bip01 Spine2"), ("Bip01 Spine2", "Bip01 Neck"), ("Bip01 Neck", "Bip01 Head"), ("Bip01 Head", null),
        ("Bip01 L Thigh", "Bip01 L Calf"), ("Bip01 L Calf", "Bip01 L Foot"), ("Bip01 L Foot", "Bip01 L Toe0"), ("Bip01 L Toe0", null),
        ("Bip01 R Thigh", "Bip01 R Calf"), ("Bip01 R Calf", "Bip01 R Foot"), ("Bip01 R Foot", "Bip01 R Toe0"), ("Bip01 R Toe0", null),
        ("Bip01 L Clavicle", "Bip01 L UpperArm"), ("Bip01 L UpperArm", "Bip01 L Forearm"), ("Bip01 L Forearm", "Bip01 L Hand"), ("Bip01 L Hand", null),
        ("Bip01 R Clavicle", "Bip01 R UpperArm"), ("Bip01 R UpperArm", "Bip01 R Forearm"), ("Bip01 R Forearm", "Bip01 R Hand"), ("Bip01 R Hand", null),
    ];

    const int TicksPerSecond = 30;

    internal static long Posed;
    internal static string Note = "not loaded";

    static SkeletonRig? s_donor;
    static bool s_tried;
    static readonly object s_lock = new();

    /// <summary>
    /// Per target rig: for each carried bone (by <see cref="Bones"/> index) its handle in the target and the donor and its rest swing; null when
    /// the rig lacks the hips or the legs (nothing is posed then).
    /// </summary>
    sealed record Map(int[] Target, int[] Donor, Quaternion[] Swing, int Hips, int DonorHips);

    static readonly ConditionalWeakTable<SkeletonRig, Map?> s_maps = new();

    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>
    /// The rig of the original's Fallout races' animation file, or null (its folder or file missing).
    /// </summary>
    internal static SkeletonRig? Donor(string? folder = null)
    {
        if (s_tried) return s_donor;
        lock (s_lock)
        {
            if (s_tried) return s_donor;
            try
            {
                folder ??= Original.Folder;
                string? path = folder is null ? null : Path.Combine(folder, "character", "meshes", "nora", "NoraLocomotion.skeleton");
                if (path is null || !File.Exists(path)) Note = "the original's NoraLocomotion.skeleton not found";
                else
                {
                    var rig = new SkeletonRig(Meitou.Data.Ogre.OgreSkeletonReader.Read(File.ReadAllBytes(path)));
                    if (rig.Layer(null!, EnterAnim) is null || rig.Layer(null!, ExitAnim) is null) Note = "climb clips not in NoraLocomotion.skeleton";
                    else { s_donor = rig; Note = "on"; }
                }
            }
            catch (Exception e) { Note = $"failed: {e.GetType().Name}"; }
            s_tried = true;
            return s_donor;
        }
    }

    /// <summary>
    /// Whether a rig can take the carried-over climb (it has Kenshi's Bip01 hips, spine and legs).
    /// </summary>
    internal static bool Fits(SkeletonRig rig) => Donor() is { } donor && MapOf(rig, donor) is not null;

    static Map? MapOf(SkeletonRig rig, SkeletonRig donor) => s_maps.GetValue(rig, r => Build(r, donor));

    static Map? Build(SkeletonRig rig, SkeletonRig donor)
    {
        int n = Bones.Length;
        var target = new int[n]; var source = new int[n]; var swing = new Quaternion[n];
        for (int i = 0; i < n; i++)
        {
            target[i] = rig.Handle(Bones[i].Bone) ?? -1;
            source[i] = donor.Handle(Bones[i].Bone) ?? -1;
            if (target[i] < 0 || source[i] < 0) { target[i] = source[i] = -1; }
        }
        // Hips, spine and both thighs are needed; anything else missing is left to the game's pose.
        foreach (string need in new[] { "Bip01", "Bip01 Spine", "Bip01 L Thigh", "Bip01 R Thigh" })
            if (target[Array.FindIndex(Bones, b => b.Bone == need)] < 0) return null;

        for (int i = 0; i < n; i++)
        {
            swing[i] = Quaternion.Identity;
            if (target[i] < 0) continue;
            if (Bones[i].Child is { } child && Array.FindIndex(Bones, b => b.Bone == child) is int c and >= 0 && target[c] >= 0)
            {
                var dt = rig.BindPosition[target[c]] - rig.BindPosition[target[i]];
                var dd = donor.BindPosition[source[c]] - donor.BindPosition[source[i]];
                if (dt.LengthSquared() > 1e-6f && dd.LengthSquared() > 1e-6f) swing[i] = Between(Vector3.Normalize(dt), Vector3.Normalize(dd));
            }
            else if (i > 0 && FindParent(i) is int p and >= 0) swing[i] = swing[p];
        }
        int hips = Array.FindIndex(Bones, b => b.Bone == "Bip01");
        return new Map(target, source, swing, target[hips], source[hips]);
    }

    /// <summary>
    /// The carried bone listed before <paramref name="i"/> that has it as its child (its parent in the chain), or -1.
    /// </summary>
    static int FindParent(int i)
    {
        for (int k = 0; k < Bones.Length; k++)
            if (Bones[k].Child == Bones[i].Bone) return k;
        return -1;
    }

    /// <summary>
    /// The shortest turn taking direction <paramref name="from"/> onto <paramref name="to"/> (both unit length).
    /// </summary>
    internal static Quaternion Between(Vector3 from, Vector3 to)
    {
        float d = Vector3.Dot(from, to);
        if (d > 0.99999f) return Quaternion.Identity;
        if (d < -0.99999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    public bool NeedsRepose(long characterKey) => Active.Count > 0 && GunPose.IdOf(characterKey) is { } id && Active.ContainsKey(id);

    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        var active = Active;
        if (current is not null || context.IsPortrait || active.Count == 0 || GunPose.IdOf(context.CharacterKey) is not { } id
            || !active.TryGetValue(id, out var climb) || Donor() is not { } donor)
            return current;

        var rig = context.Rig;
        // A rig the clip cannot be carried to (a robot spider): the pilot goes in out of sight, as before 1.3.1.
        if (MapOf(rig, donor) is not { } map) return PilotHider.HiddenPose(rig);
        if (donor.Layer(null!, climb.Clip) is not { } layer) return current;

        return Pose(rig, donor, map, layer, ClipTime(climb, layer.Clip.Length));
    }

    /// <summary>
    /// The clip's time now: ticks since its start, carried on by real time between ticks (at most three ticks).
    /// </summary>
    static float ClipTime((string Clip, long Start, long Tick, double At) c, float length)
    {
        double t = (c.Tick - c.Start) / (double)TicksPerSecond + Math.Clamp(Now - c.At, 0, 3.0 / TicksPerSecond);
        return (float)Math.Clamp(t, 0, Math.Max(0.001, length - 0.001));
    }

    [ThreadStatic] static ActiveLayer[]? t_one;

    internal static BonePose Pose(SkeletonRig rig, SkeletonRig donor, LayerDef layer, float time) =>
        MapOf(rig, donor) is { } map ? Pose(rig, donor, map, layer, time) : PilotHider.HiddenPose(rig);

    static BonePose Pose(SkeletonRig rig, SkeletonRig donor, Map map, LayerDef layer, float time)
    {
        var one = t_one ??= new ActiveLayer[1];
        one[0] = new ActiveLayer(layer, time, 1);
        var scratch = donor.Rent();
        try
        {
            scratch.PoseDerived(null, one);
            var pose = new BonePose(rig.BoneCount) { Weight = 1 };
            for (int i = 0; i < map.Target.Length; i++)
            {
                int h = map.Target[i], d = map.Donor[i];
                if (h < 0) continue;
                var turn = scratch.DerivedRotation[d] * donor.BindRotationInverse[d];
                var rest = Quaternion.Inverse(rig.BindRotationInverse[h]);
                pose.Set[h] = true;
                pose.Rotation[h] = Quaternion.Normalize(turn * map.Swing[i] * rest);
            }

            // The hips take the clip's place (its move from behind the suit into it), from the pilot's own rest height.
            var moved = scratch.DerivedPosition[map.DonorHips] - donor.BindPosition[map.DonorHips];
            var at = rig.BindPosition[map.Hips] + moved;
            // Kenshi's rig has the hips as a root; where they hang under another root, that root is moved instead.
            int root = map.Hips;
            while (root >= 0 && rig.Parent[root] >= 0) root = rig.Parent[root];
            if (root == map.Hips) pose.Position[map.Hips] = at;
            else
            {
                pose.Set[root] = true;
                pose.Rotation[root] = Quaternion.Inverse(rig.BindRotationInverse[root]);
                pose.Position[root] = rig.BindPosition[root] + moved;
            }

            Interlocked.Increment(ref Posed);
            return pose;
        }
        finally
        {
            one[0] = default;
            donor.Return(scratch);
        }
    }

    internal static string Status() => $"climb carried over: {Note}, {Active.Count} now, {Posed} poses given";
}
