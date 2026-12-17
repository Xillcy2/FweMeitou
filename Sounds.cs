using System.Numerics;
using Meitou.Game.Audio;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// The clips of the original's <c>VBFlight.pcm</c>, in the file's order (the original's own names, Fallout 4's).
/// </summary>
internal enum Sfx : byte
{
    DoorClose, DoorOpen, Step1, Step2, Step3, Step4, GunMount, SuitBoard,
    EngineA2d, EngineA3d1, EngineA3d2, EngineB3d1, EngineB3d2, EngineC3d1, EngineC3d2, EngineC3d3, EngineD3d1, EngineD3d2, EngineD3d3,
    Start2d, Start3d, Stop2d, Stop3d, Hook2d, Hook3d, Land2d, Land3d, Takeoff2d1, Takeoff2d2, Takeoff3d1, Takeoff3d2, Wings2d, Wings3d,
}

/// <summary>
/// The original's sounds, read at run time from <c>VBFlight.pcm</c> in its Workshop folder: one raw file of 33 Fallout 4 clips end to end,
/// mono, 16-bit, 48,000 samples a second. Where each clip starts and how long it is comes from the original's own table (in VertibirdFlight.dll's
/// data, read once offline on 2026-12-16 and written here as numbers); the file's size must match it to the byte, so a changed file switches the
/// sounds off instead of playing the wrong parts. Nothing of the original is shipped. The clips the port plays are read on a background thread
/// at start (about 9 MB); until then, and without the file, nothing plays.
/// </summary>
internal static class Sounds
{
    internal const string FileName = "VBFlight.pcm";

    /// <summary>The file the table was read for: its size in bytes, and its samples a second.</summary>
    internal const long FileSize = 30_046_338;
    internal const int Rate = 48_000;

    /// <summary>
    /// Byte offset and byte length of each clip (<see cref="Sfx"/> order), from VertibirdFlight.dll's table (entries of name, offset, length).
    /// </summary>
    internal static readonly (int Offset, int Length)[] Table =
    [
        (0, 507904), // drs_vertibirdflight_load_close_01
        (507904, 794624), // drs_vertibirdflight_load_open_01
        (1302528, 102540), // fst_armorpower_dirt_walk_3rd_01
        (1405068, 111456), // fst_armorpower_dirt_walk_3rd_02
        (1516524, 98082), // fst_armorpower_dirt_walk_3rd_03
        (1614606, 75790), // fst_armorpower_dirt_walk_3rd_04
        (1690396, 196164), // itm_special_minigunvertibirdmount_up
        (1886560, 468116), // npc_human_veritibirdenter_powerarmor_01
        (2354676, 2358186), // obj_vertibird_engine_a_2d_01_lpm
        (4712862, 626364), // obj_vertibird_engine_a_3d_01_lpm
        (5339226, 941662), // obj_vertibird_engine_a_3d_02_lpm
        (6280888, 1361354), // obj_vertibird_engine_b_3d_01_lpm
        (7642242, 1247972), // obj_vertibird_engine_b_3d_02_lpm
        (8890214, 1972920), // obj_vertibird_engine_c_3d_01_lpm
        (10863134, 1033670), // obj_vertibird_engine_c_3d_02_lpm
        (11896804, 1163344), // obj_vertibird_engine_c_3d_03_lpm
        (13060148, 1175372), // obj_vertibird_engine_d_3d_01_lpm
        (14235520, 1281226), // obj_vertibird_engine_d_3d_02_lpm
        (15516746, 1236226), // obj_vertibird_engine_d_3d_03_lpm
        (16752972, 516096), // obj_vertibird_engine_start_01_2d
        (17269068, 512698), // obj_vertibird_engine_start_01_3d
        (17781766, 1785856), // obj_vertibird_engine_stop_01_2d
        (19567622, 1961622), // obj_vertibird_engine_stop_01_3d
        (21529244, 450560), // obj_vertibird_hook_retract_01_2d
        (21979804, 405700), // obj_vertibird_hook_retract_01_3d
        (22385504, 1150976), // obj_vertibird_land_2d_01
        (23536480, 1127934), // obj_vertibird_land_3d_01
        (24664414, 1212416), // obj_vertibird_takeoff_2d_01
        (25876830, 1163264), // obj_vertibird_takeoff_2d_02
        (27040094, 1212640), // obj_vertibird_takeoff_3d_01
        (28252734, 1172516), // obj_vertibird_takeoff_3d_02
        (29425250, 286720), // obj_vertibird_wings_extend_01_2d
        (29711970, 334368), // obj_vertibird_wings_extend_01_3d
    ];

