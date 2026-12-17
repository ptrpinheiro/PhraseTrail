using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

internal sealed class PhraseField
{
    internal string Key, Prompt, Default;
    internal string[] Choices;
    internal bool Multiline;
}

internal sealed class Expansion
{
    internal string Text, Html;
    internal int CursorSteps;
}

internal sealed class MatchPhrase
{
    internal static readonly Regex Variable = new Regex(@"\{\{\s*([\w.-]+)\s*\}\}");
    internal static readonly Regex FormField = new Regex(@"\[\[\s*([\w-]+)\s*\]\]");
    static readonly Regex DateToken = new Regex("%(.)");
    static readonly Dictionary<string, string> DateParts = new Dictionary<string, string> {
        {"Y", "yyyy"}, {"y", "yy"}, {"m", "MM"}, {"d", "dd"}, {"H", "HH"}, {"I", "hh"},
        {"M", "mm"}, {"S", "ss"}, {"p", "tt"}, {"a", "ddd"}, {"A", "dddd"}, {"b", "MMM"}, {"B", "MMMM"},
        {"F", "yyyy'-'MM'-'dd"}, {"T", "HH':'mm':'ss"}, {"R", "HH':'mm"}, {"%", "'%'"}
    };

    internal string Label, File, SourcePath, Folder, PickerColor, ColorKey, Template, Html, Unavailable;
    internal int SourceLine, SourceIndex;
    internal PhraseSource EditableSource, RenameSource;
    internal CatalogFolder Category;
    internal string LibraryKey, SearchText;
    internal string[] Triggers, TypedTriggers, Keywords;
    internal bool Interpolate;
    internal string TriggerSummary
    {
        get
        {
            if (Triggers == null || Triggers.Length == 0) return "Search only";
            return (Triggers.Length == 1 ? "Trigger   " : "Triggers   ") + String.Join("   ·   ", Triggers);
        }
    }
    internal List<PhraseField> Fields = new List<PhraseField>();
    readonly Dictionary<string, string> dates = new Dictionary<string, string>(StringComparer.Ordinal);

    // Lower ranks come first. Every word must match, even across different fields.
    internal int SearchRank(string query, string[] words, string additionalKeyword)
    {
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        if (Triggers.Any(t => compare.Compare(t, query, options) == 0)) return 0;
        if (compare.Compare(Label, query, options) == 0) return 1;
        if (compare.IsPrefix(Label, query, options)) return 2;
        if (compare.IndexOf(Label, query, options) >= 0) return 3;
        int rank = 4;
        foreach (string word in words)
        {
            if (compare.IndexOf(Label, word, options) >= 0) continue;
            if (Triggers.Any(t => compare.IndexOf(t, word, options) >= 0) ||
                Keywords.Any(k => compare.IndexOf(k, word, options) >= 0)) rank = Math.Max(rank, 5);
            else if (compare.IndexOf(Folder, word, options) >= 0 || compare.IndexOf(File, word, options) >= 0 ||
                compare.IndexOf(additionalKeyword, word, options) >= 0) rank = Math.Max(rank, 6);
            else if (compare.IndexOf(SearchText, word, options) >= 0) rank = 7;
            else return -1;
        }
        return rank;
    }

