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
    }

    /// <summary>
    /// One suit's pose now: the clip, from when (real seconds), looping or not, a fixed share of it (a reload that follows the game's), the whole
    /// body or the upper body, and when the gun came out (the blend).
    /// </summary>
    internal sealed record State(Kind Kind, string Clip, double Start, bool Loop, float? Share, bool WholeBody, double Begin);

    static readonly ConcurrentDictionary<CharacterId, State> s_states = new();

    /// <summary>
    /// The host thread's memory of each suit: shots loaded at the last frame, the last shot, the pose kind and since when, since when the gun is out.
    /// </summary>
    static readonly Dictionary<CharacterId, (int Shots, double Fired, Kind Kind, double Since, double Begin)> s_track = [];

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

    internal static string Status() => $"gun poses {(Options.Current.GunPoses ? "on" : "off")}: {s_states.Count} suits now, {Posed} poses given"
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
            s_track.Clear();
            return;
        }

        double now = Now;
        HashSet<CharacterId>? seen = null;
        foreach (var c in frame.Snapshot.Characters)
        {
            if (!c.RangedDrawn || !view.Suits.TryGetValue(c.Id, out var suit) || suit.Phase != SuitPhase.Inside || suit.Gun.Length == 0) continue;

            (seen ??= []).Add(c.Id);
            bool known = s_track.TryGetValue(c.Id, out var t);
            if (!known) t = (c.CrossbowShots, -1, Kind.Ready, now, now);
            if (known && c.CrossbowShots < t.Shots) t.Fired = now;
            t.Shots = c.CrossbowShots;

            bool aiming = false;
            float? reloadShare = null;
            bool reloading = false;
            foreach (var layer in c.Animations)
            {
                if (layer.Weight <= 0) continue;
                if (layer.Name is AimRecord or AimClip) aiming = true;
                else if (IsReload(layer.Name, suit.ReloadAnim))
                {
                    reloading = true;
                    // A reload clip as long as the reload (the AER9's, 4 s) gives its share; a short one loops under a longer reload.
                    if (layer.Length >= 2) reloadShare = Math.Clamp(layer.Time / layer.Length, 0, 1);
                }
            }

            Kind kind;
            string clip;
            bool loop;
            double fireFor = suit.AutoGun ? AutoHoldSeconds : SingleSeconds;
            if (reloading) (kind, clip, loop) = (Kind.Reload, ReloadClip, false);
            else if (t.Fired >= 0 && now - t.Fired < fireFor) (kind, clip, loop) = (Kind.Fire, suit.AutoGun ? FireAutoClip : FireSingleClip, suit.AutoGun);
            else if (aiming) (kind, clip, loop) = (Kind.Aim, ReadyClip, true);
            else (kind, clip, loop) = (Kind.Ready, ReadyClip, true);

            if (kind != t.Kind) t.Since = now;
            t.Kind = kind;
            s_track[c.Id] = t;

            // A single shot's clip starts at the shot; a burst runs on from the first shot of the burst.
            double start = kind == Kind.Fire && !suit.AutoGun ? t.Fired : t.Since;
            var state = new State(kind, clip, start, loop, kind == Kind.Reload ? reloadShare : null, kind != Kind.Ready || aiming, t.Begin);
            if (!s_states.TryGetValue(c.Id, out var was) || was != state) s_states[c.Id] = state;
        }

        foreach (var id in s_states.Keys)
            if (seen is null || !seen.Contains(id)) s_states.TryRemove(id, out _);
        if (s_track.Count > (seen?.Count ?? 0))
            foreach (var id in s_track.Keys.ToList())
                if (seen is null || !seen.Contains(id)) s_track.Remove(id);
    }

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
        if (rig.Layer(null, state.Clip) is not { } layer)
        {
            s_missing.TryAdd(state.Clip, true);
            return current;
        }

        bool[]? mask = null;
        if (!state.WholeBody && (mask = s_upper.GetValue(rig, UpperBody)) is null) return current;

        double now = Now;
        float length = Math.Max(layer.Clip.Length, 0.001f);
        float time = state.Share is { } share ? share * length
            : state.Loop ? (float)((now - state.Start) % length)
            : (float)Math.Min(now - state.Start, length - 0.001);
        if (time < 0) time = 0;

        var one = t_layer ??= new ActiveLayer[1];
        one[0] = new ActiveLayer(layer, time, 1);
        var scratch = rig.Rent();
        try
        {
            scratch.PoseDerived(null, one);
            var pose = new BonePose(rig.BoneCount)
            {
                Weight = (float)Math.Clamp((now - state.Begin) / FadeSeconds, 0, 1),
            };
            for (int h = 0; h < rig.BoneCount; h++)
            {
                if (mask is not null && !mask[h]) continue;
                pose.Set[h] = true;
                pose.Rotation[h] = scratch.DerivedRotation[h];
                if (rig.Parent[h] < 0) pose.Position[h] = scratch.DerivedPosition[h];
            }

            int hand = s_hand.GetValue(rig, r => new StrongBox<int>(r.Handle("tag_righthand") ?? -1)).Value;
            if (hand >= 0 && pose.Set[hand]) pose.Rotation[hand] = Quaternion.Normalize(pose.Rotation[hand] * GripTurn);

            Interlocked.Increment(ref Posed);
            return pose;
        }
        finally
        {
            one[0] = default;
            rig.Return(scratch);
        }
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