    /// <summary>
    /// The clips the port plays: the cabin doors, the four power armour footsteps, the engine's loop, start and stop, the landing, the take-off
    /// and the wings, all the 3D (world) versions.
    /// </summary>
    internal static readonly Sfx[] Used =
    [
        Sfx.DoorClose, Sfx.DoorOpen, Sfx.Step1, Sfx.Step2, Sfx.Step3, Sfx.Step4, Sfx.EngineC3d1, Sfx.Start3d, Sfx.Stop3d, Sfx.Land3d, Sfx.Takeoff3d1,
        Sfx.Wings3d,
    ];

    /// <summary>The engine's loop: how much of its end is blended into its start so the seam is not heard (a quarter second).</summary>
    const int LoopFade = Rate / 4;

    /// <summary>
    /// The read clips (null until read); the engine's is its seamless loop.
    /// </summary>
    static readonly short[]?[] s_clips = new short[]?[Table.Length];

    /// <summary>
    /// What was read, or why nothing was (the status line).
    /// </summary>
    internal static volatile string Note = "not read yet";

    static int s_started;

    /// <summary>
    /// Reads the used clips from the original's folder on a background thread (once). Without the folder, or with a file of another size, the
    /// sounds stay off.
    /// </summary>
    internal static void Start(string? folder)
    {
        if (Interlocked.Exchange(ref s_started, 1) != 0) return;

        if (folder is null)
        {
            Note = "off: the original's folder was not found";
            return;
        }

        string path = Path.Combine(folder, FileName);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            Note = $"off: {FileName} is missing";
            return;
        }

        if (file.Length != FileSize)
        {
            Note = $"off: {FileName} is {file.Length} bytes, not the {FileSize} this port was made for (the original changed)";
            return;
        }

        Note = "reading";
        Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(path);
                long bytes = 0;
                foreach (var clip in Used)
                {
                    var samples = Read(stream, clip);
                    s_clips[(int)clip] = clip == Sfx.EngineC3d1 ? Loop(samples, LoopFade) : samples;
                    bytes += Table[(int)clip].Length;
                }