    internal MatchPhrase WorkingCopy(string text)
    {
        if (String.IsNullOrEmpty(text) || text.IndexOf('\0') >= 0)
            throw new InvalidOperationException("Enter text without null characters before pasting.");
        var copy = (MatchPhrase)MemberwiseClone();
        copy.Template = text;
        copy.Html = null;
        if (Fields.Count != 0)
        {
            var referenced = new HashSet<string>(Variable.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value));
            copy.Fields = Fields.Where(field => referenced.Contains(field.Key)).ToList();
        }
        if (!copy.CanRender())
            throw new InvalidOperationException("The working copy contains an unknown variable. Check the placeholders.");
        return copy;
    }

    internal bool CanRender()
    {
        if (!Interpolate) return true;
        return !Variable.Replace(Template, "").Contains("{{") &&
            Variable.Matches(Template).Cast<Match>().All(m => dates.ContainsKey(m.Groups[1].Value) ||
                Fields.Any(f => f.Key == m.Groups[1].Value));
    }

    internal Expansion Render(IDictionary<string, string> values, DateTime now)
    {
        if (Unavailable != null) throw new InvalidOperationException(Unavailable);
        if (Html != null) return new Expansion { Text = Template, Html = Html };
        int cursor = Template.IndexOf("$|$", StringComparison.Ordinal);
        if (cursor < 0)
            return new Expansion { Text = Substitute(Template, values, now) };
        string before = Substitute(Template.Substring(0, cursor), values, now);
        string after = Substitute(Template.Substring(cursor + 3).Replace("$|$", ""), values, now);
        bool singleLine = after.IndexOfAny(new[] {'\r', '\n', '\t'}) < 0;
        bool singleHint = Template.IndexOf("$|$", cursor + 3, StringComparison.Ordinal) < 0;
        return new Expansion { Text = before + after, CursorSteps = singleLine && singleHint
            ? StringInfo.ParseCombiningCharacters(after).Length : 0 };
    }

    string Substitute(string part, IDictionary<string, string> values, DateTime now)
    {
        if (!Interpolate) return part;
        return Variable.Replace(part, match =>
        {
            string key = match.Groups[1].Value;
            string mask;
            return dates.TryGetValue(key, out mask) ? now.ToString(mask, CultureInfo.InvariantCulture) : values[key];
        });
    }

    internal bool ReadVariables(YamlNode vars)
    {
        if (vars == null || !Interpolate) return true;
        var list = vars as YamlSequenceNode;
        if (list == null || (list.Children.Count != 0 && Html != null)) return false;
        foreach (var variable in list)
        {
            string name = Catalog.Scalar(variable, "name");
            if (String.IsNullOrEmpty(name)) return false;
            var args = Catalog.Get(variable, "params");
            switch (Catalog.Scalar(variable, "type"))
            {
                case "date":
                    string mask = DateMask(Catalog.Scalar(args, "format"));
                    if (mask == null || !Catalog.KeysAllowed(args, "format") || dates.ContainsKey(name)) return false;
                    dates.Add(name, mask);
                    break;
                case "form":
                    string layout = Catalog.Scalar(args, "layout");
                    if (layout == null || !Catalog.KeysAllowed(args, "layout", "fields") ||
                        !ReadFields(name + ".", layout, Catalog.Get(args, "fields"))) return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    internal bool ReadShortForm(string form, YamlNode fields)
    {
        Interpolate = true;
        if (!ReadFields("", form, fields)) return false;
        Template = FormField.Replace(form, m => "{{" + m.Groups[1].Value + "}}");
        return true;
    }

    bool ReadFields(string prefix, string layout, YamlNode fields)
    {
        if ((fields != null && !(fields is YamlMappingNode)) ||
            FormField.Replace(layout, "").Contains("[[") || layout.Contains("{{")) return false;
        foreach (Match field in FormField.Matches(layout))
        {
            string name = field.Groups[1].Value;
            string key = prefix + name;
            if (Fields.Any(f => f.Key == key)) continue;
            var options = Catalog.Get(fields, name);
            string kind = Catalog.Scalar(options, "type");
            if (options != null && !Catalog.KeysAllowed(options, "type", "default", "multiline", "values")) return false;
            if (kind != null && kind != "text" && kind != "choice") return false;
            string initial = Catalog.Scalar(options, "default") ?? "";
            var choices = Catalog.Get(options, "values");
            string[] values = kind == "choice" ? (choices is YamlScalarNode
                ? (Catalog.Scalar(choices) ?? "").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray()
                : Catalog.Items(choices).ToArray()) : null;
            if (initial.Contains("{{") || (values != null && (values.Length == 0 || values.Any(v => v.Contains("{{")))))
                return false;
            Fields.Add(new PhraseField { Key = key, Prompt = FieldPrompt(layout, field), Default = initial, Choices = values,
                Multiline = String.Equals(Catalog.Scalar(options, "multiline"), "true", StringComparison.OrdinalIgnoreCase) });
        }
        return true;
    }

    internal static string FieldPrompt(string layout, Match field)
    {
        int lineStart = field.Index > 0 ? layout.LastIndexOf('\n', field.Index - 1) + 1 : 0;
        string prompt = layout.Substring(lineStart, field.Index - lineStart).Trim();
        return prompt.Length == 0 || prompt.Contains("[[") ? field.Groups[1].Value : prompt;
    }

    static string DateMask(string value)
    {
        if (String.IsNullOrEmpty(value) || DateToken.Replace(value, "").Contains("%")) return null;
        var mask = new StringBuilder();
        int offset = 0;
        foreach (Match part in DateToken.Matches(value))
        {
            string token;
            if (!DateParts.TryGetValue(part.Groups[1].Value, out token)) return null;
            AppendLiteral(mask, value.Substring(offset, part.Index - offset));
            mask.Append(token);
            offset = part.Index + part.Length;
        }
        AppendLiteral(mask, value.Substring(offset));
        return mask.ToString();
    }

    static void AppendLiteral(StringBuilder mask, string text)
    {
        foreach (char ch in text) mask.Append('\\').Append(ch);
    }
}
