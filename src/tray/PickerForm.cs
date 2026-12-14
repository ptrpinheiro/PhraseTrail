using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class PickerForm : Form
{
    const string RowDragFormat = "PhraseTrail.Row";

    readonly TextBox search = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Search phrases" };
    readonly ListView results = new ListView { Dock = DockStyle.Fill, View = View.Details,
        FullRowSelect = true, MultiSelect = false, HideSelection = false, VirtualMode = true, AllowDrop = true, ShowItemToolTips = true,
        AccessibleName = "Folders and phrases" };
    readonly LinkLabel location = new LinkLabel { Dock = DockStyle.Fill, AutoSize = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label previewTitle = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox preview = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        BackColor = SystemColors.Window, ScrollBars = ScrollBars.Vertical, AccessibleName = "Phrase preview" };
    readonly Label status = new Label { AutoSize = true, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button paste = new Button { Text = "&Paste", AutoSize = true };
    readonly Button copy = new Button { Text = "&Copy", AutoSize = true };
    readonly Button edit = new Button { Text = "&Edit text…", AutoSize = true };
    readonly Button editMatchButton = new Button { Text = "Espanso en&try…", AutoSize = true };
    readonly Button library = new Button { Text = "&Library", AutoSize = true };
    readonly Button pinned = new Button { Text = "P&inned", AutoSize = true };
    readonly Button pin = new Button { Text = "Pi&n", AutoSize = true };
    readonly Button back = new Button { Text = "&Back", AutoSize = true };
    readonly Button up = new Button { Text = "&Up", AutoSize = true };
    readonly Button clear = new Button { Text = "Clear", AutoSize = true };
    readonly Button choose = new Button { Text = "Match &folder…", AutoSize = true };
    readonly Button reload = new Button { Text = "&Reload", AutoSize = true };
    readonly Button issues = new Button { Text = "View &issues", AutoSize = true, Visible = false };
    readonly ContextMenuStrip itemMenu = new ContextMenuStrip();
    readonly ToolTip tips = new ToolTip();
    readonly CatalogSession session;
    readonly TrayPreferences preferences;
    readonly PhraseActions actions;
    readonly Timer searchDelay = new Timer { Interval = 50 };
    sealed class ViewState
    {
        internal string FolderPath, Query, SelectedKey, TopKey;
        internal bool Pinned;
    }

    readonly List<ViewState> history = new List<ViewState>();
    string historyLibrary;
    string renameSelection, renamedScopePath;
    CatalogFolder breadcrumbFolder;
    bool breadcrumbPinned;
    Catalog catalog;
    CatalogFolder scope;
    List<PickerRow> rows = new List<PickerRow>();
    List<PickerRow> dragRows;
    int dragIndex;
    HashSet<string> pinKeys = new HashSet<string>(StringComparer.Ordinal);
    readonly Button moveUp = new Button { Text = "Move up", AutoSize = true };
    readonly Button separator = new Button { Text = "Add separator", AutoSize = true };
    readonly Button moveDown = new Button { Text = "Move down", AutoSize = true };
    readonly Label moveHint = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
    int phraseCount, folderCount, filterRevision, settingsRevision;
    PasteTarget target;
    bool showingPinned, searching, updatingRows, filtering, applying;

    internal PickerForm(CatalogSession session, PhraseColors colors, TrayPreferences preferences, PhraseActions phraseActions, Action chooseFolder,
        Action<MatchPhrase, int> editText, Action<MatchPhrase> editMatch = null)
    {
        this.session = session;
        this.preferences = preferences;
        actions = phraseActions;
        Text = TrayProgram.Name;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(560, 390);
        ClientSize = new Size(820, 475);
        StartPosition = FormStartPosition.CenterScreen;
        Font = SystemFonts.MessageBoxFont;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12),
            ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5 };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchRow.Controls.Add(new Label { Text = "&Search phrases", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        searchRow.Controls.Add(search, 1, 0);
        searchRow.Controls.Add(clear, 2, 0);
        searchRow.Controls.Add(reload, 3, 0);
        searchRow.Controls.Add(choose, 4, 0);
        layout.Controls.Add(searchRow, 0, 0);

        var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5 };
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navigation.Controls.Add(library, 0, 0);
        navigation.Controls.Add(pinned, 1, 0);
        navigation.Controls.Add(up, 2, 0);
        navigation.Controls.Add(back, 3, 0);
        navigation.Controls.Add(location, 0, 1);
        navigation.SetColumnSpan(location, 5);
        location.LinkClicked += async (sender, e) => await Navigate((CatalogFolder)e.Link.LinkData);
        back.Click += async (sender, e) => await GoBack();
        layout.Controls.Add(navigation, 0, 1);

        var browser = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(790, 365), SplitterDistance = 400,
            Panel1MinSize = 160, Panel2MinSize = 200 };
        var previewPane = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        previewPane.RowStyles.Add(new RowStyle(SizeType.Absolute, Font.Height + 9));
        previewPane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        previewPane.Controls.Add(previewTitle, 0, 0);
        previewPane.Controls.Add(preview, 0, 1);
        results.Columns.Add("Name", 375);
        results.Columns.Add("Folder", 0);
        results.SmallImageList = colors.Images;
        results.RetrieveVirtualItem += (s, e) =>
        {
            var row = RowAt(e.ItemIndex);
            if (row == null) { e.Item = new ListViewItem(new[] { "", "" }); return; }
            if (row.IsSeparator)
            {
                e.Item = new ListViewItem(new[] { "────────────────────────", "" }) { ForeColor = SystemColors.GrayText };
                return;
            }
            string star = !showingPinned && pinKeys.Contains(row.Key) ? "★  " : "";
            if (row.Folder != null)
            {
                string parent = showingPinned ? DisplayPath(row.Folder.Parent, true) : "";
                e.Item = new ListViewItem(new[] { "›  " + star + preferences.FolderName(row.Folder), parent }, colors.IndexFor(row.Folder)) {
                    ToolTipText = DisplayPath(row.Folder)
                };
                return;
            }

            var phrase = row.Phrase;
            string folder = searching || showingPinned ? DisplayPath(phrase.Category, true) : "";
            e.Item = new ListViewItem(new[] { star + phrase.Label, folder }, colors.IndexFor(phrase)) {
                ToolTipText = DisplayPath(phrase.Category),
                ForeColor = phrase.Unavailable == null ? SystemColors.WindowText : SystemColors.GrayText
            };
        };
        results.Resize += (s, e) => ResizeColumns();
        browser.Panel1.Controls.Add(results);
        browser.Panel2.Controls.Add(previewPane);
        layout.Controls.Add(browser, 0, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false };
        buttons.Controls.Add(paste);
        buttons.Controls.Add(copy);
        editMatchButton.Visible = editMatch != null;
        buttons.Controls.Add(editMatchButton);
        buttons.Controls.Add(edit);
        buttons.Controls.Add(pin);
        buttons.Controls.Add(issues);
        var organize = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4 };
        organize.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        organize.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        organize.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        organize.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        organize.Controls.Add(moveUp, 0, 0);
        organize.Controls.Add(moveDown, 1, 0);
        organize.Controls.Add(separator, 2, 0);
        organize.Controls.Add(moveHint, 3, 0);
        separator.Click += (s, e) => ChangeSeparator();
        layout.Controls.Add(organize, 0, 3);
        layout.Controls.Add(buttons, 0, 4);
        layout.Controls.Add(status, 0, 5);
        moveUp.Click += (s, e) => MoveRow(SelectedIndex, SelectedIndex - 1);
        moveDown.Click += (s, e) => MoveRow(SelectedIndex, SelectedIndex + 1);
        Controls.Add(layout);

        search.TextChanged += (s, e) => QueueFilter();
        searchDelay.Tick += async (s, e) => await Filter();
        clear.Click += (s, e) => { search.Clear(); search.Focus(); };
        library.Click += async (s, e) => await Navigate(catalog.Root);
        pinned.Click += async (s, e) =>
        {
            RememberView();
            showingPinned = true;
            search.Clear();
            await Filter("");
            results.Focus();
        };
        up.Click += async (s, e) => await GoUp();
        pin.Click += async (s, e) => await TogglePin();
        ConfigureItemMenu();
        results.SelectedIndexChanged += (s, e) => { if (!updatingRows) UpdateSelection(); };
        results.MouseDown += (s, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = results.HitTest(e.Location).Item;
            results.SelectedIndices.Clear();
            if (hit != null)
            {
                results.SelectedIndices.Add(hit.Index);
                hit.Focused = true;
            }
        };
        results.MouseDoubleClick += async (s, e) =>
        {
            var row = RowAt(e.Location);
            if (e.Button != MouseButtons.Left || filtering || applying || row == null || row != Selected) return;
            if (row.Folder != null) await Navigate(row.Folder);
            else await UsePhrase(true);
        };
        results.ItemDrag += (s, e) =>
        {
            if (!CanReorder || e.Button != MouseButtons.Left) return;
            dragIndex = ((ListViewItem)e.Item).Index;
            if (RowAt(dragIndex) == null) return;
            dragRows = rows;
            try { results.DoDragDrop(new DataObject(RowDragFormat, new byte[] { 1 }), DragDropEffects.Move); }
            finally { dragRows = null; }
        };
        results.DragEnter += OnRowsDragOver;
        results.DragOver += OnRowsDragOver;
        results.DragLeave += (s, e) => { if (dragRows == rows) UpdateSelection(); };
        results.DragDrop += (s, e) =>
        {
            int targetIndex = DropIndex(e);
            UpdateSelection();
            MoveRow(dragIndex, targetIndex);
        };
        paste.Click += async (s, e) => await UsePhrase(true);
        copy.Click += async (s, e) => await UsePhrase(false);
        edit.Click += (s, e) =>
        {
            var phrase = SelectedPhrase;
            if (phrase != null) editText(phrase, 0);
        };
        preview.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left && edit.Enabled && preview.ClientRectangle.Contains(e.Location))
                editText(SelectedPhrase, PhraseTextForm.CaretFromPreview(preview, e.Location));
        };
        editMatchButton.Click += (s, e) =>
        {
            var phrase = SelectedPhrase;
            if (phrase != null && editMatch != null) editMatch(phrase);
        };
        tips.SetToolTip(editMatchButton, "Edit this entry in the Espanso Editor");
        reload.Click += (s, e) => session.Reload();
        choose.Click += (s, e) => chooseFolder();
        issues.Click += (s, e) => MessageBox.Show(this, String.Join(Environment.NewLine, session.Current.Issues.Take(12)) +
            (session.Current.Issues.Count > 12 ? Environment.NewLine + "…" : ""), "Match folder issues", MessageBoxButtons.OK, MessageBoxIcon.Information);
        tips.SetToolTip(paste, "Paste at the previous cursor (Enter)");
        tips.SetToolTip(copy, "Copy to the clipboard (Ctrl+Enter)");
        tips.SetToolTip(up, "Go to the parent folder (Alt+Up)");
        tips.SetToolTip(back, "Return to the previous view (Alt+Left)");
        session.Changed += RefreshPreferences;
        UpdateSelection();
    }

    internal void RefreshColors()
    {
        results.Invalidate();
    }

    void ConfigureItemMenu()
    {
        var pinItem = new ToolStripMenuItem();
        var containing = new ToolStripMenuItem("Open containing folder", null, async (s, e) => await GoToPhrase(SelectedPhrase));
        var searchFolder = new ToolStripMenuItem("Search this folder", null, async (s, e) =>
        {
            var row = Selected;
            if (row != null && row.Folder != null) await SearchFolder(row.Folder);
        });
        var pasteItem = new ToolStripMenuItem("Paste at cursor", null, async (s, e) => await UsePhrase(true));
        var copyItem = new ToolStripMenuItem("Copy to clipboard", null, async (s, e) => await UsePhrase(false));
        var editItem = new ToolStripMenuItem("Edit text…", null, (s, e) => edit.PerformClick());
        var editMatchItem = new ToolStripMenuItem("Espanso entry…", null, (s, e) => editMatchButton.PerformClick());
        var rename = new ToolStripMenuItem("Rename…", null, async (s, e) => await RenameSelected()) { ShortcutKeyDisplayString = "F2" };
        var explorer = new ToolStripMenuItem("Open in File Explorer", null, (s, e) => OpenInExplorer());
        var phraseSeparator = new ToolStripSeparator();
        var move = new ToolStripMenuItem("Move");
        var first = new ToolStripMenuItem("Move to top", null, (s, e) => MoveRow(SelectedIndex, 0));
        var earlier = new ToolStripMenuItem("Move up", null, (s, e) => MoveRow(SelectedIndex, SelectedIndex - 1)) {
            ShortcutKeyDisplayString = "Ctrl+↑"
        };
        var later = new ToolStripMenuItem("Move down", null, (s, e) => MoveRow(SelectedIndex, SelectedIndex + 1)) {
            ShortcutKeyDisplayString = "Ctrl+↓"
        };
        var last = new ToolStripMenuItem("Move to bottom", null, (s, e) => MoveRow(SelectedIndex, rows.Count - 1));
        var separatorItem = new ToolStripMenuItem("Add separator below", null, (s, e) => ChangeSeparator());
        pinItem.Click += async (s, e) => await TogglePin();
        move.DropDownItems.AddRange(new ToolStripItem[] { first, earlier, later, last });
        itemMenu.Items.AddRange(new ToolStripItem[] { searchFolder, pasteItem, copyItem, editItem, editMatchItem, phraseSeparator,
            pinItem, containing, rename, explorer, separatorItem, move });
        itemMenu.Opening += (s, e) =>
        {
            var row = Selected;
            if (row == null || filtering || applying) { e.Cancel = true; return; }
            searchFolder.Visible = row.Folder != null;
            pasteItem.Visible = copyItem.Visible = editItem.Visible = phraseSeparator.Visible = row.Phrase != null;
            editMatchItem.Visible = row.Phrase != null && editMatchButton.Visible;
            pasteItem.Enabled = paste.Enabled;
            copyItem.Enabled = copy.Enabled;
            editItem.Enabled = edit.Enabled;
            editMatchItem.Enabled = editMatchButton.Enabled;
            move.Enabled = CanReorder;
            containing.Visible = row.Phrase != null;
            pinItem.Visible = !row.IsSeparator;
            rename.Visible = explorer.Visible = !row.IsSeparator;
            rename.Enabled = !session.Loading && (row.Folder != null || row.Phrase != null && row.Phrase.RenameSource != null);
            separatorItem.Enabled = !searching;
            separatorItem.Text = row.IsSeparator ? "Remove separator" : "Add separator below";
            pinItem.Text = pinKeys.Contains(row.Key) ? "Unpin" : "Pin";
            first.Enabled = earlier.Enabled = CanReorder && SelectedIndex > 0;
            last.Enabled = later.Enabled = CanReorder && SelectedIndex < rows.Count - 1;
        };
        results.ContextMenuStrip = itemMenu;
    }

    void OpenInExplorer()
    {
        var row = Selected;
        if (row == null || row.IsSeparator || filtering || applying) return;
        try { LibraryLocations.ExplorerLocation(session.DirectoryPath, catalog, row).OpenInExplorer(); }
        catch (IOException error) { status.Text = error.Message; }
        catch (Win32Exception error) { status.Text = "Could not open File Explorer. " + error.Message; }
    }

    async Task RenameSelected()
    {
        var row = Selected;
        if (row == null || row.IsSeparator || filtering || applying || session.Loading) return;
        if (row.Phrase != null && row.Phrase.RenameSource == null)
        {
            status.Text = "Rename this phrase in its source YAML.";
            return;
        }
        var snapshot = catalog;
        string root = session.DirectoryPath;
        var source = row.Folder == null ? null : LibraryLocations.BackingEntry(root, snapshot, row.Folder);
        string kind = row.Phrase != null ? "phrase" : source != null && source.IsFile ? "YAML file" : "folder";
        string currentName = row.Folder == null || source != null ? row.Name : preferences.FolderName(row.Folder);
        bool displayNameChanged = false;
        applying = true;
        SetActions();
        try
        {
            using (var dialog = new RenameEntryForm(kind, currentName, name =>
            {
                if (session.Current != snapshot || session.Loading)
                    throw new InvalidOperationException("The library changed. Close this dialog and try again.");
                if (row.Phrase != null)
                {
                    renameSelection = row.Phrase.RenameSource.Rename(name, preferences);
                    var phraseKeys = new Dictionary<string, string> { { row.Key, renameSelection } };
                    foreach (var view in history) RemapViewKeys(view, phraseKeys);
                    return;
                }
                if (row.Folder.Parent.Children.Values.Any(sibling => sibling != row.Folder &&
                    (StringComparer.CurrentCultureIgnoreCase.Equals(preferences.FolderName(sibling), name) ||
                    source != null && StringComparer.CurrentCultureIgnoreCase.Equals(sibling.Name, name))))
                    throw new InvalidOperationException("A folder with that name already exists here.");
                if (source == null)
                {
                    preferences.SetFolderName(row.Folder, name);
                    displayNameChanged = true;
                    return;
                }

                var remap = LibraryLocations.Rename(root, snapshot, row.Folder, source, name, preferences);
                renameSelection = remap[row.Key];
                string newPath = Path.Combine(row.Folder.Parent.Path, name);
                string oldPath = row.Folder.Path;
                renamedScopePath = RelocatePath(scope.Path, oldPath, newPath);
                foreach (var view in history)
                {
                    view.FolderPath = RelocatePath(view.FolderPath, oldPath, newPath);
                    RemapViewKeys(view, remap);
                }
            }))
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

            if (displayNameChanged)
            {
                breadcrumbFolder = null;
                await Filter(row.Key);
            }
            else if (renameSelection != null) session.Reload();
        }
        finally
        {
            applying = false;
            SetActions();
        }
    }

    static void RemapViewKeys(ViewState view, Dictionary<string, string> remap)
    {
        string key;
        if (remap.TryGetValue(view.SelectedKey, out key)) view.SelectedKey = key;
        if (remap.TryGetValue(view.TopKey, out key)) view.TopKey = key;
    }

    static string RelocatePath(string path, string oldPath, string newPath)
    {
        return LibraryLocations.AtOrBelow(path, oldPath) ? newPath + path.Substring(oldPath.Length) : path;
    }

    bool CanReorder { get { return !filtering && !searching && !applying && rows.Count > 1; } }
    string OrderScope { get { return showingPinned ? TrayPreferences.PinnedScope : scope.ColorKey ?? catalog.LibraryKey; } }

    int DropIndex(DragEventArgs args)
    {
        if (!CanReorder || dragRows != rows || !args.Data.GetDataPresent(RowDragFormat)) return -1;
        var hit = results.HitTest(results.PointToClient(new Point(args.X, args.Y))).Item;
        return hit == null || hit.Index == dragIndex ? -1 : hit.Index;
    }

    void OnRowsDragOver(object sender, DragEventArgs args)
    {
        int index = DropIndex(args);
        args.Effect = index < 0 ? DragDropEffects.None : DragDropEffects.Move;
        if (index >= 0) status.Text = String.Format("Move to position {0}", index + 1);
        else if (dragRows == rows) UpdateSelection();
    }

    void MoveRow(int from, int to)
    {
        if (!CanReorder || from == to || RowAt(from) == null || RowAt(to) == null) return;
        var next = new List<PickerRow>(rows);
        var moved = next[from];
        next.RemoveAt(from);
        next.Insert(to, moved);
        ApplyOrder(next, moved.Key);
    }

    void ChangeSeparator()
    {
        var row = Selected;
        if (row == null || filtering || searching || applying) return;
        var next = new List<PickerRow>(rows);
        int index = SelectedIndex;
        if (row.IsSeparator)
        {
            next.RemoveAt(index);
            ApplyOrder(next, next.Count == 0 ? null : next[Math.Min(index, next.Count - 1)].Key, row.Key);
        }
        else
        {
            var divider = PickerRow.NewSeparator(catalog.LibraryKey);
            next.Insert(index + 1, divider);
            ApplyOrder(next, divider.Key);
        }
    }

    void ApplyOrder(List<PickerRow> next, string selectedKey, string removedKey = null)
    {
        if (!SaveSettings(() => PickerRow.SaveOrder(preferences, OrderScope, next, removedKey))) return;
        ShowRows(next, selectedKey);
        UpdateSelection();
        results.Focus();
    }

    async Task TogglePin()
    {
        var row = Selected;
        if (row == null || row.IsSeparator || filtering || applying) return;
        string key = row.Key;
        if (!SaveSettings(() => preferences.TogglePin(key))) return;
        await Filter(key);
        results.Focus();
    }

    bool SaveSettings(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (IOException) { status.Text = "Could not save picker settings. Try again."; }
        catch (UnauthorizedAccessException) { status.Text = "Could not write to the picker settings."; }
        return false;
    }

    internal void OpenFor(PasteTarget destination)
    {
        if (applying || actions.Busy) return;
        if (!Visible || destination != null) target = destination;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        search.Focus();
        search.SelectAll();
        RefreshPreferences();
    }

    void QueueFilter()
    {
        filterRevision++;
        filtering = true;
        searchDelay.Stop();
        searchDelay.Start();
        SetActions();
    }

    internal async void RefreshPreferences()
    {
        if (!Visible) return;
        if (catalog != session.Current)
        {
            bool sameLibrary = String.Equals(historyLibrary, session.DirectoryPath, StringComparison.OrdinalIgnoreCase);
            if (!sameLibrary) history.Clear();
            historyLibrary = session.DirectoryPath;
            string path = sameLibrary && scope != null ? renamedScopePath ?? scope.Path : "";
            string selectedKey = sameLibrary ? renameSelection : null;
            renamedScopePath = renameSelection = null;
            catalog = session.Current;
            scope = ResolveFolder(path);
            issues.Visible = catalog.Issues.Count != 0;
            tips.SetToolTip(status, session.DirectoryPath);
            await Filter(selectedKey);
        }
        else if (filtering || settingsRevision != preferences.Revision) await Filter();
        else UpdateSelection();
    }

    string DisplayPath(CatalogFolder folder, bool shortPath = false)
    {
        var names = new Stack<string>();
        bool renamed = false;
        for (var parent = folder; parent.Parent != null; parent = parent.Parent)
        {
            string name = preferences.FolderName(parent);
            renamed |= name != parent.Name;
            names.Push(name);
        }
        if (shortPath && !renamed) return folder.ShortPath;
        return names.Count == 0 ? "Library" : String.Join(" › ", names);
    }

    CatalogFolder ResolveFolder(string path)
    {
        var folder = catalog.Root;
        foreach (string segment in path.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            CatalogFolder child;
            if (!folder.Children.TryGetValue(segment, out child)) break;
            folder = child;
        }
        return folder;
    }

    void RememberView()
    {
        if (scope == null) return;
        var top = results.VirtualListSize > 0 ? results.TopItem : null;
        if (history.Count == 100) history.RemoveAt(0);
        history.Add(new ViewState { FolderPath = scope.Path, Query = search.Text, Pinned = showingPinned,
            SelectedKey = Selected == null ? "" : Selected.Key, TopKey = top == null ? "" : rows[top.Index].Key });
    }

    async Task GoBack()
    {
        if (applying || history.Count == 0) return;
        var previous = history[history.Count - 1];
        history.RemoveAt(history.Count - 1);
        scope = ResolveFolder(previous.FolderPath);
        showingPinned = previous.Pinned;
        search.Text = previous.Query;
        int revision = filterRevision + 1;
        await Filter(previous.SelectedKey);
        if (revision != filterRevision || filtering || IsDisposed || !Visible) return;
        int top = rows.FindIndex(row => row.Key == previous.TopKey);
        if (top >= 0) results.TopItem = results.Items[top];
        results.Focus();
    }

    internal async void OpenFolderSearch(CatalogFolder requested, PasteTarget destination)
    {
        OpenFor(destination);
        CatalogFolder folder;
        if (applying || catalog == null) return;
        if (!catalog.FoldersByKey.TryGetValue(requested.ColorKey, out folder))
        {
            status.Text = "This folder is no longer in the library.";
            return;
        }
        await SearchFolder(folder);
    }

    async Task SearchFolder(CatalogFolder folder)
    {
        await Navigate(folder);
        search.Focus();
    }

    void UpdateBreadcrumbs()
    {
        if (breadcrumbFolder == scope && breadcrumbPinned == showingPinned && location.Text.Length > 0) return;
        breadcrumbFolder = scope;
        breadcrumbPinned = showingPinned;
        location.Links.Clear();
        if (showingPinned || scope == null) { location.Text = showingPinned ? "Pinned" : "Library"; location.Links.Clear(); return; }
        var trail = new Stack<CatalogFolder>();
        for (var folder = scope; folder != null; folder = folder.Parent) trail.Push(folder);
        var names = trail.Select(folder => folder.Parent == null ? "Library" : preferences.FolderName(folder)).ToArray();
        location.Text = String.Join(" › ", names);
        location.Links.Clear();
        int start = 0, index = 0;
        foreach (var folder in trail)
        {
            int length = new System.Globalization.StringInfo(names[index++]).LengthInTextElements;
            if (folder != scope) location.Links.Add(start, length, folder);
            start += length + 3;
        }
    }

    internal async void OpenContainingFolder(MatchPhrase phrase, PasteTarget destination)
    {
        OpenFor(destination);
        await GoToPhrase(phrase);
    }

    async Task GoToPhrase(MatchPhrase phrase)
    {
        if (phrase == null || applying || catalog == null) return;
        var current = catalog.Phrases.FirstOrDefault(item => item.ColorKey == phrase.ColorKey);
        if (current == null) { status.Text = "This phrase is no longer in the library."; return; }
        await Navigate(current.Category, current.ColorKey);
    }

    async Task Navigate(CatalogFolder folder, string selectedKey = "")
    {
        if (applying || (!showingPinned && folder == scope && search.TextLength == 0 && selectedKey.Length == 0)) return;
        RememberView();
        showingPinned = false;
        scope = folder;
        search.Clear();
        await Filter(selectedKey);
        results.Focus();
    }

    Task GoUp()
    {
        return showingPinned || scope == null || scope.Parent == null
            ? Task.FromResult(0) : Navigate(scope.Parent, scope.ColorKey);
    }

    int SelectedIndex { get { return results.SelectedIndices.Count == 0 ? -1 : results.SelectedIndices[0]; } }
    PickerRow Selected { get { return RowAt(SelectedIndex); } }
    MatchPhrase SelectedPhrase { get { var row = Selected; return row == null ? null : row.Phrase; } }

    PickerRow RowAt(int index) { return index >= 0 && index < rows.Count ? rows[index] : null; }

    PickerRow RowAt(Point point)
    {
        var hit = results.HitTest(point).Item;
        return hit == null ? null : RowAt(hit.Index);
    }

    async Task Filter(string selectedKey = null)
    {
        searchDelay.Stop();
        if (!Visible || catalog == null) return;
        var snapshot = catalog;
        var folder = scope;
        int revision = ++filterRevision;
        string query = search.Text;
        bool hasQuery = !String.IsNullOrWhiteSpace(query);
        filtering = true;
        SetActions();

        settingsRevision = preferences.Revision;
        var pinnedOrder = preferences.OrderFor(TrayPreferences.PinnedScope);
        Func<CatalogFolder, string> renamedPath = hasQuery && preferences.HasFolderNames ? (Func<CatalogFolder, string>)(item => DisplayPath(item)) : null;
        List<PickerRow> next;
        if (showingPinned)
        {
            next = PickerRow.PinnedRows(snapshot, pinnedOrder, query, renamedPath);
        }
        else if (hasQuery)
        {
            Func<MatchPhrase, string> names = renamedPath == null ? null : (Func<MatchPhrase, string>)(phrase => renamedPath(phrase.Category));
            var matches = await Task.Run(() => snapshot.Search(folder.Path, query, names));
            next = matches.Select(phrase => new PickerRow(phrase)).ToList();
        }
        else
        {
            next = PickerRow.FolderRows(folder, preferences.OrderFor(OrderScope));
        }
        if (IsDisposed || !Visible || revision != filterRevision) return;
        filtering = false;
        searching = hasQuery;
        pinKeys = new HashSet<string>(pinnedOrder, StringComparer.Ordinal);
        if (selectedKey == null && Selected != null) selectedKey = Selected.Key;
        ShowRows(next, selectedKey);
        UpdateSelection();
    }

    void ShowRows(List<PickerRow> next, string selectedKey)
    {
        updatingRows = true;
        results.BeginUpdate();
        try
        {
            results.SelectedIndices.Clear();
            rows = next;
            folderCount = rows.Count(row => row.Folder != null);
            phraseCount = rows.Count(row => row.Phrase != null);
            results.VirtualListSize = rows.Count;
            ResizeColumns();
            if (rows.Count != 0)
            {
                int index = Math.Max(0, rows.FindIndex(row => row.Key == selectedKey));
                results.SelectedIndices.Add(index);
                results.Items[index].Focused = true;
                results.EnsureVisible(index);
            }
            results.Invalidate();
        }
        finally
        {
            results.EndUpdate();
            updatingRows = false;
        }
    }

    void UpdateSelection()
    {
        var phrase = SelectedPhrase;
        previewTitle.Text = phrase == null ? "Phrase preview" : phrase.Label;
        tips.SetToolTip(previewTitle, phrase == null ? null : phrase.Label);
        tips.SetToolTip(preview, phrase == null ? null : "Click to edit or copy part of the phrase.");
        string text = phrase == null ? "" : phrase.Template.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        if (preview.Text != text) preview.Text = text;

        UpdateBreadcrumbs();
        tips.SetToolTip(location, showingPinned || scope == null ? null : DisplayPath(scope));
        if (session.Loading && session.Current.Phrases.Count == 0)
            status.Text = "Loading phrases…";
        else if (session.Current.Phrases.Count == 0 && session.Current.Issues.Count != 0)
            status.Text = session.Current.Issues[0];
        else if (phrase != null && phrase.Unavailable != null)
            status.Text = phrase.Unavailable;
        else if (rows.Count == 0)
            status.Text = searching ? "No matches." : showingPinned ? "Pin phrases or folders to see them here." : "This folder is empty.";
        else if (folderCount > 0)
            status.Text = String.Format("{0} {1}, {2} {3}", folderCount, folderCount == 1 ? "folder" : "folders",
                phraseCount, phraseCount == 1 ? "phrase" : "phrases");
        else
            status.Text = String.Format("{0} {1}", phraseCount, phraseCount == 1 ? "phrase" : "phrases");
        SetActions();
    }

    void SetActions()
    {
        var phrase = SelectedPhrase;
        var row = Selected;
        bool available = !filtering && !applying && !actions.Busy && phrase != null && phrase.Unavailable == null;
        paste.Enabled = available;
        copy.Enabled = available;
        edit.Enabled = editMatchButton.Enabled = !filtering && !applying && phrase != null;
        moveUp.Enabled = CanReorder && SelectedIndex > 0;
        moveDown.Enabled = CanReorder && SelectedIndex >= 0 && SelectedIndex < rows.Count - 1;
        moveHint.Text = !String.IsNullOrWhiteSpace(search.Text) ? "Clear search to move phrases and folders." :
            "Click to select. Double-click to open a folder. Drag or use Ctrl+↑ / Ctrl+↓ to reorder.";
        separator.Enabled = !filtering && !searching && !applying && row != null;
        separator.Text = row != null && row.IsSeparator ? "Remove separator" : "Add separator";
        tips.SetToolTip(separator, row != null && row.IsSeparator ? "Remove the selected separator" : "Insert a separator below the selected row");
        pin.Enabled = !filtering && !applying && row != null && !row.IsSeparator;
        pin.Text = row != null && pinKeys.Contains(row.Key) ? "&Unpin" : "Pi&n";
        library.Enabled = !applying && (showingPinned || (scope != null && scope.Parent != null));
        pinned.Enabled = !applying && scope != null && !showingPinned;
        back.Enabled = !applying && history.Count > 0;
        up.Enabled = !applying && !showingPinned && scope != null && scope.Parent != null;
        clear.Enabled = !applying && search.TextLength != 0;
        reload.Enabled = !session.Loading && !applying;
        choose.Enabled = !applying;
    }

    void ResizeColumns()
    {
        if (results.Columns.Count != 2) return;
        int width = Math.Max(0, results.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
        int folderWidth = searching || showingPinned ? width * 2 / 5 : 0;
        results.Columns[0].Width = width - folderWidth;
        results.Columns[1].Width = folderWidth;
    }

    async Task ConfirmSelection(bool insert)
    {
        if (filtering) await Filter();
        if (filtering || applying) return;
        var row = Selected;
        if (row != null && row.Folder != null)
        {
            if (insert) await Navigate(row.Folder);
        }
        else await UsePhrase(insert);
    }

    async Task UsePhrase(bool insert)
    {
        if (filtering) await Filter();
        var phrase = SelectedPhrase;
        if (filtering || applying || actions.Busy || phrase == null || phrase.Unavailable != null) return;
        applying = true;
        SetActions();
        try
        {
            var result = await actions.Use(phrase, target, insert, this);
            if (result == PhraseActionResult.Cancelled) return;
            Hide();
            if (result == PhraseActionResult.CopiedInstead)
                MessageBox.Show(PhraseActions.CopyFallback, TrayProgram.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (ExternalException error) { status.Text = error.Message; }
        catch (InvalidOperationException error) { status.Text = error.Message; }
        finally { applying = false; if (!IsDisposed) SetActions(); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if ((keys == Keys.Enter || keys == (Keys.Control | Keys.Enter)) && (search.Focused || results.Focused))
        {
            BeginInvoke((Action)(async () => await ConfirmSelection(keys == Keys.Enter)));
            return true;
        }
        if (keys == (Keys.Control | Keys.C) && results.Focused)
        {
            BeginInvoke((Action)(async () => await UsePhrase(false)));
            return true;
        }
        if ((keys == (Keys.Control | Keys.Up) || keys == (Keys.Control | Keys.Down)) && results.Focused && CanReorder)
        {
            int index = SelectedIndex;
            MoveRow(index, index + (keys == (Keys.Control | Keys.Up) ? -1 : 1));
            return true;
        }
        if (keys == Keys.Right && results.Focused && !filtering && Selected != null && Selected.Folder != null)
        {
            var folder = Selected.Folder;
            BeginInvoke((Action)(async () => await Navigate(folder)));
            return true;
        }
        if (keys == (Keys.Alt | Keys.Left)) { BeginInvoke((Action)(async () => await GoBack())); return true; }
        if ((keys == Keys.Left && results.Focused) || keys == (Keys.Alt | Keys.Up))
        {
            BeginInvoke((Action)(async () => await GoUp()));
            return true;
        }
        if (keys == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
        if (keys == Keys.F2 && results.Focused)
        {
            BeginInvoke((Action)(async () => await RenameSelected()));
            return true;
        }
        if (keys == Keys.Down && search.Focused && rows.Count > 0) { results.Focus(); return true; }
        if (keys == Keys.Escape && !applying) { Hide(); return true; }
        if (keys == Keys.F5) { BeginInvoke((Action)session.Reload); return true; }
        return base.ProcessCmdKey(ref msg, keys);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (!applying) Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            session.Changed -= RefreshPreferences;
            searchDelay.Dispose();
            itemMenu.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