                Note = $"{Used.Length} clips of {FileName} ({bytes / 1048576.0:0.0} MB)";
            }
            catch (Exception e)
            {
                Note = $"off: {FileName} could not be read ({e.GetType().Name}: {e.Message})";
            }
        });
    }

    /// <summary>
    /// One clip's samples from the open file.
    /// </summary>
    internal static short[] Read(Stream file, Sfx clip)
    {
        var (offset, length) = Table[(int)clip];
        var bytes = new byte[length];
        file.Seek(offset, SeekOrigin.Begin);
        file.ReadExactly(bytes);
        var samples = new short[length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
        return samples;
    }

    /// <summary>
    /// A clip made into a seamless loop: its last <paramref name="fade"/> samples are blended into its first, and it then starts after them, so
    /// that playing it round and round never jumps.
    /// </summary>
    internal static short[] Loop(short[] s, int fade)
    {
        if (s.Length <= 2 * fade) return s;

        var loop = new short[s.Length - fade];
        Array.Copy(s, fade, loop, 0, s.Length - 2 * fade);
        for (int k = 0; k < fade; k++)
        {
            float t = (k + 1) / (float)fade;
            loop[s.Length - 2 * fade + k] = (short)Math.Clamp(s[s.Length - fade + k] * (1 - t) + s[k] * t, short.MinValue, short.MaxValue);
        }

        return loop;
    }

    /// <summary>
    /// A clip's samples once read (null before, or with the sounds off).
    /// </summary>
    internal static short[]? Samples(Sfx clip) => s_clips[(int)clip];

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Playing (host thread)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One clip played once, then silence (the player stops it when it is over), or round and round.
    /// </summary>
    internal sealed class ClipStream(short[] samples, bool loop) : ISampleStream
    {
        int _at;

        public void Read(Span<float> buffer)
        {
            const float scale = 1f / 32768f;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (_at >= samples.Length)
                {
                    if (!loop)
                    {
                        buffer[i..].Clear();
                        return;
                    }

                    _at = 0;
                }

                buffer[i] = samples[_at++] * scale;
            }
        }
    }

    /// <summary>
    /// The clips playing once, with the real time they end at (then stopped).
    /// </summary>
    static readonly List<(ModStream Stream, double Until)> s_once = [];

    static double s_clock;

    /// <summary>
    /// How many clips were started (the status line).
    /// </summary>
    internal static int Started;

    /// <summary>
    /// Once a frame: the clock moves on and clips that are over are stopped.
    /// </summary>
    internal static void Update(ModContext c, double seconds)
    {
        s_clock += seconds;
        for (int i = s_once.Count - 1; i >= 0; i--)
        {
            var (stream, until) = s_once[i];
            if (stream.Alive && until > s_clock) continue;

            if (stream.Alive) c.Streams.Stop(stream, 0.05f);
            s_once.RemoveAt(i);
        }
    }

    /// <summary>
    /// Plays <paramref name="clip"/> once at <paramref name="at"/>, heard to <paramref name="reach"/> units, when the sounds are on, the clip is
    /// read, and the place is within earshot; null otherwise (and always without audio, as headless).
    /// </summary>
    internal static ModStream? Once(ModContext c, Sfx clip, Vector3 at, float volumeDb, float reach) =>
        Samples(clip) is { } samples ? Once(c, samples, Rate, at, volumeDb, reach) : null;

    /// <summary>
    /// Plays <paramref name="samples"/> (mono, <paramref name="rate"/> a second) once at <paramref name="at"/>, as <see cref="Once(ModContext, Sfx,
    /// Vector3, float, float)"/> (1.2: the laser shots, 32 kHz).
    /// </summary>
    internal static ModStream? Once(ModContext c, short[] samples, int rate, Vector3 at, float volumeDb, float reach)
    {
        if (!Options.Current.Sounds || c.Streams.HeardDistanceSquared(at) > reach * reach) return null;

        var stream = c.Streams.Play(new ClipStream(samples, false), rate, at, volumeDb, reach);
        if (stream is null) return null;

        Started++;
        s_once.Add((stream, s_clock + samples.Length / (double)rate + 0.25));
        return stream;
    }

    /// <summary>
    /// Plays <paramref name="clip"/> round and round at <paramref name="at"/> until stopped (null as <see cref="Once"/>, but the place's distance
    /// is not asked: a loop is moved with what makes it).
    /// </summary>
    internal static ModStream? Loop(ModContext c, Sfx clip, Vector3 at, float volumeDb, float reach)
    {
        if (!Options.Current.Sounds || Samples(clip) is not { } samples) return null;

        var stream = c.Streams.Play(new ClipStream(samples, true), Rate, at, volumeDb, reach);
        if (stream is not null) Started++;
        return stream;
    }

    // -------------------------------------------------------------------------------------------------------------------------------------------
    // Footsteps of driven power armour (host thread)
    // -------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// How far a suit walks per footstep (units; a T-45's stride) when its legs play no clip with footfalls, and how fast it may move and still be
    /// walking (faster: it rides the Vertibird or is placed).
    /// </summary>
    const float StepLength = 13, WalkingSpeedMax = 80;

    /// <summary>
    /// A leg layer this light or lighter steps on no footfall (the legs are fading in or out).
    /// </summary>
    const float StepWeight = 0.3f;

    /// <summary>
    /// Per driven suit: where it was last frame, how far it has walked since its last footstep (the fallback), which step comes next, and the
    /// leg layer it stepped on last frame and that layer's share of its cycle then.
    /// </summary>
    static readonly Dictionary<CharacterId, (Vector3 At, float Walked, int Next, string? Layer, float Share)> s_walk = [];

    static int s_walkWorld = -1;

    /// <summary>
    /// The footfalls of the game's animation records by name: the shares of the clip where each record's "Footsteps" events sit (the records'
    /// "events" and "animation events" lists, as Meitou's AnimationSoundEvents reads them for the game's own steps). Built once from the data.
    /// </summary>
    static volatile Dictionary<string, float[]>? s_footfalls;

    /// <summary>
    /// The footfall table (empty before the data is known).
    /// </summary>
    internal static IReadOnlyDictionary<string, float[]> Footfalls(Meitou.Data.GameDatabase? db)
    {
        if (s_footfalls is { } known) return known;
        if (db is null) return new Dictionary<string, float[]>();
        var table = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (var type in new[] { Meitou.Data.Fcs.FcsRecordType.Animation, Meitou.Data.Fcs.FcsRecordType.AnimalAnimation })
            foreach (var record in db.OfType(type))
            {
                List<float>? steps = null;
                foreach (var list in new[] { "events", "animation events" })
                    foreach (var reference in record.GetReferences(list))
                        if (db.Find(reference.TargetStringId) is { Type: Meitou.Data.Fcs.FcsRecordType.AnimationEvent } ev && ev.GetString("event") == "Footsteps")
                        {
                            float share = reference.Values.Value0 * 0.01f;
                            if (!(steps ??= []).Contains(share)) steps.Add(share);
                        }
                if (steps is null || table.ContainsKey(record.Name)) continue;
                steps.Sort();
                table[record.Name] = [.. steps];
            }
        s_footfalls = table;
        return table;
    }

    /// <summary>
    /// The footfalls passed going from <paramref name="from"/> to <paramref name="to"/> on a looping clip (shares of the cycle), at most two.
    /// </summary>
    internal static int Passed(float[] footfalls, float from, float to)
    {
        int n = 0;
        foreach (float f in footfalls)
        {
            bool passed = to >= from ? f > from && f <= to : f > from || f <= to;
            if (passed && ++n == 2) break;
        }
        return n;
    }

    /// <summary>
    /// Each frame, for each driven suit in the snapshot: one of the original's four Fallout 4 power armour steps in turn, on its own feet, heard
    /// to 60 m. 1.3.3: a step falls where the game's own step falls, when the heaviest leg layer passes a footfall of its record (the tester:
    /// "footstep audio and movement speed are not synced"; 1.0 to 1.3.2 stepped every 13 units walked, out of time with the legs and with the
    /// game's own steps). Legs with no footfalls in the data keep the old 13 units.
    /// </summary>
    internal static void Footsteps(ModFrame frame, ModContext c, IReadOnlySet<CharacterId> driven)
    {
        if (frame.WorldNumber != s_walkWorld)
        {
            s_walk.Clear();
            s_walkWorld = frame.WorldNumber;
        }

        if (!Options.Current.Sounds || driven.Count == 0 || frame.Seconds <= 0)
        {
            if (s_walk.Count > 0 && driven.Count == 0) s_walk.Clear();
            return;
        }

        var footfalls = Footfalls(GunPose.Db);
        foreach (var ch in frame.Snapshot.Characters)
        {
            if (!driven.Contains(ch.Id)) continue;

            // The leg layer the game steps on: the heaviest with footfalls.
            string? layer = null;
            float share = 0, weight = 0;
            float[]? falls = null;
            foreach (var l in ch.Animations)
                if (l.Weight > weight && l.Length > 0 && footfalls.TryGetValue(l.Name, out var f))
                    (layer, share, weight, falls) = (l.Name, Math.Clamp(l.Time / l.Length, 0, 1), l.Weight, f);

            var at = ch.Position;
            if (!s_walk.TryGetValue(ch.Id, out var w))
            {
                s_walk[ch.Id] = (at, 0, (ch.Id.Slot & 3), layer, share);
                continue;
            }

            float moved = new Vector2(at.X - w.At.X, at.Z - w.At.Z).Length();
            bool walking = ch.HeldBy.IsNone && moved / frame.Seconds < WalkingSpeedMax;
            int next = w.Next, steps = 0;
            float walked = 0;
            if (falls is not null)
            {
                if (walking && weight > StepWeight && layer == w.Layer) steps = Passed(falls, w.Share, share);
            }
            else
            {
                walked = walking ? w.Walked + moved : 0;
                if (walked >= StepLength)
                {
                    walked -= StepLength;
                    steps = 1;
                }
            }

            for (int i = 0; i < steps; i++)
            {
                Once(c, (Sfx)((int)Sfx.Step1 + next), at, -1, 600);
                next = (next + 1) & 3;
                if (GunPose.Trace) c.Log($"footstep c:{ch.Id.Slot}.{ch.Id.Generation} on {(falls is null ? "stride" : $"{layer} {w.Share:0.00}->{share:0.00}")}");
            }

            s_walk[ch.Id] = (at, walked, next, layer, share);
        }
    }
}

