using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// The suits' Fallout gun poses (1.1): a driven suit with its gun out is drawn in the original's own rifle clips (pa_rifle_*, in the suits'
/// animation file pa_t45_actions.skeleton, read from the original's folder like every other clip) instead of what Kenshi plays under a shot.
/// </summary>
/// <remarks>
/// <para>Why: Meitou aims and shoots with the ANIMATION "aimH" (clip <c>aimshoot</c>), and the suits' skeleton holds a melee power swing under that
/// name (aimshoot, shoot, heavy downcut and bigchopv2 are the same keys there): a suit fired with an uppercut (tester report, 2026-12-16). The
/// original's DLL drew its own gun clips; Meitou 0.33's pose modifiers (docs/modding.md "Pose modifiers") let the port do the same, display
/// only: the simulation, the shots and their timing are the game's.</para>
/// <para>What: aiming, the whole body holds <c>pa_rifle_WPNIdleReady</c>; each shot plays <c>pa_rifle_WPNFireSingleReady</c> (a gun with a
/// magazine of <see cref="AutoShots"/> or more, the minigun and the gatling laser, <c>pa_rifle_WPNFireAutoReady</c> while it keeps firing); a
/// reload plays <c>pa_rifle_Laser_WPNReload</c> (the AER9's own reload clip is the same keys); moving or standing between shots with the gun out,
/// the upper body holds the ready pose over the game's legs. The gun follows the hands: Meitou puts a drawn gun at the race's <c>hands</c>
/// point (tag_righthand).</para>
/// <para>Threads: <see cref="Frame"/> (the host's thread, once a frame) reads the published snapshot and the piloting view and writes the states;
/// <see cref="ResolveBonePose"/> runs on the pose workers and only reads them.</para>
/// </remarks>
internal sealed class GunPose : IPoseModifier
{
    /// <summary>
    /// A gun holding this many shots or more fires in bursts.
    /// </summary>
    internal const int AutoShots = 100;

    internal const string ReadyClip = "pa_rifle_WPNIdleReady", FireSingleClip = "pa_rifle_WPNFireSingleReady",
        FireAutoClip = "pa_rifle_WPNFireAutoReady", ReloadClip = "pa_rifle_Laser_WPNReload";

    /// <summary>
    /// 1.3: out of combat a driven suit keeps its gun in its hands (as the original did): standing, the original's relaxed rifle idle; moving,
    /// the upper body holds the relaxed pose (the last frame of the ready-to-relaxed clip) over the game's legs.
    /// </summary>
    internal const string RelaxedIdleClip = "pa_rifle_PoseA_Idle1", RelaxedHoldClip = "pa_rifle_WPNIdleReady_to_Relaxed";

    /// <summary>
    /// 1.3.3: moving with the gun, the upper body plays the original's own walking and running rifle clips (out of combat the relaxed ones, with
    /// the gun out the ready ones), in step with the legs the game draws. Before, it held one still frame: arms, torso and head "locked in
    /// place" while the legs walked (tester report 2026-12-17).
    /// </summary>
    internal const string WalkRelaxedClip = "pa_rifle_WPNWalkForwardRelaxed", RunRelaxedClip = "pa_rifle_WPNRunForwardRelaxed",
        WalkReadyClip = "pa_rifle_WPNWalkForwardReady", RunReadyClip = "pa_rifle_WPNRunForwardReady";

    /// <summary>
    /// 1.4: the clips one gun is held with. The rifle set is the original's rifle clips (every gun up to 1.3.3); the minigun and the gatling
    /// laser have their own heavy-gun sets (<see cref="HeavyClips"/>, tester report 2026-12-17: "it needs to use the heavy gun animation"),
    /// which have no relaxed idle loop (<see cref="RelaxedIdle"/> null): standing relaxed, the suit holds the end of the lowering clip.
    /// </summary>
    internal sealed record ClipSet(string Name, string Ready, string FireSingle, string FireAuto, string Reload, string? RelaxedIdle, string RelaxedHold,
        string WalkRelaxed, string RunRelaxed, string WalkReady, string RunReady)
    {
        internal bool Heavy => RelaxedIdle is null;
    }

    internal static readonly ClipSet Rifle = new("rifle", ReadyClip, FireSingleClip, FireAutoClip, ReloadClip, RelaxedIdleClip, RelaxedHoldClip,
        WalkRelaxedClip, RunRelaxedClip, WalkReadyClip, RunReadyClip);

    static readonly ConcurrentDictionary<string, ClipSet> s_heavySets = new();

    /// <summary>
    /// A heavy gun's set (its clip names: <c>pa_rifle_&lt;gun&gt;_WPN...</c>).
    /// </summary>
    internal static ClipSet HeavySet(string gun) => s_heavySets.GetOrAdd(gun, g => new ClipSet(g,
        HeavyClips.Clip(g, "WPNIdleReady"), HeavyClips.Clip(g, "WPNFireAutoReady"), HeavyClips.Clip(g, "WPNFireAutoReady"), HeavyClips.Clip(g, "WPNReload"),
        null, HeavyClips.Clip(g, "WPNIdleReady_to_Relaxed"),
        HeavyClips.Clip(g, "WPNWalkForwardRelaxed"), HeavyClips.Clip(g, "WPNRunForwardRelaxed"), HeavyClips.Clip(g, "WPNWalkForwardReady"),
        HeavyClips.Clip(g, "WPNRunForwardReady")));

    /// <summary>
    /// The set a suit's gun is held with: its own heavy set when the original's clips were read and the setting is on, else the rifle set.
    /// </summary>
    internal static ClipSet SetFor(string gunRecord) =>
        Options.Current.HeavyClips && HeavyClips.On && HeavyClips.GunOf(gunRecord) is { } gun && HeavyClips.Has(gun) ? HeavySet(gun) : Rifle;

    /// <summary>
    /// The driven suits whose gun the renderer draws in the hands although the game has it put away (set by <see cref="Frame"/>, replaced whole;
    /// read by <see cref="DrawnPostfix"/> on the host's thread).
    /// </summary>
    internal static volatile IReadOnlySet<CharacterId> HeldOut = new HashSet<CharacterId>();

    /// <summary>
    /// 1.3.2: standing or moving is read from the legs the game draws (the weight of its walking and running layers), not from a speed
    /// sample: 1.3.1's smoothed speed still flipped the pose several times a second as a suit set off or stopped (seen in the trace), and its
    /// legs then disagreed with the pose. Moving above <see cref="MoveLegs"/>, standing again below <see cref="StandLegs"/>.
    /// </summary>
    const float MoveLegs = 0.6f, StandLegs = 0.3f;

