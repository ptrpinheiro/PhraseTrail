using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

internal sealed class TrayBrowseMenu : ContextMenuStrip, IMessageFilter
{
    const int PageSize = 24;
    readonly PhraseColors colors;
    readonly TrayPreferences preferences;
    readonly Action<Action> saveLayout;
    HashSet<string> pinKeys;
    int settingsRevision;
    readonly ToolStripItem[] commands;
    readonly ToolStripMenuItem find;
    readonly Action<MatchPhrase, bool> choose;
    readonly Action<MatchPhrase, string> setColor;
    readonly Action<CatalogFolder, string> setFolderColor;
    readonly Action<MatchPhrase> openYaml, openContainingFolder;
    readonly Action<MatchPhrase, int> editText;
    readonly Action<MatchPhrase> editMatch;
    readonly Action<CatalogFolder> openFolderSearch;
    readonly Dictionary<string, string> pinLabels = new Dictionary<string, string>(StringComparer.Ordinal);
    Action resumeOnEscape;
    internal bool RestoringLocation { get; private set; }
    readonly TrayHoverPreview hoverPreview;
    readonly ContextMenuStrip itemMenu = new ContextMenuStrip();
    ToolStripMenuItem rightPressed;
    bool editQueued;
    Catalog built;
    string emptyMessage;
    int libraryItems, pinnedItems;

    internal TrayBrowseMenu(PhraseColors colors, TrayPreferences preferences, Action<Action> saveLayout, Action search, Action changeFolder,
        Action reload, Action exit, Action<MatchPhrase, bool> choose, Action<MatchPhrase, string> setColor,
        Action<CatalogFolder, string> setFolderColor, Action<MatchPhrase> openYaml, Action<MatchPhrase, int> editText,
        Action configurePreview, Action<MatchPhrase> openContainingFolder, Action<CatalogFolder> openFolderSearch,
        Action configureSettings, Action showHelp, Action<MatchPhrase> editMatch = null, Action createFromClipboard = null)
    {
        this.colors = colors;
        this.preferences = preferences;
        this.saveLayout = saveLayout;
        this.choose = choose;
        this.setColor = setColor;
        this.setFolderColor = setFolderColor;
        this.openYaml = openYaml;
        this.openContainingFolder = openContainingFolder;
        this.openFolderSearch = openFolderSearch;
        itemMenu.Closed += (s, e) =>
        {
            var resume = resumeOnEscape;
            resumeOnEscape = null;
            if (e.CloseReason == ToolStripDropDownCloseReason.Keyboard && resume != null) resume();
        };
        this.editText = editText;
        this.editMatch = editMatch;
        find = new ToolStripMenuItem("Open PhraseTrail…", null, (sender, args) => search());
        var editor = new ToolStripMenuItem("Espanso Editor…", null, (sender, args) => editMatch(null)) { Visible = editMatch != null };
        var items = new List<ToolStripItem> { new ToolStripSeparator(), find };
        if (createFromClipboard != null)
            items.Add(new ToolStripMenuItem("New from clipboard…", null, (sender, args) => createFromClipboard()));
        items.AddRange(new ToolStripItem[] { editor,
            new ToolStripMenuItem("Match folder…", null, (sender, args) => changeFolder()),
            new ToolStripMenuItem("Preview size…", null, (sender, args) => configurePreview()),
            new ToolStripMenuItem("Reload", null, (sender, args) => reload()),
            new ToolStripMenuItem("Settings…", null, (sender, args) => configureSettings()),
            new ToolStripMenuItem("Help…", null, (sender, args) => showHelp()),
            new ToolStripMenuItem("Exit", null, (sender, args) => exit()) });
        commands = items.ToArray();
        Items.AddRange(commands);
        hoverPreview = new TrayHoverPreview(this, preferences);
    }

    internal void SetShortcutHint(string shortcut)
    {
        find.ShortcutKeyDisplayString = shortcut;
    }

    internal void ShowFromTray(Point position)
    {
        if (Visible) return;
        Show(position, ToolStripDropDownDirection.AboveLeft);
        if (Visible) WindowsPaste.SetForegroundWindow(Handle);
    }

