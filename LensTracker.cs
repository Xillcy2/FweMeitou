using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// Where each lit headlamp's lens is (1.1): read from the suit's posed head bone after the skinning (a pose modifier's palette step), so the
/// lamp, its glow and its beam follow the helmet as the suit moves. Display only. <see cref="PilotingUi.Frame"/> says which suits it wants
/// (<see cref="Wanted"/>) and reads <see cref="Lenses"/>; the palette step runs on the pose workers.
/// </summary>
internal sealed class LensTracker : IPoseModifier
{
    /// <summary>
    /// The suits whose lamp is on (set once a frame by the host's thread, replaced whole).
    /// </summary>
    internal static volatile IReadOnlySet<CharacterId> Wanted = new HashSet<CharacterId>();

    /// <summary>
    /// Each wanted suit's lens: world position, the way it shines, and when it was read (seconds on <see cref="Now"/>).
    /// </summary>
    internal static readonly ConcurrentDictionary<CharacterId, (Vector3 At, Vector3 Way, double When)> Lenses = new();

    /// <summary>
    /// The lens in the frame's binding pose, from the head bone's binding place (model space, units; the frame faces +z): above the visor at the
    /// helmet's front.
    /// </summary>
    internal static Vector3 LensFromHead = new(0, 1.35f, 1.55f);

    /// <summary>
    /// The way the lamp shines in the binding pose: ahead and a little down.
    /// </summary>
    static readonly Vector3 Ahead = Vector3.Normalize(new Vector3(0, -0.22f, 1));

    static readonly ConditionalWeakTable<SkeletonRig, StrongBox<int>> s_head = new();

    internal static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
    {
        var wanted = Wanted;
        if (wanted.Count == 0 || context.IsPortrait || GunPose.IdOf(context.CharacterKey) is not { } id || !wanted.Contains(id)) return;

        var rig = context.Rig;
        int head = s_head.GetValue(rig, r => new StrongBox<int>(r.Handle("Bip01 Head") ?? -1)).Value;
        if (head < 0 || head >= palette.Length || head >= rig.BindPosition.Length) return;

        // The palette maps the binding pose's model space to the posed one; the world matrix places the character.
        var toWorld = palette[head] * context.World;
        var at = Vector3.Transform(rig.BindPosition[head] + LensFromHead, toWorld);
        var way = Vector3.TransformNormal(Ahead, toWorld);
        if (!float.IsFinite(at.X + at.Y + at.Z) || way.LengthSquared() < 1e-8f) return;

        Lenses[id] = (at, Vector3.Normalize(way), Now);
    }
}
