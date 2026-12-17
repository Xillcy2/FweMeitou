using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Meitou.Data.Ogre;

namespace FweMeitou;

/// <summary>
/// 1.4: the power armour's own minigun and gatling laser clips (tester report 2026-12-17: "Gatling Laser uses incorrect animation set, it needs
/// to use the heavy gun animation instead"). The original keeps them only inside its <c>PilotVisibility/T45Pilot-placement.dll</c>, so up to
/// 1.3.3 the heavy guns played the rifle clips. Decoded 2026-12-17: the DLL's raw resource (#105 in the 2026-12-17 file) is a run of frames, each
/// the 61 suit bones' skinning transforms in the skeleton's bone order (a turn w, x, y, z and a place x, y, z: the bone's pose in the model times
/// the inverse of its bind pose; checked against the rifle clips the skeleton file also holds, 0.00 degrees on every bone), 30 a second; a table
/// in the DLL's <c>.rdata</c> names each clip (24 bytes: a pointer to its name, its first frame, its frame count, its length in seconds).
/// </summary>
/// <remarks>
/// Nothing of the original is shipped: the frames are read from its DLL on the player's machine and turned into Ogre animations (each bone's
/// turn and place relative to its bind pose, as a skeleton file stores them) that are added to the suits' skeletons as Meitou reads them (a
/// postfix on <c>OgreSkeletonReader.Read</c>), so the game and the gun poses play them by name like the rifle clips. A DLL that is missing,
/// changed or unreadable leaves the heavy guns on the rifle clips (1.3.3's hold).
/// </remarks>
internal static class HeavyClips
{
    internal const string DllPath = "PilotVisibility/T45Pilot-placement.dll";

    /// <summary>
    /// The guns with their own clip sets (the clip names' middle word) and their CROSSBOW records.
    /// </summary>
    internal static readonly (string Gun, string Record)[] Guns = [("GatlingLaser", "110-FO4HeavyWeapons.mod"), ("Minigun", "100-FO4HeavyWeapons.mod")];

    /// <summary>
    /// The clips taken for each gun (the name after <c>pa_rifle_&lt;gun&gt;_</c>).
    /// </summary>
    internal static readonly string[] Parts =
    [
        "WPNIdleReady", "WPNIdleReady_to_Relaxed", "WPNFireAutoReady", "WPNReload",
        "WPNWalkForwardReady", "WPNWalkForwardRelaxed", "WPNRunForwardReady", "WPNRunForwardRelaxed",
    ];

    /// <summary>
    /// The suits' 61 bones in the order the DLL's frames list them (pa_t45_actions.skeleton's handles; FweMeitouCheck checks both suit skeletons).
    /// </summary>
    internal static readonly string[] Bones =
    [
        "root", "Bip01", "Bip01 Pelvis", "Bip01 Spine", "Bip01 Spine1", "Bip01 Neck", "Bip01 Head", "HeadNub", "PA_Helmet_Armor", "Bip01 L Clavicle",
        "Bip01 L UpperArm_PA", "Bip01 L Forearm", "Bip01 L Hand", "tag_lefthand", "Bip01 L Finger0", "Bip01 L Finger01", "Bip01 L Finger1",
        "Bip01 L Finger11", "Bip01 L Finger2", "Bip01 L Finger21", "Bip01 L Finger3", "Bip01 L Finger31", "PA_LArm_Fore_Armor", "PA_LArm_Upper_Armor",
        "Bip01 R Clavicle", "Bip01 R UpperArm", "Bip01 R Forearm", "Bip01 R Hand", "tag_righthand", "Bip01 R Finger0", "Bip01 R Finger01",
        "Bip01 R Finger1", "Bip01 R Finger11", "Bip01 R Finger2", "Bip01 R Finger21", "Bip01 R Finger3", "Bip01 R Finger31", "PA_RArm_Fore_Armor",
        "PA_RArm_Upper_Armor", "Bip01 L UpperArm", "PA_Back_Armor", "PA_Tank_Armor", "PA_Wheel", "PA_Pelvis_Armor", "PA_Pauldron_Armor",
        "PA_R_Pauldron", "PA_L_Pauldron", "Bip01 L Thigh", "Bip01 L Calf", "Bip01 L Foot", "Bip01 L Toe0", "PA_LLeg_Calf_Armor1",
        "PA_LLeg_Calf_Armor2", "PA_LLeg_Thigh_Armor", "Bip01 R Thigh", "Bip01 R Calf", "Bip01 R Foot", "Bip01 R Toe0", "PA_RLeg_Calf_Armor1",
        "PA_RLeg_Calf_Armor2", "PA_RLeg_Thigh_Armor",
    ];