    internal void Prepare(Catalog current, string message)
    {
        if (current.Phrases.Count != 0) message = null;
        if (built == current && emptyMessage == message && settingsRevision == preferences.Revision) return;
        settingsRevision = preferences.Revision;
        built = current;
        emptyMessage = message;
        SuspendLayout();
        try
        {
            for (int i = 0; i < libraryItems; i++) RemoveFirst(Items);
            foreach (var command in commands) Items.Remove(command);
            if (current.Phrases.Count == 0) Items.Add(new ToolStripMenuItem(message) { Enabled = false });
            else
            {
                var order = preferences.OrderFor(TrayPreferences.PinnedScope);
                pinKeys = new HashSet<string>(order, StringComparer.Ordinal);
                pinLabels.Clear();
                if (order.Length > 0)
                {
                    var pins = PickerRow.SavedRows(current, order, "");
                    QualifyPinLabels(pins);
                    AddRows(Items, current, pins, true);
                }
                pinnedItems = Items.Count;
                var recent = preferences.Recent(current.LibraryKey);
                if (recent.Length > 0)
                {
                    var rows = PickerRow.SavedRows(current, recent, "");
                    AddBranch(Items, "Recently used", children =>
                    {
                        pinLabels.Clear();
                        QualifyPinLabels(rows);
                        AddRows(children, current, rows, true);
                        if (rows.Count > 0) children.Add(new ToolStripSeparator());
                        children.Add("Clear recent history", null, (s, e) => saveLayout(() => preferences.ClearRecent(current.LibraryKey)));
                    }).Name = "Recent";
                }
                var library = PickerRow.FolderRows(current.Root, preferences.OrderFor(current.LibraryKey));
                library.RemoveAll(row => pinKeys.Contains(row.Key));
                if (pinnedItems > 0 && library.Any(row => !row.IsSeparator)) Items.Add(new ToolStripSeparator());
                AddRows(Items, current, library, false);
            }
            libraryItems = Items.Count;
            Items.AddRange(commands);
        }
        finally { ResumeLayout(); }
    }

    void AddFolder(ToolStripItemCollection items, Catalog catalog, CatalogFolder folder)
    {
        var rows = PickerRow.FolderRows(folder, preferences.OrderFor(folder.ColorKey ?? catalog.LibraryKey));
        AddRows(items, catalog, rows, false);
    }

    void AddRows(ToolStripItemCollection items, Catalog catalog, List<PickerRow> rows, bool pinnedView)
    {
        bool addedEntry = false, pendingSeparator = false;
        for (int i = 0; i < rows.Count;)
        {
            var row = rows[i];
            if (row.IsSeparator)
            {
                pendingSeparator = addedEntry;
                i++;
                continue;
            }
            if (pendingSeparator) items.Add(new ToolStripSeparator());
            addedEntry = true;
            pendingSeparator = false;
            if (row.Folder != null)
            {
                var folder = row.Folder;
                var item = AddBranch(items, RowLabel(row, pinnedView), children => AddFolder(children, catalog, folder));
                item.Image = colors.For(folder);
                item.AccessibleName = pinnedView ? item.Text.Replace("&&", "&") : folder.Name;
                item.Tag = folder;
                i++;
                continue;
            }

            // Page consecutive phrases without moving folders out of their saved positions.
            int first = i++;
            while (i < rows.Count && rows[i].Phrase != null) i++;
            AddPhrases(items, rows, first, i - first, pinnedView);
        }
    }

