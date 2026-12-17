using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class PickerRow
{
    internal readonly CatalogFolder Folder;
    internal readonly MatchPhrase Phrase;

    readonly string separatorKey;
    internal bool IsSeparator { get { return separatorKey != null; } }
    PickerRow(string separatorKey) { this.separatorKey = separatorKey; }

    internal static PickerRow NewSeparator(string libraryKey)
    {
        return new PickerRow("separator:" + libraryKey + ":" + Guid.NewGuid().ToString("N"));
    }

    internal static bool IsSeparatorKey(string key)
    {
        Guid id;
        return key.StartsWith("separator:library:", StringComparison.Ordinal) &&
            Guid.TryParseExact(key.Substring(key.LastIndexOf(':') + 1), "N", out id);
    }

    internal PickerRow(CatalogFolder folder) { Folder = folder; }
    internal PickerRow(MatchPhrase phrase) { Phrase = phrase; }
    internal string Key { get { return separatorKey ?? (Folder == null ? Phrase.ColorKey : Folder.ColorKey); } }
    internal string Name { get { return IsSeparator ? "" : Folder == null ? Phrase.Label : Folder.Name; } }

    internal static List<PickerRow> SavedRows(Catalog snapshot, string[] keys, string query, Func<CatalogFolder, string> renamedPath = null)
    {
        var savedKeys = new HashSet<string>(keys, StringComparer.Ordinal);
        var entries = new Dictionary<string, PickerRow>(StringComparer.Ordinal);
        var words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        query = query.Trim();
        foreach (var phrase in snapshot.Phrases)
        {
            if (!savedKeys.Contains(phrase.ColorKey)) continue;
            int rank = words.Length == 0 ? 0 : phrase.SearchRank(query, words, renamedPath == null ? "" : renamedPath(phrase.Category));
            if (rank < 0) continue;
            entries[phrase.ColorKey] = new PickerRow(phrase);
            ranks[phrase.ColorKey] = rank;
        }
        foreach (string key in keys)
        {
            if (words.Length == 0 && IsSeparatorKey(key) && key.StartsWith("separator:" + snapshot.LibraryKey + ":", StringComparison.Ordinal))
            {
                entries[key] = new PickerRow(key);
                continue;
            }
            CatalogFolder folder;
            if (!snapshot.FoldersByKey.TryGetValue(key, out folder)) continue;
            string name = renamedPath == null ? "" : renamedPath(folder);
            if (words.All(word => folder.Path.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0)) entries[key] = new PickerRow(folder);
        }
        var visible = keys.Where(entries.ContainsKey);
        if (words.Length > 0) visible = visible.OrderBy(key => ranks.ContainsKey(key) ? ranks[key] : 6);
        return visible.Select(key => entries[key]).ToList();
    }

    internal static void SaveOrder(TrayPreferences preferences, string scope, List<PickerRow> rows, string removedKey = null)
    {
        var keys = rows.Select(row => row.Key).ToList();
        var visible = new HashSet<string>(keys, StringComparer.Ordinal);
        // Retain preferences for entries that may return after a catalog reload.
        var missing = preferences.OrderFor(scope).Where(key => key != removedKey && !visible.Contains(key));
        preferences.SetOrder(scope, keys.Concat(missing));
    }

    internal static List<PickerRow> FolderRows(CatalogFolder folder, string[] order)
    {
        var items = folder.Children.Values.Select(child => new PickerRow(child))
            .Concat(folder.Phrases.Select(phrase => new PickerRow(phrase)));
        if (order.Length == 0) return items.ToList();
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < order.Length; index++) ranks.Add(order[index], index);
        return items.Concat(order.Where(IsSeparatorKey).Select(key => new PickerRow(key))).OrderBy(row =>
        {
            int rank;
            return ranks.TryGetValue(row.Key, out rank) ? rank : Int32.MaxValue;
        }).ToList();
    }
}
