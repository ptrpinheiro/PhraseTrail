using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

internal sealed class CatalogFolder
{
    internal readonly string Name, Path, ColorKey;
    internal readonly CatalogFolder Parent;
    internal string ShortPath;
    internal readonly SortedDictionary<string, CatalogFolder> Children =
        new SortedDictionary<string, CatalogFolder>(StringComparer.CurrentCultureIgnoreCase);
    internal readonly List<MatchPhrase> Phrases = new List<MatchPhrase>();

    internal CatalogFolder(string name, string path, string colorKey = null, CatalogFolder parent = null)
    {
        Name = name;
        ShortPath = name.Length == 0 ? "Library" : name;
        Path = path;
        ColorKey = colorKey;
        Parent = parent;
    }
}

internal sealed class Catalog
{
    const string ExportHeader = "# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.";
    const string ColorComment = "# picker-color:";
    const string LeadingBlankError = "While scanning a literal block scalar, found extra spaces in first line.";
    static readonly Regex ImplicitLiteral = new Regex(@"^(?<indent> *)(?<dash>- +)?[\w-]+:[ \t]+\|(?<suffix>[+-]?(?:[ \t]+#.*)?[ \t]*)$");
    static readonly Regex HiddenHtml = new Regex(@"<!--[\s\S]*?-->|<(script|style)\b[^>]*>[\s\S]*?</\1\s*>", RegexOptions.IgnoreCase);
    static readonly Regex HtmlBreak = new Regex(@"<br\b[^>]*>|</(?:p|div|li|tr|h[1-6])\s*>", RegexOptions.IgnoreCase);
    static readonly Regex HtmlTag = new Regex(@"<(?:[^""'>]|""[^""]*""|'[^']*')+>");

    internal readonly List<MatchPhrase> Phrases = new List<MatchPhrase>();
    internal readonly List<string> Issues = new List<string>();
    internal readonly CatalogFolder Root = new CatalogFolder("", "");
    internal readonly Dictionary<string, CatalogFolder> FoldersByKey = new Dictionary<string, CatalogFolder>(StringComparer.Ordinal);
    internal string LibraryKey { get; private set; }

    internal static Catalog Load(string folder)
    {
        var catalog = new Catalog();
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Choose your Espanso match folder.");
        folder = Path.GetFullPath(folder);
        foreach (string file in catalog.YamlFiles(folder))
            catalog.ReadFile(file.Substring(folder.Length).TrimStart(Path.DirectorySeparatorChar), file);
        catalog.Phrases.Sort((left, right) =>
        {
            int order = StringComparer.CurrentCultureIgnoreCase.Compare(left.Label, right.Label);
            return order == 0 ? StringComparer.OrdinalIgnoreCase.Compare(left.File, right.File) : order;
        });
        string library = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        using (var hash = SHA256.Create())
        {
            catalog.LibraryKey = "library:" + Digest(hash, library);
            foreach (var phrase in catalog.Phrases) catalog.AddToFolder(phrase, library, hash);
        }
        catalog.SetFolderPaths();
        return catalog;
    }

    void SetFolderPaths()
    {
        var counts = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var folder in FoldersByKey.Values)
            foreach (string suffix in PathSuffixes(folder))
            {
                int count;
                counts.TryGetValue(suffix, out count);
                counts[suffix] = count + 1;
            }

