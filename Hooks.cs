using System.Reflection;
using HarmonyLib;

namespace FweMeitou;

/// <summary>
/// One Harmony patch and the game member it needs.
/// </summary>
/// <param name="Name">For the log's on/off list.</param>
/// <param name="Wanted">The member, as a person would look it up in the source (said when it is missing).</param>
/// <param name="Find">The method to patch, or null when this game lacks it.</param>
/// <param name="Prefix">Runs before the method.</param>
/// <param name="Postfix">Runs after the method (may change its result).</param>
internal sealed record Hook(string Name, string Wanted, Func<MethodBase?> Find, HarmonyMethod? Prefix = null, HarmonyMethod? Postfix = null);

/// <summary>
/// Everything the mod patches, found BY NAME, in one place: a missing member leaves its part off with a log line (FweMeitouCheck applies every
/// hook offline against the game the mod is built for). Everything else uses the public mod API.
/// </summary>
internal static class Hooks
{
    internal static readonly Hook[] All =
    [
        new("armour quality", "Meitou.Simulation.Combat.ArmourPiece.Create(ArmourData, float, bool)", ArmourQuality.Target,
            Postfix: new HarmonyMethod(typeof(ArmourQuality), nameof(ArmourQuality.Postfix))),
        new("clothing fit", "Meitou.Data.Characters.CharacterAppearance.AddWorn(GameRecord item, bool female, ...)", Clothing.Target,
            Postfix: new HarmonyMethod(typeof(Clothing), nameof(Clothing.Postfix))),
        new("fusion core shown", "Meitou.Data.Characters.CharacterAppearance.Build(GameDatabase, string, string, CharacterOptions?)", SuitLook.AddWornTarget,
            Postfix: new HarmonyMethod(typeof(SuitLook), nameof(SuitLook.CorePostfix))),
        new("suits keep their frame", "Meitou.Simulation.Editing.CharacterEditing.Apply(World, PopulationData, EditCharacter)", SuitLook.ApplyTarget,
            Prefix: new HarmonyMethod(typeof(SuitLook), nameof(SuitLook.EditPrefix))),
        new("suits left out of the start's editor", "Meitou.Game.Editor.CharacterEditorPanel.OpenEditor(EditKind, IReadOnlyList<CharacterId>, CharacterId, bool, bool)",
            SuitLook.OpenEditorTarget, Prefix: new HarmonyMethod(typeof(SuitLook), nameof(SuitLook.OpenEditorPrefix))),
        new("laser shots without the crossbow sound", "Meitou.Game.Audio.CharacterAudio.PlayCombatSound(CharacterSounds, in SoundEvent, Vector3)",
            LaserSound.ShotSoundTarget, Prefix: new HarmonyMethod(typeof(LaserSound), nameof(LaserSound.ShotSoundPrefix))),
        new("suits hold their gun out of combat", "Meitou.Game.Host.WorldSync.CharacterFeed.Drawn(CharacterSnapshot, ...)", GunPose.DrawnTarget,
            Postfix: new HarmonyMethod(typeof(GunPose), nameof(GunPose.DrawnPostfix))),
        new("the laser rifle held higher in a suit's hands", "Meitou.Game.Rendering.Characters.CharacterContent.AttachToBone(CharacterAsset, AssetPart, CharacterAppearance, CharacterPart, SkeletonRig, LimbHide?)",
            GunPose.AttachTarget, Postfix: new HarmonyMethod(typeof(GunPose), nameof(GunPose.AttachPostfix))),
        new("heavy gun clips", "Meitou.Data.Ogre.OgreSkeletonReader.Read(byte[])", HeavyClips.ReadTarget,
            Postfix: new HarmonyMethod(typeof(HeavyClips), nameof(HeavyClips.ReadPostfix))),
        new("item icons from the original's folders", "Meitou.Data.Gameplay.ItemIcons.Choose(string, string, string, bool)", IconFiles.Target,
            Postfix: new HarmonyMethod(typeof(IconFiles), nameof(IconFiles.Postfix))),
        new("spinning barrels", "Meitou.Data.Characters.CharacterAppearance.Build(GameDatabase, string, string, CharacterOptions?)", SuitLook.AddWornTarget,
            Postfix: new HarmonyMethod(typeof(Barrels), nameof(Barrels.BuildPostfix))),
        new("spinning barrels on the gun", "Meitou.Game.Rendering.Characters.CharacterContent.AttachToBone(CharacterAsset, AssetPart, CharacterAppearance, CharacterPart, SkeletonRig, LimbHide?)",
            GunPose.AttachTarget, Postfix: new HarmonyMethod(typeof(Barrels), nameof(Barrels.AttachPostfix))),
        new("spinning barrels when drawn", "Meitou.Game.Host.WorldSync.CharacterFeed.Drawn(CharacterSnapshot, ...)", Barrels.DrawnTarget,
            Postfix: new HarmonyMethod(typeof(Barrels), nameof(Barrels.DrawnPostfix))),
        new("gatling laser fire rate", "Meitou.Simulation.Combat.CombatSystem.Aim(World, int, int, ref CombatSlot, CharacterCold, EffectBuffer, Vector3, int, float)",
            FireRate.Target, Prefix: new HarmonyMethod(typeof(FireRate), nameof(FireRate.Prefix)), Postfix: new HarmonyMethod(typeof(FireRate), nameof(FireRate.Postfix))),
        new("ranged fighters need a clear shot", "Meitou.Simulation.Combat.CombatSystem.FireDecision(World, int, int, int, LineMet)", LineOfFire.Target,
            Postfix: new HarmonyMethod(typeof(LineOfFire), nameof(LineOfFire.Postfix))),
    ];

    /// <summary>
    /// Why a hook cannot be applied in this game, or null when it can.
    /// </summary>
    internal static string? Problem(Hook hook) => hook.Find() is null ? $"not in this game: {hook.Wanted}" : null;
}