    /// <summary>
    /// The game's layers that move the legs (their names' words, lower case).
    /// </summary>
    static readonly HashSet<string> LegWords = ["walk", "jog", "run", "strafe", "newstrafe", "sidestep", "limp", "limprunl", "limprunr", "ninjarun",
        "aimwalk", "stepback", "swim", "swim2", "crawl"];

    /// <summary>
    /// 1.3.2: a switch between two poses (aim, shot, reload, ready, the relaxed idle and the walking hold) blends over this long from the pose
    /// last drawn. Before, every switch faded in from the game's own pose: the suit flashed through Kenshi's walk or the melee swing's end
    /// for a moment (tester report 2026-12-17: "jerks into the reference pose", "do not flow into each other").
    /// </summary>
    internal const double CrossFade = 0.25, AimHold = 0.5;

    /// <summary>
    /// The Meitou aiming record and the suits' clip under it.
    /// </summary>
    const string AimRecord = "aimH", AimClip = "aimshoot";

    /// <summary>
    /// How long a single shot's clip plays (its length), how long a burst's clip keeps playing after the last shot, and the blend into the poses.
    /// </summary>
    const double SingleSeconds = 1.0, AutoHoldSeconds = 0.5, FadeSeconds = 0.15;

    internal enum Kind : byte
    {
        Ready,
        Aim,
        Fire,
        Reload,
        Relaxed,
    }

    /// <summary>
    /// One suit's pose now: the clip, from when (real seconds), looping or not, a fixed share of it (a reload that follows the game's), the whole
    /// body or the upper body, when the gun came out (the blend), and (1.3.3) whether the clip keeps step with the game's legs (a moving clip:
    /// its time is the leg layer's share of its cycle, see <see cref="SyncedShare"/>).
    /// </summary>
    internal sealed record State(Kind Kind, string Clip, double Start, bool Loop, float? Share, bool WholeBody, double Begin, bool Synced = false,
        string? Steady = null)
    {
        /// <summary>
        /// 1.4: the steady clip under a shot or a reload (the legs and hips; the gun's set's ready clip).
        /// </summary>
        internal string SteadyClip => Steady ?? ReadyClip;
    }

    static readonly ConcurrentDictionary<CharacterId, State> s_states = new();

    /// <summary>
    /// The host thread's memory of each suit: shots loaded at the last frame, the last shot, the pose kind and since when, since when the gun is out.
    /// </summary>
    static readonly Dictionary<CharacterId, (int Shots, double Fired, Kind Kind, double Since, double Begin, bool Standing, double Aimed, double Lowered)> s_track = [];

    /// <summary>
    /// Each rig's upper body (Bip01 Spine and every bone under it), by handle; null where the rig has no spine (nothing is posed then).
    /// </summary>
    static readonly ConditionalWeakTable<SkeletonRig, bool[]?> s_upper = new();

    /// <summary>
    /// The suits' hand bone (where the race's <c>hands</c> point holds a drawn gun) by rig; -1 where the rig has none.
    /// </summary>
    static readonly ConditionalWeakTable<SkeletonRig, StrongBox<int>> s_hand = new();

