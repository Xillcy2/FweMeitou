using System.Numerics;
using Meitou.Data.Ogre;

string dir = args[0];
string mode = args.Length > 1 ? args[1] : "bones";
var skel = OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(dir, "VB01_Flight.skeleton")));

Matrix4x4 Local(OgreBone b) => Matrix4x4.CreateScale(b.Scale) * Matrix4x4.CreateFromQuaternion(b.Orientation) * Matrix4x4.CreateTranslation(b.Position);
Matrix4x4 Global(ushort h)
{
    var m = Matrix4x4.Identity;
    for (var b = skel.FindBone(h); b is not null; b = b.Parent is { } p ? skel.FindBone(p) : null) m *= Local(b);
    return m;
}

if (mode == "bones")
{
    Console.WriteLine($"{skel.Version} blend {skel.BlendMode} bones {skel.Bones.Count} anims {skel.Animations.Count} links {skel.AnimationLinks.Count}");
    foreach (var b in skel.Bones.OrderBy(b => b.Handle))
    {
        var g = Global(b.Handle);
        Console.WriteLine($"{b.Handle,3} {b.Name,-28} parent {(b.Parent?.ToString() ?? "-"),3} at {g.Translation.X,8:0.##} {g.Translation.Y,8:0.##} {g.Translation.Z,8:0.##} scale {(b.HasScale ? b.Scale.ToString() : "-")}");
    }
    foreach (var a in skel.Animations)
    {
        var moving = a.Tracks.Where(t => t.KeyFrames.Count > 1 && (t.KeyFrames.Max(k => (k.Translation - t.KeyFrames[0].Translation).Length()) > 0.01f
            || t.KeyFrames.Any(k => Math.Abs(Quaternion.Dot(k.Rotation, t.KeyFrames[0].Rotation)) < 0.9999f))).Select(t => skel.FindBone(t.Bone)?.Name ?? t.Bone.ToString());
        Console.WriteLine($"anim {a.Name} {a.Length:0.###}s tracks {a.Tracks.Count} keys {a.Tracks.Sum(t => t.KeyFrames.Count)} moving: {string.Join(" ", moving)}");
    }
    return;
}

if (mode == "cabin")
{
    var cab = OgreSkeletonReader.Read(File.ReadAllBytes(Path.Combine(dir, args[2])));
    Matrix4x4 L(OgreBone b) => Matrix4x4.CreateFromQuaternion(b.Orientation) * Matrix4x4.CreateTranslation(b.Position);
    Console.WriteLine($"{args[2]}: {cab.Bones.Count} bones, blend {cab.BlendMode}");
    foreach (var b in cab.Bones.OrderBy(b => b.Handle).Take(args.Length > 3 ? int.Parse(args[3]) : 12))
    {
        var e = ToEuler(b.Orientation);
        Console.WriteLine($"  {b.Handle,3} {b.Name,-24} parent {(b.Parent?.ToString() ?? "-"),3} pos {b.Position:0.00} rot(deg xyz) {e:0}");
    }
    foreach (var a in cab.Animations)
    {
        var parts = new List<string>();
        foreach (var t in a.Tracks.Where(t => t.Bone <= 1).OrderBy(t => t.Bone))
        {
            var bone = cab.FindBone(t.Bone)!;
            var k0 = t.KeyFrames[0]; var k1 = t.KeyFrames[^1];
            parts.Add($"{bone.Name}: first pos {bone.Position + k0.Translation:0.0} rot {ToEuler(Quaternion.Normalize(bone.Orientation * k0.Rotation)):0} last pos {bone.Position + k1.Translation:0.0} rot {ToEuler(Quaternion.Normalize(bone.Orientation * k1.Rotation)):0} keys {t.KeyFrames.Count}");
        }
        Console.WriteLine($"anim {a.Name} {a.Length:0.0}s | {string.Join(" | ", parts)}");
    }
    return;
}

if (mode == "track")
{
    string boneName = args[2];
    var bone = skel.Bones.First(b => b.Name == boneName);
    foreach (var a in skel.Animations)
    {
        var t = a.Tracks.FirstOrDefault(t => t.Bone == bone.Handle);
        if (t is null) { Console.WriteLine($"{a.Name}: no track"); continue; }
        var ks = t.KeyFrames;
        string at(int i) => $"t{ks[i].Time:0.00} tr {ks[i].Translation:0.0} rot {ToEuler(ks[i].Rotation):0}";
        var minY = ks.Min(k => k.Translation.Y); var maxY = ks.Max(k => k.Translation.Y);
        Console.WriteLine($"{a.Name} {a.Length:0.00}s keys {ks.Count}: first {at(0)} | mid {at(ks.Count / 2)} | last {at(ks.Count - 1)} | y {minY:0.0}..{maxY:0.0}");
    }
    return;
}

