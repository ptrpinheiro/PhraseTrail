using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal static class MatchBackups
{
    internal static string Root = Path.Combine(Path.GetDirectoryName(TrayProgram.PreferencesFile), "Backups");
    const int Copies = 10;

    internal static string Folder(string path)
    {
        string id = PhraseSource.Revision(Path.GetFullPath(path).ToUpperInvariant()).Substring(0, 16).Replace('/', '_');
        string name = Path.GetFileName(path);
        return Path.Combine(Root, (name.Length > 60 ? name.Substring(0, 60) : name) + "-" + id);
    }

    internal static void Create(string path, byte[] original)
    {
        string folder = Folder(path);
        Directory.CreateDirectory(folder);
        string name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N") + ".bak";
        string destination = Path.Combine(folder, name);
        using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(original, 0, original.Length);
            stream.Flush(true);
        }

        // A locked older copy should not prevent a save. Only prune our own timestamped copies.
        try
        {
            foreach (string file in Directory.GetFiles(folder, "*.bak")
                .Where(file => file != destination && Regex.IsMatch(Path.GetFileName(file),
                    @"^\d{8}-\d{6}-\d{7}-[0-9a-f]{32}\.bak$"))
                .OrderByDescending(file => file, StringComparer.Ordinal).Skip(Copies - 1))
                File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