    /// <summary>
    /// The turn of the hand bone that lines a held gun up in the rifle clips: the suits' <c>hands</c> point (pa_melee.phs, on tag_righthand)
    /// holds a gun along the bone's own frame, which in the Fallout clips points the barrel straight up; a quarter turn about the bone's z puts
    /// the barrel ahead and the grip down (worked out from the skeleton and the point: forward (0, 0, 1) and the grip (0, -1, 0) in model space
    /// in WPNIdleReady, WPNFireSingleReady, WPNFireAutoReady and WPNRunForwardReady; the reload clip tips it down and in).
    /// </summary>
    internal static readonly Quaternion GripTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2);

    [ThreadStatic] static ActiveLayer[]? t_layer;

    /// <summary>
    /// Poses given (the status line), and the clips a rig lacked (logged once each).
    /// </summary>
    internal static long Posed;

    static readonly ConcurrentDictionary<string, bool> s_missing = new();

    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>
    /// 1.3.2: the poses run on the game's clock (seconds of game time, set once a frame from the snapshot's tick), so they stop when the game
    /// is paused and keep pace at double and triple speed. 1.3.1 ran them on real time: at triple speed a shot came every third of its clip.
    /// </summary>
    static double s_clock;

    static double Clock => Volatile.Read(ref s_clock);

    /// <summary>
    /// Seconds of game time a tick (Meitou's WorldSettings.TickSeconds).
    /// </summary>
    internal const double TickSeconds = 1.0 / 30;

    /// <summary>
    /// The database the game builds its animation layers with (set at load; the game's layer names are looked up through it so their masks
    /// match the renderer's).
    /// </summary>
    internal static Meitou.Data.GameDatabase? Db;

    /// <summary>
    /// Test aid (1.3.2, <c>fwe trace on|off</c>): logs each suit's gun pose changes with the layers the game plays under it, and every frame a
    /// driven suit with a gun is drawn on the game's own layers alone.
    /// </summary>
    internal static volatile bool Trace;

    static readonly ConcurrentDictionary<CharacterId, string> s_traced = new();

    static string Layers(IEnumerable<(string Name, float Weight, float Time)> layers) =>
        string.Join(", ", layers.Where(l => l.Weight > 0.001f).Select(l => $"{l.Name} {l.Weight:0.00}@{l.Time:0.00}"));

    static void TraceLine(CharacterId id, string what)
    {
        if (s_traced.TryGetValue(id, out var last) && last == what) return;
        s_traced[id] = what;
        FweMeitouMod.Context?.Log($"trace {Now:0.000} [{id.Slot}.{id.Generation}] {what}");
    }

    internal static string Status() => $"gun poses {(Options.Current.GunPoses ? "on" : "off")}: {s_states.Count} suits now, {Posed} poses given, {BasesReplaced} steady bases, {Blends} blends, {GunsLifted} gun parts lifted in the hands ({LiftsMoved} eased); heavy gun clips {(Options.Current.HeavyClips && HeavyClips.On ? "on" : "off")}: {HeavyClips.Note}, added to {HeavyClips.Injected} skeletons"
                                       + (s_missing.IsEmpty ? "" : $", clips missing: {string.Join(", ", s_missing.Keys)}");

    /// <summary>
    /// Once a frame on the host's thread: which driven suits have their gun out and what each is doing (the snapshot's layers and loaded shots).
    /// </summary>
    internal static void Frame(ModFrame frame)
    {
        var view = FweMeitouSystem.Current?.Piloting.View;
        if (!Options.Current.Enabled || !Options.Current.GunPoses || view is not { On: true })
        {
            if (!s_states.IsEmpty) s_states.Clear();
            if (!s_base.IsEmpty) s_base.Clear();
            if (!s_live.IsEmpty) s_live.Clear();
            if (!s_idleMix.IsEmpty) s_idleMix.Clear();
            if (Watched.Count > 0) Watched = new HashSet<CharacterId>();
            s_track.Clear();
            if (HeldOut.Count > 0) HeldOut = new HashSet<CharacterId>();
            return;
        }

        double now = (frame.Snapshot.Tick + Math.Clamp(frame.Alpha, 0, 1)) * TickSeconds;
        if (now < Clock - 1)
        {
            // Another world (a load): every remembered time is from the old clock.
            s_states.Clear();
            s_base.Clear();
            s_live.Clear();
            s_idleMix.Clear();
            s_track.Clear();
        }
        Volatile.Write(ref s_clock, now);
        HashSet<CharacterId>? seen = null, heldOut = null;
        foreach (var c in frame.Snapshot.Characters)
        {
            if (!view.Suits.TryGetValue(c.Id, out var suit) || suit.Phase != SuitPhase.Inside || suit.Gun.Length == 0) continue;

            (seen ??= []).Add(c.Id);
            var set = SetFor(suit.Gun);
            bool known = s_track.TryGetValue(c.Id, out var t);
            if (!known) t = (c.CrossbowShots, -1, Kind.Ready, now, now, true, -1, double.NegativeInfinity);
            if (known && c.CrossbowShots < t.Shots) t.Fired = now;
            t.Shots = c.CrossbowShots;
            t.Standing = Standing(t.Standing, Legs(c.Animations.Select(l => (l.Name, l.Weight))));

            if (!c.RangedDrawn)
            {
                // Put away by the game: shown in the hands, relaxed (the original's suits never carry a gun on the back).
                if (!Options.Current.GunInHands) { s_states.TryRemove(c.Id, out _); s_track[c.Id] = t; continue; }
                (heldOut ??= []).Add(c.Id);
                bool standing = t.Standing;
                if (t.Kind != Kind.Relaxed)
                {
                    t.Since = now;
                    // Put away after a fight (not at first sight): the gun is lowered first (the original's ready-to-relaxed clip).
                    t.Lowered = known ? now : double.NegativeInfinity;
                }
                t.Kind = Kind.Relaxed;
                t.Fired = -1;
                s_track[c.Id] = t;
                var relaxed = RelaxedState(suit.AutoGun, standing, t.Since, t.Begin, t.Lowered, now,
                    MovingClip(suit.AutoGun && !set.Heavy, c.Animations.Select(l => (l.Name, l.Weight)), s_states.TryGetValue(c.Id, out var before) ? before.Clip : null, set), set);
                if (!s_states.TryGetValue(c.Id, out var wasRelaxed) || wasRelaxed != relaxed) s_states[c.Id] = relaxed;
                if (Trace) TraceLine(c.Id, $"Relaxed {relaxed.Clip} {(relaxed.WholeBody ? "whole" : "upper")} weight {Math.Clamp((now - t.Begin) / FadeSeconds, 0, 1):0.0}; game: "
                                           + Layers(c.Animations.Select(l => (l.Name, l.Weight, l.Time))));
                continue;
            }

            bool aiming = false;
            float? reloadShare = null;
            bool reloading = false;
            foreach (var layer in c.Animations)
            {
                if (layer.Weight <= 0) continue;
                if (layer.Name is AimRecord or AimClip) { aiming = true; t.Aimed = now; }
                else if (IsReload(layer.Name, suit.ReloadAnim))
                {
                    reloading = true;
                    // A reload clip as long as the reload (the AER9's, 4 s) gives its share; a short one loops under a longer reload.
                    if (layer.Length >= 2) reloadShare = Math.Clamp(layer.Time / layer.Length, 0, 1);
                }
            }

            // The game's aiming layer drops out between shots for a frame or two: keep aiming for a moment (the whole-body pose flickered).
            if (!aiming && t.Aimed >= 0 && now - t.Aimed < AimHold) aiming = true;

            Kind kind;
            string clip;
            bool loop;
            double fireFor = suit.AutoGun ? AutoHoldSeconds : SingleSeconds;
            if (reloading) (kind, clip, loop) = (Kind.Reload, set.Reload, false);
            else if (t.Fired >= 0 && now - t.Fired < fireFor) (kind, clip, loop) = (Kind.Fire, suit.AutoGun ? set.FireAuto : set.FireSingle, suit.AutoGun);
            else if (aiming) (kind, clip, loop) = (Kind.Aim, set.Ready, true);
            else (kind, clip, loop) = (Kind.Ready, set.Ready, true);

            if (kind != t.Kind) t.Since = now;
            t.Kind = kind;
            s_track[c.Id] = t;

            // 1.3.3: moving with the gun ready (not aiming), the upper body walks or runs with it in step with the legs.
            bool synced = false;
            if (kind == Kind.Ready && !aiming && !t.Standing
                && MovingClip(true, c.Animations.Select(l => (l.Name, l.Weight)), s_states.TryGetValue(c.Id, out var wasReady) ? wasReady.Clip : null, set) is { } moving)
                (clip, synced) = (moving, true);

            // A single shot's clip starts at the shot; a burst runs on from the first shot of the burst.
            double start = kind == Kind.Fire && !suit.AutoGun ? t.Fired : t.Since;
            // 1.3.3: standing, or moving forward in step, the ready pose takes the whole body, legs and hips included (see BasePose).
            bool whole = kind != Kind.Ready || aiming || t.Standing || synced;
            var state = new State(kind, clip, start, loop, kind == Kind.Reload ? reloadShare : null, whole, t.Begin, synced, set == Rifle ? null : set.Ready);
            if (!s_states.TryGetValue(c.Id, out var was) || was != state) s_states[c.Id] = state;
            if (Trace) TraceLine(c.Id, $"{kind} {clip} {(state.WholeBody ? "whole" : "upper")} weight {Math.Clamp((now - t.Begin) / FadeSeconds, 0, 1):0.0}; game: "
                                       + Layers(c.Animations.Select(l => (l.Name, l.Weight, l.Time))));
        }

        if (!Same(HeldOut, heldOut)) HeldOut = heldOut is null ? new HashSet<CharacterId>() : heldOut;
        foreach (var id in s_states.Keys)
            if (seen is null || !seen.Contains(id)) { s_states.TryRemove(id, out _); s_base.TryRemove(id, out _); s_idleMix.TryRemove(id, out _); }
        foreach (var id in s_live.Keys)
            if (seen is null || !seen.Contains(id)) s_live.TryRemove(id, out _);
        Watched = seen is null ? new HashSet<CharacterId>() : seen;
        if (s_track.Count > (seen?.Count ?? 0))
            foreach (var id in s_track.Keys.ToList())
                if (seen is null || !seen.Contains(id)) s_track.Remove(id);
    }

    /// <summary>
    /// How much of the game's pose is walking or running: the summed weight of its layers that move the legs (<see cref="LegWords"/>; the game
    /// plays a gait as a lower and an upper layer, "walk lower" and "walk upper": only the lower one counts).
    /// </summary>
    internal static float Legs(IEnumerable<(string Name, float Weight)> layers)
    {
        float w = 0;
        foreach (var (name, weight) in layers)
        {
            if (weight <= 0) continue;
            var words = name.ToLowerInvariant().Split(' ', '_');
            if (words.Contains("upper")) continue;
            foreach (var word in words)
                if (LegWords.Contains(word)) { w += weight; break; }
        }
        return w;
    }

    /// <summary>
    /// Standing or moving, with hysteresis on the legs' weight: moving above <see cref="MoveLegs"/>, standing below <see cref="StandLegs"/>.
    /// </summary>
    internal static bool Standing(bool standing, float legs) => legs > MoveLegs ? false : legs < StandLegs || standing;

    /// <summary>
    /// A forward gait layer of the game's legs: true walking ("walk lower", "t45_runtime_walk"), false jogging or running ("jog lower", "run lower",
    /// "ninjarun"), null for anything else (an upper-body layer, strafing, stepping back, aiming while walking, swimming).
    /// </summary>
    internal static bool? GaitWalks(string name)
    {
        var words = name.ToLowerInvariant().Split(' ', '_');
        if (words.Contains("upper")) return null;
        if (words.Contains("walk")) return true;
        if (words.Contains("jog") || words.Contains("run") || words.Contains("ninjarun")) return false;
        return null;
    }

    /// <summary>
    /// 1.3.3: the original's moving rifle clip for the game's legs (<paramref name="ready"/>: the gun out or a heavy gun; otherwise the relaxed
    /// hold): its walk while the walking layers outweigh the jogging and running ones, its run otherwise, with a margin before switching from
    /// <paramref name="was"/> (no flicker where the gaits cross). Null when the legs play no forward gait.
    /// </summary>
    internal static string? MovingClip(bool ready, IEnumerable<(string Name, float Weight)> layers, string? was, ClipSet? set = null)
    {
        set ??= Rifle;
        float walkW = 0, runW = 0;
        foreach (var (name, weight) in layers)
        {
            if (weight <= 0) continue;
            switch (GaitWalks(name))
            {
                case true: walkW += weight; break;
                case false: runW += weight; break;
            }
        }
        if (walkW + runW <= 0) return null;
        string walkClip = ready ? set.WalkReady : set.WalkRelaxed, runClip = ready ? set.RunReady : set.RunRelaxed;
        bool walk = was == walkClip ? walkW * 1.5f >= runW : was == runClip ? walkW > runW * 1.5f : walkW >= runW;
        return walk ? walkClip : runClip;
    }

    /// <summary>
    /// Where a moving clip stands so it keeps step with the game's legs, as a share of its cycle: the heaviest forward gait layer's share of its
    /// own cycle (the game plays its gaits synced: walk, jog and run lower share one phase). The game's walk is the original's own walk (the leg
    /// joints within 5 degrees at the same share, FweMeitouCheck gaitprobe); its jog is a slower cut of the run whose feet land 0.04 of a cycle
    /// earlier. Null when the legs play no forward gait or a layer's length is unknown.
    /// </summary>
    internal static float? SyncedShare(IEnumerable<(string Name, float Time, float Weight)> game, Func<string, float> lengthOf, string clip)
    {
        (string Name, float Time, float Weight)? best = null;
        foreach (var l in game)
            if (l.Weight > 0 && GaitWalks(l.Name) is not null && (best is null || l.Weight > best.Value.Weight)) best = l;
        if (best is not { } leg) return null;
        float length = lengthOf(leg.Name);
        if (length <= 0.001f) return null;
        float share = leg.Time / length;
        if (IsRun(clip) && leg.Name.ToLowerInvariant().Split(' ', '_').Contains("jog")) share -= JogLead;
        return share - MathF.Floor(share);
    }

    /// <summary>
    /// The moving clips' lengths in the suits' skeletons (seconds; FweMeitouCheck checks them against both skeletons), for the base layer the
    /// renderer plays under a whole-body moving pose.
    /// </summary>
    internal static float MovingLength(string clip) => IsWalk(clip) ? 1.6f : IsRun(clip) ? 1.0f : 0;

    /// <summary>
    /// A forward walking or running clip of any set (1.4: the heavy sets' last as long as the rifle's, 1.6 s and 1.0 s, the DLL's table).
    /// </summary>
    internal static bool IsWalk(string clip) => clip.EndsWith("_WPNWalkForwardRelaxed", StringComparison.Ordinal) || clip.EndsWith("_WPNWalkForwardReady", StringComparison.Ordinal);

    internal static bool IsRun(string clip) => clip.EndsWith("_WPNRunForwardRelaxed", StringComparison.Ordinal) || clip.EndsWith("_WPNRunForwardReady", StringComparison.Ordinal);

    /// <summary>
    /// The game's jog against the original's run: how much earlier in the cycle the run's feet land (gaitprobe: best shift 0.96).
    /// </summary>
    internal const float JogLead = 0.04f;

    /// <summary>
    /// The out-of-combat hold. 1.3.1: a heavy gun (minigun, gatling laser: <paramref name="heavy"/>) is held in the ready pose, never the rifle's
    /// relaxed clips, which carry a rifle across the chest and twisted the gatling laser (tester report 2026-12-17; the original's own heavy-gun
    /// clips pa_rifle_MachineGun_* and pa_rifle_GatlingLaser_* are baked into its T45Pilot-placement.dll, not in any skeleton file).
    /// </summary>
    /// <remarks>1.3.2: after a fight the gun is lowered with the original's ready-to-relaxed clip (<see cref="LowerSeconds"/>, whole body standing,
    /// upper body moving) and the idle then starts at its first frame, which is that clip's last (1.3.1 cut straight to the idle). Moving, the upper
    /// body stayed at the clip's end; 1.3.3: moving forward it plays <paramref name="moving"/> in step with the legs (<see cref="MovingClip"/>; the
    /// still frame stays for other ways of moving, strafing or stepping back).</remarks>
    /// <remarks>1.4: with its own heavy set (<paramref name="set"/>) a heavy gun is lowered and carried as the rifle is, with its set's clips;
    /// standing it holds the lowering clip's last frame (the heavy sets have no relaxed idle loop). The 1.3.1 hold stays for a heavy gun on the
    /// rifle set (the original's DLL not read, or the setting off).</remarks>
    internal static State RelaxedState(bool heavy, bool standing, double since, double begin, double lowered = double.NegativeInfinity, double now = 0,
        string? moving = null, ClipSet? set = null)
    {
        set ??= Rifle;
        string? steady = set == Rifle ? null : set.Ready;
        if (heavy && !set.Heavy)
            return !standing && moving is not null ? new State(Kind.Relaxed, moving, since, true, null, true, begin, true, steady)
                : new State(Kind.Relaxed, set.Ready, since, true, null, standing, begin, false, steady);
        bool lowering = now - lowered < LowerSeconds;
        double from = double.IsFinite(lowered) ? lowered : since - LowerSeconds;
        if (!standing)
            return !lowering && moving is not null ? new State(Kind.Relaxed, moving, since, true, null, true, begin, true, steady)
                : new State(Kind.Relaxed, set.RelaxedHold, from, false, null, false, begin, false, steady);
        if (lowering || set.RelaxedIdle is not { } idle) return new State(Kind.Relaxed, set.RelaxedHold, from, false, null, true, begin, false, steady);
        return new State(Kind.Relaxed, idle, double.IsFinite(lowered) ? lowered + LowerSeconds : since, true, null, true, begin, false, steady);
    }

    /// <summary>
    /// The length of the ready-to-relaxed clip (checked against the clip by FweMeitouCheck).
    /// </summary>
    internal const double LowerSeconds = 1.0;

    static bool Same(IReadOnlySet<CharacterId> a, HashSet<CharacterId>? b) => b is null ? a.Count == 0 : a.Count == b.Count && b.All(a.Contains);

    /// <summary>
    /// <c>Meitou.Game.Host.WorldSync.CharacterFeed.Drawn(...)</c> (private; builds what the renderer draws of a character), or null.
    /// </summary>
    /// <summary>
    /// Meitou's CharacterContent.AttachToBone (private): where an asset's part hangs on its bone.
    /// </summary>
    internal static System.Reflection.MethodBase? AttachTarget() =>
        HarmonyLib.AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterContent") is { } content ? HarmonyLib.AccessTools.Method(content, "AttachToBone") : null;

    /// <summary>
    /// 1.3.2: guns held higher in a suit's hands, by record: the shift in the gun mesh's own frame (its +x is down in the suits' rifle clips).
    /// The AER9 laser rifle's receiver ran through the middle of the T-45's big gauntlet fist, with the gun's body hanging below it (tester
    /// reports 2026-12-16 "a bit low" and 2026-12-17 "under the hands rather than in them"): lifted so the fist holds its grip. 1.4: 0.1 lower
    /// in every pose (tester report 2026-12-17: "lower laser rifle position offset by 0.1"; 1.3.3 lifted it 0.8).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Vector3> HoldShift = new Dictionary<string, Vector3>
    {
        ["5200112-Kenshi_Nora.mod"] = new(-0.7f, 0, 0),
    };

    /// <summary>
    /// 1.3.3: the same guns' shift in the relaxed idle (<see cref="RelaxedIdleClip"/>; tester 2026-12-17: "move laser rifle position offset down
    /// by 0.2 in idle", while it sits right when moving). Every other pose keeps <see cref="HoldShift"/>; a switch eases from one to the other
    /// over <see cref="CrossFade"/>, as the pose does.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Vector3> IdleShift = new Dictionary<string, Vector3>
    {
        ["5200112-Kenshi_Nora.mod"] = new(-0.5f, 0, 0),
    };

    /// <summary>
    /// A lifted gun part: Meitou's AssetPart and its offset on the hand bone in every pose but the relaxed idle (<see cref="High"/>, what
    /// <see cref="AttachPostfix"/> writes when the part is built) and in that idle (<see cref="Low"/>), and the share of the way to the idle one
    /// last written.
    /// </summary>
    internal sealed class Lifted(object part, Matrix4x4 high, Matrix4x4 low)
    {
        public readonly object Part = part;
        public readonly Matrix4x4 High = high, Low = low;
        public float Written;
    }

    /// <summary>
    /// The lifted gun parts of each suit's look (Meitou builds a character's parts once per look; a new look builds new parts).
    /// </summary>
    static readonly ConditionalWeakTable<CharacterAppearance, List<Lifted>> s_lifted = new();

    /// <summary>
    /// Per suit: the share of the way from the lifted hold to the idle one (0 to 1) and when it was set.
    /// </summary>
    static readonly ConcurrentDictionary<CharacterId, (float Mix, double At)> s_idleMix = new();

    /// <summary>
    /// Gun parts eased between their two holds (the status line).
    /// </summary>
    internal static long LiftsMoved;

    static System.Reflection.FieldInfo? s_offset;

    /// <summary>
    /// Gun parts lifted in the hands (the status line).
    /// </summary>
    internal static long GunsLifted;

    /// <summary>
    /// Lifts a <see cref="HoldShift"/> gun in a suit's hands: its mesh, its magazine meshes and its loaded bolts alike (every part of the gun's
    /// record on the <c>hands</c> point, as Meitou attaches them). Harmony matches the parameters by name; <paramref name="ap"/> is Meitou's
    /// internal AssetPart.
    /// </summary>
    internal static void AttachPostfix(object ap, CharacterAppearance c, CharacterPart part)
    {
        if (!Options.Current.Enabled || !Options.Current.GunPoses) return;
        if (part.Point != "hands" || part.Shown != WeaponShown.RangedDrawn || part.BindPose.HasValue) return;
        if (!HoldShift.TryGetValue(part.Record.StringId, out var shift)) return;
        if (c.Race?.StringId is not { } race || !Piloting.SuitRaces.Contains(race)) return;
        if (!c.AttachmentPoints.TryGetValue("hands", out var point) || point is null) return;
        if ((s_offset ??= ap.GetType().GetField("Offset")) is not { } field || field.FieldType != typeof(Matrix4x4)) return;
        var high = HeldOffset(point.Rotation, point.Position + part.PointOffset, part.Local, shift);
        field.SetValue(ap, high);
        Interlocked.Increment(ref GunsLifted);
        if (IdleShift.TryGetValue(part.Record.StringId, out var idle))
        {
            var parts = s_lifted.GetValue(c, _ => []);
            lock (parts)
            {
                parts.RemoveAll(p => ReferenceEquals(p.Part, ap));
                parts.Add(new Lifted(ap, high, HeldOffset(point.Rotation, point.Position + part.PointOffset, part.Local, idle)));
            }
        }
    }

    /// <summary>
    /// A gun part's place on the hand bone as Meitou computes it (the point's turn and place; the part's own placement first), with the gun
    /// shifted by <paramref name="shift"/> in its own frame.
    /// </summary>
    internal static Matrix4x4 HeldOffset(Quaternion pointRotation, Vector3 pointPosition, Matrix4x4? local, Vector3 shift) =>
        (local ?? Matrix4x4.Identity) * Matrix4x4.CreateTranslation(shift) * Matrix4x4.CreateFromQuaternion(pointRotation) * Matrix4x4.CreateTranslation(pointPosition);

    internal static System.Reflection.MethodBase? DrawnTarget() =>
        HarmonyLib.AccessTools.TypeByName("Meitou.Game.Host.WorldSync.CharacterFeed") is { } feed ? HarmonyLib.AccessTools.Method(feed, "Drawn") : null;

    /// <summary>
    /// Draws a driven suit's put-away gun in its hands (display only: the game still has it put away). Harmony matches <c>c</c> by name.
    /// </summary>
    internal static void DrawnPostfix(CharacterSnapshot c, ref Meitou.Game.Rendering.Frame.CharacterInstance __result)
    {
        if (Trace && (s_states.IsEmpty || !s_states.ContainsKey(c.Id)) && FweMeitouSystem.Current?.Piloting.View is { } v
            && v.Suits.TryGetValue(c.Id, out var driven) && driven.Phase == SuitPhase.Inside && driven.Gun.Length > 0)
            TraceLine(c.Id, "no gun pose: drawn on the game's layers: " + Layers(__result.Poses.Select(p => (p.Animation, p.Weight, p.Time))));
        if (s_live.TryGetValue(c.Id, out var live)) Volatile.Write(ref live.Game, __result.Poses.ToArray());
        if (s_states.IsEmpty || !s_states.TryGetValue(c.Id, out var state)) return;

        // 1.3.3: a moving clip keeps step with the legs the game plays (the drawn layers' times, the snapshot's lengths).
        float? share = null;
        if (state.Synced)
        {
            var animations = c.Animations;
            share = SyncedShare(__result.Poses.Select(p => (p.Animation, p.Time, p.Weight)),
                name => { foreach (var l in animations) if (l.Name == name) return l.Length; return 0; }, state.Clip);
            (live ??= s_live.GetOrAdd(c.Id, _ => new Live())).Share = share ?? -1;
        }

        var held = HeldOut;
        if (held.Count > 0 && !c.RangedDrawn && held.Contains(c.Id)) __result = __result with { WeaponDrawn = true, RangedDrawn = true };
        if (s_lifted.TryGetValue(__result.Appearance, out var lifted)) Ease(c.Id, lifted, state.Clip == RelaxedIdleClip, Clock);

        // 1.3.2: under a whole-body gun pose the suit's base animation is the pose's own steady clip, not the game's layers (see BasePose).
        if (BasePose(state, Clock, share) is { } pose && !s_missing.ContainsKey(pose.Animation))
        {
            var one = s_base.GetOrAdd(c.Id, _ => new Meitou.Game.Rendering.Frame.CharacterPose[1]);
            one[0] = pose;
            __result = __result with { Poses = one };
            Interlocked.Increment(ref BasesReplaced);
        }
    }

    /// <summary>
    /// Moves a suit's lifted gun parts toward the relaxed idle's hold (<paramref name="idle"/>) or the lifted one, the whole way in
    /// <see cref="CrossFade"/> (at once the first time the suit is seen). Meitou reads a part's offset each time it poses the suit; the two
    /// offsets differ only in their place, so a frame that reads one half-written stands between them.
    /// </summary>
    internal static float Ease(CharacterId id, List<Lifted> parts, bool idle, double now)
    {
        float target = idle ? 1 : 0;
        float mix = target;
        if (s_idleMix.TryGetValue(id, out var was))
        {
            float step = (float)Math.Clamp((now - was.At) / CrossFade, 0, 1);
            mix = target > was.Mix ? Math.Min(target, was.Mix + step) : Math.Max(target, was.Mix - step);
        }
        s_idleMix[id] = (mix, now);
        if (s_offset is not { } field) return mix;
        lock (parts)
            foreach (var p in parts)
                if (p.Written != mix)
                {
                    field.SetValue(p.Part, Matrix4x4.Lerp(p.High, p.Low, mix));
                    p.Written = mix;
                    Interlocked.Increment(ref LiftsMoved);
                }
        return mix;
    }

    /// <summary>
    /// 1.3.2 (the suit "jolts and gyrates when shooting", owner 2026-12-17; the 1.3.0 and 1.3.1 fixes did not reach it): the game's pose code
    /// takes a pose modifier's rotations for every bone it sets but a POSITION only for a root bone (PoseScratch.ApplyOverride). In the suits'
    /// skeleton the hips (Bip01) hang under "root", so their place kept coming from the layers the game plays itself, and on a suit those are
    /// melee clips under the ranged names: aiming and shooting play <c>aimshoot</c> (a power swing whose hips travel 3.1 units round a loop
    /// every 1.83 s) and a crossbow reload <c>reload 1-3</c> (hips 3.9 units). The suit's body was turned as the rifle clips say but carried
    /// round that loop: a jolt with each shot and a gyration while it kept aiming. So while the pose covers the whole body, the suit's base
    /// layer is the pose's own clip (a shot or reload: the steady ready pose that holds the legs) at the pose's time, and its hips sit where the
    /// Fallout clip puts them. Moving with the upper body posed, the game's legs (and their walk) stay.
    /// </summary>
    internal static Meitou.Game.Rendering.Frame.CharacterPose? BasePose(State state, double now, float? share = null) =>
        !state.WholeBody ? null
        : state.Kind is Kind.Fire or Kind.Reload ? new(state.SteadyClip, (float)(now - state.Begin), 1)
        : state.Synced && share is { } s && MovingLength(state.Clip) is > 0 and var length ? new(state.Clip, Math.Min(s * length, length - 0.001f), 1)
        : new(state.Clip, (float)(state.Share is { } ? 0 : now - state.Start), 1);

    /// <summary>
    /// The driven suits with a gun (set by <see cref="Frame"/>): their final pose is read back each time they are drawn (<see cref="ModifyPalette"/>).
    /// </summary>
    internal static volatile IReadOnlySet<CharacterId> Watched = new HashSet<CharacterId>();

    /// <summary>
    /// One suit's memory on the pose workers: the pose last drawn (every bone, read back from the skin), the pose a switch blends from and
    /// when it began, the base the suit stood on, and the game's own layers this frame (from <see cref="DrawnPostfix"/>).
    /// </summary>
    internal sealed class Live
    {
        public int Bones;
        public Quaternion[] Drawn = [];
        public Vector3[] DrawnAt = [];
        public bool HasDrawn;
        public double DrawnClock;
        public (Kind, string, bool)? Shape;
        public Quaternion[] From = [];
        public Vector3[] FromAt = [];
        public double FadeAt = -1;
        public Meitou.Game.Rendering.Frame.CharacterPose[]? FromBase, LastBase;
        public Meitou.Game.Rendering.Frame.CharacterPose[]? Game;

        /// <summary>
        /// 1.3.3: a moving clip's share of its cycle this frame (kept in step with the game's legs, see <see cref="SyncedShare"/>), or -1.
        /// </summary>
        public float Share = -1;
    }

    static readonly ConcurrentDictionary<CharacterId, Live> s_live = new();

    /// <summary>
    /// Switches blended (the status line).
    /// </summary>
    internal static long Blends;

    /// <summary>
    /// Each posed suit's one-layer base (reused, as the game reuses its own per slot).
    /// </summary>
    static readonly ConcurrentDictionary<CharacterId, Meitou.Game.Rendering.Frame.CharacterPose[]> s_base = new();

    /// <summary>
    /// Frames a suit was drawn on its pose's own base layer (the status line).
    /// </summary>
    internal static long BasesReplaced;

    /// <summary>
    /// Offline checks only: a suit's pose state.
    /// </summary>
    internal static void PutForCheck(CharacterId id, State state) => s_states[id] = state;

    /// <summary>
    /// For FweMeitouCheck: the game clock, and the game's own layers for a suit (as <see cref="DrawnPostfix"/> keeps them).
    /// </summary>
    internal static void SetClockForCheck(double seconds) => Volatile.Write(ref s_clock, seconds);

    internal static void PutGameForCheck(CharacterId id, Meitou.Game.Rendering.Frame.CharacterPose[] game) => s_live.GetOrAdd(id, _ => new Live()).Game = game;

    internal static void WatchForCheck(CharacterId id) => Watched = new HashSet<CharacterId> { id };

    internal static Live? LiveForCheck(CharacterId id) => s_live.TryGetValue(id, out var live) ? live : null;

    internal static void ForgetForCheck() { s_live.Clear(); s_states.Clear(); s_base.Clear(); }

    /// <summary>
    /// Whether a playing layer is the gun's reload: its crossbow's reload record, or a reload clip by name.
    /// </summary>
    internal static bool IsReload(string layer, string reloadAnim) =>
        reloadAnim.Length > 0 && layer == reloadAnim || layer.StartsWith("reload", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A posing suit keeps posing every frame (the shot clips move while the game's clip may stand still).
    /// </summary>
    public bool NeedsRepose(long characterKey) => !s_states.IsEmpty && IdOf(characterKey) is { } id && s_states.ContainsKey(id);

    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        // Another modifier's pose (a ragdoll) wins; a portrait shows the game's.
        if (current is not null || context.IsPortrait || s_states.IsEmpty) return current;
        if (IdOf(context.CharacterKey) is not { } id || !s_states.TryGetValue(id, out var state)) return current;

        var rig = context.Rig;
        if (LayerOf(rig, state.Clip, own: true) is not { } layer)
        {
            s_missing.TryAdd(state.Clip, true);
            return current;
        }

        bool[]? mask = null;
        if (!state.WholeBody && (mask = s_upper.GetValue(rig, UpperBody)) is null) return current;

        double now = Clock;
        float length = Math.Max(layer.Clip.Length, 0.001f);
        var live = s_live.GetOrAdd(id, _ => new Live());
        float time = state.Synced && live.Share >= 0 ? Math.Min(live.Share * length, length - 0.001f)
            : state.Share is { } share ? share * length
            : state.Loop ? (float)((now - state.Start) % length)
            : (float)Math.Min(now - state.Start, length - 0.001);
        if (time < 0) time = 0;

        // 1.3: a shot or a reload moves the hips (Bip01: 2.5 deg a shot, 8 deg in the reload) and, with no foot placement here, every bone under
        // them: the whole suit jolted with each shot (tester report 2026-12-16). Below the spine the steady ready pose holds; the shot plays above.
        LayerDef? steady = state.WholeBody && state.Kind is Kind.Fire or Kind.Reload ? LayerOf(rig, state.SteadyClip, own: true) : null;
        bool[]? upper = steady is null ? null : s_upper.GetValue(rig, UpperBody);
        if (upper is null) steady = null;

        var one = t_layer ??= new ActiveLayer[1];
        one[0] = new ActiveLayer(layer, time, 1);
        var scratch = rig.Rent();
        var still = steady is null ? null : rig.Rent();
        try
        {
            scratch.PoseDerived(null, one);
            if (still is not null)
            {
                one[0] = new ActiveLayer(steady!, (float)((now - state.Begin) % Math.Max(steady!.Clip.Length, 0.001f)), 1);
                still.PoseDerived(null, one);
            }
            var pose = new BonePose(rig.BoneCount)
            {
                // With nothing drawn yet to blend from, the pose fades in from the game's (the first frames of a suit).
                Weight = live.HasDrawn && Math.Abs(now - live.DrawnClock) < 0.5 ? 1 : (float)Math.Clamp((now - state.Begin) / FadeSeconds, 0, 1),
            };
            for (int h = 0; h < rig.BoneCount; h++)
            {
                if (mask is not null && !mask[h]) continue;
                pose.Set[h] = true;
                var from = still is not null && !upper![h] ? still : scratch;
                pose.Rotation[h] = from.DerivedRotation[h];
                if (rig.Parent[h] < 0) pose.Position[h] = from.DerivedPosition[h];
            }

            // The hands point sits on tag_righthand itself (pa_melee.phs: bone-local (0, 0, 0)), so turning the bone turns the gun about its hold.
            int hand = s_hand.GetValue(rig, r => new StrongBox<int>(r.Handle("tag_righthand") ?? -1)).Value;
            if (hand >= 0 && pose.Set[hand]) pose.Rotation[hand] = Quaternion.Normalize(pose.Rotation[hand] * GripTurn);

            Blend(rig, live, state, pose, now);
            Interlocked.Increment(ref Posed);
            return pose;
        }
        finally
        {
            one[0] = default;
            rig.Return(scratch);
            if (still is not null) rig.Return(still);
        }
    }

    /// <summary>
    /// 1.3.2: a pose switch blends from the pose last drawn (<see cref="Live.Drawn"/>, every bone) to the new one over <see cref="CrossFade"/>:
    /// bones the new pose leaves to the game take the game's own pose as their target, and the roots carry the hips from where the old base
    /// held them to where the new one does (the hips' place comes from the base layers, see <see cref="BasePose"/>).
    /// </summary>
    static void Blend(SkeletonRig rig, Live live, State state, BonePose pose, double now)
    {
        var shape = (state.Kind, state.Clip, state.WholeBody);
        var game = Volatile.Read(ref live.Game);
        var baseNow = state.WholeBody && BasePose(state, now, state.Synced && live.Share >= 0 ? live.Share : null) is { } own ? new[] { own } : game;
        if (live.Shape != shape)
        {
            // A pose read back long ago (the suit was not drawn in between: off screen, or its gun away) is not what the eye last saw.
            if (live.Shape is not null && live.HasDrawn && live.Bones == rig.BoneCount && Math.Abs(now - live.DrawnClock) < 0.5)
            {
                if (live.From.Length != rig.BoneCount) (live.From, live.FromAt) = (new Quaternion[rig.BoneCount], new Vector3[rig.BoneCount]);
                Array.Copy(live.Drawn, live.From, rig.BoneCount);
                Array.Copy(live.DrawnAt, live.FromAt, rig.BoneCount);
                live.FromBase = live.LastBase;
                live.FadeAt = now;
                Interlocked.Increment(ref Blends);
            }
            live.Shape = shape;
        }
        live.LastBase = baseNow;

        double f = live.FadeAt < 0 ? 1 : (now - live.FadeAt) / CrossFade;
        if (f >= 1 || f < 0 || live.From.Length != rig.BoneCount) return;
        float a = (float)(f * f * (3 - 2 * f));

        PoseScratch? gamePose = null;
        try
        {
            for (int h = 0; h < rig.BoneCount; h++)
            {
                Quaternion to;
                Vector3 toAt;
                if (pose.Set[h]) (to, toAt) = (pose.Rotation[h], pose.Position[h]);
                else
                {
                    if (gamePose is null)
                    {
                        gamePose = rig.Rent();
                        gamePose.PoseDerived(null, Active(rig, game));
                    }
                    (to, toAt) = (gamePose.DerivedRotation[h], gamePose.DerivedPosition[h]);
                }
                pose.Rotation[h] = Nlerp(live.From[h], to, a);
                if (rig.Parent[h] < 0) pose.Position[h] = Vector3.Lerp(live.FromAt[h], toAt, a);
                pose.Set[h] = true;
            }
            pose.Weight = 1;

            // The hips: their place under this pose on the old base and on the new; the roots take the rest of the way still to go.
            int hip = s_hip.GetValue(rig, r => new StrongBox<int>(r.Handle("Bip01") ?? -1)).Value;
            if (hip >= 0 && rig.Parent[hip] >= 0 && live.FromBase is { } fromBase && baseNow is not null)
            {
                var d = (HipOn(rig, fromBase, pose, hip) - HipOn(rig, baseNow, pose, hip)) * (1 - a);
                if (d.LengthSquared() < 100)
                    for (int h = 0; h < rig.BoneCount; h++)
                        if (rig.Parent[h] < 0) pose.Position[h] += d;
            }
        }
        finally
        {
            if (gamePose is not null) rig.Return(gamePose);
        }
    }

    static Vector3 HipOn(SkeletonRig rig, Meitou.Game.Rendering.Frame.CharacterPose[] layers, BonePose pose, int hip)
    {
        var scratch = rig.Rent();
        try
        {
            scratch.PoseDerived(null, Active(rig, layers), pose);
            return scratch.DerivedPosition[hip];
        }
        finally { rig.Return(scratch); }
    }

    /// <summary>
    /// The game's layers (or a base) as the rig plays them; a layer the rig lacks is left out, as the renderer does.
    /// </summary>
    static ActiveLayer[] Active(SkeletonRig rig, Meitou.Game.Rendering.Frame.CharacterPose[]? poses)
    {
        if (poses is null || poses.Length == 0) return [];
        var list = new List<ActiveLayer>(poses.Length);
        foreach (var p in poses)
            if (p.Weight > 0 && LayerOf(rig, p.Animation, own: false) is { } def) list.Add(new ActiveLayer(def, p.Time, p.Weight));
        return list.ToArray();
    }

    /// <summary>
    /// A layer of the rig (the rig caches its layers by name, in a concurrent dictionary). The port's own clips are built without the database
    /// (no record names them), the game's with it, as the renderer builds them (a game layer cached without its mask would be wrong for both).
    /// </summary>
    static LayerDef? LayerOf(SkeletonRig rig, string name, bool own) => rig.Layer(own ? null : Db, name);

    static Quaternion Nlerp(Quaternion a, Quaternion b, float f)
    {
        if (Quaternion.Dot(a, b) < 0) b = -b;
        return Quaternion.Normalize(Quaternion.Lerp(a, b, f));
    }

    static readonly ConditionalWeakTable<SkeletonRig, StrongBox<int>> s_hip = new();

    /// <summary>
    /// Reads back what was drawn of a watched suit: each bone's turn and place in the model, from its skin matrix (the skin is the bone's
    /// pose times the inverse of its bind pose: <c>PoseScratch.Offset</c>). The next switch blends from it.
    /// </summary>
    public void ModifyPalette(in PoseModifierContext context, Span<System.Numerics.Matrix4x4> palette)
    {
        if (context.IsPortrait || Watched.Count == 0 || IdOf(context.CharacterKey) is not { } id || !Watched.Contains(id)) return;
        var rig = context.Rig;
        int n = rig.BoneCount;
        if (palette.Length < n || rig.BindPosition.Length < n) return;
        var live = s_live.GetOrAdd(id, _ => new Live());
        if (live.Drawn.Length != n) (live.Drawn, live.DrawnAt) = (new Quaternion[n], new Vector3[n]);
        for (int h = 0; h < n; h++)
        {
            var m = palette[h];
            var x = new Vector3(m.M11, m.M12, m.M13);
            var y = new Vector3(m.M21, m.M22, m.M23);
            var z = new Vector3(m.M31, m.M32, m.M33);
            if (x.LengthSquared() < 1e-12f || y.LengthSquared() < 1e-12f || z.LengthSquared() < 1e-12f) return;
            x = Vector3.Normalize(x); y = Vector3.Normalize(y); z = Vector3.Normalize(z);
            var r = new System.Numerics.Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            var skin = Quaternion.CreateFromRotationMatrix(r);
            live.Drawn[h] = Quaternion.Normalize(skin * Quaternion.Inverse(rig.BindRotationInverse[h]));
            live.DrawnAt[h] = Vector3.Transform(rig.BindPosition[h], m);
        }
        live.Bones = n;
        live.HasDrawn = true;
        live.DrawnClock = Clock;
    }

    /// <summary>
    /// The upper body of <paramref name="rig"/>: Bip01 Spine and every bone under it (null without a spine).
    /// </summary>
    static bool[]? UpperBody(SkeletonRig rig)
    {
        if (rig.Handle("Bip01 Spine") is not int spine) return null;

        var upper = new bool[rig.BoneCount];
        upper[spine] = true;
        // Order lists parents before children.
        foreach (int h in rig.Order)
            if (h != spine && (uint)rig.Parent[h] < (uint)upper.Length && upper[rig.Parent[h]]) upper[h] = true;
        return upper;
    }

    /// <summary>
    /// The character a renderer key stands for (Meitou 0.33's draw key: (slot &lt;&lt; 32 | generation) + 1 under the world's epoch in the top byte).
    /// </summary>
    internal static CharacterId? IdOf(long key)
    {
        long v = (key & 0x00FF_FFFF_FFFF_FFFFL) - 1;
        if (v < 0) return null;
        return new CharacterId((int)(v >> 32), unchecked((int)(uint)v));
    }
}