    void QualifyPinLabels(List<PickerRow> pins)
    {
        foreach (var names in pins.Where(row => !row.IsSeparator).GroupBy(row => Label(row.Name, 65), StringComparer.CurrentCultureIgnoreCase))
        {
            if (names.Count() == 1) continue;
            foreach (var locations in names.GroupBy(row => (row.Folder == null ? row.Phrase.Category : row.Folder.Parent).ShortPath,
                StringComparer.CurrentCultureIgnoreCase))
            {
                foreach (var row in locations)
                {
                    string suffix = locations.Key;
                    if (locations.Count() > 1)
                        suffix += row.Folder != null ? " · folder" : " · " + System.IO.Path.GetFileName(row.Phrase.File) + " · line " + row.Phrase.SourceLine;
                    pinLabels[row.Key] = Label(row.Name, 65) + " (" + suffix.Replace("&", "&&") + ")";
                }
            }
        }
        // Compact YAML can put multiple identically named entries on one source line.
        foreach (var group in pinLabels.ToArray().GroupBy(pair => pair.Value, StringComparer.CurrentCultureIgnoreCase))
        {
            if (group.Count() < 2) continue;
            int ordinal = 0;
            foreach (var pair in group.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                pinLabels[pair.Key] = pair.Value + " · " + (++ordinal);
        }
    }

    string RowLabel(PickerRow row, bool pinnedView)
    {
        string qualified;
        string label = pinnedView && pinLabels.TryGetValue(row.Key, out qualified) ? qualified : Label(row.Name, 65);
        return (pinKeys.Contains(row.Key) ? "★  " : "") + label;
    }

    void AddPhrases(ToolStripItemCollection items, List<PickerRow> rows, int first, int count, bool pinnedView)
    {
        if (pinnedView || count <= PageSize)
        {
            for (int i = first; i < first + count; i++)
            {
                var phrase = rows[i].Phrase;
                string label = RowLabel(rows[i], pinnedView);
                items.Add(new ToolStripMenuItem(label, colors.For(phrase), (sender, args) =>
                {
                    if (phrase.Unavailable == null) choose(phrase, true);
                }) { AccessibleName = pinnedView ? label.Replace("&&", "&") : phrase.Label, Tag = phrase });
            }
            return;
        }

        int size = PageSize;
        while (((count - 1) / size) + 1 > PageSize) size *= PageSize;
        for (int offset = first; offset < first + count; offset += size)
        {
            int start = offset;
            int length = Math.Min(size, first + count - start);
            string label = Label(rows[start].Name, 25) + " – " + Label(rows[start + length - 1].Name, 25);
            var page = AddBranch(items, label, children => AddPhrases(children, rows, start, length, pinnedView));
            page.Tag = (Predicate<string>)(key => rows.FindIndex(start, length, row => row.Key == key) >= 0);
        }
    }

    internal ContextMenuStrip ShowItemMenu(ToolStripMenuItem item, Point position)
    {
        if (IsDisposed || !HasItemMenu(item) || item.IsDisposed) return null;
        // Capture the actual route, which can start at a pinned folder halfway down the tree.
        var route = new Stack<string>();
        for (ToolStripItem ancestor = item; ancestor != null; ancestor = ancestor.OwnerItem)
        {
            string id = EntryKey(ancestor);
            if (id != null) route.Push(id);
        }
        var selectedEntry = item.Tag;
        Point origin = Location;
        bool wasBrowsing = Visible;
        Action resume = () =>
        {
            if (wasBrowsing && !IsDisposed) BeginInvoke((Action)(() => RestoreLocation(origin, route.ToArray(), selectedEntry)));
        };
        Close();
        resumeOnEscape = resume;
        var commands = itemMenu.Items;
        while (commands.Count != 0) RemoveFirst(commands);
        var phrase = item.Tag as MatchPhrase;
        if (phrase != null)
        {
            bool available = phrase.Unavailable == null;
            commands.Add(new ToolStripMenuItem("Paste at cursor", null, (s, e) => choose(phrase, true)) { Enabled = available });
            commands.Add(new ToolStripMenuItem("Copy to clipboard", null, (s, e) => choose(phrase, false)) { Enabled = available });
            commands.Add("Edit text…", null, (s, e) => editText(phrase, 0));
            if (editMatch != null) commands.Add("Espanso entry…", null, (s, e) => editMatch(phrase));
            commands.Add("Open containing folder", null, (s, e) => openContainingFolder(phrase));
            commands.Add("Open YAML in editor", null, (s, e) => openYaml(phrase));
            commands.Add(new ToolStripSeparator());
            AddColorMenu(commands, "Use folder color", PhraseColors.FolderColor, PhraseColors.NamedIndex(phrase.PickerColor) >= 0,
                () => colors.ChoiceFor(phrase), color => colors.Swatch(phrase, color), color =>
                {
                    setColor(phrase, color);
                    item.Image = colors.For(phrase);
                    resume();
                });
        }
        else
        {
            var folder = (CatalogFolder)item.Tag;
            commands.Add("Open in picker", null, (s, e) => openFolderSearch(folder));
            AddColorMenu(commands, folder.Parent.ColorKey == null ? "Use automatic color" : "Use parent color", null, false,
                () => colors.ChoiceFor(folder), color => colors.Swatch(folder, color), color =>
                {
                    setFolderColor(folder, color);
                    resume();
                });
        }
        var key = phrase == null ? ((CatalogFolder)item.Tag).ColorKey : phrase.ColorKey;
        commands.Add(new ToolStripSeparator());
        commands.Add(pinKeys.Contains(key) ? "Unpin" : "Pin", null, (s, e) => { saveLayout(() => preferences.TogglePin(key)); resume(); });
        bool pinnedShortcut = item.Owner == this && Items.IndexOf(item) < pinnedItems;
        var parent = phrase == null ? ((CatalogFolder)item.Tag).Parent : phrase.Category;
        string scope = pinnedShortcut ? TrayPreferences.PinnedScope : parent.ColorKey ?? built.LibraryKey;
        var order = preferences.OrderFor(scope);
        var rows = pinnedShortcut ? PickerRow.SavedRows(built, order, "") : PickerRow.FolderRows(parent, order);
        int after = rows.FindIndex(row => row.Key == key) + 1;
        // The root tree omits promoted pins and renders consecutive dividers as one line.
        var following = rows.Skip(after).Where(row => pinnedShortcut || parent.Parent != null || !pinKeys.Contains(row.Key)).ToList();
        if ((item.OwnerItem == null || item.OwnerItem.Name != "Recent") && after > 0 && following.Any(row => !row.IsSeparator))
        {
            var dividers = new HashSet<string>(following.TakeWhile(row => row.IsSeparator).Select(row => row.Key));
            commands.Add(dividers.Count > 0 ? "Remove separator below" : "Add separator below", null, (s, e) =>
            {
                saveLayout(() =>
                {
                    if (dividers.Count > 0)
                        preferences.SetOrder(scope, order.Where(entry => !dividers.Contains(entry)));
                    else
                    {
                        rows.Insert(after, PickerRow.NewSeparator(built.LibraryKey));
                        PickerRow.SaveOrder(preferences, scope, rows);
                    }
                });
                resume();
            });
        }
        itemMenu.Show(position);
        return itemMenu;
    }

    static string EntryKey(ToolStripItem item)
    {
        if (item.Name == "Recent") return "Recent";
        var folder = item.Tag as CatalogFolder;
        if (folder != null) return folder.ColorKey;
        var phrase = item.Tag as MatchPhrase;
        return phrase == null ? null : phrase.ColorKey;
    }

    void RestoreLocation(Point origin, string[] route, object entry)
    {
        if (IsDisposed || Disposing || Visible || itemMenu.Visible) return;
        RestoringLocation = true;
        try
        {
            Prepare(built, emptyMessage);
            Show(origin);
            if (!Visible || SelectRoute(route)) return;
            // Unpinning the shortcut itself moves it back under its library ancestors.
            var canonical = new Stack<string>();
            var phrase = entry as MatchPhrase;
            if (phrase != null) canonical.Push(phrase.ColorKey);
            var folder = phrase == null ? entry as CatalogFolder : phrase.Category;
            for (; folder != null && folder.Parent != null; folder = folder.Parent) canonical.Push(folder.ColorKey);
            SelectRoute(canonical);
        }
        finally { RestoringLocation = false; }
    }

    bool SelectRoute(IEnumerable<string> route)
    {
        ToolStripDropDown branch = this;
        ToolStripMenuItem selected = null;
        foreach (string key in route)
        {
            if (selected != null) { selected.ShowDropDown(); branch = selected.DropDown; }
            while (true)
            {
                selected = branch.Items.OfType<ToolStripMenuItem>().FirstOrDefault(item => EntryKey(item) == key);
                if (selected != null) break;
                var page = branch.Items.OfType<ToolStripMenuItem>().FirstOrDefault(item => item.Tag is Predicate<string> && ((Predicate<string>)item.Tag)(key));
                if (page == null) return false;
                page.Select();
                page.ShowDropDown();
                branch = page.DropDown;
            }
            selected.Select();
        }
        return selected != null;
    }

    protected override void OnOpened(EventArgs e)
    {
        Application.AddMessageFilter(this);
        base.OnOpened(e);
    }

    protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
    {
        rightPressed = null;
        Application.RemoveMessageFilter(this);
        base.OnClosed(e);
    }

    protected override void OnClosing(ToolStripDropDownClosingEventArgs e)
    {
        // WinForms' menu filter can dismiss the cascade before the popup receives its click.
        if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked ||
            (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange && hoverPreview != null && hoverPreview.PopupHasFocus))
            QueuePreviewEditor(Cursor.Position);
        base.OnClosing(e);
    }

