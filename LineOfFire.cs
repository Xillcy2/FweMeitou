using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace FweMeitou;

/// <summary>
/// 1.3.3 (tester 2026-12-17: "fix shooting despite no direct line of sight", "fix AI targeting dead enemies"): two gaps in Meitou 0.33's line of
/// fire, the test every ranged fighter's aim (and the Vertibird's door gun) asks before a shot: <c>CombatSystem.FireDecision</c> (private),
/// which answers 1 fire, 2 wait or 0 blocked (the shooter then moves for a clear line, as it does for a wall).
/// <list type="bullet">
/// <item>The ground never blocked a shot. A building between shooter and target answers "blocked" when it stands nearer than the target, but a
/// hill or a ridge answered "fire" and the bolt flew into the slope. Now the ground does as a building does: met nearer than the target (by
/// more than <see cref="GroundMargin"/>, so the slope under the target's own feet does not count), the shot is blocked.</item>
/// <item>A body lying in the way counted as a hostile and the shot went: Meitou's bolts strike dead bodies, so the shooter fired into the dead
/// over and over while its target stood behind them. Now a dead or downed body that is not the target, met first on the line, blocks the shot.</item>
/// </list>
/// For every ranged fighter, not only the suits (setting "Ranged fighters need a clear shot"). Engine request: engine-requests.md 1.3.3.
/// </summary>
internal static class LineOfFire
{
    /// <summary>
    /// How much nearer than the target the ground must be met to block a shot (units; a body is about 17 tall).
    /// </summary>
    internal const float GroundMargin = 15;

    /// <summary>
    /// Shots held back: by the ground, by a body on the ground (the status line).
    /// </summary>
    internal static long GroundBlocked, BodiesBlocked;

    static PropertyInfo? s_hull, s_building, s_from, s_seg, s_at;

    internal static MethodBase? Target() =>
        AccessTools.Method(typeof(CombatSystem), "FireDecision") is { } m && m.GetParameters().Length == 5 && m.ReturnType == typeof(int) ? m : null;

    /// <summary>
    /// After the game's answer: a "fire" past the ground or into a body on the ground becomes "blocked". The line met is the game's private
    /// LineMet record (the first body's slot or -1, a building or not, where on the line as a share, the line).
    /// </summary>
    internal static void Postfix(object[] __args, ref int __result)
    {
        if (__result != 1 || !Options.Current.Enabled || !Options.Current.ClearShots) return;
        if (__args.Length < 5 || __args[0] is not World world || __args[1] is not int self || __args[2] is not int target || __args[4] is not { } met) return;
        if (Decide(world, self, target, met) is { } blocked) __result = blocked;
    }

    static int? Decide(World world, int self, int target, object met)
    {
        var type = met.GetType();
        if ((s_hull ??= type.GetProperty("Hull")) is not { } hullProp || (s_building ??= type.GetProperty("Building")) is not { } buildingProp
            || (s_from ??= type.GetProperty("From")) is not { } fromProp || (s_seg ??= type.GetProperty("Seg")) is not { } segProp
            || (s_at ??= type.GetProperty("At")) is not { } atProp) return null;

        var table = world.Characters;
        if ((uint)self >= (uint)table.HighWater || (uint)target >= (uint)table.HighWater) return null;
        int hull = (int)hullProp.GetValue(met)!;
        if (hull >= 0)
        {
            if (hull == target || (uint)hull >= (uint)table.HighWater || table.Cold(hull) is not { } body) return null;
            if (body.DiedTick < 0 && body.Medical is not { Incapacitated: true }) return null;
            Interlocked.Increment(ref BodiesBlocked);
            return 0;
        }

        // A building: the game's own test (blocked when nearer than the target) already answered.
        if ((bool)buildingProp.GetValue(met)!) return null;
        float at = (float)atProp.GetValue(met)!;
        if (at < 0) return null;
        var hit = (Vector3)fromProp.GetValue(met)! + (Vector3)segProp.GetValue(met)! * at;
        if (!GroundBlocks(table.Previous[self].Position, table.Previous[target].Position, hit)) return null;
        Interlocked.Increment(ref GroundBlocked);
        return 0;
    }

    /// <summary>
    /// Whether ground met at <paramref name="hit"/> stands in the way from <paramref name="shooter"/> to <paramref name="target"/> (their feet):
    /// nearer the shooter, across the ground, than the target is, by more than <see cref="GroundMargin"/>.
    /// </summary>
    internal static bool GroundBlocks(Vector3 shooter, Vector3 target, Vector3 hit)
    {
        float toTarget = new Vector2(target.X - shooter.X, target.Z - shooter.Z).Length();
        float toHit = new Vector2(hit.X - shooter.X, hit.Z - shooter.Z).Length();
        return toHit < toTarget - GroundMargin;
    }
}
