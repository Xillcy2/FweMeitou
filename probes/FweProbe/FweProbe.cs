using System.Numerics;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Ogre;
using Meitou.Game.Audio;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace FweProbe;

/// <summary>
/// Session 1's throwaway probes for the Wasteland Expedition port (plan.md "Session 1" step 3), never shipped. Console: fweprobe p1|p2|p3|p4|p5|
/// clothes|stop. Each answers one question about the Meitou API with a picture and log lines ("mod FweProbe: ..."):
/// P1 a pilot held inside a suit (ModHold at the suit's place): is the pilot visible? P2 a character held in the air and leaned: drawn there?
/// P3 the Vertibird's hull and nacelles drawn by Meshes.Draw, one part posed by a sampled VB01_Flight.skeleton track. P4 a cabin clip (ModClip)
/// from an ANIMATION record linking VBCabinMale.skeleton. P5 a slice of VBFlight.pcm through Streams.Play.
/// </summary>
public sealed class FweProbeMod : IMod, IModDataPhase
{
    internal static ModContext? C;
    internal const string ClipRecord = "FweProbe HumanIdle";
    const string Pilot = "101-CommonwealthOverhaul.mod", Suit = "111-CommonwealthOverhaul.mod", Piper = "102-CommonwealthOverhaul.mod";
    internal static readonly string[] People = [Pilot, Suit, Piper];

    // Window-thread flags the frame reads.
    internal static volatile bool DrawVertibird;
    internal static List<string> AirParts = [];
    static OgreSkeleton? s_skeleton;
    static string s_skeletonNote = "";
    static ModStream? s_stream;
    static PcmSlice? s_pcm;

    public void EditData(ModDataContext c)
    {
        // P4: the cabin skeleton as an animation file of the pilots' races, and an ANIMATION record playing its HumanIdle clip.
        var file = c.Add("1-FweProbe.mod", FcsRecordType.AnimationFile, "FweProbe VB cabin");
        file.Filenames["male animation"] = ".\\mods\\FO4Commonwealth\\VBCabinMale.skeleton";
        file.Filenames["female animation"] = ".\\mods\\FO4Commonwealth\\VBCabinFemale.skeleton";
        file.Bools["preprocess"] = true;
        var anim = c.Add("2-FweProbe.mod", FcsRecordType.Animation, ClipRecord);
        anim.Strings["anim name"] = "HumanIdle";
        anim.Strings["layer"] = "all";
        anim.Strings["slave anim"] = "";
        anim.Bools["loop"] = true;
        anim.Bools["is action"] = true;
        anim.Bools["idle"] = false;
        anim.Floats["play speed"] = 1;
        anim.Ints["chance"] = 100;
        anim.Ints["has weapon R"] = 2;
        anim.Ints["is combat mode"] = 2;
        anim.Ints["stealth mode"] = 2;
        var races = new HashSet<string>();
        foreach (string who in new[] { Pilot, Piper, "103-CommonwealthOverhaul.mod", "104-CommonwealthOverhaul.mod", "105-CommonwealthOverhaul.mod" })
            if (c.Data.Find(who)?.GetReferences("race").FirstOrDefault() is { TargetStringId: { Length: > 0 } race }) races.Add(race);
        foreach (string race in races) c.Edit(race).References["animation files"] = [new FcsReference("1-FweProbe.mod", 0, 0, 0)];
        c.Log($"P4 data: animation file + '{ClipRecord}' (HumanIdle) on races {string.Join(", ", races)}");
    }

