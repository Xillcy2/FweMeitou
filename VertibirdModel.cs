using System.Numerics;
using Meitou.Data.Ogre;

namespace FweMeitou;

/// <summary>
/// The flight skeleton's clips the port plays (<c>VB01_Flight.skeleton</c> of the original: 78 bones, 9 clips).
/// </summary>
internal enum VbClip : byte
{
    Forward,
    Hover,
    Land,
    Touchdown,
    Ground,
    Takeoff,
}

/// <summary>
/// The Vertibird as the original ships it, read once from its folder: the flight skeleton (78 bones, the clips) and the 71 <c>VBAirPart*.mesh</c>
/// pieces, each in the space of the bone that moves it. The original names each piece by its bone: <c>VBAirPart&lt;n&gt;</c> rides bone
/// <c>n % 256</c> (257, 286 and 288 are second pieces on the body, the left and the right door); checked offline (tools/VbMap "fit" and "cover":
/// every piece lands on the skinned hull under that bone's bind pose, and the pieces cover all 38,907 of the hull's vertices). So the port draws the
/// pieces, each at its bone's pose, and never the skinned hull, which a mod can only draw in its bind pose.
/// </summary>
/// <remarks>
/// Model space: Y up, the nose towards -Z, the right wing towards +X, the ground under the wheels at Y 0 in the bind pose (the aircraft landed).
/// Units are the game's (10 = 1 m): wingspan 23 m, length 17 m. Immutable after <see cref="Load"/>, so the tick thread (seats, door gun) and the
/// window thread (drawing) may both sample it.
/// </remarks>
internal sealed class VertibirdModel
{
    /// <summary>
    /// One bone: its parent (index into the arrays, -1 for none) and its bind pose relative to the parent.
    /// </summary>
    readonly int[] _parent;
    readonly Vector3[] _bindPos;
    readonly Quaternion[] _bindRot;
    readonly Dictionary<string, int> _byName;

    /// <summary>
    /// Per clip: per bone index, its key frames (null: the clip does not move that bone).
    /// </summary>
    readonly Dictionary<VbClip, (float Length, OgreKeyFrame[]?[] Tracks)> _clips = [];

    /// <summary>
    /// The rotors' loop (Spin, 6 s): it moves only the two propellers.
    /// </summary>
    readonly (float Length, OgreKeyFrame[]?[] Tracks) _spin;

    /// <summary>
    /// The pieces: mesh file and bone index.
    /// </summary>
    internal readonly IReadOnlyList<(string File, int Bone)> Parts;

    /// <summary>
    /// The body bone (COM), which the seats, the door gun and the jump seats ride.
    /// </summary>
    internal readonly int Com;

    /// <summary>
    /// The body bone's bind pose in model space, inverted (a model-space point on the body goes through it, then the body's animated pose).
    /// </summary>
    internal readonly Matrix4x4 ComBindInverse;

    /// <summary>
    /// The two engines' bones (the propellers' hubs at the wing tips): where a hurt aircraft smokes and burns.
    /// </summary>
    internal readonly int LeftEngine, RightEngine;

    internal int BoneCount => _parent.Length;

