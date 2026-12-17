using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Simulation;
using Meitou.Simulation.Editing;

namespace FweMeitou;

/// <summary>
/// Two fixes to how a suit of power armour looks (1.1, tester report 2026-12-16):
/// <list type="bullet">
/// <item>The fusion core in a suit's belt slot is drawn in the frame's core housing. The game draws a belt item skinned to the body's
/// skeleton, and the core's mesh (FO4FusionCore.mesh) is a plain one: it was drawn nowhere ("invisible when worn, fine when dropped"). A postfix
/// on <c>CharacterAppearance.Build</c> adds the core's mesh held by the frame's PA_Tank_Armor bone, in the round port on the back.</item>
/// <item>A suit keeps its frame in the character editor. A suit's race is not playable, so the start's editor (Meitou opens it on the squad)
/// showed a suit as the first offered race, and confirming made the suit a person ("the first PA reverted into a dude"). A prefix on
/// <c>CharacterEditorPanel.OpenEditor</c> leaves the suits out of the new game's editor, and a prefix on <c>CharacterEditing.Apply</c>
/// takes the look out of any edit of a suit that still comes (another editor, a multiplayer seat): its name still changes.</item>
/// </list>
/// </summary>
internal static class SuitLook
{
    /// <summary>
    /// Whether the postfix and the prefix act (settings: the mod on).
    /// </summary>
    internal static volatile bool On;

    /// <summary>
    /// Cores placed and suit edits kept (the status line).
    /// </summary>
    internal static int CoresShown, EditsKept, SuitsLeftOut;

    /// <summary>
    /// The bone the core is held by, and where it sits in the frame's binding pose (model space, units; the frame faces +z). 1.2: the original's
    /// own numbers (T45Pilot-placement.dll, the fusion core's mount: bone <c>PA_Wheel</c>, the mesh at (-0.00223, 15.62, -3.501) turned so its
    /// long axis (the mesh's y) points forward into the housing, Ogre <c>Quaternion.FromAxes(UNIT_X, UNIT_Z, -UNIT_Y)</c>). 1.1 guessed
    /// PA_Tank_Armor, 0.7 units lower and turned the other way: the core sat under the round port, end out (tester report 2026-12-16). 1.4:
    /// 0.05 higher than the original's number (tester report 2026-12-17: "raise worn belt slot fusion core position offset by 0.05").
    /// </summary>
    internal const string CoreBone = "PA_Wheel";

    internal static Matrix4x4 CorePose = Matrix4x4.CreateRotationX(MathF.PI / 2) * Matrix4x4.CreateTranslation(-0.00223f, 15.67f, -3.501f);

    /// <summary>
    /// <c>CharacterAppearance.Build(GameDatabase, string, string, CharacterOptions?)</c> (a look from its record and loadout), or null.
    /// </summary>
    internal static MethodBase? AddWornTarget() => AccessTools.Method(typeof(CharacterAppearance), nameof(CharacterAppearance.Build),
        [typeof(GameDatabase), typeof(string), typeof(string), typeof(CharacterOptions)]);

    internal static MethodBase? ApplyTarget() =>
        AccessTools.Method(typeof(CharacterEditing), nameof(CharacterEditing.Apply),
            [typeof(World), typeof(Meitou.Simulation.Population.PopulationData), typeof(EditCharacter)]);

    /// <summary>
    /// <c>Meitou.Game.Editor.CharacterEditorPanel.OpenEditor(EditKind, IReadOnlyList&lt;CharacterId&gt;, …)</c>, or null.
    /// </summary>
    internal static MethodBase? OpenEditorTarget() =>
        AccessTools.TypeByName("Meitou.Game.Editor.CharacterEditorPanel") is { } panel ? AccessTools.Method(panel, "OpenEditor") : null;

    /// <summary>
    /// Before the new game's editor opens on the squad: the suits are left out (they cannot be edited into anything but a person). A squad of suits
    /// alone opens no editor, and the game then finishes the creation as for an empty list.
    /// </summary>
    public static void OpenEditorPrefix(object __instance, EditKind kind, ref IReadOnlyList<CharacterId> characters)
    {
        if (!On || kind != EditKind.Creation || characters is null || characters.Count == 0) return;

        try
        {
            if (Traverse.Create(__instance).Field("player").Property("Session").Property("CurrentSnapshot").GetValue() is not WorldSnapshot snapshot)
                return;

            var suits = new HashSet<CharacterId>();
            foreach (var c in snapshot.Characters)
                if (c.Appearance is { } look && Piloting.SuitRaces.Contains(look.Race.StringId)) suits.Add(c.Id);
            if (!characters.Any(suits.Contains)) return;

            var kept = characters.Where(id => !suits.Contains(id)).ToList();
            SuitsLeftOut += characters.Count - kept.Count;
            FweMeitouMod.Context?.Log($"suit look: {characters.Count - kept.Count} suit(s) left out of the new game's character editor");
            characters = kept;
        }
        catch (Exception e)
        {
            FweMeitouMod.Context?.LogError($"suit look: the editor opened with the suits listed ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>
    /// After a look is built: a suit carrying a fusion core in its belt slot (the loadout's carried items; the game draws none) gets the core's
    /// mesh, held by the core housing's bone.
    /// </summary>
    public static void CorePostfix(CharacterAppearance __result)
    {
        if (!On || __result is null) return;

        try
        {
            if (!Piloting.SuitRaces.Contains(__result.Race.StringId) || __result.Loadout is not { } loadout) return;

            var core = loadout.Carried.Find(i => i.Record.StringId == RecordIds.FusionCore)?.Record;
            if (core is null || core.GetPath("mesh") is not { Length: > 0 } mesh) return;
            if (__result.Parts.Exists(p => ReferenceEquals(p.Record, core))) return;

            __result.Parts.Add(new CharacterPart { Record = core, Mesh = mesh, Field = "mesh", Mode = AttachMode.Bone, BindPose = (CoreBone, CorePose) });
            Interlocked.Increment(ref CoresShown);
        }
        catch (Exception e)
        {
            On = false;
            FweMeitouMod.Context?.LogError($"suit look switched off: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Before an edit is applied: an edit of a suit keeps its name and nothing of the look.
    /// </summary>
    public static void EditPrefix(World world, ref EditCharacter edit)
    {
        if (!On || edit.Appearance is null) return;

        try
        {
            if (!world.Characters.TryResolveNext(edit.Character, out int slot) || world.Characters.Cold(slot) is not { } cold || !Piloting.IsSuit(cold))
                return;

            edit = edit with { Appearance = null };
            Interlocked.Increment(ref EditsKept);
            FweMeitouMod.Context?.Log($"suit look: {cold.Name} kept its frame in the character editor (only its name is taken)");
        }
        catch (Exception e)
        {
            FweMeitouMod.Context?.LogError($"suit look: the edit of a suit went through unchanged ({e.GetType().Name}: {e.Message})");
        }
    }
}