    /// <summary>
    /// The clip names of a gun's set (<see cref="Parts"/>).
    /// </summary>
    internal static string Clip(string gun, string part) => $"pa_rifle_{gun}_{part}";

    /// <summary>
    /// The frames of one clip as read from the DLL: per frame, per bone (<see cref="Bones"/> order), the skinning turn and place.
    /// </summary>
    internal sealed record Frames(string Name, float Length, Quaternion[] Turn, Vector3[] Place, int Count);

    /// <summary>
    /// The clips read (null before <see cref="Load"/> or when it failed), and what happened.
    /// </summary>
    internal static IReadOnlyList<Frames>? Read;

    internal static volatile string Note = "not read yet";

    /// <summary>
    /// The skeletons the clips were added to (the status line).
    /// </summary>
    internal static int Injected;

    static int s_loaded;

    /// <summary>
    /// Whether a gun's set is available (its clips read): the gun poses then play it.
    /// </summary>
    internal static bool Has(string gun) => Read is { } read && Parts.All(p => read.Any(f => f.Name == Clip(gun, p)));

    /// <summary>
    /// The heavy gun a CROSSBOW record is, or null.
    /// </summary>
    internal static string? GunOf(string record)
    {
        foreach (var (gun, id) in Guns)
            if (id == record) return gun;
        return null;
    }

    /// <summary>
    /// Reads the clips from the original's folder (once; called at Initialize, before any skeleton is read for a world).
    /// </summary>
    internal static void Load(string? folder)
    {
        if (Interlocked.Exchange(ref s_loaded, 1) != 0) return;
        if (folder is null)
        {
            Note = "off: the original's folder was not found";
            return;
        }

        string path = Path.Combine(folder, DllPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            Note = $"off: {DllPath} is missing";
            return;
        }

        try
        {
            var wanted = Guns.SelectMany(g => Parts.Select(p => Clip(g.Gun, p))).ToList();
            Read = ReadClips(path, wanted, Bones.Length, out string why);
            Note = Read is null ? "off: " + why : $"{Read.Count} clips ({Read.Sum(f => f.Count)} frames) of {Path.GetFileName(path)}";
        }
        catch (Exception e)
        {
            Read = null;
            Note = $"off: {e.GetType().Name}: {e.Message}";
        }
    }