        foreach (var folder in FoldersByKey.Values)
        {
            string suffix = PathSuffixes(folder).FirstOrDefault(path => counts[path] == 1);
            folder.ShortPath = suffix == null ? "Library › " + folder.Path.Replace(Path.DirectorySeparatorChar.ToString(), " › ") :
                suffix.Replace(Path.DirectorySeparatorChar.ToString(), " › ");
        }
    }

    static IEnumerable<string> PathSuffixes(CatalogFolder folder)
    {
        string suffix = folder.Name;
        yield return suffix;
        for (var parent = folder.Parent; parent.Parent != null; parent = parent.Parent)
        {
            suffix = parent.Name + Path.DirectorySeparatorChar + suffix;
            yield return suffix;
        }
    }

    void AddToFolder(MatchPhrase phrase, string library, HashAlgorithm hash)
    {
        var folder = Root;
        foreach (string segment in phrase.Folder.Split(new[] { Path.DirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries))
        {
            CatalogFolder next;
            if (!folder.Children.TryGetValue(segment, out next))
            {
                string path = folder.Path.Length == 0 ? segment : folder.Path + Path.DirectorySeparatorChar + segment;
                string colorKey = "folder:" + Digest(hash, library + "\0" + path.ToUpperInvariant());
                next = new CatalogFolder(segment, path, colorKey, folder);
                folder.Children.Add(segment, next);
                FoldersByKey.Add(colorKey, next);
            }
            folder = next;
        }
        phrase.Category = folder;
        phrase.LibraryKey = LibraryKey;
        folder.Phrases.Add(phrase);
    }

    internal List<MatchPhrase> Search(string folder, string query, Func<MatchPhrase, string> additionalKeyword = null)
    {
        string[] words = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (folder.Length == 0 && words.Length == 0) return Phrases;
        string prefix = folder.Length == 0 ? "" : folder + Path.DirectorySeparatorChar;
        query = query.Trim();
        var ranked = new List<MatchPhrase>[8];
        foreach (var phrase in Phrases)
        {
            if (prefix.Length > 0 && !phrase.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) &&
                !phrase.Folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            int rank = phrase.SearchRank(query, words, additionalKeyword == null ? "" : additionalKeyword(phrase));
            if (rank < 0) continue;
            if (ranked[rank] == null) ranked[rank] = new List<MatchPhrase>();
            ranked[rank].Add(phrase);
        }
        return ranked.Where(group => group != null).SelectMany(group => group).ToList();
    }

    internal IEnumerable<string> YamlFiles(string folder, bool includePrivate = false)
    {
        FileInfo[] files;
        DirectoryInfo[] directories;
        try
        {
            var current = new DirectoryInfo(folder);
            files = current.GetFiles();
            directories = current.GetDirectories();
        }
        catch (IOException error) { Issues.Add(error.Message); yield break; }
        catch (UnauthorizedAccessException error) { Issues.Add(error.Message); yield break; }
        foreach (var file in files)
        {
            if (includePrivate ? HasYamlExtension(file.Name) : IsYaml(file.Name)) yield return file.FullName;
        }
        foreach (var child in directories)
        {
            if ((child.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            foreach (string file in YamlFiles(child.FullName, includePrivate)) yield return file;
        }
    }

    internal static bool IsYaml(string path)
    {
        return !Path.GetFileName(path).StartsWith("_", StringComparison.Ordinal) && HasYamlExtension(path);
    }

    internal static bool HasYamlExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return String.Equals(extension, ".yml", StringComparison.OrdinalIgnoreCase) ||
            String.Equals(extension, ".yaml", StringComparison.OrdinalIgnoreCase);
    }

    internal static string FolderScope(string root, string folder)
    {
        string library = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        using (var hash = SHA256.Create())
            return folder.Length == 0 ? "library:" + Digest(hash, library) :
                "folder:" + Digest(hash, library + "\0" + folder.ToUpperInvariant());
    }

    void ReadFile(string relative, string filename)
    {
        try
        {
            Phrases.AddRange(ParseFile(relative, filename, File.ReadAllText(filename), Issues));
        }
        catch (YamlException error) { Issues.Add(relative + " (YAML error near line " + error.Start.Line + ")"); }
        catch (IOException) { Issues.Add(relative + " (could not read the file)"); }
        catch (UnauthorizedAccessException) { Issues.Add(relative + " (access denied)"); }
    }

    internal static List<MatchPhrase> ParseFile(string relative, string filename, string contents, List<string> issues)
    {
        string folder = Path.GetDirectoryName(relative);
        bool exportedFlat = String.IsNullOrEmpty(folder) &&
            (contents.StartsWith(ExportHeader + "\n", StringComparison.Ordinal) ||
             contents.StartsWith(ExportHeader + "\r", StringComparison.Ordinal));
        string[] lines = exportedFlat || contents.IndexOf(ColorComment, StringComparison.Ordinal) >= 0
            ? Regex.Split(contents, "\r\n|\n|\r") : null;
        if (String.IsNullOrEmpty(folder)) folder = Path.GetFileName(relative);
        bool repaired;
        var yaml = ParseYaml(contents, out repaired);
        // The literal-indent repair changes the parser's offsets while preserving line numbers.
        int[] lineStarts = repaired ? new[] { 0 }.Concat(Regex.Matches(contents, "\r\n|[\r\n\u0085\u2028\u2029]").Cast<Match>()
            .Select(br => br.Index + br.Length)).ToArray() : null;
        string revision = null;
        var phrases = new List<MatchPhrase>();
        foreach (var doc in yaml.Documents)
        {
            var matches = Get(doc.RootNode, "matches");
            if (matches == null) continue;
            var list = matches as YamlSequenceNode;
            if (list == null) { issues.Add(relative + " (matches must be a list)"); continue; }
            foreach (var item in list)
            {
                if (!(item is YamlMappingNode)) { issues.Add(relative + " (a match must be a mapping)"); continue; }
                int line = (int)item.Start.Line - 1;
                string preceding = lines != null && line > 0 && line < lines.Length ? lines[line - 1] : "";
                string comment = preceding.TrimStart();
                string color = null;
                if (comment.StartsWith(ColorComment, StringComparison.Ordinal))
                {
                    color = comment.Substring(ColorComment.Length).Trim();
                    preceding = line > 1 ? lines[line - 2] : "";
                }
                if (exportedFlat && line >= 0 && line < lines.Length &&
                    lines[line].StartsWith("  - label:", StringComparison.Ordinal) &&
                    preceding.StartsWith("  # ", StringComparison.Ordinal))
                {
                    var parts = preceding.Substring(4).Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries);
                    folder = parts.Length == 0 ? Path.GetFileName(relative) :
                        String.Join(Path.DirectorySeparatorChar.ToString(), parts.Select(part => part.Replace('\\', '／')));
                }
                var phrase = ReadPhrase(relative, folder, color, item);
                phrase.SourcePath = filename;
                phrase.SourceLine = line + 1;
                phrase.SourceIndex = phrases.Count;
                if (item.Anchor.IsEmpty && item.Tag.IsEmpty)
                {
                    if (revision == null) revision = PhraseSource.Revision(contents);
                    phrase.RenameSource = LabelSource((YamlMappingNode)item, filename, relative, revision, contents, lineStarts);
                }
                var replace = Get(item, "replace") as YamlScalarNode;
                if (replace != null && item.Anchor.IsEmpty && replace.Anchor.IsEmpty && replace.Tag.IsEmpty &&
                    Get(item, "html") == null && Get(item, "form") == null && Get(item, "markdown") == null &&
                    Get(item, "image_path") == null)
                {
                    int start = Offset(replace.Start, lineStarts), end = Offset(replace.End, lineStarts);
                    if (start >= 0 && end > start && end <= contents.Length)
                    {
                        if (revision == null) revision = PhraseSource.Revision(contents);
                        phrase.EditableSource = new PhraseSource(filename, relative, revision, start, end,
                            replace.Style == ScalarStyle.Literal || replace.Style == ScalarStyle.Folded);
                    }
                }
                if (phrase.EditableSource != null) phrase.EditableSource.EntryIndex = phrase.SourceIndex;
                if (phrase.RenameSource != null) phrase.RenameSource.EntryIndex = phrase.SourceIndex;
                phrases.Add(phrase);
            }
        }
        AssignColorKeys(filename, phrases);
        return phrases;
    }

    static PhraseSource LabelSource(YamlMappingNode item, string path, string relative, string revision, string contents, int[] lineStarts)
    {
        int itemStart = Offset(item.Start, lineStarts);
        if (itemStart < 0 || itemStart >= contents.Length) return null;
        var node = Get(item, "label");
        if (node == null)
        {
            if (item.Style == MappingStyle.Flow)
                return contents[itemStart] == '{' ? new PhraseSource(path, relative, revision, itemStart + 1, itemStart + 1,
                    false, true, "label: ", item.Children.Count == 0 ? "" : ", ") : null;
            string newline = contents.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
            return new PhraseSource(path, relative, revision, itemStart, itemStart, false, true,
                "label: ", newline + new string(' ', (int)item.Start.Column - 1));
        }
        var label = node as YamlScalarNode;
        if (label == null || !label.Anchor.IsEmpty || !label.Tag.IsEmpty) return null;
        int start = Offset(label.Start, lineStarts), end = Offset(label.End, lineStarts);
        if (start < itemStart || end < start || end > contents.Length) return null;
        return new PhraseSource(path, relative, revision, start, end, label.Style == ScalarStyle.Literal ||
            label.Style == ScalarStyle.Folded, true, start == end ? " " : "");
    }

    static void AssignColorKeys(string filename, List<MatchPhrase> phrases)
    {
        string file = filename.ToUpperInvariant() + "\0";
        using (var hash = SHA256.Create())
        {
            foreach (var group in phrases.GroupBy(phrase => phrase.ColorKey, StringComparer.Ordinal))
            {
                string key = file + group.Key;
                if (group.Count() == 1)
                {
                    group.First().ColorKey = Digest(hash, key);
                    continue;
                }

                // Keep duplicate labels and triggers distinct, even within one file.
                foreach (var sameText in group.GroupBy(phrase => Digest(hash,
                    KeyPart(phrase.Html ?? "") + KeyPart(phrase.Template)), StringComparer.Ordinal))
                {
                    int occurrence = 0;
                    foreach (var phrase in sameText)
                    {
                        phrase.ColorKey = Digest(hash, key + "\0" + sameText.Key + "\0" +
                            occurrence.ToString(CultureInfo.InvariantCulture));
                        occurrence++;
                    }
                }
            }
        }
    }

    static string KeyPart(string value)
    {
        return value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value;
    }

    static string Digest(HashAlgorithm hash, string value)
    {
        return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }

    static int Offset(Mark mark, int[] lineStarts)
    {
        if (lineStarts == null) return (int)mark.Index;
        return mark.Line > 0 && mark.Line <= lineStarts.Length ? lineStarts[(int)mark.Line - 1] + (int)mark.Column - 1 : -1;
    }

    internal static YamlStream ParseYaml(string contents, out bool repaired)
    {
        string parsedText;
        return ParseYaml(contents, out repaired, out parsedText);
    }

    internal static YamlStream ParseYaml(string contents, out bool repaired, out string parsedText)
    {
        repaired = false;
        while (true)
        {
            var yaml = new YamlStream();
            try
            {
                using (var reader = new StringReader(contents)) yaml.Load(reader);
                parsedText = contents;
                return yaml;
            }
            catch (YamlException error)
            {
                if (error.Message != LeadingBlankError) throw;
                string withIndent = AddLiteralIndent(contents, (int)error.Start.Line - 1);
                if (withIndent == null) throw;
                contents = withIndent;
                repaired = true;
            }
        }
    }

    static string AddLiteralIndent(string contents, int firstContent)
    {
        // YamlDotNet rejects the leading indented blank line of some implicitly indented
        // literals accepted by Espanso. An explicit indent preserves their text and chomp mode.
        var lines = Regex.Split(contents, "\r\n|\n|\r");
        if (firstContent < 2 || firstContent >= lines.Length) return null;
        int header = firstContent - 1;
        int widestBlank = 0;
        while (header >= 0 && lines[header].All(ch => ch == ' '))
        {
            widestBlank = Math.Max(widestBlank, lines[header].Length);
            header--;
        }
        if (header < 0 || widestBlank == 0 || String.IsNullOrWhiteSpace(lines[firstContent])) return null;
        var match = ImplicitLiteral.Match(lines[header]);
        if (!match.Success) return null;
        int leading = lines[firstContent].Length - lines[firstContent].TrimStart(' ').Length;
        int explicitIndent = leading - match.Groups["indent"].Length - match.Groups["dash"].Length;
        if (explicitIndent < 1 || explicitIndent > 9 || widestBlank > leading) return null;
        lines[header] = lines[header].Insert(match.Groups["suffix"].Index, explicitIndent.ToString());
        return String.Join("\n", lines);
    }

    static MatchPhrase ReadPhrase(string file, string folder, string color, YamlNode row)
    {
        string replace = Scalar(row, "replace");
        string html = Scalar(row, "html");
        string form = Scalar(row, "form");
        string display = html == null ? replace ?? form ?? Scalar(row, "markdown") : PlainHtml(html);
        string[] typed = Items(Get(row, "triggers")).Concat(new[] { Scalar(row, "trigger") })
            .Where(s => !String.IsNullOrWhiteSpace(s)).ToArray();
        string regex = Scalar(row, "regex");
        string[] triggers = String.IsNullOrWhiteSpace(regex) ? typed : typed.Concat(new[] { regex }).ToArray();
        string originalLabel = Scalar(row, "label");
        string label = originalLabel;
        if (String.IsNullOrWhiteSpace(label))
        {
            label = display == null ? "" : Regex.Replace(display.Trim(), @"\s+", " ");
            if (label.Length > 110) label = label.Substring(0, 110) + "…";
            if (label.Length == 0) label = triggers.FirstOrDefault() ?? "(Unnamed match)";
        }
        var phrase = new MatchPhrase {
            Label = label, File = file, Folder = folder, PickerColor = color, Template = display ?? "",
            Html = html, Interpolate = !String.Equals(Scalar(row, "interpolate"), "false", StringComparison.OrdinalIgnoreCase),
            Triggers = triggers, TypedTriggers = typed, Keywords = Items(Get(row, "search_terms")).ToArray(), SearchText = display ?? "",
            ColorKey = KeyPart(folder.ToUpperInvariant()) +
                KeyPart(triggers.Length == 0 ? label : originalLabel ?? "") +
                String.Concat(triggers.OrderBy(trigger => trigger, StringComparer.Ordinal).Select(KeyPart))
        };
        if (new[] {replace, form, html}.Count(value => value != null) != 1 ||
            Get(row, "image_path") != null || Get(row, "markdown") != null)
            phrase.Unavailable = "Use Espanso Search to expand this match.";
        else if (phrase.Template.IndexOf('\0') >= 0 || (html != null && html.IndexOf('\0') >= 0))
            phrase.Unavailable = "This match contains a null character.";
        else if ((html != null && ((phrase.Interpolate && html.Contains("{{")) || html.Contains("$|$"))) ||
            !phrase.ReadVariables(Get(row, "vars")) ||
            (form != null && !phrase.ReadShortForm(form, Get(row, "form_fields"))) ||
            !phrase.CanRender())
            phrase.Unavailable = "Use Espanso Search to expand this template.";
        return phrase;
    }

    static string PlainHtml(string html)
    {
        return WebUtility.HtmlDecode(HtmlTag.Replace(HtmlBreak.Replace(HiddenHtml.Replace(html, ""), "\n"), ""));
    }

    internal static bool KeysAllowed(YamlNode node, params string[] allowed)
    {
        var map = node as YamlMappingNode;
        return map != null && map.Children.Keys.All(k => allowed.Contains(Scalar(k), StringComparer.Ordinal));
    }

    internal static YamlNode Get(YamlNode node, string key)
    {
        var map = node as YamlMappingNode;
        YamlNode value;
        return map != null && map.Children.TryGetValue(new YamlScalarNode(key), out value) ? value : null;
    }

    internal static string Scalar(YamlNode map, string key) { return Scalar(Get(map, key)); }

    internal static string Scalar(YamlNode node)
    {
        var scalar = node as YamlScalarNode;
        return scalar == null ? null : scalar.Value;
    }

    internal static IEnumerable<string> Items(YamlNode node)
    {
        var list = node as YamlSequenceNode;
        return list == null ? Enumerable.Empty<string>() : list.Children.Select(Scalar).Where(s => s != null);
    }
}
