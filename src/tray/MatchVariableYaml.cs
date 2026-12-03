using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

internal sealed class VariableFields
{
    static readonly Regex NamePattern = new Regex(@"\A[A-Za-z0-9_]+\z", RegexOptions.CultureInvariant);
    internal readonly string Name, Type, Parameters;
    internal readonly string[] Dependencies;
    internal readonly bool? InjectVariables;

    internal VariableFields(string name, string type, string parameters, string[] dependencies, bool? injectVariables)
    {
        Name = name;
        Type = type;
        Parameters = parameters;
        Dependencies = dependencies;
        InjectVariables = injectVariables;
    }

    internal void Validate()
    {
        if (!NamePattern.IsMatch(Name))
            throw new InvalidOperationException("Use letters, numbers, or underscores in the variable name.");
        if (String.IsNullOrWhiteSpace(Type))
            throw new InvalidOperationException("Enter an Espanso variable type.");
        if (Dependencies.Contains(Name))
            throw new InvalidOperationException("A variable cannot depend on itself.");
        if (Dependencies.Distinct(StringComparer.Ordinal).Count() != Dependencies.Length)
            throw new InvalidOperationException("Enter each dependency once.");
    }
}

internal sealed partial class MatchYaml
{
    // A negative match index selects global_vars in the current file.
    internal VariableFields[] VariablesAt(int matchIndex)
    {
        if (!singleDocument) return null;
        var mapping = VariableScope(matchIndex);
        if (mapping == null)
            return matchIndex < 0 && (root == null || root.Event is Scalar && String.IsNullOrWhiteSpace(root.Scalar))
                ? new VariableFields[0] : null;
        var list = Field(mapping, VariableKey(matchIndex));
        if (list == null) return new VariableFields[0];
        var sequence = list.Event as SequenceStart;
        if (sequence == null || !sequence.Anchor.IsEmpty || !sequence.Tag.IsEmpty) return null;
        var variables = list.Children.Select(ReadVariable).ToArray();
        return variables.Any(variable => variable == null) ? null : variables;
    }

    VariableFields ReadVariable(Node node)
    {
        if (!(node.Event is MappingStart)) return null;
        var name = Field(node, "name");
        var type = Field(node, "type");
        var parameters = Field(node, "params");
        var dependencies = Field(node, "depends_on");
        var inject = Field(node, "inject_vars");
        bool injectValue = false;
        if (name == null || name.Scalar == null || type == null || type.Scalar == null ||
            (dependencies != null && (!(dependencies.Event is SequenceStart) || dependencies.Children.Any(child => child.Scalar == null))) ||
            (inject != null && !Boolean.TryParse(inject.Scalar, out injectValue))) return null;
        return new VariableFields(name.Scalar, type.Scalar, parameters == null ? "" : ParameterText(parameters),
            dependencies == null ? new string[0] : dependencies.Children.Select(child => child.Scalar).ToArray(),
            inject == null ? (bool?)null : injectValue);
    }

    string ParameterText(Node node)
    {
        string value = text.Substring(node.Start, node.End - node.Start);
        if (node.Flow || !(node.Event is MappingStart)) return value;
        int indentation = (int)node.Event.Start.Column - 1;
        var lines = Breaks.Split(value);
        for (int i = 1; i < lines.Length; i++)
            lines[i] = lines[i].Substring(Math.Min(indentation, lines[i].TakeWhile(ch => ch == ' ').Count()));
        return String.Join("\n", lines);
    }

    internal MatchYaml SetVariable(int matchIndex, int index, VariableFields fields)
    {
        var variables = RequireVariables(matchIndex);
        fields.Validate();
        var existing = index < 0 ? null : variables[index];
        if ((existing == null || existing.Name != fields.Name) &&
            variables.Any(variable => variable.Name == fields.Name))
            throw new InvalidOperationException("That variable name already exists in this scope.");
        if (existing == null) return new MatchYaml(AddVariable(matchIndex, fields));

        var next = this;
        if (existing.Name != fields.Name)
            next = next.EditVariableField(matchIndex, index, "name", Quote(fields.Name));
        if (existing.Type != fields.Type)
            next = next.EditVariableField(matchIndex, index, "type", Quote(fields.Type));
        if (NormalizeBreaks(existing.Parameters) != NormalizeBreaks(fields.Parameters))
            next = next.EditVariableField(matchIndex, index, "params", SerializeParameters(fields.Parameters));
        if (!existing.Dependencies.SequenceEqual(fields.Dependencies))
            next = next.EditVariableField(matchIndex, index, "depends_on",
                fields.Dependencies.Length == 0 ? null : ListValue(fields.Dependencies));
        if (existing.InjectVariables != fields.InjectVariables)
            next = next.EditVariableField(matchIndex, index, "inject_vars", InjectionValue(fields.InjectVariables));
        return next;
    }

