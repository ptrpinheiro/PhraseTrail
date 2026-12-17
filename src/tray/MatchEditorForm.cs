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
    readonly Func<string, DialogResult> askToSave;
    readonly Func<string, bool> allowDuplicates;
    readonly YamlHighlighter highlighter;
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
    MatchDocument baseline, document;
    Dictionary<string, string> draftKeys;
    MatchFields initialFields;
    string root, initialYaml, initialBody, initialTriggers, initialTerms;
    int current = -1;
    bool updating, adding, dirty, tabDirty, clipboardDraft;

    internal MatchEditorForm(CatalogSession session, TrayPreferences preferences, Func<string, DialogResult> askToSave = null,
        Func<string, bool> allowDuplicates = null)
    {
        this.session = session;
        this.preferences = preferences;
        this.allowDuplicates = allowDuplicates ?? (warning => MessageBox.Show(this, warning, "Duplicate triggers",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        this.askToSave = askToSave ?? (file => MessageBox.Show(this, "Save your edits to " + file +
            " before continuing?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question));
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
        var top = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(Heading("&Match file"), 0, 0);
        top.Controls.Add(files, 1, 0);
        top.Controls.Add(newFile, 2, 0);
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var backups = Command("Backups…");
        backups.Click += (s, e) => Try(() =>
        {
            string path = document == null ? MatchBackups.Root : MatchBackups.Folder(document.Path);
            if (!Directory.Exists(path)) path = MatchBackups.Root;
            if (!Directory.Exists(path)) { status.Text = "No backups yet. Saving an existing file creates a backup."; return; }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        });
        top.Controls.Add(backups, 3, 0);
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
        highlighter = new YamlHighlighter(yaml);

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
        // The departing page still owns its controls here. Merge into memory before switching views.
        tabs.Deselecting += (s, e) =>
        {
            if (updating || document == null) return;
            if (adding && !tabDirty) ShowDocument(baseline, current, guided, false);
            else if (tabDirty && !Try(StageCurrent, false)) e.Cancel = true;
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
        duplicate.Click += (s, e) => ChangeMatch("Duplicated match.", (file, index) =>
        {
            var next = file.StageDuplicate(index);
            return CheckTriggers(next) ? file.SaveStaged(next, preferences) : null;
        }, true);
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

    internal bool OpenClipboardDraft(string path, string text)
    {
        if (String.IsNullOrWhiteSpace(text) || !ConfirmDraft()) return false;
        string folder = Path.GetFullPath(session.DirectoryPath);
        return Try(() =>
        {
            var next = File.Exists(path) ? MatchDocument.Open(folder, path) : MatchDocument.New(folder, path);
            if (!next.CanChangeEntries)
                throw new InvalidOperationException("Choose a YAML file that supports adding matches.");
            root = folder;
            ShowDocument(next, 0, guided, true);
            StartMatch();
            clipboardDraft = true;
            body.Text = NormalizeLines(text);
            status.Text = "Clipboard draft. Enter a label and save to add this phrase to " + next.Relative + ".";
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

    void ShowDocument(MatchDocument next, int index, TabPage startTab, bool refreshFiles, bool staged = false)
    {
        updating = true;
        try
        {
            bool sameSelection = startTab == tabs.SelectedTab && document != null &&
                next != null && document.Path == next.Path && index == current;
            document = next;
            if (!staged) { baseline = next; draftKeys = null; }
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
            string content = next == null ? "" : NormalizeLines(next.Text);
            if (NormalizeLines(yaml.Text) != content) yaml.Text = content;
            initialYaml = NormalizeLines(yaml.Text);
            var page = startTab ?? (next != null && !next.CanChangeEntries ? source : guided);
            if (tabs.SelectedTab != page) tabs.SelectedTab = page;
            FillFields(current < 0 || !next.CanChangeEntries ? null : next.Yaml.FieldsAt(current));
            variableEditor.LoadScope(next == null ? null : next.Yaml, current, sameSelection && startTab == variables);
            formEditor.LoadScope(next == null || !next.CanChangeEntries ? null : next.Yaml,
                current, sameSelection && startTab == forms);
            adding = clipboardDraft = false;
            tabDirty = false;
            dirty = staged && next.Text != baseline.Text;
        }
        finally { updating = false; }
        RefreshCommands();
        if (!staged)
        {
            if (tabs.SelectedTab == source) highlighter.Highlight();
            GoToMatch();
        }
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
        else status.Text = dirty ? "Unsaved edits are shared across all tabs." : "";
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
            if (next == null) return;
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
        if (tabs.SelectedTab != source || current < 0 || current >= document.Phrases.Count || tabDirty) return;
        int line = document.Phrases[current].SourceLine - 1;
        int at = yaml.GetFirstCharIndexFromLine(line);
        if (at < 0) return;
        yaml.Select(at, 0);
        yaml.ScrollToCaret();
    }

    void MarkDraft()
    {
        if (updating || document == null) return;
        if (tabs.SelectedTab == source) tabDirty = NormalizeLines(yaml.Text) != initialYaml;
        else if (tabs.SelectedTab == variables) tabDirty = variableEditor.DraftText != document.Text;
        else if (tabs.SelectedTab == forms) tabDirty = formEditor.IsDirty(document.Text);
        else tabDirty = initialFields != null && (label.Text != initialFields.Label || triggerMode.SelectedIndex != Array.IndexOf(TriggerModes, initialFields.TriggerMode) ||
                triggers.Text != initialTriggers || terms.Text != initialTerms || body.Text != initialBody);
        dirty = tabDirty || document.Text != baseline.Text;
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
        save.Enabled = hasFile && (dirty || adding || baseline.IsNew && tabs.SelectedTab == source);
        reload.Enabled = hasFile && !baseline.IsNew;
        Text = "Espanso Editor · " + TrayProgram.Name + (dirty || adding ? " *" : "");
    }

    internal bool ConfirmDraft()
    {
        if (!(dirty || adding)) return true;
        var result = dirty ? askToSave(document.Relative) : DialogResult.No;
        if (result == DialogResult.Cancel) return false;
        if (result == DialogResult.Yes) return SaveDraft();
        ShowDocument(baseline, current, tabs.SelectedTab, false);
        return true;
    }

    void StageCurrent()
    {
        var tab = tabs.SelectedTab;
        int index = current;
        MatchDocument next;
        if (tab == source)
        {
            next = document.Updated(RestoreLineEndings(document.Text, initialYaml, NormalizeLines(yaml.Text)));
        }
        else if (tab == variables) next = document.Updated(variableEditor.DraftText);
        else if (tab == forms) next = document.StageFormEdit(index, formEditor.DraftText());
        else
        {
            string mode = TriggerModes[triggerMode.SelectedIndex];
            string[] aliases = mode.Length == 0 ? new string[0] :
                triggers.Text == initialTriggers && mode == initialFields.TriggerMode ? initialFields.Triggers : ReadLines(triggers.Text);
            var fields = new MatchFields(label.Text, mode, aliases,
                terms.Text == initialTerms ? initialFields.SearchTerms : ReadLines(terms.Text),
                body.Text == initialBody ? initialFields.Replacement : NormalizeLines(body.Text),
                clipboardDraft && body.Text.Contains("{{"));
            next = adding ? document.StageAdd(fields) : document.StageEdit(current, fields);
            if (adding) index = next.Phrases.Count - 1;
        }

        // Compose each page's identity changes so a guided rename followed by a YAML reorder
        // still transfers the original pins and colors exactly once, at save time.
        var keys = document.MapEntries(next, tab == source);
        if (tab == source && current >= 0)
        {
            string active;
            if (keys.TryGetValue(document.Phrases[current].ColorKey, out active) && active != null)
                index = next.Phrases.FindIndex(p => p.ColorKey == active);
        }
        if (next.Text == baseline.Text && !baseline.IsNew)
        {
            next = baseline;
            draftKeys = null;
        }
        else draftKeys = draftKeys == null ? keys : draftKeys.ToDictionary(pair => pair.Key,
            pair => pair.Value == null ? null : keys[pair.Value], StringComparer.Ordinal);
        ShowDocument(next, index, tab, false, true);
    }

    bool CheckTriggers(MatchDocument next)
    {
        string warning = baseline.TriggerWarning(next);
        return warning == null || allowDuplicates(warning);
    }

    bool SaveDraft()
    {
        if (document == null || !save.Enabled) return true;
        bool saved = false;
        return Try(() =>
        {
            if (tabDirty || adding || document.IsNew) StageCurrent();
            if (!CheckTriggers(document)) return;
            var next = baseline.SaveStaged(document, preferences, draftKeys);
            ShowDocument(next, current, tabs.SelectedTab, true);
            Saved("Saved " + next.Relative + ".");
            saved = true;
        }) && saved;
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

    bool Try(Action action, bool showDialog = true)
    {
        try { action(); return true; }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException ||
                error is ArgumentException || error is YamlDotNet.Core.YamlException || error is Win32Exception)) throw;
            status.Text = error.Message;
            if (showDialog) MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
