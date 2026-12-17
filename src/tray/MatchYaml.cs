using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

internal sealed class MatchFields
{
    internal readonly string Label, TriggerMode, Replacement;
    internal readonly string[] Triggers, SearchTerms;
    internal readonly bool Literal;

    internal MatchFields(string label, string mode, string[] triggers, string[] searchTerms, string replacement, bool literal = false)
    {
        Label = label;
        TriggerMode = mode;
        Triggers = triggers;
        SearchTerms = searchTerms;
        Replacement = replacement;
        Literal = literal;
    }

    internal void Validate()
    {
        if (TriggerMode.Length == 0 && String.IsNullOrWhiteSpace(Label))
            throw new InvalidOperationException("Enter a label for a search-only match.");
        if (TriggerMode.Length != 0 && (Triggers.Length == 0 || Triggers.Any(String.IsNullOrWhiteSpace)))
            throw new InvalidOperationException("Enter a trigger.");
        if (TriggerMode != "triggers" && Triggers.Length > 1)
            throw new InvalidOperationException("Enter one trigger on a single line.");
        if (TriggerMode == "triggers" && Triggers.Distinct(StringComparer.Ordinal).Count() != Triggers.Length)
            throw new InvalidOperationException("Remove duplicate triggers from this match.");
    }
}

internal sealed partial class MatchYaml
{
    sealed class Node
    {
        internal ParsingEvent Event;
        internal int Start, End;
        internal bool Flow;
        internal readonly List<Node> Children = new List<Node>();
        internal string Scalar { get { var value = Event as Scalar; return value == null ? null : value.Value; } }
        internal bool Referenced
        {
            get
            {
                var node = Event as NodeEvent;
                return Event is AnchorAlias || node != null && !node.Anchor.IsEmpty || Children.Any(child => child.Referenced);
            }
        }
    }

    internal sealed class Entry
    {
        internal int Start, End, Indent;
        internal bool Flow, Referenced;
        internal string Source;
    }

    internal string Text { get { return text; } }
    readonly string text, newline, parsedText;
    static readonly Regex Breaks = new Regex("\\r\\n|[\\r\\n\\u0085\\u2028\\u2029]");
    readonly int[] lines;
    readonly Node root, sequence;
    readonly YamlNode semanticSequence;
    readonly bool singleDocument;
    readonly bool flatExport;
    readonly List<Entry> entries = new List<Entry>();

    internal MatchYaml(string text)
    {
        this.text = text;
        var lineBreaks = Breaks.Matches(text).Cast<Match>().ToArray();
        newline = lineBreaks.Length == 0 ? Environment.NewLine : lineBreaks[0].Value;
        lines = new[] { 0 }.Concat(lineBreaks.Select(item => item.Index + item.Length)).ToArray();
        flatExport = text.StartsWith("# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.", StringComparison.Ordinal);
        bool repaired;
        var yaml = Catalog.ParseYaml(text, out repaired, out parsedText);
        singleDocument = yaml.Documents.Count <= 1;
        if (yaml.Documents.Count == 0 || !singleDocument) return;
        semanticSequence = Catalog.Get(yaml.Documents[0].RootNode, "matches");
        var parser = new Parser(new StringReader(parsedText));
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        root = ReadNode(parser);
        sequence = Field(root, "matches");
        if (!(sequence != null && sequence.Event is SequenceStart)) return;
        if (sequence.Flow)
        {
            foreach (var node in sequence.Children)
                entries.Add(new Entry { Start = node.Start, End = node.End, Flow = true,
                    Source = text.Substring(node.Start, node.End - node.Start), Referenced = node.Referenced });
            return;
        }
        int index = 0;
        int indent = (int)sequence.Event.Start.Column - 1;
        foreach (int start in BlockItemStarts(sequence))
        {
            var node = sequence.Children[index++];
            int end = AfterLine(node.End);
            int withComments = FindEntryComments(start, indent, index == 1 ? root.Start : entries[index - 2].End);
            entries.Add(new Entry { Start = withComments, End = end, Indent = indent,
                Source = text.Substring(withComments, end - withComments), Referenced = node.Referenced });
        }
    }