    public void Initialize(ModContext c)
    {
        C = c;
        c.AddSystem("fweprobe", _ => new ProbeSystem(c.Carrier(1)), SystemAnchor.End);
        c.AddFrame(Frame);
        c.AddConsoleCommand("fweprobe", "fweprobe p1|p2|p3|p4|p5|clothes|stop", "FWE port session-1 probes", ctx =>
        {
            string what = ctx.Arguments.Count > 0 ? ctx.Arguments[0] : "";
            switch (what)
            {
                case "p3b":
                    AirParts = Original() is { } o ? [.. Directory.GetFiles(o, "VBAirPart*.mesh").Select(Path.GetFileName).OfType<string>()] : [];
                    DrawVertibird = true;
                    return $"p3b: hull + {AirParts.Count} VBAirPart pieces at the hull's own transform";
                case "p3":
                    DrawVertibird = true;
                    return "p3: drawing the Vertibird beside the squad's first character; " + LoadSkeleton();
                case "p5":
                    return PlaySound(ctx.Snapshot);
                case "p4":
                    float lean = ctx.Arguments.Count > 1 && float.TryParse(ctx.Arguments[1], System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
                    ctx.Enqueue(new ProbeCommand("p4") { Tick = ctx.Tick + 1, LeanX = lean });
                    return $"p4: queued, lean {lean} degrees about X";
                case "p1" or "p2" or "clothes" or "stop" or "recruittest":
                    ctx.Enqueue(new ProbeCommand(what) { Tick = ctx.Tick + 1 });
                    if (what == "stop") DrawVertibird = false;
                    return $"{what}: queued";
                case "report":
                    return $"p5: {(s_stream is null ? "no stream" : $"alive {s_stream.Alive}")}, samples read {s_pcm?.Read ?? 0}; p3: {s_skeletonNote}";
                default:
                    return "fweprobe p1|p2|p3|p3b|p4|p5|clothes|stop|report";
            }
        });
        c.Log("ready: fweprobe p1..p5, clothes, report");
    }

    /// <summary>
    /// The original's folder, as the port finds it.
    /// </summary>
    internal static string? Original()
    {
        if (GameInstall.Locate() is not { } install) return null;
        return ModList.Discover(install).FirstOrDefault(m => m.Name == "FO4Commonwealth")?.Folder;
    }

    // ---- P3 ----

    static string LoadSkeleton()
    {
        if (s_skeleton is not null) return s_skeletonNote;
        try
        {
            string path = Path.Combine(Original() ?? throw new FileNotFoundException("original's folder not found"), "VB01_Flight.skeleton");
            s_skeleton = OgreSkeletonReader.Read(File.ReadAllBytes(path));
            var spin = s_skeleton.Animations.FirstOrDefault(a => a.Name == "Spin") ?? s_skeleton.Animations[0];
            var (track, turn) = BusiestTrack(spin);
            s_rotorBone = track?.Bone ?? 0;
            s_anim = spin;
            s_skeletonNote = $"{s_skeleton.Bones.Count} bones ({string.Join(" ", s_skeleton.Bones.Take(40).Select(b => b.Name))}...), "
                + $"{s_skeleton.Animations.Count} animations; '{spin.Name}' {spin.Length:0.0}s, busiest track bone {s_rotorBone} "
                + $"'{s_skeleton.FindBone(s_rotorBone)?.Name}' turns {turn:0} degrees";
            C?.Log("P3 skeleton: " + s_skeletonNote);
        }
        catch (Exception e)
        {
            s_skeletonNote = $"skeleton failed: {e.GetType().Name}: {e.Message}";
            C?.LogError("P3 " + s_skeletonNote);
        }

        return s_skeletonNote;
    }

    static ushort s_rotorBone;
    static OgreAnimation? s_anim;

    static (OgreAnimationTrack? Track, float Degrees) BusiestTrack(OgreAnimation anim)
    {
        OgreAnimationTrack? best = null;
        float most = -1;
        foreach (var t in anim.Tracks)
        {
            float sum = 0;
            for (int i = 1; i < t.KeyFrames.Count; i++)
            {
                float dot = Math.Clamp(Math.Abs(Quaternion.Dot(t.KeyFrames[i - 1].Rotation, t.KeyFrames[i].Rotation)), 0, 1);
                sum += 2 * MathF.Acos(dot) * 180 / MathF.PI;
            }
            if (sum > most) (best, most) = (t, sum);
        }
        return (best, most);
    }

    /// <summary>
    /// The bone's model-space transform: at bind (anim null) or at <paramref name="time"/> of the animation.
    /// </summary>
    static Matrix4x4 Global(OgreSkeleton s, ushort handle, OgreAnimation? anim, float time)
    {
        var m = Matrix4x4.Identity;
        for (var bone = s.FindBone(handle); bone is not null; bone = bone.Parent is { } p ? s.FindBone(p) : null)
        {
            var rot = bone.Orientation;
            var pos = bone.Position;
            if (anim?.Tracks.FirstOrDefault(t => t.Bone == bone.Handle) is { KeyFrames.Count: > 0 } track)
            {
                var (r, tr) = Sample(track, time);
                rot = Quaternion.Normalize(rot * r);
                pos += tr;
            }
            m *= Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(pos);
        }
        return m;
    }

    static (Quaternion, Vector3) Sample(OgreAnimationTrack track, float time)
    {
        var k = track.KeyFrames;
        if (time <= k[0].Time) return (k[0].Rotation, k[0].Translation);
        for (int i = 1; i < k.Count; i++)
        {
            if (time > k[i].Time) continue;
            float f = (time - k[i - 1].Time) / Math.Max(1e-6f, k[i].Time - k[i - 1].Time);
            return (Quaternion.Slerp(k[i - 1].Rotation, k[i].Rotation, f), Vector3.Lerp(k[i - 1].Translation, k[i].Translation, f));
        }
        return (k[^1].Rotation, k[^1].Translation);
    }

    static int s_frames;

    static void Frame(ModFrame f)
    {
        if (!DrawVertibird || f.Snapshot.Characters.Count == 0) return;

        var anchor = (f.Shown is { } shown ? f.Snapshot.Characters.FirstOrDefault(c => c.Id == shown) : null)?.Position
            ?? f.Snapshot.Characters[0].Position;
        var world = Matrix4x4.CreateTranslation(anchor + new Vector3(0, 0, -45));
        var meshes = new List<ModMesh> { new("VB01_Hull.mesh", world), new("VB01_Right.mesh", world) };
        if (AirParts.Count > 0)
        {
            // P3b: the pieces beside the hull, 60 units to the side, at the hull's own transform; and once more over the hull.
            var beside = Matrix4x4.CreateTranslation(anchor + new Vector3(70, 0, -45));
            C!.Meshes.Draw("airparts", [.. AirParts.Select(a => new ModMesh(a, beside))]);
            C.Meshes.Draw("vertibird", [new("VB01_Hull.mesh", world), .. AirParts.Select(a => new ModMesh(a, world))]);
            if (s_frames++ % 300 == 0) C.Log($"P3b frame {s_frames}: {AirParts.Count} pieces");
            return;
        }
        if (s_skeleton is { } s && s_anim is { } a)
        {
            float time = (float)(f.Seconds % Math.Max(0.1f, a.Length));
            Matrix4x4.Invert(Global(s, s_rotorBone, null, 0), out var bindInverse);
            meshes.Add(new("VB01_Left.mesh", bindInverse * Global(s, s_rotorBone, a, time) * world));
        }
        else meshes.Add(new("VB01_Left.mesh", world));
        C!.Meshes.Draw("vertibird", meshes);
        if (s_frames++ % 300 == 0) C.Log($"P3 frame {s_frames}: drawn at {anchor + new Vector3(0, 0, -45)}, posed {(s_skeleton is not null)}");
    }

    // ---- P5 ----

    static string PlaySound(Meitou.Simulation.WorldSnapshot snapshot)
    {
        try
        {
            string path = Path.Combine(Original() ?? throw new FileNotFoundException("original's folder not found"), "VBFlight.pcm");
            s_pcm = new PcmSlice(path, 48000, 30, 10);
            var at = snapshot.Characters.Count > 0 ? snapshot.Characters[0].Position : Vector3.Zero;
            s_stream = C!.Streams.Play(s_pcm, 48000, at, 0, 2000);
            string note = s_stream is null ? "Play returned null (no audio in this run)" : $"playing, alive {s_stream.Alive}";
            C.Log($"P5: {note}; {s_pcm.Samples} samples ({s_pcm.Samples / 48000.0:0.0} s at 48 kHz, mono int16) from {path}");
            return "p5: " + note;
        }
        catch (Exception e)
        {
            C?.LogError($"P5 failed: {e.GetType().Name}: {e.Message}");
            return $"p5 failed: {e.Message}";
        }
    }
}

/// <summary>
/// A slice of a raw 16-bit mono PCM file, as floats; silence after the end. Read on the audio thread.
/// </summary>
internal sealed class PcmSlice : ISampleStream
{
    readonly float[] _samples;
    int _at;
    internal int Samples => _samples.Length;
    internal volatile int Read;

