using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Gameplay;

namespace FweMeitou;

/// <summary>
/// 1.4: the original's item icons (owner and tester reports 2026-12-17: "the equipped power armour related items have no images", "item icons
/// have incorrect image filepath"). An item whose icon is not drawn from its mesh shows the PNG its <c>icon</c> field names, which the game (and
/// Meitou) finds by its bare file name in the <c>Icons</c> resource group only: <c>data/icons</c>, <c>data/items/icons</c> and a mod's folders
/// of the same names. The original keeps its 527 armour icons in <c>character/meshes/fo4</c>, <c>pa_modules</c> and <c>nora</c> and its guns'
/// and ammunition's in its own root, all outside that group, so every one showed blank (two more name <c>data\items\icons\Nora*.png</c>, files
/// the original ships as <c>Pistol10mm.png</c> and <c>Ammo10mm.png</c> in <c>nora</c>). For the original's records only, an icon the game did
/// not find is looked up in the original's folder: its path under the mod's folder first, then its bare name, then (those two) without the
/// leading <c>Nora</c>.
/// </summary>
internal static class IconFiles
{
    internal static string? Folder;
    internal static volatile bool On;

    /// <summary>
    /// Records given an icon from the original's folder, and records whose icon could not be found there (the status line).
    /// </summary>
    internal static int Found, NotFound;

    static readonly ConcurrentDictionary<string, string?> s_byRecord = new(StringComparer.Ordinal);
    static Dictionary<string, string>? s_byName;
    static readonly Lock s_lock = new();

    internal static string Status() => $"item icons {(On ? "on" : "off")}: {Found} found in the original's folder, {NotFound} not found";

    /// <summary>
    /// <c>ItemIcons.Choose(string record, string material, string colour, bool playerFaction)</c>, or null.
    /// </summary>
    internal static MethodBase? Target() =>
        AccessTools.Method(typeof(ItemIcons), nameof(ItemIcons.Choose), [typeof(string), typeof(string), typeof(string), typeof(bool)]);

    /// <summary>
    /// After an icon is chosen: nothing found, or the default icon, for a record of the original whose picture is a file, gets the file from the
    /// original's folder.
    /// </summary>
    public static void Postfix(ItemIcons __instance, string record, ref ItemIconChoice __result)
    {
        if (!On || Folder is null || !Options.Current.Enabled) return;
        if (__result.Source == ItemIconSource.Render) return;
        if (__result.Source == ItemIconSource.File && !IsDefault(__result.File)) return;
        try
        {
            if (s_byRecord.GetOrAdd(record, id => Find(__instance.Database, id)) is { } file) __result = new ItemIconChoice(ItemIconSource.File, file);
        }
        catch (Exception e)
        {
            On = false;
            FweMeitouMod.Context?.LogError($"item icons switched off: {e.GetType().Name}: {e.Message}");
        }
    }

    static bool IsDefault(string? file) => file is null || Path.GetFileName(file).Equals("default_icon.png", StringComparison.OrdinalIgnoreCase);

    static string? Find(GameDatabase db, string id)
    {
        if (db.Find(id) is not { } r || ItemIcons.Renders(r)) return null;
        if (!Path.GetFileName(r.DefinedBy).Equals(RecordIds.OriginalMod, StringComparison.OrdinalIgnoreCase)) return null;
        var file = Locate(ItemIcons.StaticIconOf(r));
        if (file is null) Interlocked.Increment(ref NotFound);
        else Interlocked.Increment(ref Found);
        return file;
    }

    /// <summary>
    /// The file in the original's folder an icon path names, or null (see the class).
    /// </summary>
    internal static string? Locate(string icon)
    {
        if (Folder is null || icon.Trim().Length == 0) return null;
        string path = icon.Trim().Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];

        // ".\mods\FO4Commonwealth\character\meshes\fo4\X.png": the part after the mod's folder, in the original's folder (wherever it is).
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 2 && parts[0].Equals("mods", StringComparison.OrdinalIgnoreCase))
        {
            string under = Path.Combine([Folder, .. parts[2..]]);
            if (File.Exists(under)) return under;
        }

        var byName = Names();
        string bare = parts.Length > 0 ? parts[^1] : path;
        if (byName.TryGetValue(bare, out var named)) return named;
        if (bare.StartsWith("Nora", StringComparison.OrdinalIgnoreCase) && byName.TryGetValue(bare[4..], out var unprefixed)) return unprefixed;
        return null;
    }

    /// <summary>
    /// The original's PNG files by bare name (the first of a name in a sorted walk), read once.
    /// </summary>
    static Dictionary<string, string> Names()
    {
        if (s_byName is { } ready) return ready;
        lock (s_lock)
        {
            if (s_byName is { } again) return again;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Folder is not null && Directory.Exists(Folder))
                foreach (var f in Directory.EnumerateFiles(Folder, "*.png", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                    map.TryAdd(Path.GetFileName(f), f);
            return s_byName = map;
        }
    }

    /// <summary>
    /// For FweMeitouCheck: forget what was looked up.
    /// </summary>
    internal static void Reset()
    {
        s_byRecord.Clear();
        s_byName = null;
        Found = NotFound = 0;
    }
}