    IEnumerable<int> BlockItemStarts(Node list)
    {
        var scanner = new Scanner(new StringReader(parsedText), skipComments: true);
        int remaining = list.Children.Count;
        while (remaining > 0 && scanner.MoveNext())
        {
            var token = scanner.Current;
            int offset = Offset(token.Start);
            if (token is YamlDotNet.Core.Tokens.BlockEntry && token.Start.Column == list.Event.Start.Column &&
                offset >= list.Start && offset <= list.End)
            {
                remaining--;
                yield return LineStart(offset);
            }
        }
    }

    internal bool CanChangeEntries
    {
        get
        {
            if (!singleDocument) return false;
            if (root == null) return true;
            if (root.Event is Scalar) return String.IsNullOrWhiteSpace(root.Scalar);
            if (!(root.Event is MappingStart)) return false;
            if (sequence == null) return true;
            var list = sequence.Event as SequenceStart;
            return list != null && list.Anchor.IsEmpty && list.Tag.IsEmpty &&
                entries.Count == sequence.Children.Count && entries.All(entry => entry.End >= entry.Start);
        }
    }

    internal Entry EntryAt(int index) { return entries[index]; }
    internal int Count { get { return entries.Count; } }

    internal MatchFields FieldsAt(int index)
    {
        var list = semanticSequence as YamlSequenceNode;
        if (list == null || index >= list.Children.Count || index >= entries.Count ||
            !(sequence.Children[index].Event is MappingStart)) return null;
        var match = list.Children[index] as YamlMappingNode;
        if (match == null) return null;
        var mode = new[] { "trigger", "triggers", "regex" }.Where(key => Catalog.Get(match, key) != null).ToArray();
        if (mode.Length > 1) return null;
        string kind = mode.FirstOrDefault() ?? "";
        var trigger = Catalog.Get(match, kind);
        var terms = Catalog.Get(match, "search_terms");
        if ((kind == "triggers" ? !StringList(trigger) : trigger != null && !(trigger is YamlScalarNode)) ||
            (terms != null && !StringList(terms))) return null;
        var label = Catalog.Get(match, "label");
        if (label != null && !(label is YamlScalarNode)) return null;
        string body = new[] { "form", "html", "markdown", "image_path" }.Any(key => Catalog.Get(match, key) != null) ? null :
            Catalog.Scalar(match, "replace");
        return new MatchFields(Catalog.Scalar(label) ?? "", kind, kind == "triggers" ? Catalog.Items(trigger).ToArray() :
            trigger == null ? new string[0] : new[] { Catalog.Scalar(trigger) ?? "" }, Catalog.Items(terms).ToArray(), body);
    }

    static bool StringList(YamlNode node)
    {
        var list = node as YamlSequenceNode;
        return list != null && list.Children.All(item => item is YamlScalarNode);
    }

    internal string Edit(int index, MatchFields fields)
    {
        RequireEditable();
        var original = FieldsAt(index);
        if (original == null) throw new InvalidOperationException("Edit this match in the YAML tab.");
        fields.Validate();
        string updated = text;
        if (fields.Label != original.Label)
            updated = new MatchYaml(updated).ChangeField(index, "label", "label", OptionalString(fields.Label));
        if (fields.TriggerMode != original.TriggerMode || !fields.Triggers.SequenceEqual(original.Triggers))
            updated = new MatchYaml(updated).ChangeField(index, original.TriggerMode, fields.TriggerMode, TriggerValue(fields));
        if (!fields.SearchTerms.SequenceEqual(original.SearchTerms))
            updated = new MatchYaml(updated).ChangeField(index, "search_terms", "search_terms",
                fields.SearchTerms.Length == 0 ? null : ListValue(fields.SearchTerms));
        if (original.Replacement != null && fields.Replacement != original.Replacement)
            updated = new MatchYaml(updated).ChangeField(index, "replace", "replace", Quote(fields.Replacement));
        return updated;
    }

