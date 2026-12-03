using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using YamlDotNet.Core;

internal sealed class VariableEditorPanel : UserControl
{
    static readonly string[] Types = { "echo", "date", "clipboard", "random", "match", "form", "choice", "global", "script", "shell" };
    readonly ComboBox scope = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Variable scope" };
    readonly ListView list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, AccessibleName = "Variables" };
    readonly Label message = new Label { AutoSize = true, Dock = DockStyle.Fill };
    readonly Button add = Button("Add variable…"), edit = Button("Edit…"), remove = Button("Remove…");
    VariableFields[] fields;
    MatchYaml draft;
    int matchIndex = -1;

    internal event Action DraftChanged;
    internal string DraftText { get { return draft == null ? null : draft.Text; } }

    internal VariableEditorPanel()
    {
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        scope.Items.AddRange(new[] { "Selected match", "Global variables in this file" });
        scope.SelectedIndex = 0;
        list.Columns.Add("Name", 195);
        list.Columns.Add("Type", 115);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        actions.Controls.AddRange(new Control[] { add, edit, remove });
        layout.Controls.Add(scope, 0, 0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        layout.Controls.Add(message, 0, 3);
        Controls.Add(layout);

        scope.SelectedIndexChanged += (s, e) => RefreshRows(-1);
        list.SelectedIndexChanged += (s, e) => RefreshActions();
        list.DoubleClick += (s, e) => EditVariable(SelectedIndex);
        add.Click += (s, e) => EditVariable(-1);
        edit.Click += (s, e) => EditVariable(SelectedIndex);
        remove.Click += (s, e) => RemoveVariable();
        RefreshRows(-1);
    }

    internal void LoadScope(MatchYaml yaml, int index, bool retainSelection)
    {
        int selected = retainSelection ? SelectedIndex : -1;
        draft = yaml;
        matchIndex = index;
        if (matchIndex < 0 && scope.SelectedIndex == 0) scope.SelectedIndex = 1;
        if (!retainSelection && matchIndex >= 0) scope.SelectedIndex = 0;
        RefreshRows(selected);
    }

    int SelectedIndex { get { return list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0]; } }
    int ScopeIndex { get { return scope.SelectedIndex == 1 ? -1 : matchIndex; } }

    void RefreshRows(int selected)
    {
        bool noMatch = scope.SelectedIndex == 0 && matchIndex < 0;
        fields = draft == null || noMatch ? null : draft.VariablesAt(ScopeIndex);
        scope.Enabled = draft != null;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            if (fields != null)
                foreach (var item in fields)
                    list.Items.Add(new ListViewItem(new[] { item.Name, item.Type }));
            if (selected >= 0 && selected < list.Items.Count)
            {
                list.Items[selected].Selected = true;
                list.Items[selected].Focused = true;
            }
        }
        finally { list.EndUpdate(); }
        message.Text = noMatch ? "Select a match to edit its variables." :
            draft == null ? "Open a valid match file to edit its variables." :
            fields == null ? "Edit this variable list in the YAML tab." :
            fields.Length == 0 ? "No variables in this scope." : "";
        RefreshActions();
    }

    void RefreshActions()
    {
        add.Enabled = fields != null;
        edit.Enabled = remove.Enabled = fields != null && SelectedIndex >= 0;
    }

    void EditVariable(int index)
    {
        if (fields == null || index >= fields.Length) return;
        var field = index < 0 ? null : fields[index];
        using (var dialog = new Form { Text = field == null ? "Add variable" : "Edit variable", Font = Font,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.Font,
            MinimizeBox = false, ClientSize = new Size(560, 345), MinimumSize = new Size(455, 330) })
        using (var codeFont = new Font(FontFamily.GenericMonospace, 10))
        {
            var name = new TextBox { Text = field == null ? "" : field.Name, AccessibleName = "Variable name" };
            var type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, AccessibleName = "Variable type",
                AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
            type.Items.AddRange(Types);
            type.Text = field == null ? "echo" : field.Type;
            var dependencies = new TextBox { Text = field == null ? "" : String.Join(", ", field.Dependencies),
                AccessibleName = "Variable dependencies" };
            var inject = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Parameter interpolation" };
            inject.Items.AddRange(new[] { "Espanso default", "Enabled", "Disabled" });
            inject.SelectedIndex = field == null || !field.InjectVariables.HasValue ? 0 : field.InjectVariables.Value ? 1 : 2;
            var parameters = new RichTextBox { Multiline = true, DetectUrls = false, Font = codeFont, WordWrap = false,
                ScrollBars = RichTextBoxScrollBars.Both, AccessibleName = "Variable parameters",
                Text = field == null ? "echo: \"\"" : field.Parameters };
            if (field == null)
            {
                string example = parameters.Text;
                type.SelectedIndexChanged += (s, e) =>
                {
                    if (parameters.Text != example) return;
                    example = ParameterExample(type.Text);
                    parameters.Text = example;
                };
            }
            var ok = Button("Apply");
            var cancel = Button("Cancel");
            cancel.DialogResult = DialogResult.Cancel;

            var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new Padding(10) };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            AddField(content, 0, "&Name", name);
            AddField(content, 1, "&Type", type);
            AddField(content, 2, "&Dependencies (comma-separated)", dependencies);
            AddField(content, 3, "&Interpolate parameters", inject);
            AddField(content, 4, "&Parameters (YAML)", parameters);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Right, WrapContents = false };
            buttons.Controls.AddRange(new Control[] { ok, cancel });
            content.Controls.Add(buttons, 1, 5);
            dialog.Controls.Add(content);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            dialog.ActiveControl = name;

            ok.Click += (s, e) =>
            {
                var input = new VariableFields(name.Text.Trim(), type.Text.Trim(), parameters.Text,
                    dependencies.Text.Split(',').Select(item => item.Trim()).Where(item => item.Length != 0).ToArray(),
                    inject.SelectedIndex == 0 ? (bool?)null : inject.SelectedIndex == 1);
                if (TryEdit(dialog, () => UpdateDraft(draft.SetVariable(ScopeIndex, index, input), index < 0 ? fields.Length : index)))
                    dialog.DialogResult = DialogResult.OK;
            };
            dialog.ShowDialog(this);
        }
    }

    void RemoveVariable()
    {
        int index = SelectedIndex;
        if (fields == null || index < 0) return;
        if (MessageBox.Show(this, "Remove “" + fields[index].Name + "” from this scope?", "Remove variable",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        TryEdit(this, () => UpdateDraft(draft.DeleteVariable(ScopeIndex, index), Math.Min(index, fields.Length - 2)));
    }

    void UpdateDraft(MatchYaml updated, int selected)
    {
        bool changed = draft.Text != updated.Text;
        draft = updated;
        RefreshRows(selected);
        if (changed && DraftChanged != null) DraftChanged();
    }

    static bool TryEdit(IWin32Window owner, Action change)
    {
        try { change(); return true; }
        catch (InvalidOperationException error) { ShowError(owner, error); }
        catch (YamlException error) { ShowError(owner, error); }
        return false;
    }

    static void ShowError(IWin32Window owner, Exception error)
    {
        MessageBox.Show(owner, error.Message, "Variable editor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    static void AddField(TableLayoutPanel layout, int row, string label, Control field)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        field.Dock = DockStyle.Fill;
        layout.Controls.Add(field, 1, row);
    }

    static Button Button(string text) { return new Button { AutoSize = true, Text = text }; }

    static string ParameterExample(string type)
    {
        switch (type)
        {
            case "echo": return "echo: \"\"";
            case "date": return "format: \"%Y-%m-%d\"";
            case "random": return "choices: []";
            case "match": return "trigger: \"\"";
            case "form": return "layout: \"\"";
            case "choice": return "values: []";
            case "script": return "args: []";
            case "shell": return "cmd: \"\"";
            default: return "";
        }
    }
}
