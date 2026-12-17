using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class PickerForm
{
    readonly SplitContainer panes = new SplitContainer {
        Name = "FolderSplit", Dock = DockStyle.Fill, Size = new Size(990, 400), FixedPanel = FixedPanel.Panel1,
        SplitterWidth = 6, SplitterDistance = 205, Panel1MinSize = 120, Panel2MinSize = 370
    };
    readonly SplitContainer browser = new SplitContainer {
        Name = "PreviewSplit", Dock = DockStyle.Fill, Size = new Size(780, 400),
        SplitterWidth = 6, SplitterDistance = 340, Panel1MinSize = 155, Panel2MinSize = 185
    };
    readonly TreeView folders = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true,
        AccessibleName = "Library folders", ShowLines = false, FullRowSelect = true, Indent = 16 };
    readonly Dictionary<CatalogFolder, TreeNode> nodes = new Dictionary<CatalogFolder, TreeNode>();
    readonly CheckBox showFolders = Toggle("&Folders", true);
    readonly CheckBox showOrganize = Toggle("&Organize", false);
    readonly Button settings = new Button { Text = "Settings…", AutoSize = true };
    readonly Button more = new Button { Text = "More ▾", AutoSize = true };
    readonly ContextMenuStrip moreMenu = new ContextMenuStrip();
    readonly ContextMenuStrip editMenu = new ContextMenuStrip();
    readonly Label previewDetails = Detail("Phrase details");
    readonly Label previewSource = Detail("Phrase source");
    readonly Font heading;
    readonly PhraseColors pickerColors;
    bool syncingTree, layoutReady;

    static CheckBox Toggle(string text, bool active)
    {
        return new CheckBox { Text = text, AutoSize = true, Appearance = Appearance.Button,
            Checked = active, TextAlign = ContentAlignment.MiddleCenter, MinimumSize = new Size(82, 27) };
    }

    static Label Detail(string name)
    {
        return new Label { AccessibleName = name, AutoEllipsis = true, UseMnemonic = false,
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = SystemColors.ControlText };
    }

    static TableLayoutPanel Toolbar(int columns, int stretch)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = columns,
            RowCount = 1, Margin = Padding.Empty };
        for (int i = 0; i < columns; i++)
            row.ColumnStyles.Add(i == stretch ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        return row;
    }

    void BuildLayout(Action chooseFolder, Action createFromClipboard, Action configureSettings,
        Action<MatchPhrase, int> editText, Action<MatchPhrase> editMatch, Action<MatchPhrase> openYaml)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10),
            ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(i == 2 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));

        var bar = Toolbar(7, 2);
        bar.Controls.Add(showFolders, 0, 0);
        bar.Controls.Add(new Label { Text = "&Search", AutoSize = true, Anchor = AnchorStyles.Left }, 1, 0);
        search.Dock = DockStyle.None;
        search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        bar.Controls.Add(search, 2, 0);
        clear.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        bar.Controls.Add(clear, 3, 0);
        fromClipboard.Visible = createFromClipboard != null;
        if (createFromClipboard != null) fromClipboard.Click += (s, e) => createFromClipboard();
        bar.Controls.Add(fromClipboard, 4, 0);
        settings.Visible = configureSettings != null;
        if (configureSettings != null) settings.Click += (s, e) => configureSettings();
        bar.Controls.Add(settings, 5, 0);
        bar.Controls.Add(more, 6, 0);
        moreMenu.Items.Add(new ToolStripMenuItem("Reload", null, (s, e) => session.Reload()) { ShortcutKeyDisplayString = "F5" });
        moreMenu.Items.Add("Match folder…", null, (s, e) => chooseFolder());
        moreMenu.Opening += (s, e) => moreMenu.Items[0].Enabled = !session.Loading;
        more.ContextMenuStrip = moreMenu;
        more.Click += (s, e) => moreMenu.Show(more, new Point(more.Width, more.Height), ToolStripDropDownDirection.BelowLeft);
        layout.Controls.Add(bar, 0, 0);

        var navigation = Toolbar(6, 2);
        foreach (var button in new[] { back, up, library, pinned, recent })
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.Padding = new Padding(6, 0, 6, 0);
        }
        navigation.Controls.Add(back, 0, 0);
        navigation.Controls.Add(up, 1, 0);
        location.AutoSize = false;
        location.AutoEllipsis = true;
        location.AccessibleName = "Current location";
        navigation.Controls.Add(location, 2, 0);
        navigation.Controls.Add(library, 3, 0);
        navigation.Controls.Add(pinned, 4, 0);
        navigation.Controls.Add(recent, 5, 0);
        location.LinkClicked += async (sender, e) => await Navigate((CatalogFolder)e.Link.LinkData);
        back.Click += async (sender, e) => await GoBack();
        layout.Controls.Add(navigation, 0, 1);

        var pane = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1,
            BackColor = SystemColors.Window, Padding = new Padding(9), CellBorderStyle = TableLayoutPanelCellBorderStyle.None };
        pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pane.RowStyles.Add(new RowStyle(SizeType.Absolute, heading.Height + 9));
        pane.RowStyles.Add(new RowStyle(SizeType.Absolute, Font.Height + 9));
        pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pane.RowStyles.Add(new RowStyle(SizeType.Absolute, Font.Height + 8));
        pane.ForeColor = SystemColors.WindowText;
        previewTitle.Font = heading;
        previewTitle.UseMnemonic = false;
        preview.BorderStyle = BorderStyle.None;
        preview.Margin = new Padding(3, 10, 3, 8);
        pane.Controls.Add(previewTitle, 0, 0);
        pane.Controls.Add(previewDetails, 0, 1);
        pane.Controls.Add(preview, 0, 2);
        pane.Controls.Add(previewSource, 0, 3);
        browser.Panel1.Controls.Add(results);
        browser.Panel2.Controls.Add(pane);
        panes.Panel1.Controls.Add(folders);
        panes.Panel2.Controls.Add(browser);
        layout.Controls.Add(panes, 0, 2);
        folders.ImageList = pickerColors.Images;
        folders.ItemHeight = Math.Max(22, Font.Height + 7);
        tips.SetToolTip(showFolders, "Show or hide the folder tree");
        tips.SetToolTip(showOrganize, "Show or hide move and separator controls");
        folders.AfterSelect += async (s, e) =>
        {
            if (syncingTree || applying || e.Node == null) return;
            await Navigate((CatalogFolder)e.Node.Tag, "", true);
        };
        folders.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; results.Focus(); }
        };
        showFolders.CheckedChanged += (s, e) =>
        {
            panes.Panel1Collapsed = !showFolders.Checked;
            if (showFolders.Checked) SyncTreeSelection();
        };

        var organize = Toolbar(4, 3);
        organize.Controls.Add(moveUp, 0, 0);
        organize.Controls.Add(moveDown, 1, 0);
        organize.Controls.Add(separator, 2, 0);
        organize.Controls.Add(moveHint, 3, 0);
        organize.Visible = false;
        showOrganize.CheckedChanged += (s, e) => organize.Visible = showOrganize.Checked;
        layout.Controls.Add(organize, 0, 3);

        var footer = Toolbar(7, 2);
        footer.Controls.Add(showOrganize, 0, 0);
        footer.Controls.Add(issues, 1, 0);
        status.AutoSize = false;
        status.UseMnemonic = false;
        footer.Controls.Add(status, 2, 0);
        footer.Controls.Add(pin, 3, 0);
        footer.Controls.Add(edit, 4, 0);
        footer.Controls.Add(copy, 5, 0);
        paste.Font = heading;
        paste.MinimumSize = new Size(96, 30);
        paste.FlatStyle = FlatStyle.Flat;
        paste.FlatAppearance.BorderSize = 0;
        paste.UseVisualStyleBackColor = false;
        paste.EnabledChanged += (s, e) => StylePaste();
        StylePaste();
        footer.Controls.Add(paste, 6, 0);
        foreach (Control command in footer.Controls)
            if (command != status) command.Anchor = AnchorStyles.Right;
        layout.Controls.Add(footer, 0, 4);

        editMenu.Items.Add("Edit text…", null, (s, e) => { if (SelectedPhrase != null) editText(SelectedPhrase, 0); });
        if (editMatch != null)
            editMenu.Items.Add("Espanso entry…", null, (s, e) => { if (SelectedPhrase != null) editMatch(SelectedPhrase); });
        if (openYaml != null)
            editMenu.Items.Add("Open source YAML…", null, (s, e) => { if (SelectedPhrase != null) openYaml(SelectedPhrase); });
        edit.ContextMenuStrip = editMenu;
        edit.Click += (s, e) => editMenu.Show(edit, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
        Controls.Add(layout);
    }

    void StylePaste()
    {
        paste.BackColor = paste.Enabled ? SystemColors.Highlight : SystemColors.ControlLight;
        paste.ForeColor = paste.Enabled ? SystemColors.HighlightText : SystemColors.GrayText;
    }

    void RebuildTree()
    {
        if (catalog == null) return;
        var expanded = new HashSet<string>(nodes.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key.ColorKey));
        syncingTree = true;
        folders.BeginUpdate();
        try
        {
            folders.Nodes.Clear();
            nodes.Clear();
            AddBranch(catalog.Root, folders.Nodes, expanded);
        }
        finally
        {
            folders.EndUpdate();
            syncingTree = false;
        }
        SyncTreeSelection();
    }

    void AddBranch(CatalogFolder folder, TreeNodeCollection branch, HashSet<string> expanded)
    {
        int image = pickerColors.FolderImage(folder);
        var node = new TreeNode(folder.Parent == null ? "Library" : preferences.FolderName(folder), image, image) {
            Tag = folder, ToolTipText = DisplayPath(folder)
        };
        nodes.Add(folder, node);
        branch.Add(node);
        if (folder.Children.Count == 0) return;
        var order = preferences.OrderFor(folder.ColorKey ?? catalog.LibraryKey);
        IEnumerable<CatalogFolder> children = folder.Children.Values;
        if (order.Length != 0)
            children = PickerRow.FolderRows(folder, order).Where(row => row.Folder != null).Select(row => row.Folder);
        foreach (var child in children) AddBranch(child, node.Nodes, expanded);
        if (folder.Parent == null || expanded.Contains(folder.ColorKey)) node.Expand();
    }

    void SyncTreeSelection()
    {
        library.Font = mode == ViewMode.Folder ? heading : Font;
        pinned.Font = mode == ViewMode.Pinned ? heading : Font;
        recent.Font = mode == ViewMode.Recent ? heading : Font;
        if (scope == null || panes.Panel1Collapsed) return;
        TreeNode node = null;
        if (!CollectionView) nodes.TryGetValue(scope, out node);
        if (folders.SelectedNode == node) return;
        syncingTree = true;
        try
        {
            folders.SelectedNode = node;
            if (node != null) node.EnsureVisible();
        }
        finally { syncingTree = false; }
    }

    void UpdatePreview(MatchPhrase phrase)
    {
        var row = Selected;
        var folder = row == null ? null : row.Folder;
        string text = "";
        previewTitle.Text = phrase != null ? phrase.Label : folder != null ? preferences.FolderName(folder) : "Phrase preview";
        tips.SetToolTip(previewTitle, previewTitle.Text);
        previewDetails.Text = "";
        previewSource.Text = "";
        if (phrase != null)
        {
            previewDetails.Text = phrase.TriggerSummary;
            previewSource.Text = phrase.File + " · line " + phrase.SourceLine;
            text = phrase.Template.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        }
        else if (folder != null)
        {
            previewDetails.Text = String.Format("{0} {1}  ·  {2} {3}", folder.Children.Count,
                folder.Children.Count == 1 ? "folder" : "folders", folder.Phrases.Count, folder.Phrases.Count == 1 ? "phrase" : "phrases");
            previewSource.Text = "Double-click the folder or press Enter to open it.";
            var order = preferences.OrderFor(folder.ColorKey ?? catalog.LibraryKey);
            var contents = order.Length == 0
                ? folder.Children.Values.Select(child => "›  " + preferences.FolderName(child)).Concat(folder.Phrases.Select(p => p.Label))
                : PickerRow.FolderRows(folder, order).Where(item => !item.IsSeparator)
                    .Select(item => item.Folder == null ? item.Phrase.Label : "›  " + preferences.FolderName(item.Folder));
            var names = contents.Take(13).ToList();
            if (names.Count > 12) names[12] = "…";
            text = String.Join(Environment.NewLine, names);
        }
        tips.SetToolTip(previewDetails, previewDetails.Text);
        tips.SetToolTip(previewSource, previewSource.Text);
        tips.SetToolTip(preview, phrase == null ? null : "Click to edit or copy part of the phrase.");
        if (preview.Text != text)
        {
            preview.Text = text;
            preview.Select(0, 0);
            preview.ScrollToCaret();
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        int[] saved;
        if (TryReadLayout(preferences.Get(LayoutKey), out saved))
        {
            Bounds = FitToScreen(new Rectangle(saved[0], saved[1], saved[2], saved[3]));
            if (saved[7] == 1) WindowState = FormWindowState.Maximized;
            PerformLayout();
            SetDistance(panes, saved[4]);
            showFolders.Checked = saved[6] == 1;
            SetDistance(browser, (int)Math.Round(browser.Width * (saved[5] / 10000.0)));
        }
        else Bounds = FitToScreen(Bounds);
        layoutReady = true;
    }

    Rectangle FitToScreen(Rectangle bounds)
    {
        Rectangle area = Screen.FromRectangle(bounds).WorkingArea;
        int width = Math.Min(area.Width, Math.Max(MinimumSize.Width, bounds.Width));
        int height = Math.Min(area.Height, Math.Max(MinimumSize.Height, bounds.Height));
        int x = Math.Max(area.Left, Math.Min(area.Right - width, bounds.Left));
        int y = Math.Max(area.Top, Math.Min(area.Bottom - height, bounds.Top));
        return new Rectangle(x, y, width, height);
    }

    static void SetDistance(SplitContainer split, int distance)
    {
        int max = split.Width - split.Panel2MinSize - split.SplitterWidth;
        if (max >= split.Panel1MinSize) split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(max, distance));
    }

    internal const string LayoutKey = "picker-layout";
    internal static bool TryReadLayout(string value, out int[] data)
    {
        data = new int[8];
        if (String.IsNullOrEmpty(value)) return false;
        var parts = value.Split(',');
        if (parts.Length != data.Length) return false;
        for (int i = 0; i < data.Length; i++)
            if (!Int32.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out data[i]) ||
                data[i] < -100000 || data[i] > 100000) return false;
        return data[2] > 0 && data[3] > 0 && data[4] > 0 && data[5] > 0 && data[5] < 10000 &&
            (data[6] == 0 || data[6] == 1) && (data[7] == 0 || data[7] == 1);
    }

    void SaveLayout()
    {
        if (!layoutReady || WindowState == FormWindowState.Minimized || browser.Width <= 0) return;
        bool maximized = WindowState == FormWindowState.Maximized;
        Rectangle normal = maximized ? RestoreBounds : Bounds;
        int ratio = (int)Math.Round(10000.0 * browser.SplitterDistance / browser.Width);
        var values = new[] { normal.X, normal.Y, normal.Width, normal.Height, panes.SplitterDistance,
            ratio, showFolders.Checked ? 1 : 0, maximized ? 1 : 0 };
        string value = String.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
        if (value == preferences.Get(LayoutKey)) return;
        // A geometry change alone must not restart a search when the picker reopens.
        bool current = settingsRevision == preferences.Revision;
        if (SaveSettings(() => preferences.Set(LayoutKey, value)) && current) settingsRevision = preferences.Revision;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible && !Disposing && layoutReady) SaveLayout();
        base.OnVisibleChanged(e);
    }
}