    internal string Add(MatchFields fields)
    {
        fields.Validate();
        var parts = new List<string>();
        if (fields.Label.Length != 0) parts.Add("label: " + Quote(fields.Label));
        if (fields.TriggerMode.Length != 0) parts.Add(fields.TriggerMode + ": " + TriggerValue(fields));
        if (fields.SearchTerms.Length != 0) parts.Add("search_terms: " + ListValue(fields.SearchTerms));
        if (fields.Literal) parts.Add("interpolate: false");
        parts.Add("replace: " + Quote(fields.Replacement));
        return Append(new Entry { Source = "{" + String.Join(", ", parts) + "}", Flow = true });
    }

    internal string Append(Entry entry)
    {
        RequireEditable();
        if (sequence == null)
        {
            if (root != null && root.Flow)
                return InsertIntoFlow(root, "matches: [" + FlowSource(entry) + "]");
            int at = root == null || root.Event is Scalar ? text.Length : AfterLine(root.End);
            return Replace(at, at, LineBreakBefore(at) + "matches:" + newline + BlockSource(entry, 2));
        }
        if (sequence.Flow)
        {
            if (entry.Flow)
            {
                if (entries.Count == 0) return InsertIntoFlow(sequence, entry.Source);
                int at = entries.Last().End;
                return Replace(at, at, ", " + entry.Source);
            }
            if (root.Flow) throw new InvalidOperationException("Use the YAML tab to change the destination to a block mapping before moving this match.");
            // Preserve each existing flow entry and the comments between them when expanding the list.
            int indent = (int)root.Event.Start.Column + 1;
            var contents = new StringBuilder(newline);
            int previous = sequence.Start + 1;
            foreach (var row in entries)
            {
                AppendFlowComments(contents, previous, row.Start, indent);
                contents.Append(BlockSource(row, indent));
                previous = row.End;
            }
            AppendFlowComments(contents, previous, sequence.End - 1, indent);
            contents.Append(BlockSource(entry, indent));
            string block = contents.ToString();
            return Replace(sequence.Start, sequence.End, block.TrimEnd('\r', '\n'));
        }
        int end = entries.Last().End;
        return Replace(end, end, LineBreakBefore(end) + BlockSource(entry, entries[0].Indent));
    }

    internal string Remove(int index)
    {
        RequireEditable();
        var entry = entries[index];
        if (sequence.Flow) return RemoveFromFlow(sequence, index, entry.Start, entry.End);
        if (entries.Count > 1) return Replace(entry.Start, entry.End, "");
        var key = Key(root, "matches");
        int colon = text.IndexOf(':', key.End);
        if (colon < 0 || colon >= entry.Start)
            throw new InvalidOperationException("Remove this match in the YAML tab.");
        return Replace(entry.Start, entry.End, "").Insert(colon + 1, " []");
    }

    internal string Fingerprint(int index)
    {
        if (index >= entries.Count) return null;
        var node = sequence.Children[index];
        return text.Substring(node.Start, node.End - node.Start);
    }

    internal bool SameMatch(int index, MatchYaml other, int otherIndex)
    {
        if (entries[index].Referenced || other.entries[otherIndex].Referenced)
            return Fingerprint(index) == other.Fingerprint(otherIndex);
        return ((YamlSequenceNode)semanticSequence).Children[index]
            .Equals(((YamlSequenceNode)other.semanticSequence).Children[otherIndex]);
    }

    string ChangeField(int index, string oldKey, string newKey, string serialized)
    {
        return ChangeField(sequence.Children[index], oldKey, newKey, serialized);
    }

