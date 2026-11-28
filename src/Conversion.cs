using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class Counts { public int Ready, Review, Triggers, FilePaths, DuplicateBodies, SharedAutotexts, DuplicatesSkipped; }

internal static class Conversion
{
    sealed class Field
    {
        public string Name, Prompt, Default, Type;
        public string[] Choices;
    }
    static readonly Regex Options = new Regex(@"(?:^|\s+)-([A-Za-z][A-Za-z0-9_-]*)(?=\s|$)");
    static readonly Regex MacroName = new Regex(@"\{#([\w-]+)", RegexOptions.CultureInvariant);
    static readonly Regex UnsafeBlock = new Regex(@"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f\u2028\u2029\ufeff]");

    static string Lf(string s) { return s.Replace("\r\n", "\n").Replace('\r', '\n'); }
    static string Quote(string s)
    {
        var b = new StringBuilder("\"");
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': b.Append("\\\""); break;
                case '\\': b.Append("\\\\"); break;
                case '\n': b.Append("\\n"); break;
                case '\r': b.Append("\\r"); break;
                case '\t': b.Append("\\t"); break;
                default:
                    if (Char.IsControl(c) || c == '\u2028' || c == '\u2029' || c == '\ufeff')
                        b.Append("\\u").Append(((int)c).ToString("x4"));
                    else b.Append(c);
                    break;
            }
        }
        return b.Append('"').ToString();
    }
    // Explicit indentation and chomping preserve leading spaces and final line breaks.
    static void Scalar(TextWriter writer, int level, string key, string value)
    {
        string pad = new String(' ', level);
        if (!value.Contains("\n") || UnsafeBlock.IsMatch(value))
        {
            writer.WriteLine(pad + key + ": " + Quote(value));
            return;
        }
        string chomp = value.EndsWith("\n\n", StringComparison.Ordinal) ? "+" :
            value.EndsWith("\n", StringComparison.Ordinal) ? "" : "-";
        writer.WriteLine(pad + key + ": |2" + chomp);
        string[] lines = value.Split('\n');
        int count = value.EndsWith("\n", StringComparison.Ordinal) ? lines.Length - 1 : lines.Length;
        for (int i = 0; i < count; i++) writer.WriteLine(pad + "  " + lines[i]);
    }

    static Dictionary<string, string> ParseOptions(string args)
    {
        var pairs = Options.Matches(args);
        if (pairs.Count == 0 || pairs[0].Index != 0) return null;
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Count; i++)
        {
            int start = pairs[i].Index + pairs[i].Length;
            int end = i + 1 == pairs.Count ? args.Length : pairs[i + 1].Index;
            string key = pairs[i].Groups[1].Value;
            if (parameters.ContainsKey(key)) return null;
            parameters.Add(key, args.Substring(start, end - start).Trim());
        }
        // PhraseExpress writes the editor's cosmetic macro-token caption under this key.
        parameters.Remove("variablename");
        return parameters;
    }

    static bool TryField(string macro, int index, out Field field)
    {
        field = null;
        var match = Regex.Match(macro, @"^\{#(forminput|input)\s+([^{}]*)\}$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!match.Success) return false;
        var parameters = ParseOptions(match.Groups[2].Value);
        if (parameters == null) return false;
        string prompt, kind, def, items, values;
        bool manual = match.Groups[1].Value.Equals("input", StringComparison.OrdinalIgnoreCase);
        var allowed = manual ? new[] {"head", "single", "def"} : new[] {"text", "type", "def", "items", "vals"};
        if (parameters.Keys.Except(allowed, StringComparer.OrdinalIgnoreCase).Any()
            || !parameters.TryGetValue(manual ? "head" : "text", out prompt) || String.IsNullOrWhiteSpace(prompt)
            || prompt.Contains("[[") || prompt.Contains("]]")) return false;
        parameters.TryGetValue("def", out def);
        parameters.TryGetValue("items", out items);
        parameters.TryGetValue("vals", out values);
        if (manual)
        {
            string single;
            bool oneLine = parameters.TryGetValue("single", out single);
            if (oneLine && single.Length != 0) return false;
            kind = oneLine ? "0" : "1";
        }
        else if (!parameters.TryGetValue("type", out kind)) return false;
        if (kind != "0" && kind != "1" && kind != "4" && kind != "6") return false;
        bool choice = kind == "4" || kind == "6";
        if (choice ? (String.IsNullOrEmpty(items) || (values != null && values != items)) : (items != null || values != null))
            return false;
        string[] choices = choice ? items.Split('|') : null;
        if (choice && (choices.Any(s => String.IsNullOrWhiteSpace(s)) || (def != null && !choices.Contains(def)))) return false;
        field = new Field { Name = "field_" + index, Prompt = prompt, Default = def, Type = kind, Choices = choices };
        return true;
    }

    static readonly Dictionary<string, string> DateMasks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
        {"yyyy-mm-dd", "%Y-%m-%d"}, {"yyyymmdd", "%Y%m%d"}, {"dd.mm.yyyy", "%d.%m.%Y"},
        {"dd/mm/yyyy", "%d/%m/%Y"}, {"mm/dd/yyyy", "%m/%d/%Y"}, {"yyyy/mm/dd", "%Y/%m/%d"},
        {"yyyy-mm-dd hh:nn", "%Y-%m-%d %H:%M"}, {"yyyy-mm-dd hh:nn:ss", "%Y-%m-%d %H:%M:%S"},
        {"hh:nn", "%H:%M"}, {"hh:nn:ss", "%H:%M:%S"}
    };

    static bool TryDate(string macro, out string format)
    {
        format = null;
        var m = Regex.Match(macro, @"^\{#datetime\s+([^{}]*)\}$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return false;
        var options = ParseOptions(m.Groups[1].Value);
        string mask, locale;
        if (options == null || options.Keys.Except(new[] {"f", "locale"}, StringComparer.OrdinalIgnoreCase).Any() ||
            !options.TryGetValue("f", out mask) || !DateMasks.TryGetValue(mask, out format)) return false;
        var culture = CultureInfo.CurrentCulture;
        if (options.TryGetValue("locale", out locale))
            try { culture = CultureInfo.GetCultureInfo(locale.Replace('_', '-')); }
            catch (CultureNotFoundException) { return false; }
        if (!(culture.DateTimeFormat.Calendar is GregorianCalendar)) return false;
        format = Regex.Replace(format, "[:/]", part => (part.Value == ":" ?
            culture.DateTimeFormat.TimeSeparator : culture.DateTimeFormat.DateSeparator).Replace("%", "%%"));
        return true;
    }

    static bool TryLineBreak(string macro, out char character)
    {
        character = '\0';
        var m = Regex.Match(macro, @"^\{#asc\s+(0?10|0?13)(?:\s+([^{}]+))?\}$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        if (m.Groups[2].Success)
        {
            var options = ParseOptions(m.Groups[2].Value);
            if (options == null || options.Count != 0) return false;
        }
        character = (char)Int32.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return true;
    }

    static bool Translate(string raw, List<Field> fields, List<string> dates, List<string> reasons, out string text)
    {
        text = raw;
        if (text.Contains("{{") || text.Contains("$|$")) { reasons.Add("Literal Espanso template or cursor syntax needs escaping or review."); return false; }
        if (text.Length == 0 || String.IsNullOrWhiteSpace(text)) { reasons.Add("Empty or whitespace-only replacement."); return false; }
        var b = new StringBuilder();
        int at = 0, cursorCount = 0;
        while (at < text.Length)
        {
            int start = text.IndexOf("{#", at, StringComparison.Ordinal);
            if (start < 0) { b.Append(text.Substring(at)); break; }
            b.Append(text, at, start - at);
            int end = text.IndexOf('}', start + 2);
            if (end < 0) { reasons.Add("Incomplete PhraseExpress macro."); return false; }
            string macro = text.Substring(start, end - start + 1);
            Field field;
            string date;
            char lineBreak;
            if (macro.Equals("{#cursor}", StringComparison.OrdinalIgnoreCase) && ++cursorCount == 1)
                b.Append("$|$");
            else if (TryLineBreak(macro, out lineBreak)) b.Append(lineBreak);
            else if (TryField(Lf(macro), fields.Count + 1, out field))
            {
                fields.Add(field);
                b.Append("{{pe_form.").Append(field.Name).Append("}}");
            }
            else if (TryDate(macro, out date))
            {
                dates.Add(date);
                b.Append("{{pe_date_").Append(dates.Count).Append("}}");
            }
            else
            {
                string[] names = MacroName.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                reasons.Add("Review PhraseExpress macros: " + String.Join(", ", names) + ".");
                if (Regex.IsMatch(text, @"\{#(?:forminput|input)\b[^{}]*\s-required(?=\s|\})", RegexOptions.IgnoreCase))
                    reasons.Add("This form enforces required inputs. Recreate its validation when adapting it to Espanso.");
                if (Regex.IsMatch(text, @"\s-row(?:labels|vals|enum)(?=\s|\})", RegexOptions.IgnoreCase))
                    reasons.Add("A form control defines row labels, values or enumeration. Its layout and output need review.");
                return false;
            }
            at = end + 1;
        }
        text = Lf(b.ToString());
        return true;
    }

    static void WriteVariables(TextWriter w, List<Field> fields, List<string> dates)
    {
        if (fields.Count == 0 && dates.Count == 0) return;
        w.WriteLine("    vars:");
        for (int i = 0; i < dates.Count; i++)
        {
            w.WriteLine("      - name: pe_date_" + (i + 1));
            w.WriteLine("        type: date");
            w.WriteLine("        params:");
            Scalar(w, 10, "format", dates[i]);
        }
        if (fields.Count == 0) return;
        w.WriteLine("      - name: pe_form");
        w.WriteLine("        type: form");
        w.WriteLine("        params:");
        Scalar(w, 10, "layout", String.Join("\n", fields.Select(f => f.Prompt + " [[" + f.Name + "]]")));
        w.WriteLine("          fields:");
        foreach (var f in fields)
        {
            if (f.Type == "0" && f.Default == null) { w.WriteLine("            " + f.Name + ": {}"); continue; }
            w.WriteLine("            " + f.Name + ":");
            if (f.Type == "1") w.WriteLine("              multiline: true");
            if (f.Choices != null)
            {
                w.WriteLine("              type: choice");
                w.WriteLine("              values:");
                foreach (var opt in f.Choices) w.WriteLine("                - " + Quote(opt));
            }
            if (f.Default != null) Scalar(w, 14, "default", f.Default);
        }
    }

    static bool FileReference(string raw, out string path)
    {
        path = null;
        var m = Regex.Match(raw, @"^\s*\{#open[ \t]+([^{}\r\n]+)\}\s*$", RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        string value = m.Groups[1].Value.Trim();
        if (value.Length > 1 && value[0] == '"' && value[value.Length - 1] == '"')
            value = value.Substring(1, value.Length - 2);
        if (!Regex.IsMatch(value, @"^(?:[A-Za-z]:[\\/]|\\\\[^\\/?]+[\\/][^\\/?]+)") ||
            value.IndexOfAny(new[] {'"', '<', '>', '|', '*', '?'}) >= 0 || value.Any(Char.IsControl) ||
            value.IndexOf(':', 2) >= 0 || Regex.IsMatch(value, @"\s+-[A-Za-z]+(?:\s|$)")) return false;
        path = value;
        return true;
    }

    static void SearchTerms(TextWriter w, IEnumerable<string> words)
    {
        var terms = words.Where(s => !String.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToArray();
        if (terms.Length == 0) return;
        w.WriteLine("    search_terms:");
        foreach (var term in terms) w.WriteLine("      - " + Quote(term));
    }

    static IEnumerable<string> Autotexts(Phrase phrase)
    {
        return (phrase.Autotexts ?? new string[0]).Where(s => !String.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal);
    }

    static string TriggerKey(IEnumerable<string> triggers)
    {
        return String.Join("\n", triggers.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).Select(Quote));
    }

    static void WriteDuplicateReport(TextWriter report, List<Phrase> phrases, Counts counts)
    {
        var entries = phrases.Select((phrase, index) => new { Phrase = phrase, Number = index + 1 }).ToArray();
        var bodies = entries.Where(e => !String.IsNullOrWhiteSpace(e.Phrase.Text))
            .GroupBy(e => Lf(e.Phrase.Text), StringComparer.Ordinal).Where(g => g.Count() > 1).ToArray();
        var shortcuts = entries.SelectMany(e => Autotexts(e.Phrase).Select(trigger => new { Trigger = trigger, Entry = e }))
            .GroupBy(e => e.Trigger, StringComparer.Ordinal).Where(g => g.Count() > 1).ToArray();
        counts.DuplicateBodies = bodies.Length;
        counts.SharedAutotexts = shortcuts.Length;
        report.WriteLine("\nDuplicate check: {0} repeated body text group(s), {1} shared abbreviation(s).",
            counts.DuplicateBodies, counts.SharedAutotexts);
        if (bodies.Length > 0)
        {
            report.WriteLine("Repeated body text (formatting is not compared):");
            foreach (var group in bodies)
            {
                report.WriteLine("  Same text:");
                foreach (var entry in group) WriteEntry(report, entry.Phrase, entry.Number);
            }
        }
        if (shortcuts.Length > 0)
        {
            report.WriteLine("Abbreviations used by multiple source entries:");
            foreach (var group in shortcuts)
            {
                report.WriteLine("  " + Quote(group.Key) + ":");
                foreach (var item in group) WriteEntry(report, item.Entry.Phrase, item.Entry.Number);
            }
        }
    }

    static void WriteEntry(TextWriter report, Phrase phrase, int number)
    {
        string label = String.IsNullOrWhiteSpace(phrase.Label) ? "Phrase " + number : phrase.Label;
        report.WriteLine("    #{0} {1}", number, String.Join(" / ", phrase.Folder.Concat(new[] { label })));
    }

    // An optional inert index for file-launch actions. Only the stored path is
    // read. Generating and using these matches never opens the referenced files.
    static void WriteFilePaths(string directory, List<Phrase> phrases, SortedDictionary<int, int> duplicates)
    {
        StreamWriter w = null;
        try
        {
            for (int i = 0; i < phrases.Count; i++)
            {
                if (duplicates.ContainsKey(i + 1)) continue;
                var p = phrases[i];
                string storedPath;
                if (!FileReference(p.Text, out storedPath)) continue;
                if (w == null)
                {
                    string optional = Path.Combine(directory, "optional");
                    Directory.CreateDirectory(optional);
                    w = new StreamWriter(Path.Combine(optional, "phraseexpress-file-paths.yml"), false, Program.Utf8);
                    w.NewLine = "\n";
                    w.WriteLine("# Selecting one of these matches inserts the stored file path as text.");
                    w.WriteLine("matches:");
                }
                string label = String.IsNullOrWhiteSpace(p.Label) ? "Phrase " + (i + 1) : p.Label;
                w.WriteLine("  - label: " + Quote("File path - " + label));
                SearchTerms(w, p.Folder.Concat(p.Autotexts ?? new string[0]).Concat(new[] {Path.GetFileName(storedPath)}));
                Scalar(w, 4, "replace", storedPath);
            }
        }
        finally { if (w != null) w.Dispose(); }
    }

    internal static Counts Write(string directory, Library library, bool useAutotext, string assetDirectory, bool byFolder, bool skipDuplicates)
    {
        var counts = new Counts();
        string matchDir = Path.Combine(directory, "match");
        Directory.CreateDirectory(matchDir);
        var layout = byFolder ? new FolderLayout(matchDir, library.Root) : null;
        var files = new Dictionary<string, StringWriter>();
        var firstMatches = new Dictionary<Tuple<string, string, string, string, string>, int>();
        var duplicates = new SortedDictionary<int, int>();
        using (var report = new StreamWriter(Path.Combine(directory, "review.txt"), false, Program.Utf8))
        {
            report.WriteLine("Look up each numbered entry in the source library.json. Open the original in PhraseExpress if its body could not be read.");
            string previousFolder = null;
            for (int i = 0; i < library.Phrases.Count; i++)
            {
                if (Program.Cancelled) throw new OperationCanceledException();
                var phrase = library.Phrases[i];
                if (phrase == null || phrase.Text == null || phrase.Folder == null || phrase.Folder.Any(s => s == null))
                    throw new InvalidDataException("Invalid phrase record #" + (i + 1));
                string label = String.IsNullOrWhiteSpace(phrase.Label) ? "Phrase " + (i + 1) : phrase.Label;
                var reasons = new List<string>(phrase.Review ?? new string[0]);
                var fields = new List<Field>();
                var dates = new List<string>();
                string replacement;
                string effect = "replace";
                bool filePath = false;
                if (RichLinks.TryHtml(phrase, assetDirectory, out replacement))
                {
                    reasons.Clear();
                    effect = "html";
                }
                else if (FileReference(phrase.Text, out replacement))
                {
                    filePath = true;
                    reasons.Add("Opens an external file in PhraseExpress. The optional file-paths YAML inserts its stored path as text.");
                }
                else Translate(phrase.Text, fields, dates, reasons, out replacement);
                var triggers = Autotexts(phrase).ToArray();
                bool duplicate = false;
                if (skipDuplicates && (reasons.Count == 0 || filePath))
                {
                    // The source also identifies the form and date variables produced by Translate.
                    var key = Tuple.Create(Lf(phrase.Text), filePath ? "file-path" : effect, replacement,
                        TriggerKey(triggers), TriggerKey((phrase.OtherTriggers ?? new string[0]).Where(s => s != null)));
                    int original;
                    duplicate = firstMatches.TryGetValue(key, out original);
                    if (duplicate) duplicates.Add(i + 1, original);
                    else firstMatches.Add(key, i + 1);
                }
                if (filePath && !duplicate) counts.FilePaths++;
                if (duplicate && reasons.Count == 0) continue;
                string path = String.Join(" / ", phrase.Folder);
                string folder = byFolder ? layout.DirectoryFor(phrase.Folder) : matchDir;
                if (reasons.Count > 0)
                {
                    if (byFolder) layout.AddReference(folder, phrase);
                    counts.Review++;
                    report.WriteLine("\n#" + (i + 1) + " " + path + " / " + label);
                    foreach (string reason in reasons) report.WriteLine("  " + reason);
                    continue;
                }
                counts.Ready++;
                StringWriter w;
                if (!files.TryGetValue(folder, out w))
                {
                    w = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
                    w.WriteLine("# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.");
                    w.WriteLine("matches:");
                    files.Add(folder, w);
                }
                if (path != previousFolder)
                {
                    w.WriteLine("  # " + Regex.Replace(path, @"[\p{Cc}\p{Cf}\u2028\u2029]+", " "));
                    previousFolder = path;
                }
                w.WriteLine("  - label: " + Quote(label));
                if (useAutotext && triggers.Length > 0)
                {
                    if (triggers.Length == 1) w.WriteLine("    trigger: " + Quote(triggers[0]));
                    else { w.WriteLine("    triggers:"); foreach (var trigger in triggers) w.WriteLine("      - " + Quote(trigger)); }
                    counts.Triggers += triggers.Length;
                }
                SearchTerms(w, phrase.Folder.Concat(triggers));
                Scalar(w, 4, effect, replacement);
                WriteVariables(w, fields, dates);
            }
            WriteDuplicateReport(report, library.Phrases, counts);
            if (skipDuplicates)
            {
                counts.DuplicatesSkipped = duplicates.Count;
                report.WriteLine("\nDuplicate YAML entries skipped: " + counts.DuplicatesSkipped);
                foreach (var pair in duplicates)
                    report.WriteLine("  Skipped #{0} (kept #{1})", pair.Key, pair.Value);
            }
            report.WriteLine("\nTree rows skipped during capture:");
            foreach (var note in library.Skipped ?? new List<string>())
                report.WriteLine("  " + note.Replace(" (non-phrase row: TSepFrame)", " (separator)"));
            report.WriteLine("\nReady: {0}. For review: {1}.", counts.Ready, counts.Review);
            if (counts.FilePaths > 0) report.WriteLine("{0} of the entries for review have a stored path in optional/phraseexpress-file-paths.yml.", counts.FilePaths);
        }
        string filename = byFolder ? "phrases.yml" : "phraseexpress.yml";
        foreach (var file in files)
            File.WriteAllText(Path.Combine(file.Key, filename), file.Value.ToString(), Program.Utf8);
        if (!byFolder && counts.Ready == 0)
            File.WriteAllText(Path.Combine(matchDir, filename), "matches: []\n", Program.Utf8);
        if (byFolder) layout.WriteReferences();
        if (counts.FilePaths > 0) WriteFilePaths(directory, library.Phrases, duplicates);
        return counts;
    }
}
