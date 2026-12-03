using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

internal sealed class MatchEditorForm : Form
{
    static readonly string[] TriggerModes = { "", "trigger", "triggers", "regex" };
    readonly CatalogSession session;
    readonly TrayPreferences preferences;
    readonly ComboBox files = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Match file" };
    readonly ListBox matches = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "Matches" };
    readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
    readonly TabPage guided = new TabPage("Match");
    readonly TabPage variables = new TabPage("Variables");
    readonly TabPage forms = new TabPage("Forms");
    readonly TabPage source = new TabPage("YAML");
    readonly VariableEditorPanel variableEditor = new VariableEditorPanel();
    readonly FormEditorPanel formEditor = new FormEditorPanel();
    readonly TextBox label = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Match label" };
    readonly ComboBox triggerMode = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Trigger type" };
    readonly RichTextBox triggers = TextArea("Triggers");
    readonly RichTextBox terms = TextArea("Search terms");
    readonly RichTextBox body = TextArea("Replacement");
    readonly RichTextBox yaml = TextArea("Source YAML");
    readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        AccessibleName = "Editor status" };
    readonly Button newFile = Command("New file…"), add = Command("New match"), duplicate = Command("Duplicate"),
        move = Command("Move…"), delete = Command("Delete…"), save = Command("Save"), reload = Command("Reload");
    MatchDocument document;
    MatchFields initialFields;
    string root, initialYaml, initialBody, initialTriggers, initialTerms;
    int current = -1;
    bool updating, adding, dirty;

    internal MatchEditorForm(CatalogSession session, TrayPreferences preferences)
    {
        this.session = session;
        this.preferences = preferences;
        Text = "Espanso Editor · " + TrayProgram.Name;
        Font = SystemFonts.MessageBoxFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(960, 630);
        MinimumSize = new Size(760, 500);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(Heading("&Match file"), 0, 0);
        top.Controls.Add(files, 1, 0);
        top.Controls.Add(newFile, 2, 0);
        layout.Controls.Add(top, 0, 0);

        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 71));
        middle.Controls.Add(matches, 0, 0);
        middle.Controls.Add(tabs, 1, 0);
        layout.Controls.Add(middle, 0, 1);
        tabs.TabPages.Add(guided);
        tabs.TabPages.Add(variables);
        tabs.TabPages.Add(forms);
        tabs.TabPages.Add(source);
        variables.Controls.Add(variableEditor);
        forms.Controls.Add(formEditor);

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2, RowCount = 5 };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 69));
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 69));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        triggerMode.Items.AddRange(new[] { "Search only", "Single trigger", "Multiple triggers", "Regular expression" });
        AddField(fields, "&Label", label, 0);
        AddField(fields, "Trigger t&ype", triggerMode, 1);
        AddField(fields, "&Triggers (one per line)", triggers, 2);
        AddField(fields, "Search ter&ms (one per line)", terms, 3);
        AddField(fields, "&Replacement", body, 4);
        guided.Controls.Add(fields);
        yaml.Font = new Font(FontFamily.GenericMonospace, 10);
        yaml.AcceptsTab = true;
        yaml.WordWrap = false;
        yaml.ScrollBars = RichTextBoxScrollBars.Both;
        source.Padding = new Padding(8);
        source.Controls.Add(yaml);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var operations = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        operations.Controls.AddRange(new Control[] { add, duplicate, move, delete });
        var persistence = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        persistence.Controls.AddRange(new Control[] { reload, save });
        footer.Controls.Add(operations, 0, 0);
        footer.Controls.Add(persistence, 1, 0);
        footer.Controls.Add(status, 0, 1);
        footer.SetColumnSpan(status, 2);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);

        files.SelectedIndexChanged += (s, e) => FileSelected();
        matches.SelectedIndexChanged += (s, e) => MatchSelected();
        tabs.Selecting += (s, e) =>
        {
            if (updating || e.TabPage == tabs.SelectedTab || !(dirty || adding)) return;
            if (!ConfirmDraft()) e.Cancel = true;
        };
        tabs.Selected += (s, e) =>
        {
            if (updating) return;
            if (tabs.SelectedTab == source) GoToMatch();
            RefreshCommands();
            ShowSelectionStatus();
        };
        label.TextChanged += (s, e) => MarkDraft();
        triggerMode.SelectedIndexChanged += (s, e) => { MarkDraft(); RefreshCommands(); };
        triggers.TextChanged += (s, e) => MarkDraft();
        terms.TextChanged += (s, e) => MarkDraft();
        body.TextChanged += (s, e) => MarkDraft();
        yaml.TextChanged += (s, e) => MarkDraft();
        variableEditor.DraftChanged += MarkDraft;
        formEditor.DraftChanged += MarkDraft;
        newFile.Click += (s, e) => CreateFile();
        add.Click += (s, e) => StartMatch();
        duplicate.Click += (s, e) => ChangeMatch("Duplicated match.", (file, index) => file.Duplicate(index, preferences), true);
        move.Click += (s, e) => MoveMatch();
        delete.Click += (s, e) => DeleteMatch();
        save.Click += (s, e) => SaveDraft();
        reload.Click += (s, e) => Reload();
        FormClosing += (s, e) => { if (!e.Cancel) e.Cancel = !ConfirmDraft(); };
        RefreshCommands();
    }

    static RichTextBox TextArea(string name)
    {
        return new RichTextBox { AccessibleName = name, Dock = DockStyle.Fill, DetectUrls = false,
            MaxLength = Int32.MaxValue };
    }

    static Label Heading(string text) { return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left }; }
    static Button Command(string text) { return new Button { Text = text, AutoSize = true }; }

    static void AddField(TableLayoutPanel layout, string text, Control control, int row)
    {
        layout.Controls.Add(Heading(text), 0, row);
        layout.Controls.Add(control, 1, row);
    }

    internal bool OpenTarget(MatchPhrase phrase)
    {
        string folder = Path.GetFullPath(session.DirectoryPath);
        bool newRoot = !String.Equals(root, folder, StringComparison.OrdinalIgnoreCase);
        if (document != null && !newRoot && phrase == null) return true;
        if (!ConfirmDraft()) return false;
        root = folder;
        return Try(() =>
        {
            var paths = FilePaths();
            string path = phrase == null ? paths.FirstOrDefault() : phrase.SourcePath;
            var next = path == null ? null : MatchDocument.Open(root, path);
            int index = next == null || phrase == null ? 0 : next.Phrases.FindIndex(item => item.ColorKey == phrase.ColorKey);
            ShowDocument(next, index, null, true);
            if (next != null && phrase != null && index < 0 && next.Issue == null)
                status.Text = "The selected match changed on disk. Choose it from the list.";
        });
    }

    internal void MatchFolderChanged()
    {
        root = Path.GetFullPath(session.DirectoryPath);
        ShowDocument(null, -1, guided, false);
        Try(() =>
        {
            var path = FilePaths().FirstOrDefault();
            var next = path == null ? null : MatchDocument.Open(root, path);
            ShowDocument(next, 0, null, true);
        });
    }

    string[] FilePaths()
    {
        return new Catalog().YamlFiles(root, includePrivate: true)
            .OrderBy(path => Path.GetFileName(path).Equals("base.yml", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(path => path, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    void ShowDocument(MatchDocument next, int index, TabPage startTab, bool refreshFiles)
    {
        updating = true;
        try
        {
            bool sameSelection = startTab == tabs.SelectedTab && document != null &&
                next != null && document.Path == next.Path && index == current;
            document = next;
            if (refreshFiles) FillFiles();
            matches.Items.Clear();
            if (next != null)
            {
                var counts = next.Phrases.ToLookup(phrase => phrase.Label, StringComparer.CurrentCultureIgnoreCase);
                matches.Items.AddRange(next.Phrases.Select(phrase => (object)(counts[phrase.Label].Count() > 1 ?
                    phrase.Label + " · line " + phrase.SourceLine : phrase.Label)).ToArray());
            }
            current = matches.Items.Count == 0 ? -1 : Math.Min(index, matches.Items.Count - 1);
            matches.SelectedIndex = current;
            yaml.Text = next == null ? "" : NormalizeLines(next.Text);
            initialYaml = NormalizeLines(yaml.Text);
            tabs.SelectedTab = startTab ?? (next != null && !next.CanChangeEntries ? source : guided);
            FillFields(current < 0 || !next.CanChangeEntries ? null : next.Yaml.FieldsAt(current));
            variableEditor.LoadScope(next == null ? null : next.Yaml, current, sameSelection && startTab == variables);
            formEditor.LoadScope(next == null || !next.CanChangeEntries ? null : next.Yaml,
                current, sameSelection && startTab == forms);
            adding = false;
            dirty = false;
        }
        finally { updating = false; }
        RefreshCommands();
        GoToMatch();
        ShowSelectionStatus();
    }

    void FillFiles()
    {
        files.Items.Clear();
        foreach (var path in FilePaths()) files.Items.Add(path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar));
        if (document == null) return;
        if (!files.Items.Contains(document.Relative)) files.Items.Add(document.Relative);
        files.SelectedItem = document.Relative;
    }

    void FillFields(MatchFields fields)
    {
        initialFields = fields;
        label.Text = fields == null ? "" : fields.Label;
        triggerMode.SelectedIndex = fields == null ? 0 : Array.IndexOf(TriggerModes, fields.TriggerMode);
        triggers.Text = fields == null ? "" : String.Join("\n", fields.Triggers);
        terms.Text = fields == null ? "" : String.Join("\n", fields.SearchTerms);
        body.Text = fields == null ? "" : NormalizeLines(fields.Replacement ?? "");
        initialTriggers = triggers.Text;
        initialTerms = terms.Text;
        initialBody = body.Text;
        body.ReadOnly = fields == null || fields.Replacement == null;
    }

    void FileSelected()
    {
        if (updating || files.SelectedItem == null) return;
        string selected = (string)files.SelectedItem;
        if (document != null && selected == document.Relative) return;
        if (ConfirmDraft() && Try(() =>
        {
            var next = MatchDocument.Open(root, Path.Combine(root, selected));
            ShowDocument(next, 0, tabs.SelectedTab == guided ? null : tabs.SelectedTab, true);
        })) return;
        updating = true;
        files.SelectedItem = document == null ? null : document.Relative;
        updating = false;
    }

    void MatchSelected()
    {
        if (updating || document == null) return;
        int selected = matches.SelectedIndex;
        if (selected == current && !adding) return;
        string key = selected < 0 ? null : document.Phrases[selected].ColorKey;
        if (!ConfirmDraft())
        {
            updating = true;
            matches.SelectedIndex = adding ? -1 : current;
            updating = false;
            return;
        }
        if (key != null)
        {
            int index = document.Phrases.FindIndex(phrase => phrase.ColorKey == key);
            selected = index < 0 ? Math.Min(selected, document.Phrases.Count - 1) : index;
        }
        current = selected;
        updating = true;
        matches.SelectedIndex = selected;
        FillFields(selected < 0 || !document.CanChangeEntries ? null : document.Yaml.FieldsAt(selected));
        variableEditor.LoadScope(document.Yaml, current, false);
        formEditor.LoadScope(document.CanChangeEntries ? document.Yaml : null, current, false);
        updating = false;
        GoToMatch();
        RefreshCommands();
        ShowSelectionStatus();
    }

    void ShowSelectionStatus()
    {
        if (document == null) status.Text = "Choose New file to start an Espanso library.";
        else if (document.Issue != null) status.Text = document.Issue;
        else if (!document.CanChangeEntries) status.Text = "This file can be edited in the YAML tab.";
        else if (tabs.SelectedTab == guided && current >= 0 && initialFields == null) status.Text = "Edit this match in the YAML tab.";
        else if (tabs.SelectedTab == guided && initialFields != null && initialFields.Replacement == null)
            status.Text = formEditor.HasEditableMatchForm ? "Edit this match’s form in the Forms tab." :
                "Edit this match’s replacement in the YAML tab.";
        else status.Text = "";
    }

    void CreateFile()
    {
        if (!ConfirmDraft()) return;
        if (!Directory.Exists(root))
        {
            status.Text = "Choose an existing match folder from the tray menu.";
            return;
        }
        string path = ChooseFileName();
        if (path == null) return;
        Try(() =>
        {
            ShowDocument(MatchDocument.New(root, path), 0, guided, true);
            StartMatch();
        });
    }

    string ChooseFileName()
    {
        using (var dialog = new SaveFileDialog { InitialDirectory = root, Title = "New Espanso match file",
            Filter = "YAML (*.yml;*.yaml)|*.yml;*.yaml", DefaultExt = "yml", AddExtension = true,
            OverwritePrompt = false, CheckPathExists = true })
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    void StartMatch()
    {
        if (document == null || !document.CanChangeEntries || !ConfirmDraft()) return;
        updating = true;
        try
        {
            matches.SelectedIndex = -1;
            tabs.SelectedTab = guided;
            FillFields(new MatchFields("", "", new string[0], new string[0], ""));
            adding = true;
        }
        finally { updating = false; }
        RefreshCommands();
        label.Focus();
        status.Text = "New match";
    }

    void DeleteMatch()
    {
        var match = SelectedMatch();
        if (match == null) return;
        if (MessageBox.Show(this, "Delete “" + match.Label + "” from " + document.Relative + "?", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        ChangeMatch("Deleted match.", (file, index) => file.Delete(index, preferences), false);
    }

    void ChangeMatch(string message, Func<MatchDocument, int, MatchDocument> change, bool selectLast)
    {
        var match = SelectedMatch();
        if (match == null) return;
        int index = match.SourceIndex;
        Try(() =>
        {
            var next = change(document, index);
            ShowDocument(next, selectLast ? next.Phrases.Count - 1 : index, guided, false);
            Saved(message);
        });
    }

    MatchPhrase SelectedMatch()
    {
        return document == null || current < 0 || adding || dirty || !document.CanChangeEntries ||
            tabs.SelectedTab != guided ? null : document.Phrases[current];
    }

    void MoveMatch()
    {
        var match = SelectedMatch();
        if (match == null) return;
        using (var dialog = new Form { Text = "Move match", StartPosition = FormStartPosition.CenterParent,
            Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(450, 106) })
        {
            var choices = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                AccessibleName = "Destination file" };
            foreach (var candidate in FilePaths().Where(file => !file.Equals(document.Path, StringComparison.OrdinalIgnoreCase)))
                choices.Items.Add(candidate.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar));
            if (choices.Items.Count > 0) choices.SelectedIndex = 0;
            var toFile = Command("Move");
            toFile.DialogResult = DialogResult.OK;
            toFile.Enabled = choices.Items.Count > 0;
            var toNew = Command("New file…");
            toNew.DialogResult = DialogResult.Retry;
            var cancel = Command("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            buttons.Controls.AddRange(new Control[] { toFile, toNew, cancel });
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 3 };
            panel.Controls.Add(Heading("Destination YAML file"), 0, 0);
            panel.Controls.Add(choices, 0, 1);
            panel.Controls.Add(buttons, 0, 2);
            dialog.Controls.Add(panel);
            dialog.AcceptButton = toFile;
            dialog.CancelButton = cancel;
            var choice = dialog.ShowDialog(this);
            if (choice != DialogResult.OK && choice != DialogResult.Retry) return;
            string path = choice == DialogResult.Retry ? ChooseFileName() : Path.Combine(root, (string)choices.SelectedItem);
            if (path == null) return;
            Try(() =>
            {
                var destination = choice == DialogResult.Retry ? MatchDocument.New(root, path) : MatchDocument.Open(root, path);
                var next = document.Move(match.SourceIndex, destination, preferences);
                ShowDocument(next, next.Phrases.Count - 1, guided, true);
                Saved("Moved match to " + next.Relative + ".");
            });
        }
    }

    void Reload()
    {
        if (!ConfirmDraft()) return;
        if (document == null || document.IsNew) { MatchFolderChanged(); return; }
        Try(() =>
        {
            var key = current < 0 ? null : document.Phrases[current].ColorKey;
            var next = MatchDocument.Open(root, document.Path);
            int index = key == null ? 0 : next.Phrases.FindIndex(match => match.ColorKey == key);
            ShowDocument(next, Math.Max(index, 0), tabs.SelectedTab == guided ? null : tabs.SelectedTab, true);
        });
    }

    void GoToMatch()
    {
        if (tabs.SelectedTab != source || current < 0 || current >= document.Phrases.Count || dirty) return;
        int line = document.Phrases[current].SourceLine - 1;
        int at = yaml.GetFirstCharIndexFromLine(line);
        if (at < 0) return;
        yaml.Select(at, 0);
        yaml.ScrollToCaret();
    }

    void MarkDraft()
    {
        if (updating || document == null) return;
        if (tabs.SelectedTab == source) dirty = NormalizeLines(yaml.Text) != initialYaml;
        else if (tabs.SelectedTab == variables) dirty = variableEditor.DraftText != document.Text;
        else if (tabs.SelectedTab == forms) dirty = formEditor.IsDirty(document.Text);
        else dirty = initialFields != null && (label.Text != initialFields.Label || triggerMode.SelectedIndex != Array.IndexOf(TriggerModes, initialFields.TriggerMode) ||
                triggers.Text != initialTriggers || terms.Text != initialTerms || body.Text != initialBody);
        RefreshCommands();
    }

    void RefreshCommands()
    {
        bool hasFile = document != null, form = initialFields != null;
        label.Enabled = triggerMode.Enabled = terms.Enabled = body.Enabled = form;
        triggers.Enabled = form && triggerMode.SelectedIndex > 0;
        yaml.Enabled = hasFile;
        add.Enabled = hasFile && document.CanChangeEntries;
        duplicate.Enabled = move.Enabled = delete.Enabled = SelectedMatch() != null;
        save.Enabled = hasFile && (dirty || adding || document.IsNew && tabs.SelectedTab == source);
        reload.Enabled = hasFile && !document.IsNew;
        Text = "Espanso Editor · " + TrayProgram.Name + (dirty || adding ? " *" : "");
    }

    internal bool ConfirmDraft()
    {
        if (!(dirty || adding)) return true;
        var result = dirty ? MessageBox.Show(this, "Save your edits to " + document.Relative +
            " before continuing?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question) : DialogResult.No;
        if (result == DialogResult.Cancel) return false;
        if (result == DialogResult.Yes) return SaveDraft();
        ShowDocument(document, current, tabs.SelectedTab, false);
        return true;
    }

    bool SaveDraft()
    {
        if (document == null || !save.Enabled) return true;
        return Try(() =>
        {
            var tab = tabs.SelectedTab;
            int index = current;
            MatchDocument next;
            if (tab == source)
            {
                var active = current < 0 ? null : document.Phrases[current].ColorKey;
                next = document.SaveYaml(RestoreLineEndings(document.Text, initialYaml, NormalizeLines(yaml.Text)), preferences);
                int found = next.Phrases.FindIndex(match => match.ColorKey == active);
                if (found >= 0) index = found;
            }
            else if (tab == variables) next = document.SaveYaml(variableEditor.DraftText, preferences);
            else if (tab == forms) next = document.SaveFormEdit(index, formEditor.DraftText(), preferences);
            else
            {
                string mode = TriggerModes[triggerMode.SelectedIndex];
                string[] aliases = mode.Length == 0 ? new string[0] :
                    triggers.Text == initialTriggers && mode == initialFields.TriggerMode ? initialFields.Triggers : ReadLines(triggers.Text);
                var fields = new MatchFields(label.Text, mode, aliases,
                    terms.Text == initialTerms ? initialFields.SearchTerms : ReadLines(terms.Text),
                    body.Text == initialBody ? initialFields.Replacement : NormalizeLines(body.Text));
                next = adding ? document.Add(fields, preferences) : document.Edit(current, fields, preferences);
                if (adding) index = next.Phrases.Count - 1;
            }
            ShowDocument(next, index, tab, true);
            Saved("Saved " + next.Relative + ".");
        });
    }

    static string[] ReadLines(string text)
    {
        return NormalizeLines(text).Split('\n').Where(line => line.Length != 0).ToArray();
    }

    static string NormalizeLines(string text)
    {
        return text.IndexOf('\r') < 0 ? text : text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    internal static string RestoreLineEndings(string original, string before, string after)
    {
        if (before == after) return original;
        int start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        int beforeEnd = before.Length, afterEnd = after.Length;
        while (beforeEnd > start && afterEnd > start && before[beforeEnd - 1] == after[afterEnd - 1])
        {
            beforeEnd--;
            afterEnd--;
        }
        int startOffset = OriginalOffset(original, start), endOffset = OriginalOffset(original, beforeEnd);
        // Keep the original line breaks outside the edited region and use its first newline for new lines.
        int newline = original.IndexOfAny(new[] { '\r', '\n' });
        string ending = newline < 0 ? Environment.NewLine :
            original[newline] == '\n' ? "\n" : newline + 1 < original.Length && original[newline + 1] == '\n' ? "\r\n" : "\r";
        return original.Substring(0, startOffset) + after.Substring(start, afterEnd - start).Replace("\n", ending) + original.Substring(endOffset);
    }

    static int OriginalOffset(string text, int length)
    {
        int i = 0;
        for (int count = 0; count < length && i < text.Length; count++, i++)
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
        return i;
    }

    void Saved(string message)
    {
        status.Text = message;
        session.ScheduleReload();
    }

    bool Try(Action action)
    {
        try { action(); return true; }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException ||
                error is ArgumentException || error is YamlDotNet.Core.YamlException || error is Win32Exception)) throw;
            status.Text = error.Message;
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S)) { SaveDraft(); return true; }
        if (keyData == Keys.F5) { Reload(); return true; }
        if (keyData == (Keys.Control | Keys.N) && add.Enabled) { StartMatch(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