    string ChangeField(Node mapping, string oldKey, string newKey, string serialized, bool quoteKey = false)
    {
        var keys = mapping.Children.Where((child, i) => i % 2 == 0).ToArray();
        int at = Array.FindIndex(keys, child => child.Scalar == oldKey);
        if (at < 0)
        {
            if (serialized == null) return text;
            string field = (quoteKey ? Quote(newKey) : newKey) + ": " + serialized;
            if (mapping.Flow) return InsertIntoFlow(mapping, field);
            return Replace(keys[0].Start, keys[0].Start, field + newline + new string(' ', (int)keys[0].Event.Start.Column - 1));
        }
        var key = keys[at];
        var value = mapping.Children[at * 2 + 1];
        if (key.Referenced || value.Referenced || !(key.Event is Scalar) || key.Start >= value.Start)
            throw new InvalidOperationException("Edit this field in the YAML tab to preserve its YAML references.");
        if (serialized == null)
        {
            if (mapping.Flow) return RemoveFromFlow(mapping, at, key.Start, value.End);
            int line = LineStart(key.Start);
            int start = text.Substring(line, key.Start - line).All(ch => ch == ' ') ? line : key.Start;
            return Replace(start, AfterLine(value.End), start == line ? "" : newline);
        }
        string nextKey = oldKey == newKey ? text.Substring(key.Start, key.End - key.Start) : newKey;
        var inlineComment = "";
        if (!mapping.Flow && LineStart(key.Start) != LineStart(value.End))
        {
            int end = LineEnd(key.End);
            var scalar = value.Event as Scalar;
            bool block = scalar != null && (scalar.Style == ScalarStyle.Literal || scalar.Style == ScalarStyle.Folded);
            int header = block && value.Start < end ? value.Start + 1 : key.End;
            var comment = Regex.Match(text.Substring(header, end - header), @"[ \t]+#.*");
            if (comment.Success) inlineComment = comment.Value;
        }
        string suffix = !mapping.Flow && value.End == LineStart(value.End) ? newline : "";
        return Replace(key.Start, value.End, nextKey + ": " + serialized + inlineComment + suffix);
    }

    string InsertIntoFlow(Node container, string source)
    {
        if (container.Children.Count > 0) return Replace(container.Children[0].Start, container.Children[0].Start, source + ", ");
        return Replace(container.Start + 1, container.Start + 1, source);
    }

    string RemoveFromFlow(Node container, int index, int start, int end)
    {
        bool mapping = container.Event is MappingStart;
        int step = mapping ? 2 : 1;
        int next = (index + 1) * step;
        int comma = FindComma(end, next < container.Children.Count ? container.Children[next].Start : container.End - 1);
        if (comma >= 0) return text.Remove(comma, 1).Remove(start, end - start);
        if (index == 0) return Replace(start, end, "");
        int previous = container.Children[index * step - 1].End;
        comma = FindComma(previous, start);
        if (comma < 0) throw new InvalidOperationException("Edit this flow collection in the YAML tab.");
        return text.Remove(start, end - start).Remove(comma, 1);
    }

