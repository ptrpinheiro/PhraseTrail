using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using YamlDotNet.Core;

internal sealed class MatchDocument
{
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    internal readonly string Root, Path, Relative, Text, Issue;
    internal readonly MatchYaml Yaml;
    internal readonly List<MatchPhrase> Phrases = new List<MatchPhrase>();
    readonly byte[] original;
    readonly Encoding encoding;

    MatchDocument(string root, string path, byte[] original, Encoding encoding, string text)
    {
        Root = root;
        Path = path;
        Relative = path.Substring(root.Length).TrimStart(System.IO.Path.DirectorySeparatorChar);
        this.original = original;
        this.encoding = encoding;
        Text = text;
        try
        {
            var issues = new List<string>();
            Phrases = Catalog.ParseFile(Relative, Path, text, issues);
            if (issues.Count != 0) Issue = String.Join(Environment.NewLine, issues);
            else Yaml = new MatchYaml(text);
        }
        catch (YamlException error)
        {
            Issue = "YAML at line " + error.Start.Line + ", column " + error.Start.Column + ". " + error.Message;
        }
    }

    internal bool CanChangeEntries
    {
        get { return Yaml != null && Yaml.CanChangeEntries && Yaml.Count == Phrases.Count; }
    }

    internal bool IsNew { get { return original == null; } }

    internal static MatchDocument Open(string root, string path)
    {
        root = System.IO.Path.GetFullPath(root);
        path = ValidatePath(root, path);
        byte[] bytes = File.ReadAllBytes(path);
        using (var stream = new MemoryStream(bytes, false))
        using (var reader = new StreamReader(stream, Utf8, true))
        {
            string text = reader.ReadToEnd();
            return new MatchDocument(root, path, bytes, reader.CurrentEncoding, text);
        }
    }

    internal static MatchDocument New(string root, string path)
    {
        root = System.IO.Path.GetFullPath(root);
        path = ValidatePath(root, path);
        if (File.Exists(path)) throw new IOException("That YAML file already exists. Open it from the file list.");
        return new MatchDocument(root, path, null, Utf8, "matches: []" + Environment.NewLine);
    }

