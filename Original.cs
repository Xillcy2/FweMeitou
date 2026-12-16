using Meitou.Content;

namespace FweMeitou;

/// <summary>
/// The original's folder on this machine (Fallout: Wasteland Expedition, Workshop 3855662295, or a local mods\FO4Commonwealth): the port ships
/// none of its files and reads them from there at run time (its meshes, skeletons and sounds: the Vertibird in session 3).
/// </summary>
internal static class Original
{
    /// <summary>
    /// The Workshop item of the original.
    /// </summary>
    internal const ulong WorkshopItem = 3855662295;

    /// <summary>
    /// A file the original's folder holds (checked, so a folder that only has the .mod is not taken).
    /// </summary>
    internal const string Marker = "VB01_Flight.skeleton";

    /// <summary>
    /// The folder, or null with the reason in <see cref="Why"/>. Found once.
    /// </summary>
    internal static string? Folder => s_folder.Value;

    /// <summary>
    /// Why <see cref="Folder"/> is null, or how it was found.
    /// </summary>
    internal static string Why = "not looked for yet";

    static readonly Lazy<string?> s_folder = new(Find);

    /// <summary>
    /// The game's own lookup (GameInstall.Locate, then the mod list the launcher shows: Workshop items, then mods\&lt;name&gt;), so it finds the
    /// folder the game reads the original's data from.
    /// </summary>
    static string? Find()
    {
        try
        {
            if (GameInstall.Locate() is not { } install)
            {
                Why = "the Kenshi install was not found";
                return null;
            }

            var mod = ModList.Discover(install)
                .FirstOrDefault(m => string.Equals(m.Name, Path.GetFileNameWithoutExtension(RecordIds.OriginalMod), StringComparison.OrdinalIgnoreCase));
            if (mod is null)
            {
                Why = $"no mod named {RecordIds.OriginalMod} under {install.Root} (subscribe to Workshop item {WorkshopItem})";
                return null;
            }

            if (!File.Exists(Path.Combine(mod.Folder, Marker)))
            {
                Why = $"{mod.Folder} has no {Marker}: not the full original";
                return null;
            }

            Why = $"{mod.Folder} ({mod.Source})";
            return mod.Folder;
        }
        catch (Exception e)
        {
            Why = $"lookup failed: {e.GetType().Name}: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// A file of the original by its path inside the folder, or null.
    /// </summary>
    internal static string? PathOf(string relative) =>
        Folder is { } folder && System.IO.File.Exists(Path.Combine(folder, relative)) ? Path.Combine(folder, relative) : null;
}