    bool QueuePreviewEditor(Point point)
    {
        if (IsDisposed || Disposing || hoverPreview == null) return false;
        int caret;
        var phrase = hoverPreview.EditTarget(point, out caret);
        if (phrase == null) return false;
        if (editQueued) return true;
        editQueued = true;
        BeginInvoke((Action)(() =>
        {
            editQueued = false;
            if (IsDisposed) return;
            if (Visible) Close();
            editText(phrase, caret);
        }));
        return true;
    }

    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        const int leftDown = 0x0201, rightDown = 0x0204, rightUp = 0x0205, keyDown = 0x0100, sysKeyDown = 0x0104;
        if (!Visible) return false;
        if (message.Msg == leftDown && QueuePreviewEditor(Cursor.Position)) return true;
        if (hoverPreview.HandleInput(ref message)) return true;
        if (message.Msg == rightDown || message.Msg == rightUp)
        {
            var dropDown = Control.FromHandle(message.HWnd) as ToolStripDropDown;
            if (!ContainsMenu(dropDown)) return false;
            var point = Cursor.Position;
            var row = dropDown.GetItemAt(dropDown.PointToClient(point)) as ToolStripMenuItem;
            if (message.Msg == rightDown)
            {
                rightPressed = HasItemMenu(row) ? row : null;
                return rightPressed != null;
            }
            bool handled = rightPressed != null || HasItemMenu(row);
            if (row != null && row == rightPressed)
                BeginInvoke((Action)(() => ShowItemMenu(row, point)));
            rightPressed = null;
            return handled;
        }

