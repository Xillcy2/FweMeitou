using System.Reflection;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace FweMeitou;

/// <summary>
/// 1.4: the gatling laser's rate of fire (tester report 2026-12-17: "it requires its fire rate to be increased"). Meitou, as Kenshi, holds every
/// crossbow steady for <c>RangedFormulas.SteadyAim</c> (0.4 s) between shots: 2.5 a second, a rifle's pace, where Fallout 4's gatling laser
/// fires about 6.7 a second. After a gatling laser's shot (in <c>CombatSystem.Aim</c>, the one place a shot is taken) the wait is set from the
/// setting instead, carrying the part of a tick the last wait overran so the rate holds on average at the simulation's 30 ticks a second.
/// Nothing else changes: aim, range, damage, the 500 shots a core and the 5 s reload are the original's.
/// </summary>
internal static class FireRate
{
    /// <summary>
    /// The gatling laser's CROSSBOW record (the original's FO4HeavyWeapons part).
    /// </summary>
    internal const string Gatling = "110-FO4HeavyWeapons.mod";

    internal static volatile bool On;

    /// <summary>
    /// Shots taken at the faster rate (the status line).
    /// </summary>
    internal static long Shots;

    /// <summary>
    /// Back-to-back shots (the same shooter again within <see cref="BackToBack"/> ticks) and the ticks between them (the status line: the rate
    /// a gun firing steadily keeps). Each shooter's last shot tick, by slot (Aim runs in the act's parallel partitions: a concurrent map).
    /// </summary>
    internal static long Gaps, GapTicks;

    const int BackToBack = 12;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, int> s_last = new();

    /// <summary>
    /// <c>Meitou.Simulation.Combat.CombatSystem.Aim(World, int, int, ref CombatSlot, CharacterCold, EffectBuffer, Vector3, int, float)</c>, or
    /// null.
    /// </summary>
    internal static MethodBase? Target() => AccessTools.Method(typeof(CombatSystem), "Aim");

    /// <summary>
    /// The wait before the aim step (what is left of the last one).
    /// </summary>
    public static void Prefix(ref CombatSlot s, out float __state) => __state = s.Steady;

    /// <summary>
    /// After the aim step: a gatling laser's shot just taken (this tick's, the full steady wait set) waits <see cref="Interval"/> instead.
    /// </summary>
    public static void Postfix(int i, ref CombatSlot s, CharacterCold cold, int now, float dt, float __state)
    {
        if (!On || !Options.Current.Enabled || s.ShotTick != now || s.Steady < RangedFormulas.SteadyAim - 1e-4f) return;
        if (cold.Fighter?.Crossbow?.Data.StringId != Gatling) return;
        s.Steady = Interval(Options.Current.GatlingRate, __state, dt);
        Interlocked.Increment(ref Shots);
        if (s_last.TryGetValue(i, out int last) && now - last is > 0 and <= BackToBack)
        {
            Interlocked.Increment(ref Gaps);
            Interlocked.Add(ref GapTicks, now - last);
        }

        if (s_last.Count > 256) s_last.Clear();
        s_last[i] = now;
    }

    /// <summary>
    /// The wait after a shot for <paramref name="rate"/> shots a second, less what the last wait overran (it was <paramref name="before"/> when the
    /// tick began and fell by <paramref name="dt"/>), never below a hundredth of a second; at 2.5 or under, the game's own wait.
    /// </summary>
    internal static float Interval(float rate, float before, float dt)
    {
        if (!(rate > 2.5f)) return RangedFormulas.SteadyAim;
        float overrun = before > 0 ? before - dt : before;
        return Math.Max(0.01f, 1f / Math.Min(rate, 30f) + Math.Clamp(overrun, -dt, 0));
    }

    internal static string Status()
    {
        long gaps = Interlocked.Read(ref Gaps), ticks = Interlocked.Read(ref GapTicks);
        string steady = gaps > 0 ? $", back to back {30.0 * gaps / ticks:0.0} a second over {gaps} gaps" : "";
        return $"gatling laser {Options.Current.GatlingRate:0.0} shots a second ({(On ? "on" : "off")}, {Shots} shots{steady})";
    }
}
