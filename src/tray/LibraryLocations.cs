using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal sealed class LibraryLocation
{
    internal readonly string Path;
    internal readonly bool IsFile;
    internal LibraryLocation(string path, bool isFile) { Path = path; IsFile = isFile; }

    internal void OpenInExplorer()
    {
        if (!(IsFile ? File.Exists(Path) : Directory.Exists(Path)))
            throw new IOException("The source location is no longer available. Reload the library and try again.");
        string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        string arguments = (IsFile ? "/select," : "") + "\"" + Path + "\"";
        using (Process.Start(new ProcessStartInfo(explorer, arguments))) { }
    }
}

internal static class LibraryLocations
{
    static readonly Regex DeviceName = new Regex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static LibraryLocation BackingEntry(string root, Catalog catalog, CatalogFolder folder)
    {
        string path = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar + folder.Path;
        var sources = Sources(catalog, folder).ToArray();
        if (sources.Length > 0 && sources.All(source => Below(source, path)))
            return new LibraryLocation(path, false);
        if (sources.Length == 1 && sources[0].Equals(path, StringComparison.OrdinalIgnoreCase))
            return new LibraryLocation(path, true);
        return null;
    }

    internal static LibraryLocation ExplorerLocation(string root, Catalog catalog, PickerRow row)
    {
        if (row.Phrase != null) return new LibraryLocation(row.Phrase.SourcePath, true);
        var entry = BackingEntry(root, catalog, row.Folder);
        if (entry != null) return entry;
        var sources = Sources(catalog, row.Folder).Take(2).ToArray();
        return sources.Length == 1 && File.Exists(sources[0])
            ? new LibraryLocation(sources[0], true) : new LibraryLocation(root, false);
    }

    static IEnumerable<string> Sources(Catalog catalog, CatalogFolder folder)
    {
        return catalog.Phrases.Where(phrase => AtOrBelow(phrase.Folder, folder.Path))
            .Select(phrase => phrase.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal static bool AtOrBelow(string path, string parent)
    {
        return path.Equals(parent, StringComparison.OrdinalIgnoreCase) || Below(path, parent);
    }

    static bool Below(string path, string parent)
    {
        return path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static Dictionary<string, string> Rename(string root, Catalog catalog, CatalogFolder folder,
        LibraryLocation source, string name, TrayPreferences preferences)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(".", StringComparison.Ordinal) ||
            DeviceName.IsMatch(name.Split('.')[0].TrimEnd()))
            throw new InvalidOperationException("Enter a valid Windows " + (source.IsFile ? "file" : "folder") + " name.");
        if (source.IsFile && !Catalog.IsYaml(name))
            throw new InvalidOperationException("Use a .yml or .yaml extension and a name that does not start with an underscore.");
        string destination = Path.Combine(Path.GetDirectoryName(source.Path), name);
        string newFolder = folder.Parent.Path.Length == 0 ? name : Path.Combine(folder.Parent.Path, name);
        Move(source.Path, destination, source.IsFile);
        try
        {
            var updated = Catalog.Load(root);
            var remap = Remap(catalog, updated, folder.Path, newFolder, source.Path, destination);
            if (preferences.HasEntrySettings && remap.Any(pair => pair.Key != pair.Value))
                preferences.RemapEntries(remap);
            return remap;
        }
        catch
        {
            try { Move(destination, source.Path, source.IsFile); }
            catch (IOException error) { throw new IOException("The original location could not be restored. Check the renamed entry in Explorer.", error); }
            catch (UnauthorizedAccessException error) { throw new IOException("The original location could not be restored. Check the renamed entry in Explorer.", error); }
            throw;
        }
    }

    static Dictionary<string, string> Remap(Catalog oldCatalog, Catalog newCatalog, string oldFolder, string newFolder,
        string source, string destination)
    {
        const string changed = "The renamed entry could not be reloaded. Check for changes to its source and try again.";
        var remap = new Dictionary<string, string>(StringComparer.Ordinal);
        var folders = newCatalog.FoldersByKey.Values.ToDictionary(folder => folder.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in oldCatalog.FoldersByKey.Values.Where(folder => AtOrBelow(folder.Path, oldFolder)))
        {
            CatalogFolder next;
            if (!folders.TryGetValue(newFolder + folder.Path.Substring(oldFolder.Length), out next))
                throw new IOException(changed);
            remap.Add(folder.ColorKey, next.ColorKey);
        }
        var files = newCatalog.Phrases.Where(phrase => AtOrBelow(phrase.SourcePath, destination))
            .ToLookup(phrase => phrase.SourcePath, StringComparer.OrdinalIgnoreCase);
        foreach (var phrase in oldCatalog.Phrases.Where(phrase => AtOrBelow(phrase.SourcePath, source)))
        {
            var next = files[destination + phrase.SourcePath.Substring(source.Length)]
                .FirstOrDefault(candidate => candidate.SourceIndex == phrase.SourceIndex);
            if (next == null || next.Label != phrase.Label || next.Template != phrase.Template || next.Html != phrase.Html)
                throw new IOException(changed);
            remap.Add(phrase.ColorKey, next.ColorKey);
        }
        return remap;
    }

    static void Move(string source, string destination, bool file)
    {
        Action<string, string> move = file ? (Action<string, string>)File.Move : Directory.Move;
        if (!source.Equals(destination, StringComparison.OrdinalIgnoreCase))
        {
            move(source, destination);
            return;
        }
        if (source.Equals(destination, StringComparison.Ordinal)) return;
        // A temporary sibling allows case-only renames on Windows.
        string temporary = Path.Combine(Path.GetDirectoryName(source), Guid.NewGuid().ToString("N") + ".tmp");
        move(source, temporary);
        try { move(temporary, destination); }
        catch { move(temporary, source); throw; }
    }
}
