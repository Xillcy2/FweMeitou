using Meitou.Data.Fcs;
using Meitou.Modding;

namespace FweMeitou;

/// <summary>
/// 1.4: the original's Chinese names, descriptions and dialogue in English (tester report 2026-12-17: "most of the mod's descriptions, items, and
/// text are in Chinese"). In the data phase every string of <see cref="EnglishText"/> whose record still holds the very Chinese text the table was
/// made from (its hash) is replaced: names through a rename, the other fields as values. A string the original's author has changed since is left
/// as it is and counted. Only what a player sees is translated (the record kinds the game shows: armour, guns, items, races, characters, the
/// faction, the start, the squad's quiz lines and the materials); animations, dialogue packages and other internal records keep their names,
/// which the game may look records up by.
/// </summary>
internal static class Translation
{
    internal static int Translated, Changed, Missing;

    internal static string Note => Translated == 0 && Changed == 0 && Missing == 0 ? "not run"
        : $"{Translated} strings in English" + (Changed > 0 ? $", {Changed} changed by the original since (left as they are)" : "")
          + (Missing > 0 ? $", {Missing} records not loaded" : "");

    internal static void EditData(ModDataContext c)
    {
        Translated = Changed = Missing = 0;
        Dictionary<string, FcsRecord> edits = new(StringComparer.Ordinal);
        foreach (var (id, field, of, text) in EnglishText.Table)
        {
            if (c.Data.Find(id) is not { } record)
            {
                Missing++;
                continue;
            }

            string now = field.Length == 0 ? record.Name : record.GetString(field);
            if (!Matches(now, of, out bool realBreaks))
            {
                if (now != Shown(text, realBreaks)) Changed++;
                continue;
            }

            if (!edits.TryGetValue(id, out var edit)) edits[id] = edit = c.Edit(id);
            if (field.Length == 0)
            {
                edit.Name = Shown(text, realBreaks);
                edit.Flags |= 2;
            }
            else edit.Strings[field] = Shown(text, realBreaks);
            Translated++;
        }

        c.Log($"English text: {Note}");
    }

    /// <summary>
    /// Whether <paramref name="text"/> is the Chinese the table entry was made from: FNV-1a over its UTF-16 units, line breaks written as the two
    /// characters <c>\n</c> (as the table's source lists them); <paramref name="realBreaks"/> says the record holds real line breaks.
    /// </summary>
    internal static bool Matches(string text, uint of, out bool realBreaks)
    {
        realBreaks = text.Contains('\n');
        string key = realBreaks ? text.Replace("\r\n", "\\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) : text;
        return Hash(key) == of;
    }

    internal static string Shown(string english, bool realBreaks) => realBreaks ? english.Replace("\\n", "\n", StringComparison.Ordinal) : english;

    internal static uint Hash(string text)
    {
        uint h = 0x811C9DC5;
        foreach (char ch in text)
        {
            h ^= ch;
            h *= 0x01000193;
        }

        return h;
    }
}
