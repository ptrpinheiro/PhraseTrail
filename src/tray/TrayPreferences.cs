using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class TrayPreferences
{
    internal const int MaxPreviewLines = 500;
    const string MinimumPreviewKey = "preview-minimum";
    internal const string PinnedScope = "pinned";
    internal const int RecentLimit = 20;
    const string RecentPrefix = "recent:";
    const string PreviewLinesKey = "preview-lines";
    const string ShortcutKey = "picker-shortcut";
    const string PhraseMenuButtonKey = "phrase-menu-button";
    const string OrderPrefix = "order:";
    const string NamePrefix = "name:";
    readonly string path;
    Dictionary<string, string> choices = new Dictionary<string, string>(StringComparer.Ordinal);

    internal TrayPreferences(string path)
    {
        this.path = path;
        try { choices = Read(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal int PreviewLines
    {
        get
        {
            int count;
            return TryPreviewLines(Get(PreviewLinesKey), out count) ? count : MaxPreviewLines;
        }
    }

    internal int MinimumPreviewLines
    {
        get
        {
            int count;
            return TryPreviewLines(Get(MinimumPreviewKey), out count) ? count : 10;
        }
    }

    internal void SetPreviewSize(int minimum, int limit)
    {
        if (minimum < 1 || minimum > MaxPreviewLines) throw new ArgumentOutOfRangeException("minimum");
        if (limit < 1 || limit > MaxPreviewLines) throw new ArgumentOutOfRangeException("limit");
        Update(updated =>
        {
            updated[MinimumPreviewKey] = minimum.ToString(CultureInfo.InvariantCulture);
            updated[PreviewLinesKey] = limit.ToString(CultureInfo.InvariantCulture);
        });
    }

    internal bool RejectedShortcut { get; private set; }

    internal Keys Shortcut
    {
        get
        {
            int value;
            return Int32.TryParse(Get(ShortcutKey), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                ? (Keys)value : PickerHotkey.Default;
        }
    }

    internal void SetShortcut(Keys combination)
    {
        if (!PickerHotkey.IsValid(combination)) throw new ArgumentOutOfRangeException("combination");
        Set(ShortcutKey, combination == PickerHotkey.Default ? null : ((int)combination).ToString(CultureInfo.InvariantCulture));
    }

    internal MouseButtons PhraseMenuButton
    {
        get { return Get(PhraseMenuButtonKey) == "right" ? MouseButtons.Right : MouseButtons.Left; }
    }

    internal void SetPhraseMenuButton(MouseButtons button)
    {
        if (button != MouseButtons.Left && button != MouseButtons.Right) throw new ArgumentOutOfRangeException("button");
        Set(PhraseMenuButtonKey, button == MouseButtons.Right ? "right" : null);
    }

    internal string[] OrderFor(string scope)
    {
        return (Get(OrderPrefix + scope) ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal int Revision { get; private set; }

    internal bool HasEntrySettings { get { return choices.Keys.Any(key => key.Length == 44 || IsFolderKey(key) ||
        key.StartsWith(OrderPrefix, StringComparison.Ordinal) || key.StartsWith(NamePrefix, StringComparison.Ordinal)); } }

    internal bool HasFolderNames { get { return choices.Keys.Any(key => key.StartsWith(NamePrefix, StringComparison.Ordinal)); } }

    internal string FolderName(CatalogFolder folder) { return Get(NamePrefix + folder.ColorKey) ?? folder.Name; }

    internal void SetFolderName(CatalogFolder folder, string name)
    {
        Set(NamePrefix + folder.ColorKey, name == folder.Name ? null : name);
    }

    internal void RemapEntries(Dictionary<string, string> remap, string movedEntry = null, string previousScope = null)
    {
        Update(updated =>
        {
            // Read all moved settings before writing any destination keys.
            var moves = updated.Select(pair => new { pair.Key, pair.Value, NewKey = RemapSettingKey(pair.Key, remap) })
                .Where(pair => pair.NewKey != pair.Key).ToArray();
            foreach (var pair in moves) updated.Remove(pair.Key);
            foreach (var pair in moves)
                if (pair.NewKey != null) updated[pair.NewKey] = pair.Value;
            foreach (string scope in updated.Keys.Where(key => key.StartsWith(OrderPrefix, StringComparison.Ordinal)).ToArray())
            {
                string order = String.Join(",", updated[scope].Split(',')
                    .Where(key => key != movedEntry || scope != OrderPrefix + previousScope)
                    .Select(key =>
                    {
                        string replacement;
                        return remap.TryGetValue(key, out replacement) ? replacement : key;
                    }).Where(key => key != null).Distinct(StringComparer.Ordinal));
                if (order.Length == 0) updated.Remove(scope);
                else updated[scope] = order;
            }
        });
    }

    static string RemapSettingKey(string key, Dictionary<string, string> remap)
    {
        int prefix = key.StartsWith(OrderPrefix, StringComparison.Ordinal) ? OrderPrefix.Length :
            key.StartsWith(NamePrefix, StringComparison.Ordinal) ? NamePrefix.Length : 0;
        string replacement;
        if (!remap.TryGetValue(key.Substring(prefix), out replacement)) return key;
        return replacement == null ? null : key.Substring(0, prefix) + replacement;
    }

    internal void TogglePin(string key)
    {
        var pins = OrderFor(PinnedScope).ToList();
        if (!pins.Remove(key)) pins.Add(key);
        SetOrder(PinnedScope, pins);
    }

    internal string[] Recent(string libraryKey) { return OrderFor(RecentPrefix + libraryKey); }

    internal void Remember(MatchPhrase phrase)
    {
        if (phrase.LibraryKey == null || phrase.ColorKey == null) return;
        var previous = Recent(phrase.LibraryKey);
        if (previous.FirstOrDefault() == phrase.ColorKey) return;
        SetOrder(RecentPrefix + phrase.LibraryKey, new[] { phrase.ColorKey }
            .Concat(previous.Where(key => key != phrase.ColorKey)).Take(RecentLimit));
    }

    internal void ClearRecent(string libraryKey) { SetOrder(RecentPrefix + libraryKey, new string[0]); }

    internal void SetOrder(string scope, IEnumerable<string> items)
    {
        string value = String.Join(",", items);
        Set(OrderPrefix + scope, value.Length == 0 ? null : value);
    }

    internal string Get(string key)
    {
        string choice;
        return choices.TryGetValue(key, out choice) ? choice : null;
    }

    internal void Set(string key, string choice)
    {
        Update(updated =>
        {
            if (choice == null) updated.Remove(key);
            else updated[key] = choice;
        });
    }

    void Update(Action<Dictionary<string, string>> change)
    {
        // Read again before saving so a temporary startup read failure cannot erase saved choices.
        var updated = Read();
        change(updated);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, updated.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + "\t" + pair.Value));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        choices = updated;
        Revision++;
    }

    Dictionary<string, string> Read()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (string line in File.ReadLines(path))
            {
                string[] fields = line.Split('\t');
                if (fields.Length != 2) continue;
                bool valid = ValidSetting(fields[0], fields[1]);
                if (fields[0] == ShortcutKey) RejectedShortcut = !valid;
                if (valid) result[fields[0]] = fields[1];
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        return result;
    }

    static bool ValidSetting(string key, string value)
    {
        int count;
        int[] layout;
        if (key == PickerForm.LayoutKey) return PickerForm.TryReadLayout(value, out layout);
        if (key == PreviewLinesKey || key == MinimumPreviewKey) return TryPreviewLines(value, out count);
        if (key == ShortcutKey)
            return Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) && PickerHotkey.IsValid((Keys)count);
        if (key == PhraseMenuButtonKey) return value == "right";
        if (key.StartsWith(NamePrefix, StringComparison.Ordinal))
            return IsFolderKey(key.Substring(NamePrefix.Length)) && !String.IsNullOrWhiteSpace(value);
        if (key.StartsWith(OrderPrefix, StringComparison.Ordinal))
        {
            string scope = key.Substring(OrderPrefix.Length);
            if (scope.StartsWith(RecentPrefix, StringComparison.Ordinal))
                return scope.Length == RecentPrefix.Length + 52 && scope.StartsWith(RecentPrefix + "library:", StringComparison.Ordinal) &&
                    value.Split(',').All(item => item.Length == 44);
            return (scope == PinnedScope || IsFolderKey(scope) ||
                (scope.Length == 52 && scope.StartsWith("library:", StringComparison.Ordinal))) &&
                value.Split(',').All(item => item.Length == 44 || IsFolderKey(item) || PickerRow.IsSeparatorKey(item));
        }
        if (key.Length == 44) return value == PhraseColors.FolderColor || PhraseColors.NamedIndex(value) >= 0;
        return IsFolderKey(key) && PhraseColors.NamedIndex(value) >= 0;
    }

    static bool IsFolderKey(string key) { return key.Length == 51 && key.StartsWith("folder:", StringComparison.Ordinal); }

    static bool TryPreviewLines(string value, out int count)
    {
        return Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) &&
            count >= 1 && count <= MaxPreviewLines;
    }
}
