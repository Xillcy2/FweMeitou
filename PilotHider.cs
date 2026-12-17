using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// Keeps a pilot inside its suit out of sight (1.2): while hidden, the pilot's skeleton is posed with its root bone far under its feet, so its
/// body and everything held by its bones (a gun on the back, a hat) are drawn underground wherever the pilot is. Display only, a pose modifier
/// (Meitou 0.33 <c>ResolveBonePose</c>); the simulation never sees it.
/// </summary>
/// <remarks>
/// Why: Meitou has no way to hide a character (engine request 1), so up to 1.1 a hidden pilot was held 30 units under its suit (body separation
/// ignores bodies 20 or more units apart in height, so there it does not push the suit) and drawn upside down. Over a building's upper floor
/// 30 units under is the room below, where the pilot was seen (tester report 2026-12-16: "riders visible" on a second floor); aboard the
/// Vertibird the pilot was held at the suit's own place, upright, and showed through the armour. The pilot's portrait is drawn as usual.
/// </remarks>
internal sealed class PilotHider : IPoseModifier
{
    /// <summary>
    /// The pilots drawn hidden now (set by the simulation's serial step, replaced whole; read on the host thread and the pose workers).
    /// </summary>
    internal static volatile IReadOnlySet<CharacterId> Hidden = new HashSet<CharacterId>();

    /// <summary>
    /// How far under its feet a hidden pilot's skeleton is drawn (model units: 500 m).
    /// </summary>
    internal const float Depth = 5000;

    /// <summary>
    /// Poses given (the status line).
    /// </summary>
    internal static long Posed;

    /// <summary>
    /// Each rig's root bones (no parent), by rig.
    /// </summary>
    static readonly ConditionalWeakTable<SkeletonRig, int[]> s_roots = new();

    /// <summary>
    /// The hidden pose of each rig (its roots set far down; never changed once made, so the pose workers share it).
    /// </summary>
    static readonly ConditionalWeakTable<SkeletonRig, BonePose> s_poses = new();

    public bool NeedsRepose(long characterKey) => Hidden.Count > 0 && GunPose.IdOf(characterKey) is { } id && Hidden.Contains(id);

    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        var hidden = Hidden;
        if (hidden.Count == 0 || context.IsPortrait || current is not null || GunPose.IdOf(context.CharacterKey) is not { } id || !hidden.Contains(id))
            return current;

        Interlocked.Increment(ref Posed);
        return s_poses.GetValue(context.Rig, HiddenPose);
    }

    /// <summary>
    /// A pose of <paramref name="rig"/> whose root bones stand <see cref="Depth"/> under the model's feet, upright; the rest keep their animated
    /// offsets from them.
    /// </summary>
    internal static BonePose HiddenPose(SkeletonRig rig)
    {
        var pose = new BonePose(rig.BoneCount) { Weight = 1 };
        foreach (int h in s_roots.GetValue(rig, Roots))
        {
            pose.Set[h] = true;
            pose.Rotation[h] = Quaternion.Inverse(rig.BindRotationInverse[h]);
            pose.Position[h] = rig.BindPosition[h] - new Vector3(0, Depth, 0);
        }

        return pose;
    }

    static int[] Roots(SkeletonRig rig)
    {
        var roots = new List<int>();
        for (int h = 0; h < rig.BoneCount && h < rig.Parent.Length; h++)
            if (rig.Parent[h] < 0 && rig.ByHandle[h] is not null) roots.Add(h);
        return [.. roots];
    }
}