    int FindComma(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (text[i] == ',') return i;
            if (text[i] == '#') i = LineEnd(i);
        }
        return -1;
    }

    void AppendFlowComments(StringBuilder result, int start, int end, int indent)
    {
        foreach (string line in Breaks.Split(text.Substring(start, end - start)))
        {
            string comment = line.TrimStart(' ', '\t', ',');
            if (comment.StartsWith("#", StringComparison.Ordinal))
                result.Append(new string(' ', indent)).Append(comment).Append(newline);
        }
    }

    string FlowSource(Entry entry)
    {
        if (entry.Flow) return entry.Source;
        throw new InvalidOperationException("Use the YAML tab to change the destination to a block mapping before moving this match.");
    }

    string BlockSource(Entry entry, int indent)
    {
        string pad = new string(' ', indent);
        if (entry.Flow) return pad + "- " + entry.Source + newline;
        var lines = Breaks.Split(entry.Source);
        string source = String.Join(newline, lines.Select(line => line.Length == 0 ? "" :
            pad + line.Substring(Math.Min(entry.Indent, line.TakeWhile(ch => ch == ' ').Count()))));
        return lines.Last().Length == 0 ? source : source + newline;
    }

    int FindEntryComments(int start, int indent, int limit)
    {
        string pad = new string(' ', indent);
        while (start > limit && start > 0)
        {
            int previous = LineStart(start - 1);
            string line = text.Substring(previous, start - previous);
            if (!line.StartsWith(pad + "# picker-color:", StringComparison.Ordinal) &&
                !(flatExport && line.StartsWith(pad + "# ", StringComparison.Ordinal) &&
                !line.StartsWith(pad + "# Exported from PhraseExpress.", StringComparison.Ordinal))) break;
            start = previous;
        }
        return start;
    }

    Node ReadNode(IParser parser)
    {
        var current = parser.Current;
        var node = new Node { Event = current, Start = Offset(current.Start), End = Offset(current.End) };
        var map = current as MappingStart;
        var list = current as SequenceStart;
        parser.MoveNext();
        if (map == null && list == null) return node;
        node.Flow = map != null ? map.Style == MappingStyle.Flow : list.Style == SequenceStyle.Flow;
        while (!(parser.Current is MappingEnd) && !(parser.Current is SequenceEnd))
            node.Children.Add(ReadNode(parser));
        if (node.Flow)
        {
            int closing = Offset(parser.Current.Start);
            char delimiter = map == null ? ']' : '}';
            node.End = closing < text.Length && text[closing] == delimiter ? closing + 1 : Offset(parser.Current.End);
        }
        else if (node.Children.Count > 0) node.End = node.Children.Last().End;
        parser.MoveNext();
        return node;
    }

    static Node Key(Node node, string key) { return node.Children.Where((child, i) => i % 2 == 0).FirstOrDefault(child => child.Scalar == key); }
    static Node Field(Node node, string key)
    {
        var found = Key(node, key);
        return found == null ? null : node.Children[node.Children.IndexOf(found) + 1];
    }

    int Offset(Mark mark)
    {
        int line = (int)mark.Line - 1;
        return line < 0 || line >= lines.Length ? text.Length : Math.Min(text.Length, lines[line] + (int)mark.Column - 1);
    }

    int LineStart(int offset)
    {
        int index = Array.BinarySearch(lines, offset);
        return lines[index >= 0 ? index : ~index - 1];
    }

    int LineEnd(int offset)
    {
        var match = Breaks.Match(text, offset);
        return match.Success ? match.Index : text.Length;
    }

    int AfterLine(int offset)
    {
        if (offset == LineStart(offset)) return offset;
        var match = Breaks.Match(text, offset);
        return match.Success ? match.Index + match.Length : text.Length;
    }

    string LineBreakBefore(int index) { return index == LineStart(index) ? "" : newline; }
    string Replace(int start, int end, string replacement) { return text.Substring(0, start) + replacement + text.Substring(end); }

    void RequireEditable()
    {
        if (!CanChangeEntries) throw new InvalidOperationException("Use the YAML tab to edit this file structure.");
    }

    static string OptionalString(string value) { return value.Length == 0 ? null : Quote(value); }
    static string TriggerValue(MatchFields fields)
    {
        return fields.TriggerMode.Length == 0 ? null :
            fields.TriggerMode == "triggers" ? ListValue(fields.Triggers) : Quote(fields.Triggers[0]);
    }

    static string ListValue(IEnumerable<string> values) { return "[" + String.Join(", ", values.Select(Quote)) + "]"; }

    static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        foreach (char ch in value)
        {
            switch (ch)
            {
                case '\\': result.Append("\\\\"); break;
                case '"': result.Append("\\\""); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                default:
                    if (Char.IsControl(ch) || ch == '\u2028' || ch == '\u2029' || ch == '\uFEFF')
                        result.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                    else result.Append(ch);
                    break;
            }
        }
        return result.Append('"').ToString();
    }
}
