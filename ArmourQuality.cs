using System.Reflection;
using HarmonyLib;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Combat;

namespace FweMeitou;

/// <summary>
/// Port of the original's FO4RegularArmourQuality.dll: the Fallout armour (161 records) gets fixed values scaled by quality instead of the values
/// the game derives from the material and class. In Kenshi the DLL rewrote each armour item after the game built it; here a postfix on
/// <c>ArmourPiece.Create</c> (the one place Meitou turns an ARMOUR record and a quality into defences: combat, the tooltip and the rack all call
/// it) does the same.
/// </summary>
/// <remarks>
/// The DLL's rule (its function at RVA 0x1160, disassembled 2026-12-16; field names from Kenshi's FUN_140898e90):
/// t = 0.75 + (clamp(level, 5, 95) - 5) * 0.25 / 90; cut = t * cut, blunt = t * blunt, pierce = t * pierce, cut into stun = 1 - t * (1 - stun);
/// athletics and stealth mults when set (above 0): above 1 the bonus part scales by t (1 + (v - 1) * t), at or below 1 the value is kept.
/// What differs here, on purpose or by necessity:
/// - Cut and blunt are held to the game's own caps (0.9 and 0.8; the table's largest values are well below, so nothing changes in practice).
/// - The DLL also scaled dexterity, dodge, weather amount and the attack, defence, perception and unarmed bonuses by t. The records already hold
///   the table's full-quality values for these (checked 2026-12-16 for every non-zero entry), and Meitou reads them from the record unscaled, so
///   they stay at full strength at every quality (a level-50 piece's +4 attack stays +4, not +3).
/// - A piece with no coverage list is never graded in Meitou (quality 1): it gets t = 1, as the DLL would only for a level of 95 or more.
/// </remarks>
internal static partial class ArmourQuality
{
    /// <summary>
    /// One record's values at full quality (t = 1), as the DLL's table holds them.
    /// </summary>
    internal readonly record struct Fixed(float Cut, float NotStun, float Blunt, float Pierce, float Weather, float Athletics, float Stealth,
        float Dexterity, float Dodge, int Attack, int Defence, int Perception, int Unarmed);

    /// <summary>
    /// Whether the postfix changes pieces (set from the settings and the record check).
    /// </summary>
    internal static volatile bool On;

    /// <summary>
    /// The records the check found missing: their entries are skipped.
    /// </summary>
    internal static volatile HashSet<string> Skip = [];

    /// <summary>
    /// The DLL's quality factor for an item level.
    /// </summary>
    internal static float FactorOfLevel(int level) => 0.75f + (Math.Clamp(level, 5, 95) - 5) * 0.25f / 90f;

    /// <summary>
    /// The factor for Meitou's quality: level x 0.01 when graded; an ungraded piece with coverage had a level of 0 or less (t 0.75), one
    /// without coverage cannot be told apart from full quality (t 1).
    /// </summary>
    internal static float Factor(ArmourData a, float quality, bool graded) =>
        !graded ? (a.Coverage.Count > 0 ? FactorOfLevel(0) : 1f) : FactorOfLevel((int)MathF.Round(quality * 100f));

    /// <summary>
    /// The piece as the DLL would have it; unchanged for a record not in the table.
    /// </summary>
    internal static ArmourPiece Apply(ArmourPiece piece, float t)
    {
        if (!Table.TryGetValue(piece.Data.StringId, out var f) || Skip.Contains(piece.Data.StringId)) return piece;

        return piece with
        {
            CutDefence = Math.Clamp(t * f.Cut, 0f, 0.9f),
            BluntDefence = Math.Clamp(t * f.Blunt, 0f, 0.8f),
            PierceDefence = Math.Max(0f, t * f.Pierce),
            CutIntoStun = Math.Clamp(1f - t * f.NotStun, 0f, 1f),
            Athletics = f.Athletics > 0 ? Scaled(f.Athletics, t) : piece.Athletics,
            Stealth = f.Stealth > 0 ? Scaled(f.Stealth, t) : piece.Stealth,
        };
    }

    /// <summary>
    /// A multiplier the DLL scales: the bonus above 1 by t; a penalty (at or below 1) as it is.
    /// </summary>
    internal static float Scaled(float v, float t) => v > 1f ? 1f + (v - 1f) * t : v;

    /// <summary>
    /// <c>ArmourPiece.Create(ArmourData a, float quality, bool graded)</c>, or null.
    /// </summary>
    internal static MethodBase? Target() =>
        AccessTools.Method(typeof(ArmourPiece), "Create", [typeof(ArmourData), typeof(float), typeof(bool)]);

    /// <summary>
    /// Harmony matches the parameters by name (a, quality, graded).
    /// </summary>
    public static void Postfix(ArmourData a, float quality, bool graded, ref ArmourPiece __result)
    {
        if (!On) return;

        try
        {
            __result = Apply(__result, Factor(a, quality, graded));
        }
        catch (Exception e)
        {
            On = false;
            FweMeitouMod.Context?.LogError($"armour quality switched off: {e.GetType().Name}: {e.Message}");
        }
    }
}