    /// <summary>
    /// Reads <paramref name="wanted"/> clips of <paramref name="bones"/> bones from the DLL at <paramref name="path"/> (partial reads: the PE headers,
    /// <c>.rdata</c> and the frames needed). Null with <paramref name="why"/> when the file is not as expected.
    /// </summary>
    internal static List<Frames>? ReadClips(string path, IReadOnlyList<string> wanted, int bones, out string why)
    {
        using var file = File.OpenRead(path);
        var pe = Pe.Open(file);
        if (pe is null) { why = "not a 64-bit PE file"; return null; }
        if (pe.Section(".rdata") is not { } rdata) { why = "no .rdata section"; return null; }

        var data = pe.ReadAt(rdata.Raw, rdata.RawSize);
        // Every 24-byte entry (pointer to a "pa_..." name in .rdata, first frame, frames, length) in the table that holds the wanted names.
        var entries = new Dictionary<string, (int Start, int Count, float Length)>(StringComparer.Ordinal);
        int tableEnd = 0;
        foreach (string name in wanted)
        {
            if (entries.ContainsKey(name)) continue;
            int at = IndexOf(data, Encoding.ASCII.GetBytes("\0" + name + "\0"));
            if (at < 0) continue;
            at++;
            ulong va = pe.ImageBase + (ulong)(rdata.Va + at);
            int entry = IndexOfQword(data, va);
            if (entry < 0) continue;
            // The table around it: walk back and forth over entries that point at names.
            int first = entry;
            while (first - 24 >= 0 && NameAt(pe, rdata, data, first - 24) is not null) first -= 24;
            for (int e = first; e + 24 <= data.Length && NameAt(pe, rdata, data, e) is { } n; e += 24)
            {
                int start = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(e + 8)), count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(e + 12));
                float length = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(e + 16));
                if (start < 0 || count <= 0 || count > 100_000 || !(length > 0 && length < 1000)) break;
                entries.TryAdd(n, (start, count, length));
                tableEnd = Math.Max(tableEnd, start + count);
            }
        }

        var missing = wanted.Where(w => !entries.ContainsKey(w)).ToList();
        if (missing.Count > 0) { why = $"clip table lacks {missing.Count} clips ({missing[0]} ...)"; return null; }

        // The frames: the raw resource exactly as long as the table's frames (#105 in the 2026-12-17 DLL: 25,249 frames).
        int frameBytes = bones * 28;
        long want = (long)tableEnd * frameBytes;
        var resource = pe.RcData().FirstOrDefault(r => r.Size == want);
        if (resource.Size == 0) { why = $"no resource of {tableEnd} frames x {bones} bones ({want} bytes)"; return null; }

        var result = new List<Frames>(wanted.Count);
        foreach (string name in wanted)
        {
            var (start, count, length) = entries[name];
            var raw = pe.ReadAt(resource.Offset + (long)start * frameBytes, count * frameBytes);
            var turn = new Quaternion[count * bones];
            var place = new Vector3[count * bones];
            for (int i = 0; i < count * bones; i++)
            {
                var s = raw.AsSpan(i * 28, 28);
                float w = F(s, 0), x = F(s, 4), y = F(s, 8), z = F(s, 12);
                turn[i] = Quaternion.Normalize(new Quaternion(x, y, z, w));
                place[i] = new Vector3(F(s, 16), F(s, 20), F(s, 24));
            }

            result.Add(new Frames(name, length, turn, place, count));
        }

        why = "";
        return result;
    }

    static float F(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadSingleLittleEndian(s[at..]);

    static string? NameAt(Pe pe, Pe.SectionInfo rdata, byte[] data, int entry)
    {
        ulong va = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(entry));
        if (va < pe.ImageBase) return null;
        long at = (long)(va - pe.ImageBase) - rdata.Va;
        if (at < 0 || at >= data.Length) return null;
        int end = Array.IndexOf(data, (byte)0, (int)at, Math.Min(200, data.Length - (int)at));
        if (end <= at + 3) return null;
        var text = Encoding.ASCII.GetString(data, (int)at, end - (int)at);
        return text.StartsWith("pa_", StringComparison.Ordinal) && text.All(c => c > ' ' && c < 127) ? text : null;
    }

    static int IndexOf(byte[] data, byte[] what) => data.AsSpan().IndexOf(what);

    static int IndexOfQword(byte[] data, ulong value)
    {
        Span<byte> want = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(want, value);
        for (int from = 0; from < data.Length;)
        {
            int i = data.AsSpan(from).IndexOf(want);
            if (i < 0) return -1;
            i += from;
            if (i % 8 == 0) return i;
            from = i + 1;
        }

        return -1;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // Into a skeleton
    // ---------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>OgreSkeletonReader.Read(byte[])</c> (every skeleton Meitou reads goes through it), or null.
    /// </summary>
    internal static MethodBase? ReadTarget() => AccessTools.Method(typeof(OgreSkeletonReader), nameof(OgreSkeletonReader.Read), [typeof(byte[])]);

    internal static volatile bool On;

    /// <summary>
    /// After a skeleton is read: a suit's skeleton that holds the rifle clips (pa_t45_actions and pa_t45_drive: exactly <see cref="Bones"/>, by
    /// name, and <see cref="GunPose.ReadyClip"/>) gets the heavy clips it lacks. The other five 61-bone files get nothing (memory).
    /// </summary>
    public static void ReadPostfix(OgreSkeleton __result)
    {
        if (!On || __result is null || Read is not { } read) return;
        try
        {
            if (Add(__result, read) > 0) Interlocked.Increment(ref Injected);
        }
        catch (Exception e)
        {
            On = false;
            FweMeitouMod.Context?.LogError($"heavy gun clips switched off: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Adds the clips <paramref name="skeleton"/> lacks, as Ogre animations relative to its own bind pose; 0 when it is not a suit's skeleton.
    /// </summary>
    internal static int Add(OgreSkeleton skeleton, IReadOnlyList<Frames> clips)
    {
        if (skeleton.Bones.Count != Bones.Length || !skeleton.Animations.Any(a => a.Name == GunPose.ReadyClip)) return 0;
        var handle = new int[Bones.Length];
        for (int k = 0; k < Bones.Length; k++)
        {
            var bone = skeleton.Bones.FirstOrDefault(b => b.Name == Bones[k]);
            if (bone is null) return 0;
            handle[k] = bone.Handle;
        }

        // The bind pose in the model, per DLL bone.
        var byHandle = skeleton.Bones.ToDictionary(b => b.Handle);
        var bindTurn = new Quaternion[Bones.Length];
        var bindPlace = new Vector3[Bones.Length];
        var parent = new int[Bones.Length];
        var index = new Dictionary<int, int>();
        for (int k = 0; k < Bones.Length; k++) index[handle[k]] = k;
        for (int k = 0; k < Bones.Length; k++)
            parent[k] = byHandle[(ushort)handle[k]].Parent is { } p && index.TryGetValue(p, out int pk) ? pk : -1;
        var done = new bool[Bones.Length];
        void Bind(int k)
        {
            if (done[k]) return;
            var b = byHandle[(ushort)handle[k]];
            if (parent[k] < 0) (bindTurn[k], bindPlace[k]) = (b.Orientation, b.Position);
            else
            {
                Bind(parent[k]);
                bindTurn[k] = bindTurn[parent[k]] * b.Orientation;
                bindPlace[k] = bindPlace[parent[k]] + Vector3.Transform(b.Position, bindTurn[parent[k]]);
            }
            done[k] = true;
        }
        for (int k = 0; k < Bones.Length; k++) Bind(k);

        int added = 0;
        foreach (var clip in clips)
        {
            if (skeleton.Animations.Any(a => string.Equals(a.Name, clip.Name, StringComparison.OrdinalIgnoreCase))) continue;
            skeleton.Animations.Add(ToAnimation(clip, skeleton, byHandle, handle, parent, bindTurn, bindPlace));
            added++;
        }

        return added;
    }

    /// <summary>
    /// One clip as an Ogre animation: each frame's skinning transforms back to model poses (S x bind), then to each bone's local pose under its
    /// parent, then relative to the bone's own bind pose (Ogre: turn = bind x key, place = bind + key).
    /// </summary>
    internal static OgreAnimation ToAnimation(Frames clip, OgreSkeleton skeleton, Dictionary<ushort, OgreBone> byHandle, int[] handle, int[] parent,
        Quaternion[] bindTurn, Vector3[] bindPlace)
    {
        int n = Bones.Length;
        var animation = new OgreAnimation { Name = clip.Name, Length = clip.Length };
        var tracks = new OgreAnimationTrack[n];
        for (int k = 0; k < n; k++)
        {
            tracks[k] = new OgreAnimationTrack { Bone = (ushort)handle[k] };
            animation.Tracks.Add(tracks[k]);
        }

        var modelTurn = new Quaternion[n];
        var modelPlace = new Vector3[n];
        float step = clip.Count > 1 ? clip.Length / (clip.Count - 1) : 0;
        for (int f = 0; f < clip.Count; f++)
        {
            for (int k = 0; k < n; k++)
            {
                var s = clip.Turn[f * n + k];
                modelTurn[k] = Quaternion.Normalize(s * bindTurn[k]);
                modelPlace[k] = clip.Place[f * n + k] + Vector3.Transform(bindPlace[k], s);
            }

            for (int k = 0; k < n; k++)
            {
                Quaternion local;
                Vector3 at;
                if (parent[k] < 0) (local, at) = (modelTurn[k], modelPlace[k]);
                else
                {
                    var inv = Quaternion.Inverse(modelTurn[parent[k]]);
                    local = inv * modelTurn[k];
                    at = Vector3.Transform(modelPlace[k] - modelPlace[parent[k]], inv);
                }

                var bone = byHandle[(ushort)handle[k]];
                var key = Quaternion.Normalize(Quaternion.Inverse(bone.Orientation) * local);
                tracks[k].KeyFrames.Add(new OgreKeyFrame(f * step, key, at - bone.Position, Vector3.One, false));
            }
        }

        return animation;
    }

    // ---------------------------------------------------------------------------------------------------------------------------------------
    // A small PE reader over a stream (the DLL is 89 MB: only what is needed is read)
    // ---------------------------------------------------------------------------------------------------------------------------------------

    internal sealed class Pe
    {
        internal readonly record struct SectionInfo(string Name, int Va, int VirtualSize, long Raw, int RawSize);

        readonly Stream _stream;
        readonly List<SectionInfo> _sections = [];
        internal ulong ImageBase;
        int _rsrcRva;

        Pe(Stream stream) => _stream = stream;

        internal static Pe? Open(Stream stream)
        {
            var pe = new Pe(stream);
            var head = pe.ReadAt(0, 4096);
            if (head.Length < 0x40 || head[0] != 'M' || head[1] != 'Z') return null;
            int nt = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(0x3C));
            if (nt < 0 || nt + 24 + 240 > head.Length || BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(nt)) != 0x4550) return null;
            int sections = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(nt + 6)), optional = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(nt + 20));
            int opt = nt + 24;
            if (BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(opt)) != 0x20B) return null;
            pe.ImageBase = BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(opt + 24));
            pe._rsrcRva = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(opt + 112 + 2 * 8));
            int table = opt + optional;
            for (int i = 0; i < sections && table + i * 40 + 40 <= head.Length; i++)
            {
                var s = head.AsSpan(table + i * 40, 40);
                string name = Encoding.ASCII.GetString(s[..8]).TrimEnd('\0');
                pe._sections.Add(new SectionInfo(name, BinaryPrimitives.ReadInt32LittleEndian(s[12..]), BinaryPrimitives.ReadInt32LittleEndian(s[8..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(s[20..]), BinaryPrimitives.ReadInt32LittleEndian(s[16..])));
            }

            return pe;
        }

        internal SectionInfo? Section(string name) => _sections.FirstOrDefault(s => s.Name == name) is { Name.Length: > 0 } s ? s : null;

        internal long Offset(int rva)
        {
            foreach (var s in _sections)
                if (rva >= s.Va && rva < s.Va + Math.Max(s.VirtualSize, s.RawSize)) return rva - s.Va + s.Raw;
            return -1;
        }

        internal byte[] ReadAt(long offset, int length)
        {
            if (offset < 0 || length <= 0 || offset >= _stream.Length) return [];
            length = (int)Math.Min(length, _stream.Length - offset);
            var buffer = new byte[length];
            _stream.Position = offset;
            _stream.ReadExactly(buffer);
            return buffer;
        }

        /// <summary>
        /// The RT_RCDATA resources (first language each): file offset and size.
        /// </summary>
        internal List<(int Id, long Offset, long Size)> RcData()
        {
            var list = new List<(int, long, long)>();
            long root = Offset(_rsrcRva);
            if (_rsrcRva <= 0 || root < 0) return list;
            // An entry's subdirectory comes back as -(its offset) - 1 (see Entries).
            static long Sub(long entry) => -entry - 1;
            foreach (var (typeId, typeDir) in Entries(root, root))
            {
                if (typeId != 10 || typeDir >= 0) continue;
                foreach (var (id, nameDir) in Entries(root, root + Sub(typeDir)))
                {
                    if (nameDir >= 0) continue;
                    var langs = Entries(root, root + Sub(nameDir));
                    if (langs.Count == 0 || langs[0].Data < 0) continue;
                    var leaf = ReadAt(root + langs[0].Data, 16);
                    if (leaf.Length < 8) continue;
                    long at = Offset(BinaryPrimitives.ReadInt32LittleEndian(leaf));
                    if (at >= 0) list.Add((id, at, BinaryPrimitives.ReadUInt32LittleEndian(leaf.AsSpan(4))));
                }
            }

            return list;
        }

        List<(int Id, long Data)> Entries(long root, long dir)
        {
            var list = new List<(int, long)>();
            var head = ReadAt(dir, 16);
            if (head.Length < 16) return list;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(12)) + BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(14));
            var body = ReadAt(dir + 16, count * 8);
            for (int e = 0; e + 8 <= body.Length; e += 8)
            {
                uint name = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(e)), data = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(e + 4));
                if ((name & 0x8000_0000) != 0) continue;
                list.Add(((int)name, (data & 0x8000_0000) != 0 ? -(long)(data & 0x7FFF_FFFF) - 1 : data));
            }

            return list;
        }
    }
}
