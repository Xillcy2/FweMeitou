using System.Numerics;
using Meitou.Modding;

namespace FweMeitou;

/// <summary>
/// The base game's own particle effects the port throws (EFFECT records of the base game, by string id; nothing of the original): sparks where
/// shots strike the Vertibird and where laser beams end, smoke and fire from a hurt or falling Vertibird and its wreck, the blast of the crash,
/// the dust of its rotors near the ground. Host thread only (the mod's frame and its feeds).
/// </summary>
internal static class Fx
{
    /// <summary>"small- sparks1".</summary>
    internal const string Sparks = "5463-nodes_furniture1_otto.mod";

    /// <summary>"small- fire1_small".</summary>
    internal const string Fire = "5461-new_furniture_otto.mod";

    /// <summary>"small- smoke3_small".</summary>
    internal const string Smoke = "5462-nodes_furniture1_otto.mod";

    /// <summary>"Furnace_smoke".</summary>
    internal const string BigSmoke = "99049-Newwworld.mod";

    /// <summary>"DesertBlast-BillowCloud".</summary>
    internal const string Blast = "44959-Newwworld.mod";

    /// <summary>"Dustkick01".</summary>
    internal const string Dust = "51000-Newwworld.mod";

    /// <summary>
    /// The effects found missing (logged once each).
    /// </summary>
    static readonly HashSet<string> s_missing = [];

    /// <summary>
    /// How many effects were thrown (the console's status line).
    /// </summary>
    internal static int Thrown;

    /// <summary>
    /// Throws <paramref name="effect"/> at <paramref name="at"/> for <paramref name="seconds"/> when the particles have it (none while they are
    /// off, as in a headless run: logged once per effect, then quiet). False when nothing was thrown.
    /// </summary>
    internal static bool Play(ModContext c, string effect, EffectAnchor at, float seconds, Vector3? tint = null)
    {
        if (!c.HasEffect(effect))
        {
            if (s_missing.Add(effect)) c.Log($"effect {effect} not loaded now (particles off, or the record is missing): not shown");
            return false;
        }

        if (!c.PlayEffect(effect, at, Math.Clamp(seconds, 0.05f, 30f), tint)) return false;

        Thrown++;
        return true;
    }
}