if (mode == "floor")
{
    // Hull vertices (bind pose = landed) in slices: for each z band, the y levels inside the cabin (|x| < 12), to find the floor and roof.
    var h = OgreMeshReader.Read(File.ReadAllBytes(Path.Combine(dir, "VB01_Hull.mesh")));
    var all = new List<Vector3>();
    if (h.SharedVertexData?.ReadPositions() is { } hs2) all.AddRange(hs2);
    foreach (var sm in h.SubMeshes) if (!sm.UseSharedVertices && sm.VertexData?.ReadPositions() is { } p4) all.AddRange(p4);
    for (float z = -60; z < 70; z += 6)
    {
        var band = all.Where(v => v.Z >= z && v.Z < z + 6 && MathF.Abs(v.X) < 12).ToList();
        if (band.Count == 0) continue;
        var hist = band.GroupBy(v => (int)MathF.Floor(v.Y / 3) * 3).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}");
        var wide = all.Where(v => v.Z >= z && v.Z < z + 6 && v.Y > 12 && v.Y < 30).ToList();
        float halfWidth = wide.Count > 0 ? wide.Max(v => MathF.Abs(v.X)) : 0;
        Console.WriteLine($"z {z,4}..{z + 6,4}: n {band.Count,5} half-width(y12-30) {halfWidth,5:0.0} y-hist {string.Join(" ", hist)}");
    }
    return;
}

if (mode == "info")
{
    foreach (var name in args.Skip(2))
    {
        var m = OgreMeshReader.Read(File.ReadAllBytes(Path.Combine(dir, name)));
        var pos = new List<Vector3>();
        if (m.SharedVertexData?.ReadPositions() is { } sp) pos.AddRange(sp);
        foreach (var sm in m.SubMeshes) if (!sm.UseSharedVertices && sm.VertexData?.ReadPositions() is { } p2) pos.AddRange(p2);
        var min = pos.Aggregate(Vector3.Min); var max = pos.Aggregate(Vector3.Max);
        Console.WriteLine($"{name}: verts {pos.Count} subs {m.SubMeshes.Count} skel {m.SkeletonName ?? "-"} assigns {m.BoneAssignments.Count + m.SubMeshes.Sum(s => s.BoneAssignments.Count)} mats {string.Join(",", m.SubMeshes.Select(s => s.MaterialName).Distinct())} box {min:0.0} {max:0.0} bounds {m.Bounds}");
    }
    return;
}

if (mode == "cover")
{
    var hullC = OgreMeshReader.Read(File.ReadAllBytes(Path.Combine(dir, "VB01_Hull.mesh")));
    var hv = new List<Vector3>();
    if (hullC.SharedVertexData?.ReadPositions() is { } hs) hv.AddRange(hs);
    foreach (var sm in hullC.SubMeshes) if (!sm.UseSharedVertices && sm.VertexData?.ReadPositions() is { } p2) hv.AddRange(p2);
    var placed = new HashSet<(int, int, int)>();
    foreach (var file in Directory.GetFiles(dir, "VBAirPart*.mesh"))
    {
        int n = int.Parse(Path.GetFileNameWithoutExtension(file)["VBAirPart".Length..]) % 256;
        var g = Global((ushort)n);
        var m = OgreMeshReader.Read(File.ReadAllBytes(file));
        var pos = new List<Vector3>();
        if (m.SharedVertexData?.ReadPositions() is { } sp) pos.AddRange(sp);
        foreach (var sm in m.SubMeshes) if (!sm.UseSharedVertices && sm.VertexData?.ReadPositions() is { } p3) pos.AddRange(p3);
        foreach (var p in pos) { var w = Vector3.Transform(p, g); placed.Add(((int)MathF.Round(w.X * 20), (int)MathF.Round(w.Y * 20), (int)MathF.Round(w.Z * 20))); }
    }
    int covered = 0; var missBox = (Min: new Vector3(float.MaxValue), Max: new Vector3(float.MinValue)); int miss = 0;
    foreach (var v in hv)
    {
        bool hit = false;
        for (int a = -1; a <= 1 && !hit; a++) for (int b = -1; b <= 1 && !hit; b++) for (int c = -1; c <= 1 && !hit; c++)
            hit = placed.Contains(((int)MathF.Round(v.X * 20) + a, (int)MathF.Round(v.Y * 20) + b, (int)MathF.Round(v.Z * 20) + c));
        if (hit) covered++; else { miss++; missBox = (Vector3.Min(missBox.Min, v), Vector3.Max(missBox.Max, v)); }
    }
    Console.WriteLine($"hull vertices {hv.Count}, covered by the parts (part NN on bone NN % 256) {covered}, not covered {miss} box {missBox.Min:0.0} {missBox.Max:0.0}");
    return;
}

