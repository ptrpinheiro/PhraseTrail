using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core.Events;

internal sealed class FormDefinition
{
    internal readonly int VariableIndex;
    internal readonly string Name, Layout, Replacement;
    internal readonly bool CanEdit;
    readonly Dictionary<string, PhraseField> options;

    internal FormDefinition(int index, string name, string layout, string replacement, bool canEdit,
        Dictionary<string, PhraseField> options)
    {
        VariableIndex = index;
        Name = name;
        Layout = layout;
        Replacement = replacement;
        CanEdit = canEdit;
        this.options = options;
    }

    internal PhraseField GetOptions(string name)
    {
        PhraseField field;
        return options.TryGetValue(name, out field) ? field : new PhraseField { Key = name, Default = "" };
    }

    internal IEnumerable<PhraseField> Prompts(string layout)
    {
        foreach (var matches in MatchPhrase.FormField.Matches(layout).Cast<Match>().GroupBy(token => token.Groups[1].Value))
        {
            string fieldName = matches.Key;
            var field = GetOptions(fieldName);
            yield return new PhraseField { Key = fieldName, Prompt = MatchPhrase.FieldPrompt(layout, matches.First()),
                Choices = field == null ? null : field.Choices, Default = field == null ? "" : field.Default,
                Multiline = field != null && field.Multiline };
        }
    }

    internal string Preview(string layout, IDictionary<string, string> values)
    {
        if (Replacement == null)
            return MatchPhrase.FormField.Replace(layout.Replace("$|$", ""), token =>
            {
                string value;
                return values.TryGetValue(token.Groups[1].Value, out value) ? value : token.Value;
            });
        string prefix = Name + ".";
        return MatchPhrase.Variable.Replace(Replacement.Replace("$|$", ""), token =>
        {
            string name = token.Groups[1].Value;
            string value;
            return name.StartsWith(prefix, StringComparison.Ordinal) &&
                values.TryGetValue(name.Substring(prefix.Length), out value) ? value : token.Value;
        });
    }

    public override string ToString() { return VariableIndex < 0 ? "Match form" : Name; }
}

