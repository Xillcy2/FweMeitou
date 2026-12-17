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
    /// The suits whose lamp is on, with their helmet's lens (model space of the binding pose; set by the host's thread, replaced whole).
    /// </summary>
    internal static volatile IReadOnlyDictionary<CharacterId, Vector3> Wanted = new Dictionary<CharacterId, Vector3>();

    /// <summary>
    /// Each wanted suit's lens: world position, the way it shines, and when it was read (seconds on <see cref="Now"/>).
    /// </summary>
    internal static readonly ConcurrentDictionary<CharacterId, (Vector3 At, Vector3 Way, double When, Matrix4x4 Head)> Lenses = new();

    /// <summary>
    /// Each power armour helmet's lens in the frame's binding pose (model space, units; the frame faces +z), by the helmet's record: the
    /// original's own table (T45Pilot-placement.dll, the headlamp's seven helmets, carried by Bip01 Head). 1.1 used one guessed point over the
    /// head for every helmet, so the light came from the wrong place on all but the T-45 (tester report 2026-12-16): the T-60's lamp is on the
    /// right of its brow, the raider helmet's on the left.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (Vector3 Lens, bool Warm, string Name)> Helmets = new Dictionary<string, (Vector3, bool, string)>
    {
        ["5100012-PowerArmorKenshi.mod"] = (new Vector3(0.6033f, 21.5617f, 0.8197f), true, "T-45"),
        ["5100110-PowerArmorKenshi.mod"] = (new Vector3(0.0004f, 21.722f, 0.6697f), false, "T-51b"),
        ["5100120-PowerArmorKenshi.mod"] = (new Vector3(0.9257f, 21.6004f, 0.8195f), false, "T-60"),
        ["5100130-PowerArmorKenshi.mod"] = (new Vector3(0.0503f, 20.5837f, 1.2228f), false, "X-01"),
        ["5100140-PowerArmorKenshi.mod"] = (new Vector3(0.0532f, 20.6155f, 0.8397f), false, "X-02"),
        ["5100150-PowerArmorKenshi.mod"] = (new Vector3(-1.2227f, 20.8344f, 1.3402f), false, "Raider"),
        ["5100160-PowerArmorKenshi.mod"] = (new Vector3(-0.0437f, 20.779f, 0.6611f), false, "Hellfire"),
    };

    /// <summary>
    /// One of a helmet's eye lenses in the frame's binding pose (model space, units): its middle, the way its face looks, its long axis, and its
    /// length and height along that axis and across it in its own plane.
    /// </summary>
    internal readonly record struct Eye(Vector3 Centre, Vector3 Facing, Vector3 Axis, float Length, float Height);

    /// <summary>
    /// 1.4: the helmets whose eye lenses light up with the lamp, by name (tester report 2026-12-17: "the eyes glow in Fallout 4 when flashlight
    /// on" for the X-01; the original cannot swap the helmet's texture when the lamp is switched, nor can this port, so a glow is drawn on each
    /// lens instead). The X-01's two lenses measured on its own mesh (pa_x01_Helmet.mesh: the 24 triangles textured with the lens's flat dark
    /// texels of PAHD_x01_D.dds, 12 an eye; FweMeitouCheck checks the numbers against the mesh).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Eye[]> Eyes = new Dictionary<string, Eye[]>
    {
        ["X-01"] =
        [
            new(new Vector3(0.6272f, 20.5337f, 1.1253f), new Vector3(0.848f, -0.357f, 0.391f), new Vector3(0.459f, 0.129f, -0.879f), 0.639f, 0.412f),
            new(new Vector3(-0.5964f, 20.5832f, 1.1409f), new Vector3(-0.856f, -0.336f, 0.393f), new Vector3(-0.426f, 0.028f, -0.904f), 0.621f, 0.453f),
        ],
    };

    /// <summary>
    /// The way the lamp shines in the binding pose (the original's: ahead, 0.12 down per unit).
    /// </summary>
    static readonly Vector3 Ahead = Vector3.Normalize(new Vector3(0, -0.12f, 1));

    static readonly ConditionalWeakTable<SkeletonRig, StrongBox<int>> s_head = new();

    internal static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
    {
        var wanted = Wanted;
        if (wanted.Count == 0 || context.IsPortrait || GunPose.IdOf(context.CharacterKey) is not { } id || !wanted.TryGetValue(id, out var lens)) return;

        var rig = context.Rig;
        int head = s_head.GetValue(rig, r => new StrongBox<int>(r.Handle("Bip01 Head") ?? -1)).Value;
        if (head < 0 || head >= palette.Length || head >= rig.BindPosition.Length) return;

        // The palette maps the binding pose's model space to the posed one; the world matrix places the character.
        var toWorld = palette[head] * context.World;
        var at = Vector3.Transform(lens, toWorld);
        var way = Vector3.TransformNormal(Ahead, toWorld);
        if (!float.IsFinite(at.X + at.Y + at.Z) || way.LengthSquared() < 1e-8f) return;

        Lenses[id] = (at, Vector3.Normalize(way), Now, toWorld);
    }
}