    internal PcmSlice(string path, int rate, int fromSecond, int seconds)
    {
        using var file = File.OpenRead(path);
        file.Position = (long)fromSecond * rate * 2;
        var bytes = new byte[seconds * rate * 2];
        int got = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        _samples = new float[got / 2];
        for (int i = 0; i < _samples.Length; i++) _samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
    }

    void ISampleStream.Read(Span<float> buffer)
    {
        int n = Math.Clamp(_samples.Length - _at, 0, buffer.Length);
        _samples.AsSpan(_at, n).CopyTo(buffer);
        buffer[n..].Clear();
        _at += n;
        Read += buffer.Length;
    }
}

internal sealed record ProbeCommand(string What) : SimCommand { public float LeanX { get; init; } }

/// <summary>
/// P1, P2, P4 and the clothes: serial steps only.
/// </summary>
internal sealed class ProbeSystem(CarrierId carrier) : ITickSystem
{
    bool _p1, _p2, _p4;
    long _recruitTest = -1;
    Vector3 _p4At;
    float _p4Lean;
    Vector3 _p2At;
    long _logged = -1000;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is not ProbeCommand { What: var what } probe) continue;
            var who = Find(world);
            var table = world.Characters;
            switch (what)
            {
                case "p1":
                    _p1 = who.ContainsKey(FweProbeMod.People[0]) && who.ContainsKey(FweProbeMod.People[1]);
                    FweProbeMod.C?.Log(_p1 ? "P1: holding Nora at her T-45's place" : "P1: Nora or her T-45 not in the squad");
                    break;
                case "p2":
                    if (who.TryGetValue(FweProbeMod.People[2], out var piper) && table.TryResolveNext(piper, out int ps))
                    {
                        _p2 = true;
                        _p2At = table.Next[ps].Position + new Vector3(0, 40, 0);
                        FweProbeMod.C?.Log($"P2: holding Piper at {_p2At}, leaned 30 degrees");
                    }
                    break;
                case "p4":
                    if (who.TryGetValue(FweProbeMod.People[2], out var p4) && table.TryResolveNext(p4, out int s4) && table.Cold(s4) is { } cold)
                    {
                        cold.ModClip = new ModClip(FweProbeMod.ClipRecord, long.MaxValue);
                        _p4 = true;
                        _p4Lean = probe.LeanX;
                        _p4At = table.Next[s4].Position + new Vector3(25, 0, 0);
                        FweProbeMod.C?.Log($"P4: Piper plays '{FweProbeMod.ClipRecord}'");
                    }
                    break;
                case "clothes":
                    Clothes(world, who);
                    break;
                case "recruittest":
                    _recruitTest = world.Tick;
                    FweProbeMod.C?.Log("recruit test: waiting for the Hub patrol's Nora (an NPC)");
                    break;
                case "stop":
                    _p1 = _p2 = false;
                    break;
            }
        }

        Hold(world);
    }

    public void SlowWorld(World world)
    {
        Hold(world);
        if (_recruitTest >= 0) RecruitTest(world);
        if (world.Tick - _logged < 150 || !(_p1 || _p2 || _p4)) return;

        _logged = world.Tick;
        var who = Find(world);
        var table = world.Characters;
        foreach (var (record, id) in who)
            if (table.TryResolveNext(id, out int s))
                FweProbeMod.C?.Log($"tick {world.Tick}: {record} at {table.Next[s].Position}, held {table.Cold(s)?.ModHold is not null}");
    }

    void Hold(World world)
    {
        var who = Find(world);
        var table = world.Characters;
        if (_p1 && who.TryGetValue(FweProbeMod.People[0], out var nora) && who.TryGetValue(FweProbeMod.People[1], out var suit)
            && table.TryResolveNext(nora, out int ns) && table.TryResolveNext(suit, out int ss) && table.Cold(ns) is { } noraCold)
        {
            noraCold.ModHold ??= new CharacterHold(carrier);
            table.Next[ns].Position = table.Next[ss].Position;
        }

        if (_p2 && who.TryGetValue(FweProbeMod.People[2], out var piper) && table.TryResolveNext(piper, out int ps) && table.Cold(ps) is { } piperCold)
        {
            piperCold.ModHold ??= new CharacterHold(carrier) { Lean = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6) };
            table.Next[ps].Position = _p2At;
        }

        if (_p4 && who.TryGetValue(FweProbeMod.People[2], out var seated) && table.TryResolveNext(seated, out int qs) && table.Cold(qs) is { } seatedCold)
        {
            seatedCold.ModHold ??= new CharacterHold(carrier)
            {
                Lean = _p4Lean == 0 ? null : Quaternion.CreateFromAxisAngle(Vector3.UnitX, _p4Lean * MathF.PI / 180),
            };
            table.Next[qs].Position = _p4At;
        }
    }

    /// <summary>
    /// Fires the port's whole-patrol effect (registered code 3855601) as the quiz's last line would: speaker the patrol's Nora (an NPC), target
    /// a player character. Waits for the patrol to load (up to 2 game minutes).
    /// </summary>
    void RecruitTest(World world)
    {
        var table = world.Characters;
        CharacterId speaker = default, target = default;
        bool found = false;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { DiedTick: < 0 } c) continue;
            if (!found && !c.IsPlayer && c.RecordId == "101-CommonwealthOverhaul.mod") (speaker, found) = (table.IdOf(slot), true);
            if (c.IsPlayer && target.Generation == 0 && target.Slot == 0) target = table.IdOf(slot);
        }

        if (!found)
        {
            if (world.Tick - _recruitTest > 3600)
            {
                FweProbeMod.C?.Log("recruit test: no Hub patrol Nora within 2 minutes");
                _recruitTest = -1;
            }
            return;
        }

        _recruitTest = -1;
        var handler = world.SystemOf<Meitou.Simulation.Dialogue.DialogueSystem>()?.Extensions?.DialogueEffects.GetValueOrDefault(3855601);
        if (handler is null)
        {
            FweProbeMod.C?.Log("recruit test: effect 3855601 is not registered");
            return;
        }

        table.TryResolveNext(speaker, out int ss);
        var npcSquad = world.Squads.Find(table.Cold(ss)!.SquadId);
        int before = SquadManagement.PlayerSquads(world).Sum(s => s.Members.Count);
        FweProbeMod.C?.Log($"recruit test: speaker {table.NameOf(speaker)} in squad {npcSquad?.Id} of {npcSquad?.Members.Count}, target {table.NameOf(target)}; player had {before}");
        handler(new DialogueAct(world, speaker, target, new Meitou.Data.Gameplay.Dialogue.DialogueEffect(3855601, 0)));
        var squads = SquadManagement.PlayerSquads(world);
        FweProbeMod.C?.Log($"recruit test: player now {squads.Sum(s => s.Members.Count)} in {squads.Count} squads: "
            + string.Join("; ", squads.Select(s => $"{s.Name} {s.Members.Count}")));
    }

    static Dictionary<string, CharacterId> Find(World world)
    {
        var table = world.Characters;
        var found = new Dictionary<string, CharacterId>();
        foreach (var id in SquadManagement.PlayerSquads(world).SelectMany(s => s.Members))
            if (table.TryResolveNext(id, out int s) && table.Cold(s) is { } c && FweProbeMod.People.Contains(c.RecordId))
                found.TryAdd(c.RecordId, id);
        return found;
    }

    /// <summary>
    /// Nora takes off her clothes' top and legs and puts on vanilla cargo pants and a chest plate, for the clothing question.
    /// </summary>
    static void Clothes(World world, Dictionary<string, CharacterId> who)
    {
        var table = world.Characters;
        if (world.SystemOf<PopulationSystem>() is not { } population || !who.TryGetValue(FweProbeMod.People[0], out var nora)
            || !table.TryResolveNext(nora, out int s) || table.Cold(s) is not { Inventory: { } inventory } cold) return;

        var worn = new List<string>();
        foreach (string record in new[] { "550-gamedata.base", "2166-gamedata.base" })
        {
            if (population.Data.Items.Create(record, 1, 0.5f) is not { } item) continue;
            var displaced = inventory.Items.Find(i => i.Section == item.EquipmentSection);
            if (displaced is not null) inventory.Items.Remove(displaced);
            if (InventoryCommands.TryEquip(inventory, item, cold)) worn.Add(item.Name);
        }

        CharacterRefresh.Refresh(population.Data, cold, CharacterRefreshKind.Equipment);
        FweProbeMod.C?.Log($"clothes: Nora wears {string.Join(", ", worn)}");
    }
}