/// <summary>
/// The Vertibird's sounds (host thread): its engine round and round while it flies (moved with it), the landing, the engines winding down and
/// the door opening on the ground, the engines starting, the take-off and the door closing as it leaves, the engines winding down as it falls.
/// </summary>
internal static class VertibirdSound
{
    static ModStream? s_engine;
    static VbPhase s_last = VbPhase.None;

    /// <summary>How far the Vertibird is heard (units, times the Sound range setting).</summary>
    const float EngineReach = 2500, EventReach = 2000;

    /// <summary>
    /// Once a frame with the drawn state (null: no Vertibird).
    /// </summary>
    internal static void Frame(ModContext c, VbDraw? cur, VbDraw? prev, double seconds)
    {
        Sounds.Update(c, seconds);
        var phase = cur?.Phase ?? VbPhase.None;
        if (!Options.Current.Sounds || cur is null || phase is VbPhase.None or VbPhase.Called)
        {
            StopEngine(c, 0.5f);
            s_last = phase;
            return;
        }

        var at = cur.Position + new Vector3(0, 30, 0);
        bool air = phase is VbPhase.Inbound or VbPhase.Holding or VbPhase.Cruise or VbPhase.Departing or VbPhase.Landing or VbPhase.TakingOff
            or VbPhase.Crashing;
        if (air && s_engine is not { Alive: true }) s_engine = Sounds.Loop(c, Sfx.EngineC3d1, at, 0, EngineReach);
        else if (!air) StopEngine(c, phase == VbPhase.Landed ? 3f : 0.3f);
        if (s_engine is { Alive: true }) c.Streams.Move(s_engine, at);

        // What happens as a phase begins (not on the first frame after a load, when nothing began).
        if (phase != s_last && s_last != VbPhase.None)
        {
            switch (phase)
            {
                case VbPhase.Landing:
                    Sounds.Once(c, Sfx.Land3d, at, 0, EventReach);
                    break;
                case VbPhase.Landed:
                    Sounds.Once(c, Sfx.Stop3d, at, -2, EventReach);
                    Sounds.Once(c, Sfx.DoorOpen, at, -3, 900);
                    Sounds.Once(c, Sfx.Wings3d, at, -3, 900);
                    break;
                case VbPhase.TakingOff:
                    Sounds.Once(c, Sfx.Start3d, at, 0, EventReach);
                    Sounds.Once(c, Sfx.Takeoff3d1, at, 0, EventReach);
                    Sounds.Once(c, Sfx.DoorClose, at, -3, 900);
                    break;
                case VbPhase.Crashing:
                    Sounds.Once(c, Sfx.Stop3d, at, 2, EventReach);
                    break;
            }
        }

        s_last = phase;
    }

    static void StopEngine(ModContext c, float fade)
    {
        if (s_engine is { Alive: true } engine) c.Streams.Stop(engine, fade);
        s_engine = null;
    }
}