    internal MatchYaml DeleteVariable(int matchIndex, int index)
    {
        RequireVariables(matchIndex);
        var mapping = VariableScope(matchIndex);
        string key = VariableKey(matchIndex);
        var list = Field(mapping, key);
        var item = list.Children[index];
        if (item.Referenced)
            throw new InvalidOperationException("Remove this variable in the YAML tab to preserve its YAML references.");
        if (list.Flow) return new MatchYaml(RemoveFromFlow(list, index, item.Start, item.End));
        if (list.Children.Count == 1) return new MatchYaml(ChangeField(mapping, key, key, "[]"));
        var starts = BlockItemStarts(list).ToArray();
        if (starts.Length != list.Children.Count)
            throw new InvalidOperationException("Remove this variable in the YAML tab.");
        return new MatchYaml(Replace(starts[index], AfterLine(item.End), ""));
    }

    VariableFields[] RequireVariables(int matchIndex)
    {
        var variables = VariablesAt(matchIndex);
        if (variables == null) throw new InvalidOperationException("Edit these variables in the YAML tab.");
        return variables;
    }

    Node VariableScope(int matchIndex)
    {
        var mapping = matchIndex < 0 ? root : matchIndex < Count ? sequence.Children[matchIndex] : null;
        return mapping != null && mapping.Event is MappingStart ? mapping : null;
    }

    static string VariableKey(int matchIndex) { return matchIndex < 0 ? "global_vars" : "vars"; }
    static string NormalizeBreaks(string value) { return Breaks.Replace(value, "\n"); }
    static string InjectionValue(bool? value) { return !value.HasValue ? null : value.Value ? "true" : "false"; }

    MatchYaml EditVariableField(int matchIndex, int index, string field, string value)
    {
        var item = Field(VariableScope(matchIndex), VariableKey(matchIndex)).Children[index];
        return new MatchYaml(ChangeField(item, field, field, value));
    }

    string AddVariable(int matchIndex, VariableFields fields)
    {
        string parameters = SerializeParameters(fields.Parameters);
        string variable = "{name: " + Quote(fields.Name) + ", type: " + Quote(fields.Type) +
            (parameters == null ? "" : ", params: " + parameters) +
            (fields.Dependencies.Length == 0 ? "" : ", depends_on: " + ListValue(fields.Dependencies)) +
            (fields.InjectVariables.HasValue ? ", inject_vars: " + InjectionValue(fields.InjectVariables) : "") + "}";
        string key = VariableKey(matchIndex);
        var mapping = VariableScope(matchIndex);
        if (mapping == null) return text + LineBreakBefore(text.Length) + key + ": [" + variable + "]" + newline;
        var list = Field(mapping, key);
        if (list == null) return ChangeField(mapping, key, key, "[" + variable + "]");
        if (list.Children.Count == 0) return InsertIntoFlow(list, variable);
        int end = list.Children.Last().End;
        if (list.Flow) return Replace(end, end, ", " + variable);
        int nextLine = AfterLine(end);
        string indent = new string(' ', (int)list.Event.Start.Column - 1);
        return Replace(nextLine, nextLine, LineBreakBefore(nextLine) + indent + "- " + variable + newline);
    }

    static string SerializeParameters(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) return null;
        bool repaired;
        var yaml = Catalog.ParseYaml(value, out repaired);
        if (yaml.Documents.Count != 1 || !(yaml.Documents[0].RootNode is YamlMappingNode))
            throw new InvalidOperationException("Enter parameters as a YAML mapping, for example echo: Hello.");
        CompactParameters(yaml.Documents[0].RootNode);
        using (var writer = new StringWriter())
        {
            yaml.Save(new Emitter(writer, EmitterSettings.Default.WithBestWidth(Int32.MaxValue)), assignAnchors: false);
            string emitted = writer.ToString().TrimEnd('\r', '\n');
            string documentEnd = Environment.NewLine + "...";
            return emitted.EndsWith(documentEnd, StringComparison.Ordinal) ?
                emitted.Substring(0, emitted.Length - documentEnd.Length) : emitted;
        }
    }

    // Flow collections fit in both block and inline variable entries.
    static void CompactParameters(YamlNode node)
    {
        if (!node.Anchor.IsEmpty || !node.Tag.IsEmpty)
            throw new InvalidOperationException("Edit parameters with YAML anchors or tags in the YAML tab.");
        var mapping = node as YamlMappingNode;
        var sequence = node as YamlSequenceNode;
        var scalar = node as YamlScalarNode;
        if (mapping != null)
        {
            mapping.Style = MappingStyle.Flow;
            foreach (var field in mapping.Children)
            {
                CompactParameters(field.Key);
                CompactParameters(field.Value);
            }
        }
        else if (sequence != null)
        {
            sequence.Style = SequenceStyle.Flow;
            foreach (var item in sequence.Children) CompactParameters(item);
        }
        else if (scalar != null && (scalar.Style == ScalarStyle.Literal ||
            scalar.Style == ScalarStyle.Folded || scalar.Value != null && Breaks.IsMatch(scalar.Value)))
            scalar.Style = ScalarStyle.DoubleQuoted;
    }
}
