using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using YamlDotNet.Core;

internal sealed class FormEditorPanel : UserControl
{
    readonly ComboBox forms = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Form to edit" };
    readonly RichTextBox layout = TextArea("Form layout");
    readonly ListView fields = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, AccessibleName = "Form fields" };
    readonly Button create = Button("Create form"), add = Button("Add prompt…"), edit = Button("Edit field…"),
        remove = Button("Remove field…"), preview = Button("Preview…");
    readonly Label message = new Label { AutoSize = true, Dock = DockStyle.Fill };
    MatchYaml draft;
    FormDefinition selected;
    int match = -1;
    string loadedLayout;
    bool loading;

    internal event Action DraftChanged;
    internal bool HasEditableMatchForm
    {
        get { return forms.Items.Cast<FormDefinition>().Any(form => form.VariableIndex < 0 && form.CanEdit); }
    }
    internal bool IsDirty(string original) { return draft != null && (draft.Text != original || HasLayoutEdits); }
    internal string DraftText() { return LayoutDraft().Text; }
    bool HasLayoutEdits { get { return selected != null && loadedLayout != ReadLayout(); } }

    internal FormEditorPanel()
    {
        Dock = DockStyle.Fill;
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(Heading("&Form"), 0, 0);
        top.Controls.Add(forms, 1, 0);
        top.Controls.Add(create, 2, 0);
        content.Controls.Add(top, 0, 0);
        content.Controls.Add(Heading("Layout (use [[field]] for a prompt)"), 0, 1);
        content.Controls.Add(layout, 0, 2);
        fields.Columns.Add("Field", 145);
        fields.Columns.Add("Prompt", 180);
        fields.Columns.Add("Control", 108);
        content.Controls.Add(fields, 0, 3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        actions.Controls.AddRange(new Control[] { add, edit, remove, preview });
        content.Controls.Add(actions, 0, 4);
        content.Controls.Add(message, 0, 5);
        Controls.Add(content);

        forms.SelectedIndexChanged += (sender, args) => SelectForm();
        layout.TextChanged += (sender, args) => { if (!loading) { RefreshFields(SelectedField); ReportDraft(); } };
        fields.SelectedIndexChanged += (sender, args) => RefreshButtons();
        fields.DoubleClick += (sender, args) => { if (edit.Enabled) EditPrompt(false); };
        create.Click += (sender, args) => TryEdit(this, () =>
        {
            draft = draft.CreateForm(match);
            LoadForms(-1, null);
            ReportDraft();
            layout.Focus();
        });
        add.Click += (sender, args) => EditPrompt(true);
        edit.Click += (sender, args) => EditPrompt(false);
        remove.Click += (sender, args) => RemovePrompt();
        preview.Click += (sender, args) => ShowPreview();
        RefreshFields(null);
    }

    internal void LoadScope(MatchYaml yaml, int index, bool retainSelection)
    {
        int variable = retainSelection && selected != null ? selected.VariableIndex : -1;
        string field = retainSelection ? SelectedField : null;
        draft = yaml;
        match = index;
        LoadForms(variable, field);
    }

    void LoadForms(int preferred, string field)
    {
        loading = true;
        try
        {
            forms.Items.Clear();
            var available = draft == null || match < 0 ? new FormDefinition[0] : draft.FormsAt(match);
            forms.Items.AddRange(available);
            int position = Array.FindIndex(available, form => form.VariableIndex == preferred);
            forms.SelectedIndex = available.Length == 0 ? -1 : Math.Max(0, position);
            selected = forms.SelectedItem as FormDefinition;
            layout.Text = selected == null ? "" : selected.Layout;
            loadedLayout = ReadLayout();
        }
        finally { loading = false; }
        RefreshFields(field);
    }

    string SelectedField
    {
        get { return fields.SelectedItems.Count == 0 ? null : fields.SelectedItems[0].Text; }
    }

    string ReadLayout() { return layout.Text.Replace("\r\n", "\n").Replace('\r', '\n'); }

    MatchYaml LayoutDraft()
    {
        return HasLayoutEdits ? draft.SetFormLayout(match, selected.VariableIndex, ReadLayout()) : draft;
    }

    void SelectForm()
    {
        if (loading) return;
        var target = forms.SelectedItem as FormDefinition;
        if (target == null || target == selected) return;
        if (!TryEdit(this, () =>
        {
            draft = LayoutDraft();
            LoadForms(target.VariableIndex, null);
            ReportDraft();
        }))
        {
            loading = true;
            forms.SelectedItem = selected;
            loading = false;
        }
    }

    void ReportDraft() { if (DraftChanged != null) DraftChanged(); }

    void RefreshFields(string fieldName)
    {
        fields.BeginUpdate();
        try
        {
            fields.Items.Clear();
            if (selected != null)
            {
                foreach (var phrase in selected.Prompts(ReadLayout()))
                {
                    var item = new ListViewItem(new[] { phrase.Key, phrase.Prompt, FieldKind(selected.GetOptions(phrase.Key)) });
                    fields.Items.Add(item);
                    item.Selected = phrase.Key == fieldName;
                }
            }
        }
        finally { fields.EndUpdate(); }
        RefreshButtons();
    }

    void RefreshButtons()
    {
        bool editable = selected != null && selected.CanEdit;
        string field = SelectedField;
        create.Enabled = selected == null && draft != null && match >= 0 && draft.CanCreateForm(match);
        forms.Enabled = forms.Items.Count > 1;
        layout.Enabled = selected != null;
        layout.ReadOnly = !editable;
        add.Enabled = editable;
        edit.Enabled = remove.Enabled = editable && field != null && selected.GetOptions(field) != null;
        preview.Enabled = editable;
        message.Text = match < 0 || draft == null ? "Select a match to edit its form." :
            selected != null && !editable ? "Edit this form in the YAML tab." :
            selected != null && field != null && selected.GetOptions(field) == null ? "Edit this field’s options in the YAML tab." :
            selected == null && !create.Enabled ? "Create a form for this match in the YAML tab." : "";
    }

    void EditPrompt(bool newField)
    {
        string key = newField ? "" : SelectedField;
        var original = newField ? new PhraseField { Default = "" } : selected.GetOptions(key);
        if (original == null) return;
        using (var dialog = new Form { Text = newField ? "Add prompt" : "Edit form field", Font = Font,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.Font,
            MinimizeBox = false, ClientSize = new Size(495, 360), MinimumSize = new Size(420, 335) })
        {
            var name = new TextBox { Text = key, ReadOnly = !newField, AccessibleName = "Form field name" };
            var prompt = new TextBox { AccessibleName = "Prompt text" };
            var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Form field control" };
            kind.Items.AddRange(new[] { "Text", "Multiline text", "Dropdown" });
            kind.SelectedIndex = original.Choices != null ? 2 : original.Multiline ? 1 : 0;
            var initial = TextArea("Form field default");
            initial.Height = 54;
            initial.Text = original.Default;
            string originalDefault = initial.Text;
            var choices = TextArea("Dropdown choices");
            choices.Text = original.Choices == null ? "" : String.Join("\n", original.Choices);
            string originalChoices = choices.Text;
            choices.Enabled = kind.SelectedIndex == 2;
            kind.SelectedIndexChanged += (sender, args) => choices.Enabled = kind.SelectedIndex == 2;
            var apply = Button("Apply");
            var cancel = Button("Cancel");
            cancel.DialogResult = DialogResult.Cancel;

            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2,
                RowCount = newField ? 6 : 5, Padding = new Padding(10) };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int row = 0;
            AddField(rows, row++, "&Name", name);
            if (newField) AddField(rows, row++, "&Prompt text", prompt);
            AddField(rows, row++, "&Control", kind);
            AddField(rows, row++, "&Default", initial);
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rows.Controls.Add(Heading("Dropdown choices (one per line)"), 0, row);
            rows.Controls.Add(choices, 1, row++);
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
            buttons.Controls.AddRange(new Control[] { apply, cancel });
            rows.Controls.Add(buttons, 1, row);
            dialog.Controls.Add(rows);
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;
            apply.Click += (sender, args) =>
            {
                if (TryEdit(dialog, () =>
                {
                    string fieldName = name.Text.Trim();
                    string text = ReadLayout();
                    if (newField)
                    {
                        if (!MatchYaml.IsFormFieldName(fieldName))
                            throw new InvalidOperationException("Start the field name with a letter or underscore. Use letters, numbers, underscores, or hyphens.");
                        if (selected.Prompts(text).Any(field => field.Key == fieldName))
                            throw new InvalidOperationException("This form already uses that field name.");
                        string caption = prompt.Text.Trim();
                        string line = (caption.Length == 0 ? "" : caption + " ") + "[[" + fieldName + "]]";
                        text += (text.Length == 0 || text.EndsWith("\n", StringComparison.Ordinal) ? "" : "\n") + line;
                    }
                    var input = new PhraseField { Key = fieldName, Multiline = kind.SelectedIndex == 1,
                        Default = initial.Text == originalDefault ? original.Default : initial.Text,
                        Choices = kind.SelectedIndex != 2 ? null : choices.Text == originalChoices && original.Choices != null
                            ? original.Choices : choices.Lines.Where(choice => choice.Length != 0).ToArray() };
                    int variable = selected.VariableIndex;
                    draft = draft.SetFormLayout(match, variable, text).SetFormField(match, variable, input);
                    LoadForms(variable, fieldName);
                    ReportDraft();
                })) dialog.DialogResult = DialogResult.OK;
            };
            dialog.ShowDialog(this);
        }
    }

    void RemovePrompt()
    {
        string field = SelectedField;
        if (field == null || selected == null) return;
        if (MessageBox.Show(this, "Remove the “" + field + "” input and its placeholders from this form?",
            "Remove form field", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        TryEdit(this, () =>
        {
            int variable = selected.VariableIndex;
            string text = MatchPhrase.FormField.Replace(ReadLayout(), token => token.Groups[1].Value == field ? "" : token.Value);
            draft = draft.SetFormLayout(match, variable, text).RemoveFormField(match, variable, field);
            LoadForms(variable, null);
            ReportDraft();
        });
    }

    void ShowPreview()
    {
        TryEdit(this, () =>
        {
            var form = selected;
            string text = ReadLayout();
            var prompts = form.Prompts(text).ToArray();
            if (prompts.Any(field => form.GetOptions(field.Key) == null))
                throw new InvalidOperationException("Use Espanso to preview forms with dynamic choices or other advanced fields.");
            using (var dialog = new PhraseInputForm("Form preview", prompts, values => form.Preview(text, values)))
                dialog.ShowDialog(this);
        });
    }

    static string FieldKind(PhraseField field)
    {
        return field == null ? "YAML" : field.Choices != null ? "Dropdown" : field.Multiline ? "Multiline text" : "Text";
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
        MessageBox.Show(owner, error.Message, "Forms editor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    static void AddField(TableLayoutPanel owner, int row, string label, Control field)
    {
        owner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        owner.Controls.Add(Heading(label), 0, row);
        field.Dock = DockStyle.Fill;
        owner.Controls.Add(field, 1, row);
    }

    static RichTextBox TextArea(string name) { return new RichTextBox { AccessibleName = name, Dock = DockStyle.Fill, DetectUrls = false,
        MaxLength = Int32.MaxValue }; }
    static Label Heading(string text) { return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left }; }
    static Button Button(string text) { return new Button { AutoSize = true, Text = text }; }
}
