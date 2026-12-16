using System.Reflection;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Characters;

namespace FweMeitou;

/// <summary>
/// Port of the original's FO4Clothing.dll: a Fallout-race character (Nora's vault dweller, Piper, Cait, Danse) wearing vanilla clothing gets the
/// original's refit of that piece for the Fallout body (FO4VE_*.mesh, in the original's folder) in place of the vanilla mesh, which floats off
/// the body (session 1 picture, runs/start-clothes.png). A postfix on <c>CharacterAppearance.AddWorn</c>, where Meitou chooses a worn item's
/// mesh by gender; the look is built on any thread, so the postfix only reads tables.
/// </summary>
/// <remarks>
/// The DLL also renamed some animation clips for these races ("walk upper sword" to "FO4 Kenshi walk upper sword"); the races' own skeletons
/// (VanillaNoraLocomotion, VanillaVaultMaleMotion) already hold the vanilla clip names, so that half is not ported until a walk or fight shows a
/// need (open in session 4's play-tests).
/// </remarks>
internal static partial class Clothing
{
    /// <summary>
    /// The Fallout races the DLL refits for.
    /// </summary>
    internal static readonly HashSet<string> Races =
        [RecordIds.Race5200101, RecordIds.Race5200105, RecordIds.Race5200270, RecordIds.Race5200271, RecordIds.Race5200272];

    /// <summary>
    /// The refits as the original's records name its files (found through its folder, Workshop or local).
    /// </summary>
    const string Prefix = ".\\mods\\FO4Commonwealth\\";

    /// <summary>
    /// Whether the postfix swaps meshes (settings, record check, patch).
    /// </summary>
    internal static volatile bool On;

    /// <summary>
    /// How many pieces were swapped this session (for the status line).
    /// </summary>
    internal static int Swapped;

    /// <summary>
    /// <c>CharacterAppearance.AddWorn(GameRecord item, bool female, ...)</c>, or null.
    /// </summary>
    internal static MethodBase? Target() => AccessTools.Method(typeof(CharacterAppearance), "AddWorn");

    /// <summary>
    /// The refit's path for a vanilla mesh path and sex, or null.
    /// </summary>
    internal static string? RefitOf(string mesh, bool female) =>
        Table.TryGetValue((Path.GetFileName(mesh.Replace('\\', '/')).ToLowerInvariant(), female), out var refit) ? Prefix + refit : null;

    /// <summary>
    /// Harmony matches the parameters by name (item, female). The part AddWorn just added for this item is the last one with its record.
    /// </summary>
    public static void Postfix(CharacterAppearance __instance, GameRecord item, bool female)
    {
        if (!On) return;

        try
        {
            if (!Races.Contains(__instance.Race.StringId)) return;

            var parts = __instance.Parts;
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                if (!ReferenceEquals(parts[i].Record, item)) continue;

                if (RefitOf(parts[i].Mesh, female) is { } refit)
                {
                    parts[i] = parts[i] with { Mesh = refit };
                    Interlocked.Increment(ref Swapped);
                }
                return;
            }
        }
        catch (Exception e)
        {
            On = false;
            FweMeitouMod.Context?.LogError($"clothing fit switched off: {e.GetType().Name}: {e.Message}");
        }
    }
}