if (mode is "map" or "fit")
{
    string reference = args.Length > 2 ? args[2] : "VB01_Hull.mesh";
    var hull = OgreMeshReader.Read(File.ReadAllBytes(Path.Combine(dir, reference)));
    // Hull vertices with their dominant bone.
    var verts = new List<(Vector3 P, int Bone, float W)>();
    void AddVerts(Vector3[]? pos, List<OgreBoneAssignment> ba)
    {
        if (pos is null) return;
        var best = new (int Bone, float W)[pos.Length];
        for (int i = 0; i < best.Length; i++) best[i] = (-1, -1);
        foreach (var a in ba) if (a.VertexIndex < pos.Length && a.Weight > best[a.VertexIndex].W) best[a.VertexIndex] = (a.BoneIndex, a.Weight);
        for (int i = 0; i < pos.Length; i++) verts.Add((pos[i], best[i].Bone, best[i].W));
    }
    AddVerts(hull.SharedVertexData?.ReadPositions(), hull.BoneAssignments);
    foreach (var sm in hull.SubMeshes) if (!sm.UseSharedVertices) AddVerts(sm.VertexData?.ReadPositions(), sm.BoneAssignments);
    Console.WriteLine($"hull: {verts.Count} vertices, {hull.SubMeshes.Count} submeshes, skeleton {hull.SkeletonName}, multi-weight {verts.Count(v => v.W < 0.999f)}");
    // Grid for nearest lookup.
    var grid = new Dictionary<(int, int, int), List<int>>();
    const float cell = 0.5f;
    (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
    for (int i = 0; i < verts.Count; i++) { var k = Key(verts[i].P); if (!grid.TryGetValue(k, out var l)) grid[k] = l = []; l.Add(i); }
    int Nearest(Vector3 p, out float d)
    {
        var (x, y, z) = Key(p); int best = -1; d = float.MaxValue;
        for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++)
            if (grid.TryGetValue((x + a, y + b, z + c), out var l)) foreach (int i in l) { float dd = Vector3.DistanceSquared(verts[i].P, p); if (dd < d) (d, best) = (dd, i); }
        d = MathF.Sqrt(d); return best;
    }
    foreach (var file in Directory.GetFiles(dir, "VBAirPart*.mesh").OrderBy(f => f))
    {
        var m = OgreMeshReader.Read(File.ReadAllBytes(file));
        var pos = new List<Vector3>();
        if (m.SharedVertexData?.ReadPositions() is { } sp) pos.AddRange(sp);
        foreach (var sm in m.SubMeshes) if (!sm.UseSharedVertices && sm.VertexData?.ReadPositions() is { } p2) pos.AddRange(p2);
        var votes = new Dictionary<int, int>(); int matched = 0; float worst = 0;
        foreach (var p in pos)
        {
            int n = Nearest(p, out float d);
            if (n < 0 || d > 0.02f) continue;
            matched++; worst = Math.Max(worst, d);
            votes[verts[n].Bone] = votes.GetValueOrDefault(verts[n].Bone) + 1;
        }
        var min = pos.Count > 0 ? pos.Aggregate(Vector3.Min) : default; var max = pos.Count > 0 ? pos.Aggregate(Vector3.Max) : default;
        if (mode == "fit")
        {
            // Each bone's bind transform as the candidate: the share of the piece's vertices that land on a reference vertex.
            var sample = pos.Where((_, i) => i % Math.Max(1, pos.Count / 300) == 0).ToList();
            var scores = new List<(int Bone, int Hits, int BoneVotes)>();
            for (int b = -1; b < skel.Bones.Count; b++)
            {
                var g = b < 0 ? Matrix4x4.Identity : Global((ushort)b);
                int hits = 0, own = 0;
                foreach (var p in sample)
                {
                    int n = Nearest(Vector3.Transform(p, g), out float d);
                    if (n >= 0 && d < 0.05f) { hits++; if (verts[n].Bone == b) own++; }
                }
                scores.Add((b, hits, own));
            }
            var ranked = scores.OrderByDescending(x => x.Hits).ThenByDescending(x => x.BoneVotes).ToList();
            var bestFit = ranked[0];
            string name(int b) => b < 0 ? "MODEL" : skel.FindBone((ushort)b)?.Name ?? "?";
            Console.WriteLine($"FIT {Path.GetFileNameWithoutExtension(file),-14} verts {pos.Count,5} best {bestFit.Bone,3} {name(bestFit.Bone),-30} {bestFit.Hits}/{sample.Count} skin-agrees {bestFit.BoneVotes}; next {ranked[1].Bone} {name(ranked[1].Bone)} {ranked[1].Hits}; box {min:0.0} {max:0.0}");
            continue;
        }
        var top = votes.OrderByDescending(v => v.Value).Take(3).Select(v => $"{v.Key}:{skel.FindBone((ushort)Math.Max(0, v.Key))?.Name}={v.Value}");
        Console.WriteLine($"{Path.GetFileNameWithoutExtension(file),-14} verts {pos.Count,5} matched {matched,5} sub {m.SubMeshes.Count} mats {string.Join(",", m.SubMeshes.Select(s => s.MaterialName).Distinct())} centre {(min + max) / 2:0.0} votes {string.Join(" ", top)}");
    }
}

static Vector3 ToEuler(Quaternion q)
{
    // Degrees about X, Y, Z (intrinsic X then Y then Z is enough to read an upright or a 90-degree turn).
    var m = Matrix4x4.CreateFromQuaternion(q);
    float y = MathF.Asin(Math.Clamp(-m.M13, -1, 1));
    float x = MathF.Atan2(m.M23, m.M33);
    float z = MathF.Atan2(m.M12, m.M11);
    return new Vector3(x, y, z) * (180 / MathF.PI);
}