    internal static string ValidatePath(string root, string path)
    {
        path = System.IO.Path.GetFullPath(path);
        string prefix = root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !Catalog.HasYamlExtension(path) ||
            path.Substring(prefix.Length).IndexOf(':') >= 0)
            throw new InvalidOperationException("Choose a .yml or .yaml file inside the current match folder.");
        var directory = new DirectoryInfo(System.IO.Path.GetDirectoryName(path));
        if (!directory.Exists) throw new DirectoryNotFoundException("Choose an existing folder for the YAML file.");
        while (directory != null)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Choose a YAML file in a folder with a direct path.");
            if (String.Equals(directory.FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar),
                root.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) break;
            directory = directory.Parent;
        }
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidOperationException("Choose a YAML file with a direct path.");
        }
        catch (FileNotFoundException) { }
        return path;
    }

    internal MatchDocument Edit(int index, MatchFields fields, TrayPreferences preferences)
    {
        return SaveStaged(StageEdit(index, fields), preferences);
    }

    internal MatchDocument StageEdit(int index, MatchFields fields)
    {
        var next = Updated(Yaml.Edit(index, fields));
        CheckRows(next, Phrases.Count, index, 0);
        var edited = next.Yaml.FieldsAt(index);
        if (edited == null || edited.Label != fields.Label || edited.TriggerMode != fields.TriggerMode ||
            !edited.Triggers.SequenceEqual(fields.Triggers) || !edited.SearchTerms.SequenceEqual(fields.SearchTerms) ||
            edited.Replacement != fields.Replacement)
            throw new InvalidOperationException("The guided edit could not be applied. Use the YAML tab for this match.");
        return next;
    }

    internal MatchDocument Add(MatchFields fields, TrayPreferences preferences)
    {
        return SaveStaged(StageAdd(fields), preferences);
    }

    internal MatchDocument StageAdd(MatchFields fields)
    {
        var next = Updated(Yaml.Add(fields));
        CheckRows(next, Phrases.Count + 1, -1, 0);
        return next;
    }

    internal MatchDocument Duplicate(int index, TrayPreferences preferences)
    {
        return SaveStaged(StageDuplicate(index), preferences);
    }

    internal MatchDocument StageDuplicate(int index)
    {
        var entry = Transferable(index);
        var next = Updated(Yaml.Append(entry));
        CheckRows(next, Phrases.Count + 1, -1, 0);
        CheckTransfer(index, next);
        return next;
    }

    internal MatchDocument Delete(int index, TrayPreferences preferences)
    {
        var next = Updated(Yaml.Remove(index));
        CheckRows(next, Phrases.Count - 1, index, -1);
        Commit(this, next, InOrder(next, index), preferences);
        return next;
    }

    internal MatchDocument Move(int index, MatchDocument destination, TrayPreferences preferences)
    {
        if (String.Equals(Path, destination.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a different destination file.");
        if (!String.Equals(Root, destination.Root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a destination in the current match folder.");
        if (!destination.CanChangeEntries)
            throw new InvalidOperationException("Open the destination in the YAML tab and fix its structure before moving the match.");
        var entry = Transferable(index);
        var target = destination.Updated(destination.Yaml.Append(entry));
        destination.CheckRows(target, destination.Phrases.Count + 1, -1, 0);
        CheckTransfer(index, target);
        var remaining = Updated(Yaml.Remove(index));
        CheckRows(remaining, Phrases.Count - 1, index, -1);
        var remap = InOrder(remaining, index);
        foreach (var pair in destination.InOrder(target, -1)) remap.Add(pair.Key, pair.Value);
        var source = Phrases[index];
        var moved = target.Phrases.Last();
        remap[source.ColorKey] = moved.ColorKey;
        string previousScope = source.Folder.Equals(moved.Folder, StringComparison.OrdinalIgnoreCase) ? null :
            Catalog.FolderScope(Root, source.Folder);
        Commit(this, remaining, remap, preferences, destination, target, source.ColorKey, previousScope);
        return target;
    }

    MatchYaml.Entry Transferable(int index)
    {
        var entry = Yaml.EntryAt(index);
        if (entry.Referenced)
            throw new InvalidOperationException("Use the YAML tab to copy or move this match and its YAML anchors or aliases together.");
        return entry;
    }

    void CheckTransfer(int index, MatchDocument destination)
    {
        if (!Yaml.SameMatch(index, destination.Yaml, destination.Phrases.Count - 1))
            throw new InvalidOperationException("Copying this match would change its YAML values. Use the YAML tab to move it.");
    }

    internal MatchPhrase SaveScalar(int index, string updated, bool label, string value, TrayPreferences preferences)
    {
        var next = Updated(updated);
        if (next.Phrases.Count != Phrases.Count)
            throw new InvalidOperationException("The edit changed the number of matches.");
        if (CanChangeEntries) CheckRows(next, Phrases.Count, index, 0);
        var edited = next.Phrases[index];
        if (label && edited.Label != value)
            throw new InvalidOperationException("The new label could not be saved.");
        if (!label && (edited.EditableSource == null || edited.Template != value))
            throw new InvalidOperationException("The edited match could not be saved as plain text.");
        Commit(this, next, InOrder(next, -1), preferences);
        return edited;
    }

    internal MatchDocument SaveFormEdit(int index, string text, TrayPreferences preferences)
    {
        return SaveStaged(StageFormEdit(index, text), preferences);
    }

    internal MatchDocument StageFormEdit(int index, string text)
    {
        var next = Updated(text);
        CheckRows(next, Phrases.Count, index, 0);
        return next;
    }

    internal MatchDocument SaveYaml(string text, TrayPreferences preferences)
    {
        var next = Updated(text);
        return SaveStaged(next, preferences, MapEntries(next, true));
    }

    internal MatchDocument SaveStaged(MatchDocument next, TrayPreferences preferences, Dictionary<string, string> keys = null)
    {
        if (next.Path != Path || next.Issue != null || next.IsNew)
            throw new InvalidOperationException("The draft is not valid for this file.");
        Commit(this, next, keys ?? InOrder(next, -1), preferences);
        return next;
    }

    internal Dictionary<string, string> MapEntries(MatchDocument next, bool fromYaml)
    {
        if (!fromYaml) return InOrder(next, -1);
        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Yaml != null)
        {
            var before = Phrases.ToDictionary(phrase => phrase.SourceIndex);
            var after = next.Phrases.ToDictionary(phrase => phrase.SourceIndex);
            MapUnique(before, after, remap, phrase => Yaml.Fingerprint(phrase.SourceIndex),
                phrase => next.Yaml.Fingerprint(phrase.SourceIndex));
            MapUnique(before, after, remap, phrase => phrase.ColorKey, phrase => phrase.ColorKey);
            MapUnique(before, after, remap, phrase => phrase.Label, phrase => phrase.Label);
            foreach (var phrase in before.Values) remap[phrase.ColorKey] = null;
        }
        return remap;
    }

    internal string TriggerWarning(MatchDocument next)
    {
        // Check only newly introduced occurrences, so an unrelated edit doesn't flag old conflicts.
        var existing = Phrases.SelectMany(p => p.TypedTriggers).ToLookup(t => t, StringComparer.Ordinal);
        var proposed = next.Phrases.SelectMany(p => p.TypedTriggers, (p, trigger) => new { p, trigger })
            .ToLookup(item => item.trigger, item => item.p, StringComparer.Ordinal);
        var added = proposed.Where(group => group.Count() > existing[group.Key].Count()).ToList();
        if (added.Count == 0) return null;
        var other = Catalog.Load(Root).Phrases
            .Where(p => !String.Equals(p.SourcePath, Path, StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.TypedTriggers, (p, trigger) => new { p, trigger })
            .ToLookup(item => item.trigger, item => item.p, StringComparer.Ordinal);
        var warnings = new List<string>();
        foreach (var group in added)
        {
            var matches = group.Concat(other[group.Key]).ToList();
            if (matches.Count < 2) continue;
            warnings.Add("“" + group.Key + "”  " + String.Join(" / ", matches.Take(3)
                .Select(p => p.Label + " (" + p.File + ", line " + p.SourceLine + ")")) +
                (matches.Count > 3 ? " …" : ""));
        }
        if (warnings.Count == 0) return null;
        return "These triggers occur more than once in the match library.\n\n" +
            String.Join("\n", warnings.Take(6)) + (warnings.Count > 6 ? "\n…" : "") +
            "\n\nSave with duplicate triggers?";
    }

    static void MapUnique(Dictionary<int, MatchPhrase> before, Dictionary<int, MatchPhrase> after,
        Dictionary<string, string> remap, Func<MatchPhrase, string> oldKey, Func<MatchPhrase, string> newKey)
    {
        var next = after.Values.ToLookup(newKey, StringComparer.Ordinal);
        foreach (var group in before.Values.ToLookup(oldKey, StringComparer.Ordinal))
        {
            if (String.IsNullOrEmpty(group.Key) || group.Count() != 1 || next[group.Key].Count() != 1) continue;
            var source = group.Single();
            var target = next[group.Key].Single();
            remap[source.ColorKey] = target.ColorKey;
            before.Remove(source.SourceIndex);
            after.Remove(target.SourceIndex);
        }
    }

    internal MatchDocument Updated(string text)
    {
        byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var next = new MatchDocument(Root, Path, bytes, encoding, text);
        if (next.Issue != null) throw new InvalidOperationException(next.Issue);
        return next;
    }

    void CheckRows(MatchDocument next, int count, int changed, int delta)
    {
        if (!next.CanChangeEntries || next.Phrases.Count != count)
            throw new InvalidOperationException("The edit could not be applied to this YAML structure. Use the YAML tab.");
        for (int i = 0; i < Phrases.Count; i++)
            if (i != changed && !Yaml.SameMatch(i, next.Yaml, i > changed ? i + delta : i))
                throw new InvalidOperationException("The edit would change a neighboring match. Use the YAML tab for this file.");
    }

    Dictionary<string, string> InOrder(MatchDocument next, int removed)
    {
        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < Phrases.Count; i++)
            remap.Add(Phrases[i].ColorKey, i == removed ? null :
                next.Phrases[removed >= 0 && i > removed ? i - 1 : i].ColorKey);
        return remap;
    }

    static void Commit(MatchDocument oldSource, MatchDocument source, Dictionary<string, string> remap,
        TrayPreferences preferences, MatchDocument oldDestination = null, MatchDocument destination = null,
        string movedEntry = null, string previousScope = null)
    {
        var changes = new List<FileChange>();
        try
        {
            Stage(changes, oldSource, source);
            if (oldDestination != null) Stage(changes, oldDestination, destination);
            foreach (var change in changes) change.BackUp();
            foreach (var change in changes) change.Apply();
            if (preferences != null && preferences.HasEntrySettings &&
                (remap.Any(pair => pair.Key != pair.Value) || previousScope != null))
                preferences.RemapEntries(remap, movedEntry, previousScope);
        }
        catch (Exception error)
        {
            var failures = new List<string>();
            foreach (var change in Enumerable.Reverse(changes))
            {
                try { change.RollBack(); }
                catch (IOException rollback) { failures.Add(rollback.Message); }
                catch (UnauthorizedAccessException rollback) { failures.Add(rollback.Message); }
            }
            if (failures.Count != 0)
                throw new IOException(error.Message + Environment.NewLine + String.Join(Environment.NewLine, failures), error);
            throw;
        }
        finally
        {
            foreach (var change in changes) change.Dispose();
        }
    }

    static void Stage(List<FileChange> changes, MatchDocument before, MatchDocument after)
    {
        if (before.original != null && before.original.SequenceEqual(after.original)) return;
        var change = new FileChange(before, after);
        changes.Add(change);
        change.Stage();
    }

    sealed class FileChange : IDisposable
    {
        readonly MatchDocument before, after;
        readonly string temp, backup;
        FileStream originalHandle;
        bool applied, ownsTemp, keepBackup;

        internal FileChange(MatchDocument before, MatchDocument after)
        {
            this.before = before;
            this.after = after;
            temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(before.Path), Guid.NewGuid().ToString("N") + ".tmp");
            backup = temp + ".bak";
        }

        internal void Stage()
        {
            ValidatePath(before.Root, before.Path);
            if (before.original != null)
            {
                originalHandle = new FileStream(before.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using (var copy = new MemoryStream())
                {
                    originalHandle.CopyTo(copy);
                    if (!before.original.SequenceEqual(copy.ToArray())) throw Changed(before);
                }
            }
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                ownsTemp = true;
                stream.Write(after.original, 0, after.original.Length);
            }
        }

        internal void BackUp()
        {
            if (before.original != null) MatchBackups.Create(before.Path, before.original);
        }

        internal void Apply()
        {
            ValidatePath(before.Root, before.Path);
            if (originalHandle == null)
            {
                if (File.Exists(before.Path)) throw Changed(before);
                File.Move(temp, before.Path);
                applied = true;
                return;
            }
            File.Replace(temp, before.Path, backup);
            applied = true;
            originalHandle.Dispose();
            originalHandle = null;
            if (!before.original.SequenceEqual(File.ReadAllBytes(backup))) throw Changed(before);
        }

        internal void RollBack()
        {
            if (!applied) return;
            keepBackup = true;
            string recovery = File.Exists(backup) ? " The previous copy is at " + backup + "." : "";
            try
            {
                if (!after.original.SequenceEqual(File.ReadAllBytes(before.Path)))
                    throw new IOException("Another edit changed " + before.Relative + " during the save." + recovery);
            }
            catch (FileNotFoundException error)
            {
                throw new IOException(before.Relative + " was removed during the save." + recovery, error);
            }
            if (before.original == null) File.Delete(before.Path);
            else File.Replace(backup, before.Path, null);
            keepBackup = false;
        }

        static IOException Changed(MatchDocument file)
        {
            return new IOException(file.Relative + " changed on disk. Reload the file before saving again.");
        }

        public void Dispose()
        {
            if (originalHandle != null) originalHandle.Dispose();
            if (ownsTemp) DeleteIfPresent(temp);
            if (applied && !keepBackup) DeleteIfPresent(backup);
        }

        static void DeleteIfPresent(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