    VertibirdModel(OgreSkeleton skeleton, IReadOnlyList<(string, int)> parts)
    {
        var bones = skeleton.Bones.OrderBy(b => b.Handle).ToList();
        var index = new Dictionary<ushort, int>();
        for (int i = 0; i < bones.Count; i++) index[bones[i].Handle] = i;
        _parent = [.. bones.Select(b => b.Parent is { } p && index.TryGetValue(p, out int pi) ? pi : -1)];
        _bindPos = [.. bones.Select(b => b.Position)];
        _bindRot = [.. bones.Select(b => Quaternion.Normalize(b.Orientation))];
        _byName = bones.Select((b, i) => (b.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        foreach (var clip in Enum.GetValues<VbClip>())
            if (skeleton.Animations.FirstOrDefault(a => a.Name == clip.ToString()) is { } anim) _clips[clip] = Tracks(anim, index, bones.Count);
        _spin = skeleton.Animations.FirstOrDefault(a => a.Name == "Spin") is { } spin ? Tracks(spin, index, bones.Count) : (0, new OgreKeyFrame[]?[bones.Count]);
        Parts = parts;
        Com = _byName.GetValueOrDefault("COM", 1);
        LeftEngine = _byName.GetValueOrDefault("LeftPropeller", Com);
        RightEngine = _byName.GetValueOrDefault("RightPropeller", Com);
        Matrix4x4.Invert(BindGlobal(Com), out ComBindInverse);
    }

    static (float, OgreKeyFrame[]?[]) Tracks(OgreAnimation anim, Dictionary<ushort, int> index, int count)
    {
        var tracks = new OgreKeyFrame[]?[count];
        foreach (var t in anim.Tracks)
            if (index.TryGetValue(t.Bone, out int i) && t.KeyFrames.Count > 0) tracks[i] = [.. t.KeyFrames.OrderBy(k => k.Time)];
        return (Math.Max(anim.Length, 0.001f), tracks);
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Loading
    // -------------------------------------------------------------------------------------------------------------------------------------------

    static readonly Lock s_lock = new();
    static VertibirdModel? s_model;
    static bool s_tried;

    /// <summary>
    /// Why <see cref="Shared"/> is null, or what was read.
    /// </summary>
    internal static string Note = "not read yet";

    /// <summary>
    /// The model read from the original's folder (once; null when the folder or a file is missing). Any thread.
    /// </summary>
    internal static VertibirdModel? Shared
    {
        get
        {
            if (s_tried) return s_model;

            lock (s_lock)
            {
                if (s_tried) return s_model;

                s_model = Original.Folder is { } folder ? Load(folder, out Note) : null;
                if (Original.Folder is null) Note = "the original's folder was not found";
                s_tried = true;
                return s_model;
            }
        }
    }

    /// <summary>
    /// Reads the skeleton and lists the pieces from <paramref name="folder"/>; null (with the reason) when something is missing.
    /// </summary>
    internal static VertibirdModel? Load(string folder, out string note)
    {
        try
        {
            string path = Path.Combine(folder, "VB01_Flight.skeleton");
            if (!File.Exists(path))
            {
                note = "VB01_Flight.skeleton missing";
                return null;
            }

            var skeleton = OgreSkeletonReader.Read(File.ReadAllBytes(path));
            // Bones are kept by index in handle order; a piece names its bone by handle.
            var byHandle = skeleton.Bones.OrderBy(b => b.Handle).Select((b, i) => (b.Handle, i)).ToDictionary(x => (int)x.Handle, x => x.i);
            var parts = new List<(string, int)>();
            foreach (var file in Directory.GetFiles(folder, "VBAirPart*.mesh").Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
            {
                if (!int.TryParse(file.AsSpan("VBAirPart".Length, file.Length - "VBAirPart".Length - ".mesh".Length), out int n)) continue;
                if (byHandle.TryGetValue(n % 256, out int bone)) parts.Add((file, bone));
            }

            if (parts.Count == 0)
            {
                note = "no VBAirPart*.mesh pieces";
                return null;
            }

            var model = new VertibirdModel(skeleton, parts);
            note = $"{skeleton.Bones.Count} bones, {model._clips.Count} clips, {parts.Count} pieces";
            return model;
        }
        catch (Exception e)
        {
            note = $"could not read the Vertibird: {e.GetType().Name}: {e.Message}";
            return null;
        }
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Poses
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A clip's length in seconds (0 when the skeleton lacks it).
    /// </summary>
    internal float Length(VbClip clip) => _clips.TryGetValue(clip, out var c) ? c.Length : 0;

    /// <summary>
    /// Whether the clip loops (the flight clips the port holds on) or holds its last frame (the one-off moves).
    /// </summary>
    internal static bool Loops(VbClip clip) => clip is VbClip.Forward or VbClip.Hover or VbClip.Ground;

    /// <summary>
    /// The bones' poses in model space: <paramref name="clip"/> at <paramref name="time"/> seconds, blended from <paramref name="from"/> at
    /// <paramref name="fromTime"/> by <paramref name="blend"/> (1: the clip alone), the propellers turned by the rotor loop at
    /// <paramref name="rotorTime"/>. Fills <paramref name="globals"/> (one per bone).
    /// </summary>
    internal void Pose(VbClip clip, float time, VbClip from, float fromTime, float blend, float rotorTime, Span<Matrix4x4> globals)
    {
        int n = _parent.Length;
        Span<Vector3> pos = n <= 128 ? stackalloc Vector3[n] : new Vector3[n];
        Span<Quaternion> rot = n <= 128 ? stackalloc Quaternion[n] : new Quaternion[n];
        var a = _clips.GetValueOrDefault(clip);
        var b = _clips.GetValueOrDefault(from);
        float ta = Wrap(clip, time, a.Length), tb = Wrap(from, fromTime, b.Length);
        float tr = _spin.Length > 0 ? rotorTime % _spin.Length : 0;
        for (int i = 0; i < n; i++)
        {
            var (pa, ra) = Local(i, a.Tracks, ta);
            if (blend < 0.999f)
            {
                var (pb, rb) = Local(i, b.Tracks, tb);
                pa = Vector3.Lerp(pb, pa, blend);
                ra = Quaternion.Slerp(rb, ra, blend);
            }

            if (_spin.Tracks[i] is { } spin)
            {
                var (k, _) = Sample(spin, tr);
                ra = Quaternion.Normalize(ra * k.Rotation);
            }

            pos[i] = pa;
            rot[i] = ra;
        }

        // Parents come before children in handle order in this skeleton; a parent later in the list is still found (computed on the way).
        Span<bool> done = n <= 128 ? stackalloc bool[n] : new bool[n];
        for (int i = 0; i < n; i++) Global(i, pos, rot, globals, done);
    }

    void Global(int i, Span<Vector3> pos, Span<Quaternion> rot, Span<Matrix4x4> globals, Span<bool> done)
    {
        if (done[i]) return;

        var local = Matrix4x4.CreateFromQuaternion(rot[i]) * Matrix4x4.CreateTranslation(pos[i]);
        int p = _parent[i];
        if (p >= 0)
        {
            Global(p, pos, rot, globals, done);
            local *= globals[p];
        }

        globals[i] = local;
        done[i] = true;
    }

    /// <summary>
    /// A bone's local pose under a clip's tracks (the bind pose where the clip has no track): Ogre's own rule, the key's turn after the bind turn
    /// and its offset added to the bind offset.
    /// </summary>
    (Vector3, Quaternion) Local(int i, OgreKeyFrame[]?[]? tracks, float time)
    {
        if (tracks?[i] is not { } keys) return (_bindPos[i], _bindRot[i]);

        var (k, _) = Sample(keys, time);
        return (_bindPos[i] + k.Translation, Quaternion.Normalize(_bindRot[i] * k.Rotation));
    }

    static float Wrap(VbClip clip, float time, float length)
    {
        if (length <= 0) return 0;
        if (Loops(clip)) return ((time % length) + length) % length;
        return Math.Clamp(time, 0, length);
    }

    static (OgreKeyFrame, int) Sample(OgreKeyFrame[] keys, float time)
    {
        if (keys.Length == 1 || time <= keys[0].Time) return (keys[0], 0);
        if (time >= keys[^1].Time) return (keys[^1], keys.Length - 1);

        int lo = 0, hi = keys.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (keys[mid].Time <= time) lo = mid;
            else hi = mid;
        }

        var a = keys[lo];
        var b = keys[hi];
        float f = (time - a.Time) / Math.Max(1e-6f, b.Time - a.Time);
        return (new OgreKeyFrame(time, Quaternion.Slerp(a.Rotation, b.Rotation, f), Vector3.Lerp(a.Translation, b.Translation, f), Vector3.One, false), lo);
    }

    /// <summary>
    /// The bind pose of a bone in model space.
    /// </summary>
    Matrix4x4 BindGlobal(int i)
    {
        var m = Matrix4x4.CreateFromQuaternion(_bindRot[i]) * Matrix4x4.CreateTranslation(_bindPos[i]);
        return _parent[i] >= 0 ? m * BindGlobal(_parent[i]) : m;
    }

    /// <summary>
    /// The body's move from its bind pose under a pose (what a point fixed to the body goes through before the aircraft's own transform).
    /// </summary>
    internal Matrix4x4 BodyOffset(ReadOnlySpan<Matrix4x4> globals) => ComBindInverse * globals[Com];

    /// <summary>
    /// The body's move from its bind pose at one moment of the clips (the tick thread's seats and gun; no rotor needed).
    /// </summary>
    internal Matrix4x4 BodyOffset(VbClip clip, float time, VbClip from, float fromTime, float blend)
    {
        Span<Matrix4x4> g = stackalloc Matrix4x4[_parent.Length];
        Pose(clip, time, from, fromTime, blend, 0, g);
        return BodyOffset(g);
    }

    internal int Bone(string name) => _byName.GetValueOrDefault(name, -1);
}
