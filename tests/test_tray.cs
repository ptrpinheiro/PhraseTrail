using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class TrayTests
{
    static void Require(bool actual, string failure)
    {
        if (!actual) throw new Exception(failure);
    }

    static MatchPhrase Find(Catalog catalog, string label)
    {
        return catalog.Phrases.Single(p => p.Label == label);
    }

    [STAThread]
    static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void Run(string[] args)
    {
        string root = Path.Combine(Path.GetTempPath(), "phrase-picker-test-" + Guid.NewGuid().ToString("N"));
        MatchBackups.Root = root + "-backups";
        try
        {
            var child = Directory.CreateDirectory(Path.Combine(root, "Topic", "Items"));
            File.WriteAllText(Path.Combine(child.FullName, "test.yaml"), @"matches:
  # picker-color: purple
  - label: Café
    triggers: [':a', ':b']
    search_terms: [tópico]
    replace: |+
      First line
        indented

  - label: Date and form
    replace: ""{{stamp}} {{details.person}} $|$fim 👋""
    vars:
      - name: stamp
        type: date
        params: {format: '%Y-%m-%d %H:%M'}
      - name: details
        type: form
        params:
          layout: Name [[person]]
          fields:
            person: {default: Guest}
  - label: Short form
    form: 'Team [[team]]'
    form_fields:
      team: {type: choice, values: [East, West], default: West}
  - label: HTML link
    html: '<p>Olá <a href=""https://example.invalid/"">ação</a><br>text</p>'
  - label: Without interpolation
    replace: '{{keep}}'
    interpolate: false
  - label: Unresolved
    replace: '{{later}}'
  - label: Script
    replace: '{{result}}'
    vars:
      - {name: result, type: shell, params: {cmd: 'echo should not run'}}
  - label: Picture
    image_path: '$CONFIG/picture.png'
", new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(root, "_excluded.yml"), "matches: [{label: Excluded, replace: x}]");
            File.WriteAllText(Path.Combine(root, "broken.yml"), "matches: [");
            File.WriteAllText(Path.Combine(root, "blank-line.yml"),
                "matches:\n  - label: Leading blank\n    replace: |-\n      \n      Hello\n");
            File.WriteAllText(Path.Combine(root, "flat.yml"), @"# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.
matches:
  # Support / Database
  - label: Flat first
    replace: 'First'
  # picker-color: gray
  - label: Flat second
    replace: 'Second'
  # Support / Tickets
  - label: Flat third
    replace: 'Third'
");
            File.WriteAllText(Path.Combine(root, "duplicates.yml"),
                "matches:\n  - {label: Same, trigger: ':same', replace: First}\n" +
                "  - {label: Same, trigger: ':same', replace: Second}\n" +
                "  - {label: Same, trigger: ':same', replace: Second}\n");
            var catalog = Catalog.Load(root);
            Require(catalog.Phrases.Count == 15 && catalog.Issues.Count == 1, "Catalog size and YAML error isolation");
            var plain = Find(catalog, "Café");
            Require(catalog.Search("", "cafe topico :b Items").Contains(plain), "Accent-insensitive search across match fields");
            Require(plain.Folder == Path.Combine("Topic", "Items"), "Nested folder");
            var database = catalog.Root.Children["Support"].Children["Database"];
            var first = Find(catalog, "Flat first");
            var second = Find(catalog, "Flat second");
            Require(database.Phrases.SequenceEqual(new[] {first, second}), "Exported folder headings and inheritance");
            Require(catalog.Search("Support", "second").Single() == second, "Folder filter includes descendants");
            Require(plain.PickerColor == "purple" && second.PickerColor == "gray", "Optional per-phrase color comment");
            var duplicates = catalog.Phrases.Where(phrase => phrase.Label == "Same").ToArray();
            Require(duplicates.Select(phrase => phrase.ColorKey).Distinct().Count() == duplicates.Length,
                "Same-label phrases have distinct color keys");
            CheckMenu(catalog, first, second, root);
            CheckSettings(root);
            CheckProductivity(root);
            CheckPreview();
            CheckSave(root);
            CheckRename(root);
            CheckMatchEditor(root);
            CheckVariableYaml();
            CheckFormYaml();
            CheckPicker(root);
            var empty = new Dictionary<string, string>();
            var now = new DateTime(2026, 1, 2, 21, 34, 56);
            Require(Find(catalog, "Leading blank").Render(empty, now).Text == "\nHello",
                "Preserve Espanso literal blocks with an indented leading blank");
            Require(plain.Render(empty, now).Text == "First line\n  indented\n\n", "YAML literal and trailing newlines");
            var template = Find(catalog, "Date and form");
            Require(template.Fields.Single().Default == "Guest", "Form default");
            var values = new Dictionary<string, string> { {"details.person", "Ana {{literal}}"} };
            var custom = template.WorkingCopy("Updated {{stamp}}");
            Require(custom.Fields.Count == 0 && template.Fields.Count == 1 && custom.Render(empty, now).Text == "Updated 2026-01-02 21:34",
                "Customized text renders dates without prompting for removed fields or changing the original");
            ExpectInvalid(() => template.WorkingCopy("{{unknown}}"));
            var filled = template.Render(values, now);
            Require(filled.Text == "2026-01-02 21:34 Ana {{literal}} fim 👋" && filled.CursorSteps == 5,
                "Form and date rendering, grapheme count and literal user input");
            var choice = Find(catalog, "Short form");
            var field = choice.Fields.Single();
            Require(field.Choices.SequenceEqual(new[] {"East", "West"}) && field.Default == "West", "Choice values and default");
            Require(choice.Render(new Dictionary<string, string> { {"team", "East"} }, now).Text == "Team East", "Short form output");
            Require(Find(catalog, "Without interpolation").Render(empty, now).Text == "{{keep}}", "Disabled interpolation");
            foreach (string label in new[] {"Unresolved", "Script", "Picture"})
                Require(Find(catalog, label).Unavailable != null, label + " must be unavailable");

            var customized = Find(catalog, "HTML link").WorkingCopy("Edited link").Render(empty, now);
            Require(customized.Text == "Edited link" && customized.Html == null, "Working copy cannot paste outdated HTML");
            var rich = Find(catalog, "HTML link").Render(empty, now);
            Require(rich.Text == "Olá ação\ntext\n", "Plain clipboard fallback for HTML");
            string formatted = WindowsPaste.ClipboardHtml(rich.Html);
            var format = Regex.Match(formatted, @"StartFragment:(\d+)\r\nEndFragment:(\d+)");
            int start = Int32.Parse(format.Groups[1].Value), end = Int32.Parse(format.Groups[2].Value);
            Require(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(formatted), start, end - start) == rich.Html,
                "HTML clipboard offsets must count UTF-8 bytes");
            Console.WriteLine("Passed PhraseTrail regression tests, including folder navigation, picker layout, previews, ranked search, recent phrases, clipboard drafts, customized paste, tray clicks and editor checks.");
            foreach (string directory in args)
            {
                var real = Catalog.Load(directory);
                Require(real.Issues.Count == 0 && real.Phrases.Count != 0, "Export catalog must load cleanly");
                Require(real.Phrases.Select(phrase => phrase.ColorKey).Distinct().Count() == real.Phrases.Count,
                    "Every exported phrase has a distinct color key");
                Console.WriteLine("Export catalog loaded: {0} phrases, {1} available.",
                    real.Phrases.Count, real.Phrases.Count(p => p.Unavailable == null));
            }
        }
        finally
        {
            string topic = Path.Combine(root, "Topic"), items = Path.Combine(topic, "Items");
            if (Directory.Exists(MatchBackups.Root)) Directory.Delete(MatchBackups.Root, true);
            if (Directory.Exists(items)) { File.Delete(Path.Combine(items, "test.yaml")); Directory.Delete(items); }
            if (Directory.Exists(topic)) Directory.Delete(topic);
            if (Directory.Exists(root))
            {
                File.Delete(Path.Combine(root, "_excluded.yml"));
                File.Delete(Path.Combine(root, "broken.yml"));
                File.Delete(Path.Combine(root, "blank-line.yml"));
                File.Delete(Path.Combine(root, "flat.yml"));
                File.Delete(Path.Combine(root, "duplicates.yml"));
                File.Delete(Path.Combine(root, "colors.txt"));
                Directory.Delete(root);
            }
        }
    }

    static void CheckMenu(Catalog catalog, MatchPhrase expected, MatchPhrase authoredColor, string root)
    {
        MatchPhrase selected = null;
        MatchPhrase opened = null;
        MatchPhrase edited = null;
        bool paste = false, settingsOpened = false, helpOpened = false;
        MatchPhrase editorMatch = null;
        int editorOpens = 0;
        Action noop = () => { };
        string settings = Path.Combine(root, "colors.txt");
        string yaml = Path.Combine(root, "flat.yml");
        byte[] yamlBefore = File.ReadAllBytes(yaml);
        var preferences = new TrayPreferences(settings);
        string legacyPath = settings + ".legacy";
        try
        {
            File.WriteAllText(legacyPath, "preview-lines\t2" + Environment.NewLine);
            var legacy = new TrayPreferences(legacyPath);
            Require(legacy.PreviewLines == 2 && legacy.MinimumPreviewLines == 10, "Existing preview limits keep their value and gain the default minimum");
        }
        finally { File.Delete(legacyPath); }
        using (var colors = new PhraseColors(preferences))
        using (var menu = new TrayBrowseMenu(colors, preferences, save => save(), noop, noop, noop, noop,
            (phrase, insert) => { selected = phrase; paste = insert; }, colors.Set, colors.Set,
            phrase => opened = phrase, (phrase, caret) => edited = phrase,
            () => preferences.SetPreviewSize(17, 12), phrase => opened = phrase, folder => { },
            () => settingsOpened = true, () => helpOpened = true,
            phrase => { editorMatch = phrase; editorOpens++; }))
        {
            menu.Prepare(catalog, "");
            var workArea = Screen.PrimaryScreen.WorkingArea;
            menu.ShowFromTray(new Point(workArea.Right - 1, workArea.Bottom - 1));
            Application.DoEvents();
            Require(menu.Visible && workArea.Contains(menu.Bounds), "The left-click phrases menu opens within the screen working area");
            menu.Close();
            MenuItem(menu.Items, "Settings…").PerformClick();
            MenuItem(menu.Items, "Help…").PerformClick();
            MenuItem(menu.Items, "Espanso Editor…").PerformClick();
            Require(editorOpens == 1 && editorMatch == null, "The tray opens the library editor");
            menu.SetShortcutHint("Ctrl+Shift+F23");
            Require(settingsOpened && helpOpened && MenuItem(menu.Items, "Open PhraseTrail…").ShortcutKeyDisplayString == "Ctrl+Shift+F23",
                "The tray menu opens settings and help and displays the current shortcut");
            var support = (ToolStripMenuItem)menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Support");
            Require(support.DropDownItems.Count == 1 && !support.DropDownItems[0].Enabled, "Submenu deferred until opening");
            support.ShowDropDown();
            var supportColors = OpenColorMenu(menu, support);
            Require(MenuItem(supportColors.DropDownItems, "Use automatic color").Checked, "Top-level folder defaults to automatic");
            MenuItem(supportColors.DropDownItems, "Orange").PerformClick();
            Require(colors.IndexFor(expected) == PhraseColors.NamedIndex("orange"), "Phrases inherit the parent folder color");
            Require(colors.IndexFor(authoredColor) == PhraseColors.NamedIndex("gray"), "YAML phrase color overrides folder color");

            var database = MenuItem(support.DropDownItems, "Database");
            database.ShowDropDown();
            var phraseItem = MenuItem(database.DropDownItems, expected.Label);
            Require(phraseItem.Image == colors.For(expected) && !phraseItem.HasDropDownItems, "Hovering a phrase has no action submenu");
            phraseItem.PerformClick();
            Require(selected == expected && paste, "Selecting a phrase pastes it");
            var actions = menu.ShowItemMenu(phraseItem, new Point(10, 10));
            MenuItem(actions.Items, "Copy to clipboard").PerformClick();
            Require(selected == expected && !paste, "Copy dispatch from the context menu");
            MenuItem(actions.Items, "Open YAML in editor").PerformClick();
            Require(opened == expected && opened.SourcePath == yaml && File.ReadAllLines(yaml)[opened.SourceLine - 1].Contains(expected.Label),
                "Editor action identifies the exact phrase source");
            MenuItem(actions.Items, "Edit text…").PerformClick();
            Require(edited == expected, "Edit text opens the selected phrase");
            MenuItem(actions.Items, "Espanso entry…").PerformClick();
            Require(editorOpens == 2 && editorMatch == expected, "The tray edits the selected match");
            Require(!actions.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "Edit source YAML…"),
                "The tray uses one menu entry to open the built-in editor");
            Require(!actions.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "Preview"), "The context menu has no duplicate preview command");
            var colorMenu = OpenColorMenu(menu, phraseItem);
            var green = MenuItem(colorMenu.DropDownItems, "Green");
            Require(MenuItem(colorMenu.DropDownItems, "Use folder color").Checked, "Folder default is checked");
            green.PerformClick();
            Require(green.Checked && colors.ChoiceFor(expected) == "green" && phraseItem.Image == green.Image,
                "Choosing a color updates the tray dot and its checkmark");

            var authoredMenu = OpenColorMenu(menu, MenuItem(database.DropDownItems, authoredColor.Label));
            Require(MenuItem(authoredMenu.DropDownItems, "Use YAML color").Checked, "YAML default is checked");
            MenuItem(authoredMenu.DropDownItems, "Use folder color").PerformClick();
            Require(colors.ChoiceFor(authoredColor) == PhraseColors.FolderColor, "Folder color can override a YAML color");
            var databaseColors = OpenColorMenu(menu, database);
            var teal = MenuItem(databaseColors.DropDownItems, "Teal");
            Require(MenuItem(databaseColors.DropDownItems, "Use parent color").Checked, "Subfolder defaults to inheritance");
            teal.PerformClick();
            Require(teal.Checked && colors.IndexFor(authoredColor) == PhraseColors.NamedIndex("teal"),
                "Subfolder color takes precedence over its parent");
            Require(colors.IndexFor(expected) == PhraseColors.NamedIndex("green"), "Individual color takes precedence over both folders");
            menu.Prepare(catalog, "");
            support = MenuItem(menu.Items, "Support");
            support.ShowDropDown();
            database = MenuItem(support.DropDownItems, "Database");
            database.ShowDropDown();
            Require(MenuItem(database.DropDownItems, authoredColor.Label).Image == colors.For(authoredColor),
                "Folder changes refresh cached phrase dots at the next menu opening");
            Require(preferences.MinimumPreviewLines == 10 && preferences.PreviewLines == 500, "Preview defaults to 500 lines");
            MenuItem(menu.Items, "Preview size…").PerformClick();
            Require(preferences.PreviewLines == 12, "Preview size command dispatch");
            var topic = MenuItem(menu.Items, "Topic");
            topic.ShowDropDown();
            var items = MenuItem(topic.DropDownItems, "Items");
            items.ShowDropDown();
            var script = MenuItem(items.DropDownItems, "Script");
            actions = menu.ShowItemMenu(script, new Point(10, 10));
            Require(!MenuItem(actions.Items, "Paste at cursor").Enabled &&
                !MenuItem(actions.Items, "Copy to clipboard").Enabled && MenuItem(actions.Items, "Color").Enabled &&
                MenuItem(actions.Items, "Open YAML in editor").Enabled, "Unsupported expansions can still be colored and edited");
            menu.Prepare(new Catalog(), "Loading phrases…");
            Require(menu.Items[0].Text == "Loading phrases…" && menu.Items.Count == 10, "Menu snapshot replaced");
        }

        var loaded = Catalog.Load(root);
        var reloaded = Find(loaded, expected.Label);
        var reloadedAuthored = Find(loaded, authoredColor.Label);
        preferences = new TrayPreferences(settings);
        Require(preferences.MinimumPreviewLines == 17 && preferences.PreviewLines == 12, "Preview size persists after reloading");
        using (var colors = new PhraseColors(preferences))
        {
            Require(colors.IndexFor(reloaded) == PhraseColors.NamedIndex("green"), "Selected color persists after reloading");
            Require(colors.ChoiceFor(reloadedAuthored) == PhraseColors.FolderColor, "Folder override persists after reloading");
            Require(colors.IndexFor(reloadedAuthored) == PhraseColors.NamedIndex("teal"), "Subfolder color persists after reloading");
            colors.Set(reloadedAuthored.Category, null);
            Require(colors.IndexFor(reloadedAuthored) == PhraseColors.NamedIndex("orange"), "Reset inherits the saved parent color");
            colors.Set(reloaded, PhraseColors.FolderColor);
            colors.Set(reloadedAuthored, null);
        }
        using (var colors = new PhraseColors(new TrayPreferences(settings)))
        {
            Require(colors.ChoiceFor(reloaded) == PhraseColors.FolderColor, "Folder reset persists");
            Require(colors.IndexFor(reloadedAuthored) == PhraseColors.NamedIndex("gray"), "Reset restores the original YAML color");
        }
        Require(File.ReadAllBytes(yaml).SequenceEqual(yamlBefore), "Color changes do not write to Espanso YAML");
    }

    static void CheckProductivity(string root)
    {
        string library = Directory.CreateDirectory(Path.Combine(root, "productivity")).FullName;
        try
        {
            string file = Path.Combine(library, "base.yml"), settings = Path.Combine(library, "preferences.txt");
            File.WriteAllText(file, @"matches:
  - {label: A body, replace: 'cluster status'}
  - {label: B keyword, search_terms: [cluster], replace: 'keyword'}
  - {label: Check cluster, replace: 'partial'}
  - {label: Cluster report, replace: 'prefix'}
  - {label: Clúster, replace: 'exact'}
  - {label: Z trigger, triggers: [run, cluster], replace: 'trigger'}
");
            var child = Directory.CreateDirectory(Path.Combine(library, "Cluster"));
            File.WriteAllText(Path.Combine(child.FullName, "folder.yml"), "matches: [{label: C folder, replace: folder}]\n");
            var catalog = Catalog.Load(library);
            var results = catalog.Search("", " CLUSTER ");
            Require(results.Select(p => p.Label).SequenceEqual(new[] { "Z trigger", "Clúster", "Cluster report",
                "Check cluster", "B keyword", "C folder", "A body" }), "Trigger, title, keyword, folder and body priority");
            Require(catalog.Search("Cluster", "cluster").Single().Label == "C folder" &&
                catalog.Search("", "keyword cluster").Single().Label == "B keyword", "Ranking respects scope and cross-field matching");

            var prefs = new TrayPreferences(settings);
            var first = results.First();
            var last = results.Last();
            foreach (var phrase in results) prefs.Remember(phrase);
            prefs.Remember(first);
            prefs.Remember(last);
            var saved = new TrayPreferences(settings).Recent(catalog.LibraryKey);
            Require(saved.Length == results.Count && saved[0] == last.ColorKey && saved[1] == first.ColorKey &&
                prefs.Recent("another").Length == 0 && !File.ReadAllText(settings).Contains("cluster status"),
                "Recents are unique, persistent, library-specific and contain identifiers only");
            Require(PickerRow.SavedRows(catalog, saved, "cluster").First().Phrase == first, "Search ranks recent results");
            var used = new PhraseActions(prefs.Remember);
            Require(used.Use(new MatchPhrase { Unavailable = "Unavailable", LibraryKey = first.LibraryKey,
                ColorKey = first.ColorKey }, null, true, null).Result == PhraseActionResult.Cancelled &&
                prefs.Recent(catalog.LibraryKey)[0] == last.ColorKey, "Cancelled actions do not enter history");

            using (var session = new CatalogSession(library))
            using (var colors = new PhraseColors(prefs))
            {
                Action noop = () => { };
                bool create = false;
                MatchPhrase chosen = null;
                using (var menu = new TrayBrowseMenu(colors, prefs, save => save(), noop, noop, noop, noop,
                    (phrase, paste) => chosen = phrase, colors.Set, colors.Set, phrase => { }, (phrase, caret) => { },
                    noop, phrase => { }, folder => { }, noop, noop, null, () => create = true))
                {
                    menu.Prepare(catalog, "");
                    MenuItem(menu.Items, "New from clipboard…").PerformClick();
                    Require(create, "Tray exposes clipboard creation");
                    var recent = MenuItem(menu.Items, "Recently used");
                    recent.ShowDropDown();
                    Require(recent.DropDownItems[0].Tag == last, "Tray lists latest phrase first");
                    recent.DropDownItems[0].PerformClick();
                    Require(chosen == last, "Recent tray entries dispatch the original phrase");
                }
                using (var picker = new PickerForm(session, colors, prefs, used, noop, (p, caret) => { }, null, () => create = true))
                {
                    session.Start();
                    WaitForPicker(() => !session.Loading);
                    picker.OpenFor(null);
                    var controls = NestedControls(picker).ToArray();
                    var list = controls.OfType<ListView>().Single();
                    var search = controls.OfType<TextBox>().Single(c => c.AccessibleName == "Search phrases");
                    controls.OfType<Button>().Single(b => b.Text == "Recent").PerformClick();
                    Require(list.VirtualListSize == saved.Length && list.Items[0].Text == last.Label &&
                        !controls.OfType<Button>().Single(b => b.Text == "Move down").Enabled, "Recent view is chronological");
                    search.Text = "cluster";
                    WaitForPicker(() => list.Items[0].Text == first.Label && list.SelectedIndices.Contains(0));
                    create = false;
                    controls.OfType<Button>().Single(b => b.Text == "New from clipboard…").PerformClick();
                    Require(create, "Picker exposes clipboard creation");
                }

                string original = File.ReadAllText(file);
                using (var editor = new MatchEditorForm(session, prefs, path => DialogResult.Cancel))
                {
                    const string text = "Olá 👋\r\n{{literal}}";
                    Require(editor.OpenClipboardDraft(file, text), "Clipboard draft opens");
                    editor.Show();
                    var controls = NestedControls(editor).ToArray();
                    var label = controls.OfType<TextBox>().Single(c => c.AccessibleName == "Match label");
                    var save = controls.OfType<Button>().Single(b => b.Text == "Save");
                    label.Text = "Clipboard test";
                    Require(!editor.OpenClipboardDraft(file, "second") && File.ReadAllText(file) == original,
                        "An unsaved draft can veto another clipboard request");
                    save.PerformClick();
                    var stored = Find(Catalog.Load(library), "Clipboard test");
                    Require(stored.Template == text.Replace("\r\n", "\n") && stored.Unavailable == null && !stored.Interpolate &&
                        stored.Triggers.Length == 0, "Clipboard text saves as a literal, search-only phrase");
                    string newFile = Path.Combine(library, "new.yml");
                    Require(editor.OpenClipboardDraft(newFile, "new text") && !File.Exists(newFile), "New file waits for Save");
                    label.Text = "New clipboard phrase";
                    var tabs = controls.OfType<TabControl>().Single();
                    tabs.SelectedIndex = 3;
                    tabs.SelectedIndex = 1;
                    tabs.SelectedIndex = 0;
                    Require(!File.Exists(newFile) && label.Text == "New clipboard phrase" && save.Enabled,
                        "A new clipboard draft can visit multiple tabs before its first save");
                    save.PerformClick();
                    Require(Find(Catalog.Load(library), "New clipboard phrase").Template == "new text", "Save creates the selected YAML file");
                }
                string before = File.ReadAllText(file);
                MatchPhrase pasted = null;
                using (var editor = new PhraseTextForm(last, 0, p => { }, noop, prefs, (copy, owner) =>
                {
                    pasted = copy;
                    return System.Threading.Tasks.Task.FromResult(PhraseActionResult.CopiedInstead);
                }))
                {
                    editor.Show();
                    var controls = NestedControls(editor).ToArray();
                    var body = controls.OfType<RichTextBox>().Single();
                    body.Text = "Private one-off message";
                    controls.OfType<Button>().Single(b => b.Text == "&Paste working copy").PerformClick();
                    Require(pasted != null && pasted.Template == body.Text && pasted.ColorKey == last.ColorKey &&
                        last.Template == "cluster status" && File.ReadAllText(file) == before &&
                        controls.OfType<Label>().Any(l => l.Text == PhraseActions.CopyFallback) &&
                        controls.OfType<Button>().Single(b => b.Text == "&Save").Enabled,
                        "Working copy sends edited text, retains the draft and reports copy fallback without saving");
                }
                var refreshed = Find(Catalog.Load(library), last.Label);
                string renamed = refreshed.RenameSource.Rename("Renamed recent", prefs);
                Require(prefs.Recent(catalog.LibraryKey)[0] == renamed, "Recent entries follow renames");
                for (int i = 0; i < 25; i++)
                    prefs.Remember(new MatchPhrase { LibraryKey = catalog.LibraryKey, ColorKey = PhraseSource.Revision(i.ToString()) });
                Require(new TrayPreferences(settings).Recent(catalog.LibraryKey).Length == 20, "Bound history to 20 phrases");
                prefs.ClearRecent(catalog.LibraryKey);
                Require(new TrayPreferences(settings).Recent(catalog.LibraryKey).Length == 0, "History can be cleared");
            }
        }
        finally { Directory.Delete(library, true); }
    }

    static void CheckSettings(string root)
    {
        string path = Path.Combine(root, "shortcut-settings.txt");
        string registryPath = @"Software\PhraseTrail-tests-" + Guid.NewGuid().ToString("N");
        const string executable = @"C:\Program Files\PhraseTrail\PhraseTrail.exe";
        var startup = new PickerStartup(executable, registryPath);
        try
        {
            Require(!startup.IsRegistered(), "Startup is off before the user opts in");
            startup.SetRegistered(true);
            using (var key = Registry.CurrentUser.OpenSubKey(registryPath, true))
            {
                Require(startup.IsRegistered() && (string)key.GetValue(TrayProgram.Name) == "\"" + executable + "\" --startup",
                    "Startup uses the quoted executable path and launch flag");
                key.SetValue("Another app", "leave in place");
            }
            startup.SetRegistered(false);
            using (var key = Registry.CurrentUser.OpenSubKey(registryPath))
                Require(!startup.IsRegistered() && key.GetValue("Another app") != null, "Disabling startup removes only PhraseTrail");

            var preferences = new TrayPreferences(path);
            Require(preferences.Shortcut == PickerHotkey.Default, "New profiles use the default shortcut");
            foreach (var combination in new[] { Keys.Control | Keys.V, Keys.Shift | Keys.A, Keys.Shift | Keys.D9, Keys.Shift | Keys.Space })
            {
                Require(!PickerHotkey.IsValid(combination), "Typing and paste shortcuts must be rejected");
                File.WriteAllText(path, "picker-shortcut\t" + (int)combination + Environment.NewLine);
                var rejected = new TrayPreferences(path);
                Require(rejected.Shortcut == PickerHotkey.Default && rejected.RejectedShortcut,
                    "Unsafe saved shortcuts fall back to the default and trigger a warning");
            }
            Require(PickerHotkey.NeedsWarning(Keys.Control | Keys.C) && !PickerHotkey.NeedsWarning(PickerHotkey.Default) &&
                PickerHotkey.IsValid(Keys.Shift | Keys.F3), "Warn on common shortcuts and allow Shift with function keys");
            Require(preferences.PhraseMenuButton == MouseButtons.Left, "Left-click opens the phrases menu by default");
            preferences.SetPreviewSize(12, 72);
            const Keys first = Keys.Control | Keys.Alt | Keys.F21;
            const Keys next = Keys.Control | Keys.Shift | Keys.F22;
            const Keys occupied = Keys.Alt | Keys.Shift | Keys.F23;
            using (var shortcut = new PickerHotkey(() => { }, first))
            using (var blocker = new PickerHotkey(() => { }, occupied))
            {
                Require(shortcut.Registered && blocker.Registered, "Test combinations must be registered with Windows");
                Require(!shortcut.TryChange(occupied, () => { throw new Exception("Unavailable shortcuts must not be saved"); }) &&
                    shortcut.Combination == first, "A shortcut conflict preserves the current shortcut");
                try
                {
                    shortcut.TryChange(next, () => { throw new IOException("Fixture save failure"); });
                    throw new Exception("Expected an error from the settings store");
                }
                catch (IOException) { }
                using (var replacement = new PickerHotkey(() => { }, next))
                    Require(shortcut.Combination == first && replacement.Registered,
                        "A failed save preserves the current shortcut and releases the replacement");

                int trayButtonChanges = 0;
                using (var settings = new TraySettingsForm(startup, shortcut, combination =>
                    shortcut.TryChange(combination, () => preferences.SetShortcut(combination)), preferences, () => trayButtonChanges++))
                {
                    settings.Show();
                    var layout = settings.Controls.OfType<TableLayoutPanel>().Single();
                    var sections = layout.Controls.OfType<GroupBox>().Select(group => group.Controls[0]).ToArray();
                    var launch = sections[0].Controls.OfType<CheckBox>().Single();
                    Require(!launch.Checked, "The startup checkbox shows the stored preference");
                    launch.AccessibilityObject.DoDefaultAction();
                    Require(launch.Checked && startup.IsRegistered(), "Toggling startup on saves the setting immediately");
                    launch.AccessibilityObject.DoDefaultAction();
                    Require(!launch.Checked && !startup.IsRegistered(), "Toggling startup off removes the setting immediately");
                    var keys = sections[1].Controls.OfType<FlowLayoutPanel>().First();
                    var apply = sections[1].Controls.OfType<FlowLayoutPanel>().Last().Controls.OfType<Button>()
                        .Single(button => button.Text == "Apply shortcut");
                    var enabled = sections[1].Controls.OfType<CheckBox>().Single();
                    enabled.Checked = false;
                    apply.PerformClick();
                    Require(!shortcut.Registered && new TrayPreferences(path).Shortcut == Keys.None, "Disabling releases and saves the shortcut");
                    using (var disabled = new PickerHotkey(() => { }, new TrayPreferences(path).Shortcut))
                    using (var available = new PickerHotkey(() => { }, first))
                        Require(!disabled.Registered && available.Registered, "A disabled shortcut stays off after restart");
                    enabled.Checked = true;
                    keys.Controls.OfType<CheckBox>().Single(check => check.Text == "Alt").Checked = false;
                    keys.Controls.OfType<ComboBox>().Single().SelectedItem = Keys.V;
                    Require(!apply.Enabled, "Settings cannot apply Ctrl+V");
                    keys.Controls.OfType<CheckBox>().Single(check => check.Text == "Shift").Checked = true;
                    keys.Controls.OfType<ComboBox>().Single().SelectedItem = Keys.F22;
                    apply.PerformClick();
                    var restored = new TrayPreferences(path);
                    Require(shortcut.Combination == next && restored.Shortcut == next && restored.PreviewLines == 72,
                        "Applying the shortcut replaces it immediately and preserves other preferences on reload");
                    var swap = sections[2].Controls.OfType<CheckBox>().Single();
                    Require(!swap.Checked, "Tray click settings show the default mapping");
                    swap.AccessibilityObject.DoDefaultAction();
                    restored = new TrayPreferences(path);
                    Require(swap.Checked && trayButtonChanges == 1 && restored.PhraseMenuButton == MouseButtons.Right &&
                        restored.PreviewLines == 72 && restored.Shortcut == next, "Swapping tray clicks saves immediately and preserves the other settings");
                    swap.AccessibilityObject.DoDefaultAction();
                    Require(!swap.Checked && trayButtonChanges == 2 && new TrayPreferences(path).PhraseMenuButton == MouseButtons.Left,
                        "Clearing the checkbox restores the default mouse buttons");
                }
                using (var previous = new PickerHotkey(() => { }, first))
                    Require(previous.Registered, "Changing the shortcut releases the old combination");
                using (var help = new TrayHelpForm(shortcut, MouseButtons.Right))
                {
                    string instructions = help.Controls.OfType<RichTextBox>().Single().Text;
                    Require(instructions.Contains(PickerHotkey.Display(next)) &&
                        instructions.Contains("Right-click the tray icon to open the phrases menu") &&
                        instructions.Contains("Left-click the tray icon to open the PhraseTrail window"),
                        "Help shows the active shortcut and swapped tray clicks");
                }
            }
            using (var restarted = new PickerHotkey(() => { }, new TrayPreferences(path).Shortcut))
                Require(restarted.Registered && restarted.Combination == next, "Restart registers the saved shortcut");
            preferences.SetShortcut(PickerHotkey.Default);
            Require(new TrayPreferences(path).Shortcut == PickerHotkey.Default, "Restore the default shortcut");
            File.AppendAllText(path, "picker-shortcut\t" + (int)(Keys.Control | Keys.F12) + Environment.NewLine);
            Require(new TrayPreferences(path).Shortcut == PickerHotkey.Default, "Ignore a reserved shortcut in stored settings");
            File.AppendAllText(path, "phrase-menu-button\tmiddle" + Environment.NewLine);
            Require(new TrayPreferences(path).PhraseMenuButton == MouseButtons.Left, "Ignore an invalid saved mouse button");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(registryPath, false);
            File.Delete(path);
        }
    }

    static void CheckMatchEditor(string root)
    {
        string library = Directory.CreateDirectory(Path.Combine(root, "match-editor")).FullName;
        try
        {
            string path = Path.Combine(library, "base.yml");
            string target = Path.Combine(Directory.CreateDirectory(Path.Combine(library, "Target")).FullName, "other.yaml");
            string preferencesFile = Path.Combine(library, "editor-settings.txt");
            const string neighboringEntry = "  - {label: Neighbor, trigger: ':neighbor', replace: same}";
            var original = String.Join("\r\n", new[] {
                "# Configuration header", "global_vars: []", "matches:", "  # picker-color: purple",
                "  - label: Original # label note", "    triggers:", "      - ':old'",
                "    replace: |- # body note", "      Old body", "    custom: {nested: [one, two]} # keep",
                "  # Neighbor note", neighboringEntry, ""
            });
            File.WriteAllText(path, original, new UTF8Encoding(true));
            const string destination = "matches: [{label: Other, replace: okay}, # last entry\n]\n";
            File.WriteAllText(target, destination);
            var preferences = new TrayPreferences(preferencesFile);
            var file = MatchDocument.Open(library, path);
            Require(file.CanChangeEntries && file.Phrases.Count == 2, "The editor reads block entries with nested fields");
            string oldKey = file.Phrases[0].ColorKey;
            string sourceScope = Catalog.FolderScope(library, file.Phrases[0].Folder);
            preferences.TogglePin(oldKey);
            preferences.Set(oldKey, "red");
            preferences.SetOrder(sourceScope, file.Phrases.Reverse<MatchPhrase>().Select(phrase => phrase.ColorKey));

            var fields = new MatchFields("Edited", "regex", new[] { @":find\d+" }, new[] { "help desk", "é" }, "First\n  👋 # literal");
            byte[] originalBytes = File.ReadAllBytes(path);
            file = file.Edit(0, fields, preferences);
            string backups = MatchBackups.Folder(path);
            Require(File.ReadAllBytes(Directory.GetFiles(backups, "*.bak").Single()).SequenceEqual(originalBytes),
                "The first backup preserves all original bytes including the BOM");
            file.SaveYaml(file.Text, preferences);
            Require(Directory.GetFiles(backups, "*.bak").Length == 1, "An unchanged save creates no backup");
            string currentKey = file.Phrases[0].ColorKey;
            Require(currentKey != oldKey && preferences.OrderFor(TrayPreferences.PinnedScope).Single() == currentKey &&
                preferences.Get(currentKey) == "red" && preferences.OrderFor(sourceScope).Last() == currentKey,
                "Editing the label and trigger preserves pin, color and order");
            Require(file.Yaml.FieldsAt(0).Replacement == fields.Replacement && file.Yaml.FieldsAt(0).Triggers.Single() == fields.Triggers[0],
                "The guided editor round-trips multiline Unicode and escaped regex triggers");
            Require(file.Text.Contains("global_vars: []\r\n") && file.Text.Contains("# label note") &&
                file.Text.Contains("# body note") && file.Text.Contains("custom: {nested: [one, two]} # keep") &&
                file.Text.Contains("  # Neighbor note\r\n" + neighboringEntry + "\r\n") &&
                File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }),
                "Guided editing preserves comments, unknown fields, neighbors, CRLF and BOM");

            file = file.Duplicate(0, preferences);
            Require(file.Phrases.Count == 3 && file.Yaml.SameMatch(0, file.Yaml, 2) &&
                preferences.OrderFor(TrayPreferences.PinnedScope).Single() == file.Phrases[0].ColorKey &&
                preferences.Get(file.Phrases[2].ColorKey) == null, "Duplicate copies YAML and keeps the original tray settings");
            string before = file.Text;
            bool rolledBack = false;
            using (new FileStream(preferencesFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { file.Move(0, MatchDocument.Open(library, target), preferences); }
                catch (IOException) { rolledBack = true; }
            }
            Require(rolledBack && File.ReadAllText(path) == before && File.ReadAllText(target) == destination,
                "A failed move rolls back both YAML files");
            var moved = file.Move(0, MatchDocument.Open(library, target), preferences);
            file = MatchDocument.Open(library, path);
            Require(moved.Phrases.Select(phrase => phrase.Label).SequenceEqual(new[] { "Other", "Edited" }) &&
                file.Phrases.Select(phrase => phrase.Label).SequenceEqual(new[] { "Neighbor", "Edited" }) &&
                moved.Text.Contains("# last entry") && moved.Phrases.Last().PickerColor == "purple" &&
                preferences.OrderFor(TrayPreferences.PinnedScope).Single() == moved.Phrases.Last().ColorKey &&
                preferences.Get(moved.Phrases.Last().ColorKey) == "red" && preferences.OrderFor(sourceScope).Length == 1,
                "Moving the selected duplicate keeps its comments, pin and color and removes its old folder position");
            moved = moved.Delete(1, preferences);
            Require(!preferences.OrderFor(TrayPreferences.PinnedScope).Any() && moved.Phrases.Single().Label == "Other",
                "Deleting a match clears its pin and leaves the other entries");
            moved = moved.Delete(0, preferences);
            Require(moved.Text.Contains("matches: []") && moved.Phrases.Count == 0, "Deleting the last match leaves an empty list");

            var draft = MatchDocument.New(library, Path.Combine(library, "new.yml"));
            Require(!File.Exists(draft.Path), "A new file is only written on save");
            var searchOnly = new MatchFields("Find this", "", new string[0], new[] { "search" }, "search only");
            draft = draft.Add(searchOnly, preferences);
            Require(!Directory.Exists(MatchBackups.Folder(draft.Path)), "Creating a new file needs no backup");
            draft = draft.Add(new MatchFields("", "triggers", new[] { ":x", ":y" }, new string[0], "👋"), preferences);
            draft = draft.Edit(1, new MatchFields("Choice", "trigger", new[] { ":z" }, new[] { "topic" }, "updated"), preferences);
            draft = draft.Edit(1, new MatchFields("Choice", "", new string[0], new string[0], "updated"), preferences);
            Require(draft.Yaml.FieldsAt(0).TriggerMode == "" && draft.Yaml.FieldsAt(1).TriggerMode == "" &&
                draft.Yaml.FieldsAt(1).SearchTerms.Length == 0, "Flow entries support adding, changing and removing trigger and search fields");

            ExpectInvalid(() => draft.SaveYaml("matches: [", preferences));
            ExpectInvalid(() => draft.SaveYaml("matches: [not-a-match]", preferences));
            Require(File.ReadAllText(draft.Path) == draft.Text, "Invalid source YAML leaves the file intact");
            draft = draft.SaveYaml("# YAML editor\nmatches:\n  - label: Advanced\n    form: 'Name [[name]]'\n", preferences);
            Require(draft.Phrases.Single().Fields.Single().Key == "name", "The source editor can save a native Espanso form");
            File.AppendAllText(draft.Path, "# external change\n");
            bool stale = false;
            try { draft.SaveYaml(draft.Text.Replace("Advanced", "Stale edit"), preferences); }
            catch (IOException) { stale = true; }
            Require(stale && File.ReadAllText(draft.Path).EndsWith("# external change\n"), "The source editor rejects stale drafts");
            Require(MatchEditorForm.RestoreLineEndings("a\r\nb\nc\r\n", "a\nb\nc\n", "a\nb\nchanged\n") ==
                "a\r\nb\nchanged\r\n", "Source editing preserves line endings outside the edited region");
            CheckMatchEditorWindow(library, file.Phrases.First(), preferences);
            CheckTriggerConflicts(library, path);
        }
        finally { Directory.Delete(library, true); }
    }

    static void CheckTriggerConflicts(string library, string path)
    {
        var file = MatchDocument.Open(library, path);
        var duplicate = file.StageDuplicate(0);
        Require(file.TriggerWarning(duplicate).Contains(":neighbor"), "Duplicate checks triggers in the same file");
        Require(duplicate.TriggerWarning(duplicate.Updated("# note\n" + duplicate.Text)) == null,
            "Existing duplicates do not warn on unrelated saves");
        var regex = new MatchFields("Pattern", "regex", new[] { ":neighbor" }, new string[0], "abc");
        Require(file.TriggerWarning(file.StageAdd(regex)) == null, "Regex patterns are not typed trigger collisions");
        ExpectInvalid(() => file.StageAdd(new MatchFields("Empty", "trigger", new[] { "  " }, new string[0], "abc")));
        var backupFolder = MatchBackups.Folder(file.Path);
        for (int i = 0; i < 12; i++)
            file = file.SaveYaml(file.Text + "# revision " + i + "\n", null);
        Require(Directory.GetFiles(backupFolder, "*.bak").Length == 10, "Retain only the last ten backups for this path");
        string blocked = Path.Combine(library, "blocked.yml");
        File.WriteAllText(blocked, "matches: []\n");
        File.WriteAllText(MatchBackups.Folder(blocked), "not a directory");
        bool failed = false;
        try { MatchDocument.Open(library, blocked).SaveYaml("# changed\nmatches: []\n", null); }
        catch (IOException) { failed = true; }
        Require(failed && File.ReadAllText(blocked) == "matches: []\n", "A backup failure leaves the original intact");
    }

    static void CheckMatchEditorWindow(string root, MatchPhrase phrase, TrayPreferences preferences)
    {
        var decisions = new Queue<DialogResult>(new[] { DialogResult.Cancel, DialogResult.No, DialogResult.Yes });
        int warnings = 0;
        File.WriteAllText(Path.Combine(root, "conflict.yaml"), "matches: [{trigger: ':x', label: Existing, replace: ok}]\n");
        using (var session = new CatalogSession(root))
        using (var editor = new MatchEditorForm(session, preferences, file => decisions.Dequeue(),
            warning => { Require(warning.Contains(":x") && warning.Contains("conflict.yaml") && warning.Contains("Existing"),
                "Trigger warning identifies conflict"); return ++warnings > 1; }))
        {
            Require(editor.OpenTarget(phrase), "The editor can open a picker selection");
            editor.Show();
            var controls = NestedControls(editor).ToArray();
            var tabs = controls.OfType<TabControl>().Single();
            var label = controls.OfType<TextBox>().Single(control => control.AccessibleName == "Match label");
            var source = controls.OfType<RichTextBox>().Single(control => control.AccessibleName == "Source YAML");
            var save = controls.OfType<Button>().Single(control => control.Text == "Save");
            Require(label.Text == phrase.Label && tabs.SelectedTab.Text == "Match", "The guided editor opens on the selected match");
            string original = File.ReadAllText(phrase.SourcePath);
            label.Text = "Unsaved draft";
            tabs.SelectedIndex = 3;
            Require(tabs.SelectedIndex == 3 && source.Text.Contains("Unsaved draft") && save.Enabled &&
                decisions.Count == 3 && File.ReadAllText(phrase.SourcePath) == original, "Tabs share a draft without prompting or writing");
            string valid = source.Text;
            source.Text = "matches: [";
            tabs.SelectedIndex = 0;
            Require(tabs.SelectedIndex == 3 && source.Text == "matches: [" && save.Enabled, "Invalid YAML stays editable on its tab");
            source.Text = valid.Replace("Unsaved draft", "Edited from YAML");
            tabs.SelectedIndex = 0;
            Require(label.Text == "Edited from YAML" && !editor.ConfirmDraft() && save.Enabled,
                "Cancel keeps edits made across tabs");
            Require(editor.ConfirmDraft() && !save.Enabled && File.ReadAllText(phrase.SourcePath) == original,
                "Discard restores all pages without writing");
            tabs.SelectedIndex = 0;
            Require(label.Text == phrase.Label, "Discard restores the original label");
            label.Text = "Shared draft";
            tabs.SelectedIndex = 3;
            source.Select(source.Text.IndexOf("matches:", StringComparison.Ordinal), 1);
            Require(source.SelectionColor.ToArgb() != source.ForeColor.ToArgb(), "YAML keys are highlighted");
            source.Select(source.TextLength, 0);
            string beforeTyping = source.Text;
            source.SelectedText = "# comment";
            Application.DoEvents();
            Thread.Sleep(300);
            Application.DoEvents();
            Require(source.SelectionStart == source.TextLength && source.SelectionLength == 0, "Highlighting preserves caret");
            source.Undo();
            Require(source.Text == beforeTyping, "Undo removes the edit, not syntax highlighting");
            source.Text = source.Text.Replace("Shared draft", "Saved from YAML");
            tabs.SelectedIndex = 0;
            Require(tabs.SelectedIndex == 0 && label.Text == "Saved from YAML" && editor.ConfirmDraft() && decisions.Count == 0 &&
                File.ReadAllText(phrase.SourcePath).Contains("Saved from YAML"), "Save applies the shared draft when leaving the editor");
            label.Text = "Renamed from editor";
            save.PerformClick();
            Require(MatchDocument.Open(root, phrase.SourcePath).Phrases.Any(item => item.Label == "Renamed from editor"),
                "Using Save in the guided editor writes the source file");
            Require(tabs.TabPages.Cast<TabPage>().Select(page => page.Text).SequenceEqual(new[] { "Match", "Variables", "Forms", "YAML" }),
                "The Forms tab is between Variables and YAML");
            tabs.SelectedIndex = 1;
            AddFixtureVariable(editor);
            Require(save.Enabled && MatchDocument.Open(root, phrase.SourcePath).Yaml.VariablesAt(phrase.SourceIndex).Length == 0,
                "Applying a variable creates a draft without writing the file");
            tabs.SelectedIndex = 2;
            tabs.SelectedIndex = 3;
            Require(source.Text.Contains("stamp") && save.Enabled, "The variable is shared with the YAML view");
            tabs.SelectedIndex = 1;
            save.PerformClick();
            Require(tabs.SelectedTab.Text == "Variables" &&
                MatchDocument.Open(root, phrase.SourcePath).Yaml.VariablesAt(phrase.SourceIndex).Single().Name == "stamp",
                "Saving writes the staged local variable and keeps the Variables tab open");
            var scope = controls.OfType<ComboBox>().Single(control => control.AccessibleName == "Variable scope");
            var variables = controls.OfType<ListView>().Single(control => control.AccessibleName == "Variables");
            scope.SelectedIndex = 1;
            Require(variables.Items.Count == 0, "The globals scope shows the variables defined in the current file");
            tabs.SelectedIndex = 2;
            controls.OfType<Button>().Single(control => control.Text == "Create form").PerformClick();
            WithEditorDialog(editor, "Add prompt…", "Add prompt", dialog =>
            {
                var inputs = NestedControls(dialog).ToArray();
                inputs.OfType<TextBox>().Single(control => control.AccessibleName == "Form field name").Text = "status";
                inputs.OfType<TextBox>().Single(control => control.AccessibleName == "Prompt text").Text = "Status:";
                inputs.OfType<ComboBox>().Single(control => control.AccessibleName == "Form field control").SelectedIndex = 2;
                inputs.OfType<RichTextBox>().Single(control => control.AccessibleName == "Form field default").Text = "Open";
                inputs.OfType<RichTextBox>().Single(control => control.AccessibleName == "Dropdown choices").Text = "Closed\nOpen";
                inputs.OfType<Button>().Single(control => control.Text == "Apply").PerformClick();
                Require(dialog.DialogResult == DialogResult.OK, "The prompt dialog stages dropdown options");
            });
            Require(save.Enabled && MatchDocument.Open(root, phrase.SourcePath).Yaml.FormsAt(phrase.SourceIndex).Length == 0,
                "Creating a form and adding a prompt stage a draft");
            tabs.SelectedIndex = 0;
            tabs.SelectedIndex = 3;
            Require(source.Text.Contains("form_fields:") && save.Enabled && decisions.Count == 0, "The staged form survives tab changes");
            tabs.SelectedIndex = 2;
            WithEditorDialog(editor, "Preview…", "Form preview", dialog =>
            {
                var inputs = NestedControls(dialog).ToArray();
                var sample = inputs.OfType<TextBox>().Single(control => control.AccessibleName == "Rendered text");
                var dropdown = inputs.OfType<ComboBox>().Single();
                Require(sample.Text.Contains("Status: Open") && dropdown.Text == "Open", "The preview loads the dropdown default");
                dropdown.SelectedIndex = 0;
                Require(sample.Text.Contains("Status: Closed"), "The preview updates for a new selection");
                dialog.Close();
            });
            save.PerformClick();
            Require(tabs.SelectedTab.Text == "Forms" &&
                MatchDocument.Open(root, phrase.SourcePath).Yaml.FormsAt(phrase.SourceIndex).Single().GetOptions("status").Default == "Open",
                "Saving writes the form and keeps the Forms tab open");
            tabs.SelectedIndex = 3;
            Require(source.Text.Contains("Renamed from editor") && source.Text.Contains("stamp") && source.Text.Contains("form_fields:") &&
                source.GetLineFromCharIndex(source.SelectionStart) > 0,
                "The YAML tab shows the saved file and locates the selected match");
            source.Text = source.Text.Replace("Renamed from editor", "Renamed in YAML");
            save.PerformClick();
            Require(MatchDocument.Open(root, phrase.SourcePath).Phrases.Any(item => item.Label == "Renamed in YAML"),
                "Using Save in the built-in YAML tab writes the source file");
            string saved = File.ReadAllText(phrase.SourcePath);
            source.Text = source.Text.Replace(":neighbor", ":x");
            tabs.SelectedIndex = 0;
            save.PerformClick();
            Require(warnings == 1 && save.Enabled && File.ReadAllText(phrase.SourcePath) == saved,
                "Declining a cross-file trigger conflict leaves the draft and original intact");
            save.PerformClick();
            Require(warnings == 2 && !save.Enabled && File.ReadAllText(phrase.SourcePath).Contains(":x"),
                "An intentional duplicate needs confirmation");
            var changed = MatchDocument.Open(root, phrase.SourcePath);
            changed.SaveYaml(changed.Text.Replace(":x", ":neighbor"), preferences);
        }
    }

    static void AddFixtureVariable(MatchEditorForm editor)
    {
        WithEditorDialog(editor, "Add variable…", "Add variable", dialog =>
        {
            var fields = NestedControls(dialog).ToArray();
            fields.OfType<TextBox>().Single(control => control.AccessibleName == "Variable name").Text = "stamp";
            fields.OfType<ComboBox>().Single(control => control.AccessibleName == "Variable type").Text = "date";
            fields.OfType<RichTextBox>().Single(control => control.AccessibleName == "Variable parameters").Text = "format: \"%Y-%m-%d\"";
            fields.OfType<Button>().Single(control => control.Text == "Apply").PerformClick();
            Require(dialog.DialogResult == DialogResult.OK, "The variable dialog stages guided fields");
        });
    }

    static void WithEditorDialog(MatchEditorForm editor, string command, string caption, Action<Form> check)
    {
        Exception failure = null;
        bool opened = false;
        using (var timer = new System.Windows.Forms.Timer { Interval = 20 })
        {
            timer.Tick += (s, e) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == caption);
                if (dialog == null) return;
                timer.Stop();
                opened = true;
                try { check(dialog); }
                catch (Exception error) { failure = error; }
                finally { if (dialog.DialogResult == DialogResult.None && !dialog.IsDisposed) dialog.Close(); }
            };
            timer.Start();
            NestedControls(editor).OfType<Button>().Single(button => button.Text == command).PerformClick();
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        Require(opened, "The " + caption + " dialog opens from " + command);
    }

    static void CheckFormYaml()
    {
        const string sibling = "  - {label: Neighbor, replace: Untouched}";
        var plain = new MatchYaml("matches:\r\n  - {label: Reply, trigger: ':reply', replace: Hello}\r\n" + sibling + "\r\n");
        var guided = plain.CreateForm(0).SetFormLayout(0, -1, "Hello [[name]]\nStatus: [[status]]\n[[name]]");
        var initial = new PhraseField { Key = "name", Default = "Guest", Multiline = true };
        var choice = new PhraseField { Key = "status", Default = "Open", Choices = new[] { "Open", "Closed" } };
        guided = guided.SetFormField(0, -1, initial).SetFormField(0, -1, choice);
        var form = guided.FormsAt(0).Single();
        var fields = form.Prompts(form.Layout).ToArray();
        Require(fields.Length == 2 && fields[0].Multiline && fields[0].Default == "Guest" && fields[1].Prompt == "Status:" &&
            fields[1].Choices.SequenceEqual(choice.Choices), "Short forms load text, multiline and static dropdown fields");
        Require(form.Preview(form.Layout, new Dictionary<string, string> { {"name", "Ana"}, {"status", "Closed"} }) ==
            "Hello Ana\nStatus: Closed\nAna", "A repeated placeholder shares one sample value");
        Require(guided.Text.EndsWith(sibling + "\r\n") && guided.Text.Contains("trigger: ':reply'"), "Creating a form preserves neighboring entries and triggers");
        guided = guided.SetFormLayout(0, -1, "Hello [[name]]").RemoveFormField(0, -1, "status");
        Require(!guided.Text.Contains("type: choice") && guided.FormsAt(0).Single().GetOptions("name").Multiline,
            "Removing a field preserves the other field's options");
        ExpectInvalid(() => guided.SetFormField(0, -1, new PhraseField { Key = "status", Default = "Absent", Choices = new[] { "Open" } }));

        const string other = "          keep: {layout: untouched} # other parameter";
        const string feature = "            topics: {type: list, values: [one, two]} # keep list box";
        var verbose = new MatchYaml("matches:\n  - label: Imported\n    replace: '{{pe_form.name}} {{extra}}'\n    vars:\n" +
            "      - name: extra\n        type: clipboard\n      - name: pe_form\n        type: form\n        params:\n" +
            "          layout: |- # layout\n            Name: [[name]]\n            Topics: [[topics]]\n            Team: [[team]]\n" +
            other + "\n          fields:\n            name:\n              # keep field comment\n              default: Original\n" + feature +
            "\n            team: {type: choice, values: '{{teams}}'}\n      - {name: other, type: form, params: {layout: '[[x]]'}}\n");
        int firstForm = verbose.FormsAt(0).First().VariableIndex;
        verbose = verbose.SetFormLayout(0, firstForm, "Customer: [[name]]\nTopics: [[topics]]\nTeam: [[team]]")
            .SetFormField(0, firstForm, new PhraseField { Key = "name", Default = "Guest" });
        form = verbose.FormsAt(0).First();
        Require(verbose.FormsAt(0).Length == 2 && form.GetOptions("name").Default == "Guest" &&
            form.GetOptions("topics") == null && form.GetOptions("team") == null, "A match can expose multiple form variables and preserve advanced fields");
        Require(verbose.Text.Contains("# layout") && verbose.Text.Contains("# keep field comment") &&
            verbose.Text.Contains(other) && verbose.Text.Contains(feature) &&
            verbose.Text.Contains("team: {type: choice, values: '{{teams}}'}") &&
            verbose.Text.Contains("replace: '{{pe_form.name}} {{extra}}'"), "Editing a form variable preserves other parameters and the match replacement");
        Require(form.Preview(form.Layout, new Dictionary<string, string> { {"name", "Sample"} }) == "Sample {{extra}}",
            "A verbose preview substitutes the selected form’s fields into the match’s replacement");
        ExpectInvalid(() => verbose.RemoveFormField(0, firstForm, "name"));
    }

    static void CheckVariableYaml()
    {
        const string sibling = "      - {name: kept, type: clipboard} # sibling\r\n";
        const string untouched = "  - {label: Other, replace: Other, vars: [{name: other, type: clipboard}]}\r\n";
        var source = new MatchYaml("# Header\r\nglobal_vars: [] # globals\r\nmatches:\r\n" +
            "  - label: With variables\r\n    replace: '{{used}}'\r\n    vars:\r\n" +
            "      - name: used # name\r\n        type: echo\r\n        params:\r\n          echo: Hello\r\n" +
            "        extension_field: keep\r\n" + sibling + untouched);
        Require(source.VariablesAt(0).Select(item => item.Name).SequenceEqual(new[] { "used", "kept" }) &&
            source.VariablesAt(-1).Length == 0, "Local and global variables are loaded independently");
        var text = new VariableFields("used", "form", "layout: |-\n  Name [[who]]\nfields:\n  who: {multiline: true}",
            new[] { "kept" }, false);
        var edited = source.SetVariable(0, 0, text);
        var read = edited.VariablesAt(0).First();
        Require(read.Type == "form" && read.Parameters.Contains("Name [[who]]") && read.Parameters.Contains("multiline: true") &&
            read.Dependencies.Single() == "kept" && read.InjectVariables == false, "The editor saves nested parameters and options");
        Require(edited.Text.Contains("name: used # name") && edited.Text.Contains("extension_field: keep\r\n") &&
            edited.Text.Contains(sibling) && edited.Text.EndsWith(untouched), "Editing a variable preserves surrounding YAML and comments");
        var global = new VariableFields("team", "echo", "echo: Team", new string[0], null);
        edited = edited.SetVariable(-1, -1, global);
        Require(edited.VariablesAt(-1).Single().Name == "team" && edited.VariablesAt(1).Single().Name == "other" &&
            edited.Text.Contains("# globals"), "A global can be added without disturbing other variables");
        var date = new VariableFields("today", "date", "format: \"%Y/%m/%d\"", new string[0], null);
        edited = edited.SetVariable(0, -1, date).DeleteVariable(0, 1);
        Require(edited.VariablesAt(0).Select(item => item.Name).SequenceEqual(new[] { "used", "today" }) &&
            edited.Text.EndsWith(untouched), "A block variable list supports appending and deleting exact entries");
        edited = edited.DeleteVariable(1, 0).DeleteVariable(-1, 0).DeleteVariable(0, 1).DeleteVariable(0, 0);
        Require(edited.VariablesAt(0).Length == 0 && edited.VariablesAt(1).Length == 0 && edited.VariablesAt(-1).Length == 0,
            "Removing the last variable leaves an empty list in both YAML styles");
        var inline = new MatchYaml("matches: [{label: Inline, replace: Text}]\n").SetVariable(0, -1, date);
        Require(inline.VariablesAt(0).Single().Type == "date", "A match without vars can acquire a local variable in flow YAML");
        ExpectInvalid(() => inline.SetVariable(0, -1, date));
        ExpectInvalid(() => source.SetVariable(-1, -1, new VariableFields("bad name", "echo", "", new string[0], null)));
        ExpectInvalid(() => source.SetVariable(-1, -1, new VariableFields("valid", "echo", "[1, 2]", new string[0], null)));
    }

    static IEnumerable<Control> NestedControls(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            yield return control;
            foreach (var child in NestedControls(control)) yield return child;
        }
    }

    static void CheckPreview()
    {
        bool truncated;
        int shown;
        string text = "  first\r\n\rthird\nfourth";
        string limited = TrayPreviewPopup.LimitedText(text, 3, out truncated, out shown);
        Require(limited == "  first\r\n\r\nthird" && truncated && shown == 3,
            "Preview preserves indentation and blank lines, and truncates mixed line endings");
        string fiveHundred = String.Join("\n", Enumerable.Range(1, 500));
        TrayPreviewPopup.LimitedText(fiveHundred, 500, out truncated, out shown);
        Require(!truncated && shown == 500, "Exactly 500 lines fit");
        TrayPreviewPopup.LimitedText(fiveHundred + "\n501", 500, out truncated, out shown);
        Require(truncated && shown == 500, "Previews omit the 501st line");
        var phrase = new MatchPhrase { Label = "Sample", Template = fiveHundred + "\n501" };
        using (var workingCopy = new PhraseTextForm(phrase, 0, p => { }, () => { }))
        {
            var layout = (TableLayoutPanel)workingCopy.Controls[0];
            var editor = (RichTextBox)layout.GetControlFromPosition(0, 0);
            var buttons = (FlowLayoutPanel)layout.GetControlFromPosition(0, 1);
            var copy = buttons.Controls.OfType<Button>().Single(button => button.Text == "&Copy selection");
            Require(editor.Lines.Length == 501 && !copy.Enabled, "Working copy contains the full phrase and requires a selection to copy");
            editor.Select(0, 1);
            editor.SelectedText = "edited";
            editor.Select(0, 6);
            Require(copy.Enabled && editor.SelectedText == "edited" && phrase.Template.StartsWith("1\n"),
                "Working copy edits can be selected separately from the original phrase");
        }
        using (var settings = new PreviewSizeForm(17, 12))
            Require(settings.MinimumLines == 17 && settings.LineLimit == 12, "Preview size dialog shows the saved limit");

        using (var preview = new TrayPreviewPopup())
        {
            var areaForSize = Screen.PrimaryScreen.WorkingArea;
            var anchor = new Rectangle(areaForSize.Left, areaForSize.Top, 100, 20);
            var shortPhrase = new MatchPhrase { Label = "Short", Template = "one" };
            preview.SetPhrase(shortPhrase, 10, 500);
            preview.ShowBeside(areaForSize, anchor, anchor, anchor);
            var body = (TextBox)((TableLayoutPanel)preview.Controls[0]).GetControlFromPosition(0, 1);
            Require(body.ClientSize.Height >= 10 * body.Font.Height && body.Text == "one",
                "One-line hover preview has ten lines of usable height without padding the text");
            int height = preview.Height;
            preview.SetPhrase(shortPhrase, 14, 500);
            preview.ShowBeside(areaForSize, anchor, anchor, anchor);
            Require(preview.Height > height && body.ClientSize.Height >= 14 * body.Font.Height, "Changing minimum resizes the same preview");
            preview.SetPhrase(new MatchPhrase { Label = "Two", Template = "one\ntwo" }, 10, 1);
            preview.ShowBeside(areaForSize, anchor, anchor, anchor);
            Require(body.Text == "one" && body.ClientSize.Height >= 10 * body.Font.Height, "Minimum height and text limit work independently");
        }

        var area = new Rectangle(-1000, 0, 1000, 720);
        var cascade = new Rectangle(-500, 180, 480, 440);
        var leaf = new Rectangle(-250, 250, 230, 370);
        var row = new Rectangle(-249, 330, 228, 22);
        var preferred = new Size(470, 850);
        var popup = TrayPreviewPopup.FindBounds(area, cascade, leaf, row, preferred);
        Require(area.Contains(popup) && popup.Right == leaf.Left && popup.Height == area.Height,
            "A tall preview is reachable directly from the leaf even when it overlaps an ancestor menu");

        leaf = new Rectangle(-650, 250, 260, 370);
        row = new Rectangle(-649, 330, 258, 22);
        cascade = new Rectangle(-650, 180, 630, 440);
        popup = TrayPreviewPopup.FindBounds(area, cascade, leaf, row, new Size(470, 100));
        Require(area.Contains(popup) && popup.Right == leaf.Left && popup.Top == row.Top,
            "Prefer the clear side of the leaf and align a short preview with the phrase");

        leaf = area;
        row = new Rectangle(-999, 90, 998, 22);
        popup = TrayPreviewPopup.FindBounds(area, area, leaf, row, preferred);
        Require(area.Contains(popup) && popup.Top == row.Bottom && !popup.IntersectsWith(row),
            "A full-width leaf keeps its preview reachable below the phrase on a narrow screen");
        row.Y = 650;
        popup = TrayPreviewPopup.FindBounds(area, area, leaf, row, preferred);
        Require(area.Contains(popup) && popup.Bottom == row.Top && !popup.IntersectsWith(row),
            "A full-width leaf keeps its preview reachable above a phrase near the monitor bottom");
    }

    static void CheckSave(string root)
    {
        string path = Path.Combine(root, "save.yml");
        string yaml = String.Join("\r\n", new[] {
            "matches:",
            "  - {label: Same, replace: 'Untouched 👋'} # sibling",
            "  - {label: Same, replace: 'Change me'} # saved entry",
            "  # picker-color: purple",
            "  - label: Block",
            "    replace: |- # header",
            "      ",
            "      Initial text",
            "",
            "  - {label: HTML, html: '<b>Html</b>'}",
            "  - {label: Form, form: 'Hello [[name]]'}",
            "  - {label: Anchor, replace: &text 'Shared'}",
            "  - {label: Alias, replace: *text}",
            ""
        });
        File.WriteAllText(path, yaml, new UTF8Encoding(true));
        try
        {
            var catalog = Catalog.Load(root);
            var original = catalog.Phrases.Single(phrase => phrase.Template == "Change me");
            var block = Find(catalog, "Block");
            string edited = "\nNew: \"text\" # 👋\n\tIndented\n\n";
            var source = block.EditableSource.Save(edited);
            string changed = File.ReadAllText(path);
            string originalBlock = "|- # header\r\n      \r\n      Initial text";
            int at = yaml.IndexOf(originalBlock, StringComparison.Ordinal);
            Require(changed.StartsWith(yaml.Substring(0, at), StringComparison.Ordinal) &&
                changed.EndsWith(" # header" + yaml.Substring(at + originalBlock.Length), StringComparison.Ordinal),
                "Only the selected scalar changes, with CRLF, inline comments, and neighboring rows preserved");
            Require(File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }), "Save preserves the UTF-8 BOM");
            Require(Find(Catalog.Load(root), "Block").Template == edited, "Saved Unicode and multiline content round-trips");
            bool stale = false;
            try { original.EditableSource.Save("Stale edit"); }
            catch (InvalidOperationException) { stale = true; }
            Require(stale && File.ReadAllText(path) == changed, "A stale editor leaves the updated file intact");
            source.Save("");
            Require(Find(Catalog.Load(root), "Block").Template == "", "The same working copy can save again and clear a replacement");

            catalog = Catalog.Load(root);
            foreach (string label in new[] { "HTML", "Form", "Anchor", "Alias" })
                Require(Find(catalog, label).EditableSource == null, "Derived or shared text must be edited in the source YAML");
            original = catalog.Phrases.Single(phrase => phrase.Template == "Change me");
            int saves = 0;
            using (var editor = new PhraseTextForm(original, 0, p => { }, () => saves++))
            {
                var layout = (TableLayoutPanel)editor.Controls[0];
                var text = (RichTextBox)layout.GetControlFromPosition(0, 0);
                var buttons = (FlowLayoutPanel)layout.GetControlFromPosition(0, 1);
                var save = buttons.Controls.OfType<Button>().Single(button => button.Text == "&Save");
                editor.Show();
                Require(!save.Enabled, "Save starts disabled with no edits");
                text.Text = "Saved from the editor";
                Require(save.Enabled, "Editing a text replacement enables Save");
                save.PerformClick();
                Require(saves == 1 && !save.Enabled, "Save commits changes and requests a catalog reload");
            }
            catalog = Catalog.Load(root);
            Require(catalog.Phrases.Any(phrase => phrase.Template == "Saved from the editor") &&
                catalog.Phrases.Any(phrase => phrase.Template == "Untouched 👋"), "Save targets the exact selected match in a flow mapping");
            var snapshot = MatchDocument.Open(root, path);
            var entry = snapshot.Phrases.Single(phrase => phrase.Template == "Saved from the editor");
            string external = snapshot.Text + "# external save\n";
            File.WriteAllText(path + ".replacement", external);
            File.Replace(path + ".replacement", path, null);
            bool conflict = false;
            try { snapshot.SaveScalar(entry.SourceIndex, snapshot.Text.Replace(entry.Template, "local"), false, "local", null); }
            catch (IOException) { conflict = true; }
            Require(conflict && File.ReadAllText(path) == external, "A replacement after reading the working copy wins over a stale save");
        }
        finally { File.Delete(path); }
    }

    static void CheckRename(string root)
    {
        string library = Directory.CreateDirectory(Path.Combine(root, "rename-fixture")).FullName;
        string source = Path.Combine(library, @"Notes\Examples\entries.yml");
        string moved = Path.Combine(library, @"Renamed Notes\Examples\entries.yml");
        string topFile = Path.Combine(library, "plain.yml");
        string renamedFile = Path.Combine(library, "Plain Examples.yaml");
        string flat = Path.Combine(library, "flat.yml");
        string profile = Path.Combine(library, "profile.txt");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(source));
            File.WriteAllText(source, String.Join("\r\n", new[] {
                "matches:",
                "  - {label: Same, trigger: ':same', replace: 'Keep me'} # first",
                "  - {label: Same, trigger: ':same', replace: 'Select me'} # second",
                "  - {replace: 'Flow without label'}",
                "  - replace: Block without label",
                "  - label:",
                "    replace: Empty label",
                "  - label: |- # title",
                "      Multiline label",
                "    form: 'Hello [[name]]'",
                "  - label: &shared 'Shared'",
                "    replace: Shared label",
                "  - label: *shared",
                "    replace: Own text",
                ""
            }), new UTF8Encoding(true));
            File.WriteAllText(topFile, "matches: [{label: Plain, replace: Text}]");
            File.WriteAllText(flat, "# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.\n" +
                "matches:\n  # Support / Backup\n  - label: Exported\n    replace: Text\n");
            var preferences = new TrayPreferences(profile);
            var catalog = Catalog.Load(library);
            Require(catalog.Issues.Count == 0, String.Join(", ", catalog.Issues));
            var old = catalog.Phrases.Single(phrase => phrase.Template == "Select me");
            preferences.TogglePin(old.ColorKey);
            preferences.Set(old.ColorKey, "teal");
            string key = old.RenameSource.Rename("Renamed: \"example\" # 👋", preferences);
            string yaml = File.ReadAllText(source);
            Require(yaml.Contains("{label: Same, trigger: ':same', replace: 'Keep me'} # first") &&
                yaml.Contains("trigger: ':same', replace: 'Select me'} # second") &&
                File.ReadAllBytes(source).Take(3).SequenceEqual(new byte[] { 239, 187, 191 }),
                "Renaming a duplicate preserves the target content, trigger, sibling, comment, and encoding");
            preferences = new TrayPreferences(profile);
            Require(preferences.OrderFor(TrayPreferences.PinnedScope).Single() == key && preferences.Get(key) == "teal",
                "Phrase renames preserve pins and color");
            ExpectInvalid(() => old.RenameSource.Rename("Stale name", preferences));
            Require(File.ReadAllText(source) == yaml, "Stale renames preserve the current YAML");

            var titleChanges = new Dictionary<string, string> {
                { "Flow without label", "New flow title" }, { "Block without label", "New block title" },
                { "Empty label", "New empty title" }, { "Multiline label", "New form title" }
            };
            foreach (var rename in titleChanges)
            {
                catalog = Catalog.Load(library);
                Find(catalog, rename.Key).RenameSource.Rename(rename.Value, preferences);
                Require(Find(Catalog.Load(library), rename.Value).Label == rename.Value, "Rename round-trips YAML label " + rename.Key);
            }
            catalog = Catalog.Load(library);
            Require(catalog.Phrases.Where(phrase => phrase.Label == "Shared").All(phrase => phrase.RenameSource == null),
                "Anchored or aliased labels are left for editing in YAML");
            var notes = catalog.Root.Children["Notes"];
            var examples = notes.Children["Examples"];
            var renamedPhrase = catalog.Phrases.Single(phrase => phrase.ColorKey == key);
            var folderLocation = LibraryLocations.ExplorerLocation(library, catalog, new PickerRow(notes));
            var phraseLocation = LibraryLocations.ExplorerLocation(library, catalog, new PickerRow(renamedPhrase));
            var support = catalog.Root.Children["Support"];
            var virtualLocation = LibraryLocations.ExplorerLocation(library, catalog, new PickerRow(support));
            Require(!folderLocation.IsFile && folderLocation.Path == Path.Combine(library, "Notes") &&
                phraseLocation.IsFile && phraseLocation.Path == source && virtualLocation.IsFile && virtualLocation.Path == flat,
                "Explorer opens a physical folder or selects the appropriate YAML file");
            Require(LibraryLocations.BackingEntry(library, catalog, support) == null, "Flat export grouping has no physical folder");
            preferences.SetFolderName(support, "Operations");
            Require(new TrayPreferences(profile).FolderName(support) == "Operations", "A virtual folder's display name is saved");

            preferences.TogglePin(notes.ColorKey);
            preferences.Set(examples.ColorKey, "orange");
            var divider = PickerRow.NewSeparator(catalog.LibraryKey).Key;
            preferences.SetOrder(examples.ColorKey, new[] { key, divider });
            var remapped = LibraryLocations.Rename(library, catalog, notes, folderLocation, "Renamed Notes", preferences);
            var next = Catalog.Load(library);
            var newFolder = next.Root.Children["Renamed Notes"];
            var newExamples = newFolder.Children["Examples"];
            preferences = new TrayPreferences(profile);
            Require(File.Exists(moved) && !File.Exists(source) && newFolder.ColorKey == remapped[notes.ColorKey] &&
                preferences.Get(newExamples.ColorKey) == "orange" &&
                preferences.OrderFor(newExamples.ColorKey).SequenceEqual(new[] { remapped[key], divider }) &&
                preferences.OrderFor(TrayPreferences.PinnedScope).SequenceEqual(new[] { remapped[key], newFolder.ColorKey }),
                "Moving a physical folder preserves descendant colors, order, separators, and pins");

            var yamlGroup = next.Root.Children["plain.yml"];
            var file = LibraryLocations.BackingEntry(library, next, yamlGroup);
            ExpectInvalid(() => LibraryLocations.Rename(library, next, yamlGroup, file, "CON.yml", preferences));
            LibraryLocations.Rename(library, next, yamlGroup, file, "Plain Examples.yaml", preferences);
            Require(File.Exists(renamedFile) && !File.Exists(topFile) &&
                Catalog.Load(library).Root.Children.ContainsKey("Plain Examples.yaml"), "Renaming a YAML group renames the backing file");
        }
        finally
        {
            foreach (string file in new[] { source, moved, topFile, renamedFile, flat, profile })
                if (File.Exists(file)) File.Delete(file);
            foreach (string directory in new[] { Path.GetDirectoryName(source), Path.GetDirectoryName(moved),
                Path.Combine(library, "Notes"), Path.Combine(library, "Renamed Notes"), library })
                if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    static void ExpectInvalid(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected the operation to reject the requested change.");
    }

    static void CheckPicker(string root)
    {
        string settingsPath = root + ".picker-settings";
        Exception failure = null;
        using (var dispatcher = new Control())
        {
            dispatcher.CreateControl();
            dispatcher.BeginInvoke((Action)(() =>
            {
                try { CheckPickerWindow(root, settingsPath); CheckPickerLayout(root, settingsPath); CheckEditorLifecycle(root); CheckDeepNavigation(root); }
                catch (Exception error) { failure = error; }
                finally { Application.ExitThread(); }
            }));
            try { Application.Run(); }
            finally { File.Delete(settingsPath); }
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    static void CheckPickerLayout(string root, string settingsPath)
    {
        Action noop = () => { };
        bool configured = false, chosen = false;
        MatchPhrase source = null;
        Rectangle normal;
        int distance, treeWidth;
        var prefs = new TrayPreferences(settingsPath);
        using (var session = new CatalogSession(root))
        using (var colors = new PhraseColors(prefs))
        {
            session.Start();
            WaitForPicker(() => !session.Loading);
            using (var picker = new PickerForm(session, colors, prefs, new PhraseActions(), () => chosen = true,
                (p, caret) => { }, p => { }, noop, () => configured = true, p => source = p))
            {
                picker.OpenFor(null);
                var controls = NestedControls(picker).ToArray();
                var tree = controls.OfType<TreeView>().Single();
                var list = controls.OfType<ListView>().Single();
                var crumbs = controls.OfType<LinkLabel>().Single();
                var details = controls.OfType<Label>().Single(c => c.AccessibleName == "Phrase details");
                var origin = controls.OfType<Label>().Single(c => c.AccessibleName == "Phrase source");
                var panes = controls.OfType<SplitContainer>().Single(c => c.Name == "FolderSplit");
                var browser = controls.OfType<SplitContainer>().Single(c => c.Name == "PreviewSplit");
                var topic = tree.Nodes[0].Nodes.Cast<TreeNode>().Single(n => n.Text == "Topic");
                tree.SelectedNode = topic;
                Require(crumbs.Text == "Library › Topic" && details.Text.Contains("phrases"), "Selecting a folder updates the list and folder preview");
                tree.SelectedNode = topic.Nodes[0];
                Require(crumbs.Text == "Library › Topic › Items" && tree.SelectedNode.Text == "Items", "Deep tree navigation");
                controls.OfType<Button>().Single(b => b.Text == "&Back").PerformClick();
                Require(tree.SelectedNode == topic, "Back synchronizes the tree");
                tree.SelectedNode = topic.Nodes[0];
                int index = Enumerable.Range(0, list.VirtualListSize).Single(i => list.Items[i].Text.Contains("Café"));
                list.SelectedIndices.Clear();
                list.SelectedIndices.Add(index);
                Require(details.Text.Contains(":a") && details.Text.Contains(":b") && origin.Text.Contains("test.yaml") &&
                    origin.Text.Contains("line "), "Preview shows both triggers and the source location");
                controls.OfType<Button>().Single(b => b.Text == "Settings…").PerformClick();
                var edit = controls.OfType<Button>().Single(b => b.Text.StartsWith("&Edit"));
                edit.PerformClick();
                MenuItem(edit.ContextMenuStrip.Items, "Open source YAML…").PerformClick();
                edit.ContextMenuStrip.Close();
                Require(configured && source != null && source.Label == "Café", "Settings and source actions reach their handlers");
                var more = controls.OfType<Button>().Single(b => b.Text.StartsWith("More"));
                more.PerformClick();
                MenuItem(more.ContextMenuStrip.Items, "Match folder…").PerformClick();
                more.ContextMenuStrip.Close();
                Require(chosen, "More opens the match folder chooser");
                session.Reload();
                WaitForPicker(() => !session.Loading);
                Require(tree.SelectedNode.Text == "Items" && tree.SelectedNode.Tag == session.Current.Root.Children["Topic"].Children["Items"],
                    "Tree selection rebinds to the refreshed catalog");
                picker.Size = picker.MinimumSize;
                Require(list.Width > 100 && controls.OfType<TextBox>().Single(b => b.AccessibleName == "Search phrases").Width > 60 &&
                    controls.OfType<Button>().All(b => !b.Visible || b.Right <= b.Parent.ClientSize.Width),
                    "Primary controls remain usable at the minimum size");
                picker.Size = new Size(950, 510);
                panes.SplitterDistance = 181;
                browser.SplitterDistance = 298;
                normal = picker.Bounds;
                distance = browser.SplitterDistance;
                treeWidth = panes.SplitterDistance;
                picker.Hide();
            }
            var restored = new TrayPreferences(settingsPath);
            using (var picker = new PickerForm(session, colors, restored, new PhraseActions(), noop, (p, caret) => { }))
            {
                picker.OpenFor(null);
                var controls = NestedControls(picker).ToArray();
                var panes = controls.OfType<SplitContainer>().Single(c => c.Name == "FolderSplit");
                var browser = controls.OfType<SplitContainer>().Single(c => c.Name == "PreviewSplit");
                Require(picker.Bounds == normal && Math.Abs(browser.SplitterDistance - distance) <= 2 &&
                    Math.Abs(panes.SplitterDistance - treeWidth) <= 2, "Window and both splitter positions survive reopening");
                controls.OfType<CheckBox>().Single(c => c.Text == "&Folders").Checked = false;
                Require(panes.Panel1Collapsed && browser.Width > 800, "Collapsing the tree releases space for phrases");
                picker.Hide();
            }
            using (var picker = new PickerForm(session, colors, new TrayPreferences(settingsPath), new PhraseActions(), noop, (p, caret) => { }))
            {
                picker.OpenFor(null);
                Require(!NestedControls(picker).OfType<TreeView>().Single().Visible, "Collapsed folder tree stays collapsed");
            }
            restored.Set(PickerForm.LayoutKey, "90000,-90000,920,540,200,5000,1,0");
            using (var picker = new PickerForm(session, colors, new TrayPreferences(settingsPath), new PhraseActions(), noop, (p, caret) => { }))
            {
                picker.OpenFor(null);
                Require(Screen.FromControl(picker).WorkingArea.Contains(picker.Bounds), "Off-screen saved bounds return to a visible monitor");
            }
            int[] ignored;
            Require(!PickerForm.TryReadLayout("broken", out ignored) &&
                !PickerForm.TryReadLayout("0,0,800,400,20,11000,0,0", out ignored), "Malformed layout preferences are ignored");
        }
    }

    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr window, int command);

    static void CheckPickerWindow(string root, string settingsPath)
    {
        MatchPhrase edited = null, matchEditorSelection = null;
        int editCaret = -1;
        var settings = new TrayPreferences(settingsPath);
        string yaml = Path.Combine(root, "Topic", "Items", "test.yaml");
        byte[] before = File.ReadAllBytes(yaml);
        using (var session = new CatalogSession(root))
        using (var colors = new PhraseColors(settings))
        using (var picker = new PickerForm(session, colors, settings, new PhraseActions(), () => { },
            (phrase, caret) => { edited = phrase; editCaret = caret; }, phrase => matchEditorSelection = phrase))
        {
            picker.ShowInTaskbar = false;
            picker.OpenFor(null);
            Require(IsWindowVisible(picker.Handle), "The picker window is visible on first open");
            ShowWindow(picker.Handle, 0); // SW_HIDE, without calling Form.Hide().
            Require(!IsWindowVisible(picker.Handle), "The native picker window is hidden");
            picker.OpenFor(null);
            Require(IsWindowVisible(picker.Handle), "Reopening recovers a hidden native picker window");
            session.Start();
            var layout = (TableLayoutPanel)picker.Controls[0];
            var search = NestedControls(picker).OfType<TextBox>().Single(box => box.AccessibleName == "Search phrases");
            var browser = NestedControls(picker).OfType<SplitContainer>().Single(split => split.Name == "PreviewSplit");
            var list = (ListView)browser.Panel1.Controls[0];
            var preview = NestedControls(picker).OfType<TextBox>().Single(box => box.AccessibleName == "Phrase preview");
            var mouseClick = typeof(Control).GetMethod("OnMouseClick", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic);
            WaitForPicker(() => !session.Loading && list.VirtualListSize != 0);
            mouseClick.Invoke(preview, new object[] { new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0) });
            Require(edited == null, "Clicking the empty preview of a folder does not open an editor");
            var rootRows = Enumerable.Range(0, list.VirtualListSize).Select(index => list.Items[index]);
            Require(rootRows.Any(item => item.Text == "›  Topic") &&
                rootRows.All(item => item.SubItems.Count == 2 && item.Text.StartsWith("›  ")),
                "The library shows immediate folders with the required virtual list columns");
            var buttons = (TableLayoutPanel)layout.GetControlFromPosition(0, 4);
            var pin = buttons.Controls.OfType<Button>().Single(button => button.Text == "Pi&n");
            var edit = buttons.Controls.OfType<Button>().Single(button => button.Text.StartsWith("&Edit"));
            var organization = buttons.Controls.OfType<CheckBox>().Single();
            Require(!NestedControls(picker).OfType<Button>().Single(button => button.Text == "Move up").Visible && !organization.Checked, "Reorder controls start hidden");
            organization.Checked = true;
            var organize = (TableLayoutPanel)layout.GetControlFromPosition(0, 3);
            var moveUp = (Button)organize.GetControlFromPosition(0, 0);
            var moveDown = (Button)organize.GetControlFromPosition(1, 0);
            var divider = (Button)organize.GetControlFromPosition(2, 0);
            var hint = (Label)organize.GetControlFromPosition(3, 0);
            var topic = session.Current.Root.Children["Topic"];
            int topicIndex = rootRows.Single(item => item.Text == "›  Topic").Index;
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(topicIndex);
            Require(edit.Visible && !edit.Enabled, "The Edit menu is disabled on folders");
            MoveSelectedToTop(list);
            Require(list.Items[0].Text == "›  Topic" &&
                new TrayPreferences(settingsPath).OrderFor(session.Current.LibraryKey)[0] == topic.ColorKey,
                "Folder reordering persists per library");
            Require(hint.Visible && hint.Text.Contains("Ctrl+") && moveUp.Visible && !moveUp.Enabled && moveDown.Enabled,
                "The picker shows reorder guidance and enables moves that are in bounds");
            moveDown.PerformClick();
            Require(list.SelectedIndices[0] == 1 && list.Items[1].Text == "›  Topic", "Move down keeps the folder selected");
            moveUp.PerformClick();
            divider.PerformClick();
            Require(list.SelectedIndices[0] == 1 && list.Items[1].Text.All(ch => ch == '─') && list.Items[1].Text.Length > 0 && !pin.Enabled,
                "Adding a separator selects a movable divider below the folder");
            moveDown.PerformClick();
            var stored = new TrayPreferences(settingsPath);
            var restored = PickerRow.FolderRows(session.Current.Root, stored.OrderFor(session.Current.LibraryKey));
            Require(restored[2].IsSeparator, "Folder separators retain moved positions on disk");
            divider.PerformClick();
            Require(!settings.OrderFor(session.Current.LibraryKey).Any(PickerRow.IsSeparatorKey), "Removed separator stays removed");
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(0);
            pin.PerformClick();
            Require(list.Items[0].Text == "›  ★  Topic", "Pin marks a folder in the library");

            search.Text = "Date and form";
            WaitForPicker(() => list.VirtualListSize == 1 && list.Items[0].Text == "Date and form");
            Require(!moveUp.Enabled && !moveDown.Enabled && hint.Text.Contains("Clear search"), "Search explains how to enable moves");
            Require(edit.Enabled, "A result can be edited directly after search");
            var point = preview.GetPositionFromCharIndex(4);
            mouseClick.Invoke(preview, new object[] { new MouseEventArgs(MouseButtons.Right, 1, point.X, point.Y, 0) });
            Require(edited == null, "Right-clicking the preview does not open an editor");
            mouseClick.Invoke(preview, new object[] { new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0) });
            Require(edited != null && edited.Label == "Date and form" && editCaret == 4,
                "Clicking the preview opens the phrase editor at the clicked character");
            edit.PerformClick();
            Require(edit.ContextMenuStrip.Visible, "Edit opens the combined actions");
            MenuItem(edit.ContextMenuStrip.Items, "Edit text…").PerformClick();
            edit.ContextMenuStrip.Close();
            Require(edited != null && edited.Label == "Date and form" && editCaret == 0, "Edit opens the selected result at the beginning");
            edit.PerformClick();
            MenuItem(edit.ContextMenuStrip.Items, "Espanso entry…").PerformClick();
            edit.ContextMenuStrip.Close();
            Require(matchEditorSelection == edited, "The Edit menu opens the selected Espanso entry");
            matchEditorSelection = null;
            list.ContextMenuStrip.Show(list, new Point(10, 10));
            MenuItem(list.ContextMenuStrip.Items, "Espanso entry…").PerformClick();
            Require(matchEditorSelection == edited, "The picker sends the selected match to the guided editor");
            Require(!list.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "Edit source YAML…"),
                "The picker uses one menu entry to open the built-in editor");
            list.ContextMenuStrip.Close();
            picker.Hide();
            picker.OpenFor(null);
            Require(search.Text == "Date and form" && list.SelectedIndices.Count == 1,
                "Reopening preserves the current search and selection");
            pin.PerformClick();
            WaitForPicker(() => list.Items[0].Text == "★  Date and form");
            var navigation = (TableLayoutPanel)layout.GetControlFromPosition(0, 1);
            ((Button)navigation.GetControlFromPosition(4, 0)).PerformClick();
            Require(list.VirtualListSize == 2 && list.Items[0].Text == "›  Topic" && list.Items[1].Text == "Date and form",
                "Pinned shows folders and phrases in pin order");
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(1);
            MoveSelectedToTop(list);
            session.Reload();
            WaitForPicker(() => !session.Loading);
            Require(list.Items[0].Text == "Date and form" &&
                new TrayPreferences(settingsPath).OrderFor(TrayPreferences.PinnedScope).SequenceEqual(new[] { edited.ColorKey, topic.ColorKey }),
                "Pinned order persists after catalog and settings reload");
            Require(list.SelectedIndices.Count == 1 && list.SelectedIndices[0] == 0 && pin.Enabled && pin.Text == "&Unpin",
                String.Format("Reload keeps the moved entry selected and available to unpin (selected index: {0}, {1}, enabled: {2})",
                    list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0], pin.Text, pin.Enabled));
            Action noop = () => { };
            using (var menu = new TrayBrowseMenu(colors, settings, save => { save(); picker.RefreshPreferences(); },
                noop, noop, noop, noop, (phrase, insert) => { }, colors.Set, colors.Set,
                phrase => { }, (phrase, caret) => { }, noop, phrase => picker.OpenContainingFolder(phrase, null),
                folder => picker.OpenFolderSearch(folder, null), noop, noop))
            {
                var catalog = session.Current;
                menu.Prepare(catalog, "");
                var shortcut = (ToolStripMenuItem)menu.Items[0];
                Require(((MatchPhrase)shortcut.Tag).ColorKey == edited.ColorKey && !shortcut.HasDropDownItems, "Pinned phrase is a direct tray action");
                MenuItem(menu.ShowItemMenu(shortcut, new Point(10, 10)).Items, "Add separator below").PerformClick();
                Require(list.VirtualListSize == 3 && list.Items[1].Text.All(ch => ch == '─') && list.Items[1].Text.Length > 0,
                    "Adding a separator from the tray updates the pinned list");
                var savedPins = new TrayPreferences(settingsPath).OrderFor(TrayPreferences.PinnedScope);
                Require(PickerRow.SavedRows(catalog, savedPins, "").ElementAt(1).IsSeparator &&
                    PickerRow.SavedRows(catalog, savedPins, "Date").Count == 1, "Pinned separator persists and search omits dividers");
                menu.Prepare(catalog, "");
                Require(menu.Items[1] is ToolStripSeparator && menu.Items[2].Text == "★  Topic", "Tray shows the saved divider between direct pins");
                var folderShortcut = (ToolStripMenuItem)menu.Items[2];
                Require(menu.Items.OfType<ToolStripMenuItem>().Count(i => i.Tag == folderShortcut.Tag) == 1,
                    "Pinned root folder appears once");
                folderShortcut.ShowDropDown();
                Require(MenuItem(folderShortcut.DropDownItems, "Items").Tag is CatalogFolder, "Pinned folder opens its descendants");
                var sourceFolder = MenuItem(folderShortcut.DropDownItems, "Items");
                sourceFolder.ShowDropDown();
                Require(((MatchPhrase)MenuItem(sourceFolder.DropDownItems, "★  Date and form").Tag).ColorKey == edited.ColorKey, "Original phrase is marked");
                shortcut = (ToolStripMenuItem)menu.Items[0];
                MenuItem(menu.ShowItemMenu(shortcut, new Point(10, 10)).Items, "Remove separator below").PerformClick();
                menu.Prepare(catalog, "");
                shortcut = (ToolStripMenuItem)menu.Items[0];
                MenuItem(menu.ShowItemMenu(shortcut, new Point(10, 10)).Items, "Unpin").PerformClick();
                Require(list.VirtualListSize == 1 && list.Items[0].Text == "›  Topic", "Tray unpin updates the open picker");
                menu.Prepare(catalog, "");
                Require(menu.Items[0].Text == "★  Topic" && menu.Items[1] is ToolStripSeparator, "Tray pin cache refreshes without catalog reload");
                pin.PerformClick();
                menu.Prepare(catalog, "");
                var trayTopic = MenuItem(menu.Items, "Topic");
                Require(menu.Items[0] == trayTopic, "Removing last pin from picker removes tray shortcuts");
                picker.Hide();
                MenuItem(menu.ShowItemMenu(trayTopic, new Point(10, 10)).Items, "Pin").PerformClick();
                picker.OpenFor(null);
                Require(list.VirtualListSize == 1 && list.Items[0].Text == "›  Topic", "Tray pin updates a hidden picker on reopen");
                var roots = catalog.Root.Children.Values.ToArray();
                var a = roots[0]; var promoted = roots[1]; var c = roots[2];
                settings.SetOrder(TrayPreferences.PinnedScope, new[] { promoted.ColorKey });
                settings.SetOrder(catalog.LibraryKey, new[] { a.ColorKey, promoted.ColorKey, PickerRow.NewSeparator(catalog.LibraryKey).Key, c.ColorKey });
                menu.Prepare(catalog, "");
                var originalA = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Tag == a);
                Require(menu.Items[menu.Items.IndexOf(originalA) + 1] is ToolStripSeparator, "Fixture has a visible divider beside a promoted pin");
                MenuItem(menu.ShowItemMenu(originalA, new Point(10, 10)).Items, "Remove separator below").PerformClick();
                Require(settings.OrderFor(catalog.LibraryKey).SequenceEqual(new[] { a.ColorKey, promoted.ColorKey, c.ColorKey }),
                    "Removing the visible separator preserves hidden root positions");
                settings.SetOrder(TrayPreferences.PinnedScope, new[] { edited.ColorKey });
                menu.Prepare(catalog, "");
                var direct = (ToolStripMenuItem)menu.Items[0];
                MenuItem(menu.ShowItemMenu(direct, new Point(10, 10)).Items, "Open containing folder").PerformClick();
                Require(list.Items[list.SelectedIndices[0]].Text.Contains("Date and form") && list.VirtualListSize > 1 &&
                    ((LinkLabel)navigation.GetControlFromPosition(2, 0)).Text == "Library › Topic › Items", "Tray opens the phrase selected in its full folder path");
                search.Text = "Date and form";
                WaitForPicker(() => list.VirtualListSize == 1 && list.Items[0].SubItems[1].Text == "Items");
                var itemMenu = list.ContextMenuStrip;
                itemMenu.Show(list, new Point(4, 4));
                MenuItem(itemMenu.Items, "Open containing folder").PerformClick();
                itemMenu.Close();
                Require(search.Text == "" && list.VirtualListSize > 1 && list.Items[list.SelectedIndices[0]].Text.Contains("Date and form"),
                    "Open containing folder clears even a search within the current folder");
            }

            ((Button)navigation.GetControlFromPosition(3, 0)).PerformClick();
            int supportIndex = Enumerable.Range(0, list.VirtualListSize).Single(index => list.Items[index].Text == "›  Support");
            list.SelectedIndices.Clear();
            list.SelectedIndices.Add(supportIndex);
            RenameFromPicker(list, "Operations");
            Require(list.Items[list.SelectedIndices[0]].Text == "›  Operations", "Renaming a flat export folder refreshes its selected row");
            search.Text = "Operations first";
            WaitForPicker(() => list.VirtualListSize == 1 && list.Items[0].Text == "Flat first");
            RenameFromPicker(list, "Flat first renamed");
            WaitForPicker(() => !session.Loading && list.VirtualListSize == 1 && list.Items[0].Text == "Flat first renamed");
            Require(list.Items[0].SubItems[1].Text == "Operations › Database",
                "The main window shows the renamed phrase and searches under the folder's new display name");
        }
        Require(File.ReadAllBytes(yaml).SequenceEqual(before), "Pinning and reordering leave the source YAML untouched");
    }

    static void RenameFromPicker(ListView list, string name)
    {
        var menu = list.ContextMenuStrip;
        menu.Show(list, new Point(4, 4));
        Require(MenuItem(menu.Items, "Open in File Explorer").Enabled, "Explorer is available from the selected row menu");
        bool submitted = false;
        using (var timer = new System.Windows.Forms.Timer { Interval = 25 })
        {
            timer.Tick += (sender, args) =>
            {
                var dialog = Application.OpenForms.OfType<RenameEntryForm>().FirstOrDefault(form => form.Visible);
                if (dialog == null) return;
                timer.Stop();
                dialog.Controls.OfType<Panel>().Single(panel => !(panel is FlowLayoutPanel)).Controls.OfType<TextBox>().Single().Text = name;
                submitted = true;
                dialog.AcceptButton.PerformClick();
            };
            timer.Start();
            MenuItem(menu.Items, "Rename…").PerformClick();
            menu.Close();
        }
        Require(submitted, "The main window's Rename action opens the rename dialog");
    }

    // Exercise the same modal choices for window close and the tray exit preflight.
    static void ChooseDraftButtons(Action action, params string[] choices)
    {
        var pending = new Queue<string>(choices);
        using (var timer = new System.Windows.Forms.Timer { Interval = 25 })
        {
            timer.Tick += (sender, args) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Unsaved changes" && form.Visible);
                if (dialog == null) return;
                var buttons = ((TableLayoutPanel)dialog.Controls[0]).Controls.OfType<FlowLayoutPanel>().Single();
                var choice = pending.Dequeue();
                buttons.Controls.OfType<Button>().Single(b => b.Text == choice).PerformClick();
            };
            timer.Start();
            action();
            Require(pending.Count == 0, "Each dirty draft offers the requested close choice");
        }
    }

    static void CheckEditorLifecycle(string root)
    {
        string file = Path.Combine(root, "review-edits.yml"), settingsPath = root + ".edit-settings";
        File.WriteAllText(file, "# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.\nmatches:\n" +
            "  - {label: Lifecycle, replace: first}\n  - {label: Lifecycle, replace: second}\n" +
            "  # Support / Replication / Examples\n  - label: Deep A\n    replace: one\n" +
            "  # Support / Backup / Examples\n  - label: Deep B\n    replace: two\n");
        try
        {
            var prefs = new TrayPreferences(settingsPath);
            using (var session = new CatalogSession(root))
            {
                int completed = 0;
                session.Changed += () => { if (!session.Loading) completed++; };
                session.Start();
                WaitForPicker(() => completed == 1);
                Require(Find(session.Current, "Deep A").Category.ShortPath == "Replication › Examples" &&
                    Find(session.Current, "Deep B").Category.ShortPath == "Backup › Examples",
                    "Repeated leaf names show the shortest unambiguous folder paths");
                var pair = session.Current.Phrases.Where(p => p.Label == "Lifecycle").OrderBy(p => p.SourceLine).ToArray();
                prefs.TogglePin(pair[0].ColorKey);
                prefs.Set(pair[0].ColorKey, "red");
                prefs.Set(pair[1].ColorKey, "green");
                prefs.SetOrder(pair[0].Category.ColorKey, pair.Reverse().Select(p => p.ColorKey));
                // A locked settings file must leave both the original YAML and the saved identities usable.
                byte[] before = File.ReadAllBytes(file);
                bool rolledBack = false;
                using (new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { pair[0].EditableSource.Save("second", prefs); }
                    catch (IOException) { rolledBack = true; }
                }
                Require(rolledBack && File.ReadAllBytes(file).SequenceEqual(before), "Failed settings migration restores the original YAML");
                // Drain the watch events from the simulated failure before counting a successful save.
                var rollbackSettled = Stopwatch.StartNew();
                WaitForPicker(() => rollbackSettled.ElapsedMilliseconds > 850 && !session.Loading);
                int beforeSave = completed;
                using (var first = new PhraseTextForm(pair[0], 0, p => { }, session.ScheduleReload, prefs))
                using (var second = new PhraseTextForm(pair[1], 0, p => { }, session.ScheduleReload, prefs))
                {
                    first.Show(); second.Show();
                    var body = (RichTextBox)((TableLayoutPanel)first.Controls[0]).GetControlFromPosition(0, 0);
                    var other = (RichTextBox)((TableLayoutPanel)second.Controls[0]).GetControlFromPosition(0, 0);
                    body.Text = "second";
                    other.Text = "separate unfinished draft";
                    ChooseDraftButtons(() => Require(!TrayContext.CanCloseWorkingCopies(new[] { second, first }), "Keep editing vetoes tray exit"),
                        "Discard", "Keep editing");
                    Require(!first.IsDisposed && !second.IsDisposed && other.Text == "separate unfinished draft",
                        "Canceling tray exit preserves every unclosed draft");
                    ChooseDraftButtons(() => second.Close(), "Discard");
                    Require(second.IsDisposed && !File.ReadAllText(file).Contains("separate unfinished draft"), "Discard leaves the saved phrase intact");
                    ChooseDraftButtons(() => first.Close(), "Keep editing");
                    Require(!first.IsDisposed && body.Text == "second", "Cancel close preserves edited text");
                    ChooseDraftButtons(() => first.Close(), "Save");
                    Require(first.IsDisposed, "Successful save on close dismisses the editor");
                }
                WaitForPicker(() => completed >= beforeSave + 1);
                var settle = Stopwatch.StartNew();
                WaitForPicker(() => settle.ElapsedMilliseconds > 850);
                Require(completed == beforeSave + 1, "An editor save and its watcher notifications produce one reload");
                var savedPair = session.Current.Phrases.Where(p => p.Label == "Lifecycle").OrderBy(p => p.SourceLine).ToArray();
                var stored = new TrayPreferences(settingsPath);
                Require(savedPair.All(p => p.Template == "second") && savedPair[0].ColorKey != savedPair[1].ColorKey &&
                    stored.OrderFor(TrayPreferences.PinnedScope).SequenceEqual(new[] { savedPair[0].ColorKey }) &&
                    stored.Get(savedPair[0].ColorKey) == "red" && stored.Get(savedPair[1].ColorKey) == "green" &&
                    stored.OrderFor(savedPair[0].Category.ColorKey).SequenceEqual(savedPair.Reverse().Select(p => p.ColorKey)),
                    "The edited duplicate and its sibling retain separate pins, colors and positions on disk");
                File.AppendAllText(file, "  - {label: External update, replace: external}\n");
                WaitForPicker(() => session.Current.Phrases.Any(p => p.Label == "External update"));
            }
        }
        finally { File.Delete(file); File.Delete(settingsPath); }
    }

    static ToolStripMenuItem Highlight(TrayBrowseMenu menu)
    {
        Rectangle bounds;
        return TrayHoverPreview.FindHighlight(menu, out bounds);
    }

    static void CheckDeepNavigation(string root)
    {
        string folder = Directory.CreateDirectory(root + ".deep").FullName;
        string yaml = Path.Combine(folder, "deep.yml"), settingsPath = root + ".deep-settings";
        string[] branches = { "Backup", "Replication" };
        var lines = new List<string> { "# Exported from PhraseExpress. Find labeled phrases in the Espanso search bar.", "matches:" };
        foreach (string branch in branches)
        {
            lines.Add("  # Support / Production / Servers / Operations / Runbooks / " + branch + " / Examples");
            lines.Add("  - label: Checklist");
            lines.Add("    replace: checklist");
            for (int i = 0; i < 80; i++)
            {
                lines.Add("  - label: Step " + i.ToString("00"));
                lines.Add("    replace: " + branch + " example " + i);
            }
        }
        File.WriteAllLines(yaml, lines);
        try
        {
            var prefs = new TrayPreferences(settingsPath);
            Action noop = () => { };
            using (var session = new CatalogSession(folder))
            using (var colors = new PhraseColors(prefs))
            using (var picker = new PickerForm(session, colors, prefs, new PhraseActions(), noop, (p, caret) => { }))
            using (var menu = new TrayBrowseMenu(colors, prefs, save => { save(); picker.RefreshPreferences(); },
                noop, noop, noop, noop, (p, paste) => { }, colors.Set, colors.Set, p => { }, (p, i) => { }, noop,
                p => picker.OpenContainingFolder(p, null), f => picker.OpenFolderSearch(f, null), noop, noop))
            {
                picker.ShowInTaskbar = false;
                picker.OpenFor(null);
                session.Start();
                WaitForPicker(() => !session.Loading && session.Current.Phrases.Count == 162);
                var catalog = session.Current;
                var duplicatePins = catalog.Phrases.Where(p => p.Label == "Checklist").ToList();
                foreach (var p in duplicatePins) { prefs.TogglePin(p.ColorKey); prefs.TogglePin(p.Category.ColorKey); }
                var leaf = duplicatePins.Single(p => p.Folder.Contains("Backup")).Category;
                var path = new Stack<CatalogFolder>();
                for (var f = leaf; f.Parent != null; f = f.Parent) path.Push(f);
                Require(path.Count == 7, "Deep fixture has seven nested folders");
                var step = leaf.Phrases.Single(p => p.Label == "Step 45");
                menu.Prepare(catalog, "");
                menu.Show(new Point(18, 24));
                var pins = menu.Items.OfType<ToolStripMenuItem>().Take(4).ToList();
                Require(pins.Select(i => i.Text).Distinct().Count() == 4 && pins.All(i => i.Text.Contains("(")) &&
                    pins.Any(i => i.Text.Contains("Backup")) && pins.Any(i => i.Text.Contains("Replication")),
                    "Direct phrase and folder pins with duplicate names have distinct visible labels");
                ToolStripItemCollection children = menu.Items;
                ToolStripMenuItem deepest = null;
                foreach (var f in path)
                {
                    deepest = children.OfType<ToolStripMenuItem>().Single(i => i.Tag == f);
                    deepest.Select();
                    deepest.ShowDropDown();
                    children = deepest.DropDownItems;
                }
                var page = children.OfType<ToolStripMenuItem>().Single(i => i.Tag is Predicate<string> && ((Predicate<string>)i.Tag)(step.ColorKey));
                page.Select();
                page.ShowDropDown();
                var original = page.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Tag == step);
                original.Select();
                var actions = menu.ShowItemMenu(original, new Point(30, 30));
                Require(!menu.Visible && actions.Visible, "The action menu opens for the selected deep phrase");
                typeof(ToolStripDropDown).GetMethod("ProcessDialogKey", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic).Invoke(actions, new object[] { Keys.Escape });
                WaitForPicker(() => menu.Visible && Highlight(menu) != null && Highlight(menu).Tag == step);
                foreach (var choice in new[] { "Pin", "Color", "Unpin" })
                {
                    actions = menu.ShowItemMenu(Highlight(menu), new Point(30, 30));
                    if (choice == "Color")
                    {
                        var color = MenuItem(actions.Items, "Color");
                        color.ShowDropDown();
                        MenuItem(color.DropDownItems, "Teal").PerformClick();
                    }
                    else MenuItem(actions.Items, choice).PerformClick();
                    if (actions.Visible) actions.Close(ToolStripDropDownCloseReason.ItemClicked);
                    WaitForPicker(() => menu.Visible && Highlight(menu) != null && Highlight(menu).Tag == step);
                    Require(Highlight(menu).Owner != menu, "Organizing keeps the original folder and page");
                }
                Require(prefs.Get(step.ColorKey) == "teal" && !prefs.OrderFor(TrayPreferences.PinnedScope).Contains(step.ColorKey),
                    "Color, pin and unpin persist while browsing");
                var direct = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Tag == duplicatePins[0]);
                actions = menu.ShowItemMenu(direct, new Point(30, 30));
                MenuItem(actions.Items, "Unpin").PerformClick();
                if (actions.Visible) actions.Close(ToolStripDropDownCloseReason.ItemClicked);
                WaitForPicker(() => menu.Visible && Highlight(menu) != null && Highlight(menu).Tag == duplicatePins[0]);
                Require(Highlight(menu).Owner != menu, "Unpinning a direct shortcut restores its original library row");
                var pinnedFolder = menu.Items.OfType<ToolStripMenuItem>().First(i => i.Tag == leaf);
                actions = menu.ShowItemMenu(pinnedFolder, new Point(30, 30));
                Require(actions.Items[0].Text == "Open in picker", "Folder search is the first tray action");
                MenuItem(actions.Items, "Open in picker").PerformClick();
                actions.Close();
                var layout = (TableLayoutPanel)picker.Controls[0];
                var search = NestedControls(picker).OfType<TextBox>().Single(box => box.AccessibleName == "Search phrases");
                var list = NestedControls(picker).OfType<ListView>().Single();
                var nav = (TableLayoutPanel)layout.GetControlFromPosition(0, 1);
                var crumbs = (LinkLabel)nav.GetControlFromPosition(2, 0);
                var back = (Button)nav.GetControlFromPosition(0, 0);
                Require(search.Focused && crumbs.Text.EndsWith("Backup › Examples"), "Folder search opens at the selected location with typing focus");
                search.Text = "Step";
                WaitForPicker(() => list.VirtualListSize == 80);
                list.SelectedIndices.Clear();
                list.SelectedIndices.Add(45);
                list.TopItem = list.Items[41];
                int top = list.TopItem.Index;
                var context = list.ContextMenuStrip;
                context.Show(list, new Point(2, 2));
                var first = context.Items.OfType<ToolStripMenuItem>().Where(i => i.Available).Take(3).Select(i => i.Text);
                Require(first.SequenceEqual(new[] { "Paste at cursor", "Copy to clipboard", "Edit text…" }), "Primary phrase actions match tray order");
                MenuItem(context.Items, "Open containing folder").PerformClick();
                context.Close();
                back.PerformClick();
                WaitForPicker(() => search.Text == "Step" && list.VirtualListSize == 80 && list.SelectedIndices.Contains(45));
                Require(list.TopItem.Index == top, "Back restores the exact scroll position");
                Require(crumbs.Links.Count == 7, "Every ancestor has a clickable breadcrumb");
                crumbs.AccessibilityObject.GetChild(2).DoDefaultAction();
                WaitForPicker(() => crumbs.Text == "Library › Support › Production");
                picker.OpenFolderSearch(leaf.Parent, null);
                search.Text = "Step";
                WaitForPicker(() => list.VirtualListSize == 80);
                Require(list.Items[0].SubItems[1].Text.Contains("Backup"), "Search includes descendants and excludes the sibling branch");
                ((Button)nav.GetControlFromPosition(4, 0)).PerformClick();
                picker.OpenContainingFolder(duplicatePins[0], null);
                back.PerformClick();
                WaitForPicker(() => crumbs.Text == "Pinned" && list.VirtualListSize == 3);
            }
        }
        finally { File.Delete(yaml); File.Delete(settingsPath); Directory.Delete(folder); }
    }

    static void MoveSelectedToTop(ListView list)
    {
        var menu = list.ContextMenuStrip;
        menu.Show(list, new Point(4, 4));
        MenuItem(MenuItem(menu.Items, "Move").DropDownItems, "Move to top").PerformClick();
        menu.Close();
    }

    static void WaitForPicker(Func<bool> ready)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ready() && elapsed.ElapsedMilliseconds < 5000)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Require(ready(), "Picker did not refresh in time");
    }

    static ToolStripMenuItem OpenColorMenu(TrayBrowseMenu menu, ToolStripMenuItem item)
    {
        var actions = menu.ShowItemMenu(item, new Point(10, 10));
        var color = MenuItem(actions.Items, "Color");
        color.ShowDropDown();
        return color;
    }

    static ToolStripMenuItem MenuItem(ToolStripItemCollection items, string label)
    {
        return items.OfType<ToolStripMenuItem>().Single(i => i.Text == label);
    }
}