internal sealed partial class MatchYaml
{
    static readonly string[] FormOptionKeys = { "type", "multiline", "default", "values", "trim_string_values" };
    static readonly Regex NewFormFieldName = new Regex(@"\A[A-Za-z_][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant);

    internal FormDefinition[] FormsAt(int index)
    {
        var match = VariableScope(index);
        if (index < 0 || match == null) return new FormDefinition[0];
        var forms = new List<FormDefinition>();
        if (Field(match, "form") != null)
            forms.Add(ReadForm(match, -1, "", null));
        var vars = Field(match, "vars");
        if (vars != null && vars.Event is SequenceStart)
        {
            string replacement = FieldScalar(match, "replace");
            for (int i = 0; i < vars.Children.Count; i++)
            {
                var variable = vars.Children[i];
                if (!(variable.Event is MappingStart) || FieldScalar(variable, "type") != "form") continue;
                forms.Add(ReadForm(Field(variable, "params"), i, FieldScalar(variable, "name") ?? "Form variable", replacement));
            }
        }
        return forms.ToArray();
    }

    FormDefinition ReadForm(Node container, int variable, string name, string replacement)
    {
        var mapping = container != null && container.Event is MappingStart;
        var layout = mapping ? Field(container, LayoutKey(variable)) : null;
        var fields = mapping ? Field(container, FieldsKey(variable)) : null;
        bool editable = layout != null && layout.Scalar != null && !layout.Referenced && !Tagged(layout) &&
            !Tagged(container) && ((MappingStart)container.Event).Anchor.IsEmpty &&
            (fields == null || fields.Event is MappingStart && !Tagged(fields) && ((MappingStart)fields.Event).Anchor.IsEmpty);
        var options = new Dictionary<string, PhraseField>(StringComparer.Ordinal);
        if (editable && fields != null)
        {
            for (int i = 0; i < fields.Children.Count; i += 2)
            {
                string key = fields.Children[i].Scalar;
                if (key == null) { editable = false; break; }
                options.Add(key, ReadFormOptions(key, fields.Children[i + 1]));
            }
        }
        return new FormDefinition(variable, name, layout == null ? "" : layout.Scalar ?? "", replacement, editable, options);
    }

    static PhraseField ReadFormOptions(string key, Node options)
    {
        if (!(options.Event is MappingStart) || options.Referenced || Tagged(options) ||
            options.Children.Where((child, i) => i % 2 == 0).Any(child => !FormOptionKeys.Contains(child.Scalar))) return null;
        string type = FieldScalar(options, "type");
        if (Field(options, "type") != null && type != "text" && type != "choice") return null;
        string initial = FieldScalar(options, "default") ?? "";
        var values = Field(options, "values");
        var multiline = Field(options, "multiline");
        var trimStrings = Field(options, "trim_string_values");
        bool multilineValue = false, trim = true;
        if ((multiline != null && !Boolean.TryParse(multiline.Scalar, out multilineValue)) ||
            (trimStrings != null && !Boolean.TryParse(trimStrings.Scalar, out trim)) ||
            (Field(options, "default") != null && FieldScalar(options, "default") == null)) return null;
        string[] choices = null;
        if (type == "choice")
        {
            if (values == null) choices = new string[0];
            else if (values.Event is SequenceStart && values.Children.All(value => value.Scalar != null))
                choices = values.Children.Select(value => value.Scalar).ToArray();
            else if (values.Scalar != null)
            {
                choices = NormalizeBreaks(values.Scalar).Split('\n');
                if (trim) choices = choices.Select(value => value.Trim()).Where(value => value.Length != 0).ToArray();
            }
            else return null;
            if (choices.Any(value => value.Contains("{{"))) return null;
        }
        if (initial.Contains("{{")) return null;
        return new PhraseField { Key = key, Default = initial, Choices = choices, Multiline = multilineValue };
    }

    internal bool CanCreateForm(int index)
    {
        var match = VariableScope(index);
        if (index < 0 || match == null || Tagged(match) || !((MappingStart)match.Event).Anchor.IsEmpty ||
            FieldScalar(match, "interpolate") == "false" || Field(match, "form_fields") != null ||
            new[] { "form", "html", "markdown", "image_path" }.Any(key => Field(match, key) != null)) return false;
        var replace = Field(match, "replace");
        var vars = Field(match, "vars");
        return replace != null && replace.Scalar != null && !replace.Referenced && !Tagged(replace) &&
            (vars == null || vars.Event is SequenceStart && vars.Children.All(variable =>
                variable.Event is MappingStart && FieldScalar(variable, "name") != "form1" &&
                FieldScalar(variable, "type") != "form"));
    }

    internal MatchYaml CreateForm(int index)
    {
        if (!CanCreateForm(index)) throw new InvalidOperationException("Create this form in the YAML tab.");
        var match = VariableScope(index);
        return new MatchYaml(ChangeField(match, "replace", "form", Quote(FieldScalar(match, "replace"))));
    }

    internal MatchYaml SetFormLayout(int index, int variable, string layout)
    {
        var form = RequireForm(index, variable);
        if (NormalizeBreaks(form.Layout) == NormalizeBreaks(layout)) return this;
        string key = LayoutKey(variable);
        return new MatchYaml(ChangeField(FormTarget(index, variable), key, key, Quote(NormalizeBreaks(layout))));
    }

    internal MatchYaml SetFormField(int index, int variable, PhraseField field)
    {
        var form = RequireForm(index, variable);
        var old = form.GetOptions(field.Key);
        if (old == null) throw new InvalidOperationException("Edit this field’s options in the YAML tab.");
        if (field.Choices != null && (field.Choices.Length == 0 ||
            field.Default.Length != 0 && !field.Choices.Contains(field.Default)))
            throw new InvalidOperationException("Enter at least one dropdown choice and use one of the choices as the default.");
        var target = FormTarget(index, variable);
        string fieldsKey = FieldsKey(variable);
        var fields = Field(target, fieldsKey);
        bool sameControl = old.Multiline == field.Multiline && SameChoices(old.Choices, field.Choices);
        if (sameControl && old.Default == field.Default) return this;
        var options = fields == null ? null : Field(fields, field.Key);
        if (sameControl && options != null)
        {
            string value = field.Default.Length == 0 ? null : Quote(field.Default);
            return new MatchYaml(value == null && options.Children.Count == 2
                ? ChangeField(fields, field.Key, field.Key, "{}")
                : ChangeField(options, "default", "default", value));
        }

        var pairs = new List<string>();
        if (field.Choices != null)
        {
            pairs.Add("type: choice");
            pairs.Add("values: " + ListValue(field.Choices));
        }
        else if (field.Multiline) pairs.Add("multiline: true");
        if (field.Default.Length != 0) pairs.Add("default: " + Quote(field.Default));
        string content = "{" + String.Join(", ", pairs) + "}";
        return new MatchYaml(fields == null
            ? ChangeField(target, fieldsKey, fieldsKey, "{" + Quote(field.Key) + ": " + content + "}")
            : ChangeField(fields, field.Key, field.Key, content, quoteKey: true));
    }

    internal MatchYaml RemoveFormField(int index, int variable, string name)
    {
        var form = RequireForm(index, variable);
        if (form.GetOptions(name) == null)
            throw new InvalidOperationException("Remove this field in the YAML tab.");
        if (form.Replacement != null && MatchPhrase.Variable.Matches(form.Replacement).Cast<Match>()
            .Any(token => token.Groups[1].Value == form.Name + "." + name))
            throw new InvalidOperationException("Update this field’s reference in the match replacement before removing it.");
        var target = FormTarget(index, variable);
        string key = FieldsKey(variable);
        var fields = Field(target, key);
        if (fields == null || Field(fields, name) == null) return this;
        return new MatchYaml(fields.Children.Count == 2 ? ChangeField(target, key, key, "{}") :
            ChangeField(fields, name, name, null));
    }

    internal static bool IsFormFieldName(string value) { return NewFormFieldName.IsMatch(value); }

    FormDefinition RequireForm(int index, int variable)
    {
        var form = FormsAt(index).FirstOrDefault(candidate => candidate.VariableIndex == variable);
        if (form == null || !form.CanEdit) throw new InvalidOperationException("Edit this form in the YAML tab.");
        return form;
    }

    Node FormTarget(int index, int variable)
    {
        var match = VariableScope(index);
        return variable < 0 ? match : Field(Field(match, "vars").Children[variable], "params");
    }

    static string LayoutKey(int variable) { return variable < 0 ? "form" : "layout"; }
    static string FieldsKey(int variable) { return variable < 0 ? "form_fields" : "fields"; }
    static string FieldScalar(Node mapping, string key)
    {
        var field = Field(mapping, key);
        return field == null ? null : field.Scalar;
    }

    static bool Tagged(Node node)
    {
        var field = node.Event as NodeEvent;
        return field != null && !field.Tag.IsEmpty;
    }

    static bool SameChoices(string[] first, string[] second)
    {
        return first == null ? second == null : second != null && first.SequenceEqual(second);
    }
}
