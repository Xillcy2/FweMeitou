using System.Security.Cryptography;
using System.Text;
using Meitou.Data;

namespace FweMeitou;

/// <summary>
/// One record of the original the port reads (Generated/RecordIds.cs).
/// </summary>
/// <param name="Id">The string id.</param>
/// <param name="Type">The FCS type number.</param>
/// <param name="TypeName">The type, for the log.</param>
/// <param name="Fingerprint">The reference lists' fingerprint when the table was made; null: checked for type only.</param>
/// <param name="Part">The part of the port that needs it (start, recruit, pairs, armour, vertibird).</param>
internal sealed record Expected(string Id, int Type, string TypeName, string? Fingerprint, string Part);

/// <summary>
/// Compares the loaded data with the table made from the original's FO4Commonwealth.mod, once per session in the data phase. A record that is
/// missing or of another type is a failure and switches its part off (the part would misread it); a changed reference list is reported (the
/// original was updated, or another mod edits the record) and the part stays on, since data mods may add to a list on purpose.
/// </summary>
internal static class RecordCheck
{
    /// <summary>
    /// The result of the last check (null before the data phase).
    /// </summary>
    internal static volatile Result? Last;

    /// <param name="Missing">Records not in the data or of another type, with the part that needs them.</param>
    /// <param name="Changed">Records whose reference lists differ from the table.</param>
    /// <param name="OriginalLoaded">Whether FO4Commonwealth.mod is among the loaded data files.</param>
    /// <param name="Checked">How many records were compared.</param>
    internal sealed record Result(IReadOnlyList<Expected> Missing, IReadOnlyList<Expected> Changed, bool OriginalLoaded, int Checked)
    {
        /// <summary>Whether a part may run: the original is loaded and none of its records is missing.</summary>
        internal bool PartOk(string part) => OriginalLoaded && !Missing.Any(e => e.Part == part);

        /// <summary>Armour records present in the data (missing ones are skipped one by one, the part stays on).</summary>
        internal bool ArmourPresent(string id) => !Missing.Any(e => e.Id == id);

        /// <summary>One line for the log and the F10 row.</summary>
        internal string Describe() => !OriginalLoaded
            ? $"{RecordIds.OriginalMod} is not loaded: enable the original above this mod; every part is off"
            : $"{Checked} records of {RecordIds.OriginalMod} checked: {Missing.Count} missing or of another type"
              + (Missing.Count > 0 ? $" ({string.Join(", ", Missing.Take(5).Select(e => $"{e.Id} for {e.Part}"))}{(Missing.Count > 5 ? ", ..." : "")})" : "")
              + $", {Changed.Count} with changed references"
              + (Changed.Count > 0 ? $" ({string.Join(", ", Changed.Take(5).Select(e => e.Id))}{(Changed.Count > 5 ? ", ..." : "")})" : "");
    }

    /// <summary>
    /// Checks <paramref name="db"/> against the table.
    /// </summary>
    internal static Result Run(GameDatabase db)
    {
        bool loaded = db.Files.Any(f => string.Equals(Path.GetFileName(f), RecordIds.OriginalMod, StringComparison.OrdinalIgnoreCase));
        var missing = new List<Expected>();
        var changed = new List<Expected>();
        foreach (var e in RecordIds.Table)
        {
            if (db.Find(e.Id) is not { } r || (int)r.Type != e.Type)
            {
                missing.Add(e);
                continue;
            }

            if (e.Fingerprint is { } want && Fingerprint(r) != want) changed.Add(e);
        }

        return Last = new Result(missing, changed, loaded, RecordIds.Table.Length);
    }

    /// <summary>
    /// The reference lists' fingerprint, as tools/gen_ids.py computes it: each list with entries, in ordinal order of names, as
    /// "list:" + targets in ordinal order joined by "," + ";", hashed with SHA-256, the first 16 hex digits.
    /// </summary>
    internal static string Fingerprint(GameRecord r)
    {
        var text = new StringBuilder();
        foreach (string list in r.ReferenceLists.OrderBy(l => l, StringComparer.Ordinal))
        {
            var targets = r.GetReferences(list).Select(x => x.TargetStringId).OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (targets.Count == 0) continue;

            text.Append(list).Append(':').Append(string.Join(",", targets)).Append(';');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}