        if (message.Msg == keyDown || message.Msg == sysKeyDown)
        {
            var key = (Keys)message.WParam.ToInt32() | ModifierKeys;
            if (key == Keys.Apps || key == (Keys.Shift | Keys.F10))
            {
                Rectangle occupied;
                var row = TrayHoverPreview.FindHighlight(this, out occupied);
                if (!HasItemMenu(row)) return false;
                var point = row.Owner.PointToScreen(new Point(row.Bounds.Left, row.Bounds.Bottom));
                BeginInvoke((Action)(() => ShowItemMenu(row, point)));
                return true;
            }
        }
        return false;
    }

    bool ContainsMenu(ToolStripDropDown dropDown)
    {
        while (dropDown != null)
        {
            if (dropDown == this) return true;
            dropDown = dropDown.OwnerItem == null ? null : dropDown.OwnerItem.Owner as ToolStripDropDown;
        }
        return false;
    }

    static bool HasItemMenu(ToolStripMenuItem item)
    {
        return item != null && (item.Tag is MatchPhrase || item.Tag is CatalogFolder);
    }

    static void AddColorMenu(ToolStripItemCollection actions, string resetLabel, string resetChoice, bool yamlColor,
        Func<string> current, Func<string, Image> swatch, Action<string> select)
    {
        var color = AddBranch(actions, "Color", options =>
        {
            AddColorOption(options, resetLabel, resetChoice, current, swatch, select);
            if (yamlColor) AddColorOption(options, "Use YAML color", null, current, swatch, select);
            options.Add(new ToolStripSeparator());
            foreach (string name in PhraseColors.Names)
                AddColorOption(options, Char.ToUpperInvariant(name[0]) + name.Substring(1), name, current, swatch, select);
        });
        ((ToolStripDropDownMenu)color.DropDown).ShowCheckMargin = true;
    }

    static void AddColorOption(ToolStripItemCollection options, string label, string choice, Func<string> current,
        Func<string, Image> swatch, Action<string> select)
    {
        options.Add(new ToolStripMenuItem(label, swatch(choice), (s, e) =>
        {
            select(choice);
            string selected = current();
            foreach (ToolStripItem option in options)
            {
                var selectable = option as ToolStripMenuItem;
                if (selectable != null)
                    selectable.Checked = String.Equals((string)selectable.Tag, selected, StringComparison.OrdinalIgnoreCase);
            }
        }) {
            Tag = choice,
            Checked = String.Equals(choice, current(), StringComparison.OrdinalIgnoreCase)
        });
    }

    static ToolStripMenuItem AddBranch(ToolStripItemCollection items, string label, Action<ToolStripItemCollection> fill)
    {
        var branch = new ToolStripMenuItem(label);
        branch.DropDownItems.Add(new ToolStripMenuItem() { Enabled = false });
        EventHandler populate = null;
        populate = (sender, args) =>
        {
            branch.DropDownOpening -= populate;
            branch.DropDown.SuspendLayout();
            try
            {
                RemoveFirst(branch.DropDownItems);
                fill(branch.DropDownItems);
            }
            finally { branch.DropDown.ResumeLayout(); }
        };
        branch.DropDownOpening += populate;
        items.Add(branch);
        return branch;
    }

    static void RemoveFirst(ToolStripItemCollection items)
    {
        var item = items[0];
        items.RemoveAt(0);
        item.Dispose();
    }

    static string Label(string name, int limit)
    {
        name = name.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        if (name.Length > limit)
            name = name.Substring(0, Char.IsHighSurrogate(name[limit - 1]) ? limit - 1 : limit) + "…";
        return name.Replace("&", "&&");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.RemoveMessageFilter(this);
            if (hoverPreview != null) hoverPreview.Dispose();
            itemMenu.Dispose();
        }
        base.Dispose(disposing);
    }
}
