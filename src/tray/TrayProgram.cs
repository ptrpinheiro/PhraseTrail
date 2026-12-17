using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;

internal static class TrayProgram
{
    internal const string Name = "PhraseTrail";
    // Keep the existing settings directory and instance mutex across the rename.
    internal static readonly string PreferencesFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EspansoPhrasePicker", "match-folder.txt");
    internal static readonly string TrayPreferencesFile = Path.Combine(Path.GetDirectoryName(PreferencesFile), "phrase-colors.txt");

    [STAThread]
    internal static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool fromStartup = args.Length == 1 && args[0] == PickerStartup.Argument;
        bool first;
        using (var instance = new Mutex(true, @"Local\EspansoPhrasePicker", out first))
        {
            if (!first)
            {
                if (!fromStartup)
                    MessageBox.Show("The picker is running in the notification area.", Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                string folder = args.Length == 0 || fromStartup ? DefaultFolder() : Path.GetFullPath(args[0]);
                using (var app = new TrayContext(folder))
                    Application.Run(app);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    static string DefaultFolder()
    {
        string saved = null;
        try { saved = File.ReadAllText(PreferencesFile).Trim(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        if (Directory.Exists(saved)) return saved;
        string config = Environment.GetEnvironmentVariable("ESPANSO_CONFIG_DIR");
        if (String.IsNullOrWhiteSpace(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "espanso");
        return Path.GetFullPath(Path.Combine(config, "match"));
    }
}

internal sealed class TrayContext : ApplicationContext
{
    readonly WindowsPaste windows = new WindowsPaste();
    readonly Control dispatcher = new Control();
    readonly TrayPreferences preferences = new TrayPreferences(TrayProgram.TrayPreferencesFile);
    readonly PhraseColors colors;
    readonly PhraseActions actions;
    readonly List<PhraseTextForm> workingCopies = new List<PhraseTextForm>();
    readonly NotifyIcon tray;
    readonly TrayBrowseMenu menu;
    readonly PickerForm picker;
    readonly CatalogSession catalog;
    readonly PickerHotkey shortcut;
    readonly Icon icon, trayIcon;
    MatchEditorForm matchEditor;
    PasteTarget menuTarget;
    bool showingDialog;

    internal TrayContext(string folder)
    {
        dispatcher.CreateControl();
        using (var artwork = typeof(TrayProgram).Assembly.GetManifestResourceStream("PhraseTrail.ico"))
            icon = artwork == null ? (Icon)SystemIcons.Application.Clone() : new Icon(artwork);
        trayIcon = new Icon(icon, SystemInformation.SmallIconSize);
        colors = new PhraseColors(preferences);
        catalog = new CatalogSession(folder);
        actions = new PhraseActions(RecordUse);
        picker = new PickerForm(catalog, colors, preferences, actions, ChooseFolder,
            (phrase, caret) => OpenTextEditor(phrase, caret, picker.Destination), OpenMatchEditor, CreateFromClipboard,
            ConfigureSettings, OpenYaml) { Icon = icon };
        shortcut = new PickerHotkey(ShowPicker, preferences.Shortcut);
        menu = new TrayBrowseMenu(colors, preferences, SaveMenuLayout, OpenSearchFromMenu,
            () => dispatcher.BeginInvoke((Action)ChooseFolder), catalog.Reload, RequestExit, UseFromMenu,
            (phrase, choice) => SaveColor(() => colors.Set(phrase, choice)),
            (category, choice) => SaveColor(() => colors.Set(category, choice)), OpenYaml, (phrase, caret) => OpenTextEditor(phrase, caret, menuTarget),
            () => dispatcher.BeginInvoke((Action)ConfigurePreview), (phrase) =>
            {
                var target = menuTarget;
                dispatcher.BeginInvoke((Action)(() => picker.OpenContainingFolder(phrase, target)));
            }, folderToSearch =>
            {
                var target = menuTarget;
                dispatcher.BeginInvoke((Action)(() => picker.OpenFolderSearch(folderToSearch, target)));
            }, () => dispatcher.BeginInvoke((Action)ConfigureSettings),
            () => dispatcher.BeginInvoke((Action)OpenHelp), OpenMatchEditor, CreateFromClipboard);
        UpdateMenuShortcut();
        menu.Opening += (sender, args) =>
        {
            if (actions.Busy || showingDialog) { args.Cancel = true; return; }
            if (!menu.RestoringLocation) menuTarget = windows.Capture();
            string message = catalog.Loading ? "Loading phrases…" : (catalog.Current.Issues.Count == 0
                ? "No phrases in the match folder" : "Could not load the match folder");
            menu.Prepare(catalog.Current, message);
        };
        tray = new NotifyIcon { Icon = trayIcon, Text = TrayBuild.Tooltip };
        UpdateTrayMenuButton();
        tray.MouseClick += HandleTrayClick;
        tray.Visible = true;
        if (!shortcut.Registered && shortcut.Combination != Keys.None)
            Notify(PickerHotkey.Display(shortcut.Combination) + " is unavailable. Choose another shortcut in Settings.", ToolTipIcon.Warning);
        else if (shortcut.Registered && preferences.RejectedShortcut)
            Notify("The saved shortcut is no longer allowed. Using " + PickerHotkey.Display(shortcut.Combination) + " instead.", ToolTipIcon.Warning);
        catalog.Start();
    }

    void UpdateTrayMenuButton()
    {
        // NotifyIcon opens its attached context menu automatically on right-click.
        tray.ContextMenuStrip = preferences.PhraseMenuButton == MouseButtons.Right ? menu : null;
    }

    void HandleTrayClick(object sender, MouseEventArgs args)
    {
        if (showingDialog || actions.Busy || (args.Button != MouseButtons.Left && args.Button != MouseButtons.Right)) return;
        if (args.Button != preferences.PhraseMenuButton) ShowPicker();
        else if (args.Button == MouseButtons.Left) menu.ShowFromTray(Cursor.Position);
    }

    void OpenSearchFromMenu()
    {
        var target = menuTarget;
        dispatcher.BeginInvoke((Action)(() => picker.OpenFor(target)));
    }

    void ShowPicker()
    {
        if (showingDialog) return;
        var target = menu.Visible ? menuTarget : windows.Capture();
        if (menu.Visible) menu.Close();
        picker.OpenFor(target);
    }

    void ChooseFolder()
    {
        if (actions.Busy) return;
        using (var dialog = new FolderBrowserDialog { Description = "Choose the Espanso match folder or an exported match folder.",
            SelectedPath = catalog.DirectoryPath, ShowNewFolderButton = false })
        {
            var result = picker.Visible ? dialog.ShowDialog(picker) : dialog.ShowDialog();
            if (result != DialogResult.OK) return;
            bool changed = !String.Equals(catalog.DirectoryPath, dialog.SelectedPath, StringComparison.OrdinalIgnoreCase);
            if (changed && matchEditor != null && !matchEditor.ConfirmDraft()) return;
            catalog.UseFolder(dialog.SelectedPath);
            if (changed && matchEditor != null) matchEditor.MatchFolderChanged();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TrayProgram.PreferencesFile));
                File.WriteAllText(TrayProgram.PreferencesFile, dialog.SelectedPath);
            }
            catch (IOException) { Notify("Match folder changed for this session.", ToolTipIcon.Info); }
            catch (UnauthorizedAccessException) { Notify("Match folder changed for this session.", ToolTipIcon.Info); }
        }
    }

    void RequestExit()
    {
        if (showingDialog) return;
        showingDialog = true;
        try
        {
            if (CanCloseWorkingCopies(workingCopies.ToArray()) && (matchEditor == null || matchEditor.ConfirmDraft()))
                ExitThread();
        }
        finally { showingDialog = false; }
    }

    internal static bool CanCloseWorkingCopies(IEnumerable<PhraseTextForm> editors)
    {
        foreach (var editor in editors)
            if (!editor.IsDisposed && !editor.ConfirmClose()) return false;
        return true;
    }

    void SaveMenuLayout(Action save)
    {
        try
        {
            save();
            picker.RefreshPreferences();
        }
        catch (IOException) { Notify("Could not save the menu layout. Try again.", ToolTipIcon.Warning); }
        catch (UnauthorizedAccessException) { Notify("Could not write to the picker settings.", ToolTipIcon.Warning); }
    }

    void SaveColor(Action save)
    {
        try
        {
            save();
            picker.RefreshColors();
        }
        catch (IOException) { Notify("Could not save the color. Try again.", ToolTipIcon.Warning); }
        catch (UnauthorizedAccessException) { Notify("Could not write the color settings.", ToolTipIcon.Warning); }
    }

    void UseFromMenu(MatchPhrase phrase, bool paste)
    {
        var target = menuTarget;
        dispatcher.BeginInvoke((Action)(async () => await ApplyPhrase(phrase, target, paste)));
    }

    void RecordUse(MatchPhrase phrase)
    {
        try { preferences.Remember(phrase); }
        catch (IOException) { Notify("Could not save recent history.", ToolTipIcon.Warning); }
        catch (UnauthorizedAccessException) { Notify("Could not write recent history.", ToolTipIcon.Warning); }
        if (picker.Visible) dispatcher.BeginInvoke((Action)picker.RefreshPreferences);
    }

    void OpenTextEditor(MatchPhrase phrase, int caret, PasteTarget target)
    {
        dispatcher.BeginInvoke((Action)(() =>
        {
            var editor = new PhraseTextForm(phrase, caret, OpenYaml, catalog.ScheduleReload, preferences,
                (copy, owner) => actions.Use(copy, target, true, owner));
            workingCopies.Add(editor);
            editor.FormClosed += (s, e) => workingCopies.Remove(editor);
            editor.Show();
        }));
    }

    void CreateFromClipboard()
    {
        dispatcher.BeginInvoke((Action)(() =>
        {
            string text;
            try { text = Clipboard.GetText(TextDataFormat.UnicodeText); }
            catch (ExternalException) { Notify("The clipboard is busy. Try again.", ToolTipIcon.Warning); return; }
            if (String.IsNullOrWhiteSpace(text))
            {
                Notify("Copy some text before creating a phrase.", ToolTipIcon.Info);
                return;
            }
            showingDialog = true;
            try
            {
                using (var dialog = new OpenFileDialog {
                    Title = "Choose a match file or enter a new filename for the clipboard phrase",
                    InitialDirectory = catalog.DirectoryPath, FileName = "base.yml",
                    Filter = "YAML (*.yml;*.yaml)|*.yml;*.yaml", DefaultExt = "yml",
                    AddExtension = true, CheckFileExists = false, CheckPathExists = true })
                {
                    if (dialog.ShowDialog(picker.Visible ? (Control)picker : dispatcher) == DialogResult.OK)
                        ShowEditor(editor => editor.OpenClipboardDraft(dialog.FileName, text));
                }
            }
            finally { showingDialog = false; }
        }));
    }

    void OpenMatchEditor(MatchPhrase phrase)
    {
        dispatcher.BeginInvoke((Action)(() => ShowEditor(editor => editor.OpenTarget(phrase))));
    }

    void ShowEditor(Func<MatchEditorForm, bool> open)
    {
        if (matchEditor == null)
        {
            matchEditor = new MatchEditorForm(catalog, preferences) { Icon = icon };
            matchEditor.FormClosed += (s, e) => matchEditor = null;
        }
        if (!open(matchEditor) && !matchEditor.Visible)
        {
            matchEditor.Dispose();
            matchEditor = null;
            return;
        }
        if (!matchEditor.Visible) matchEditor.Show();
        if (matchEditor.WindowState == FormWindowState.Minimized) matchEditor.WindowState = FormWindowState.Normal;
        matchEditor.Activate();
    }

    void OpenYaml(MatchPhrase phrase)
    {
        dispatcher.BeginInvoke((Action)(() =>
        {
            try
            {
                if (!File.Exists(phrase.SourcePath))
                {
                    Notify("Could not find the source YAML. Reload the match folder and try again.", ToolTipIcon.Warning);
                    return;
                }
                try
                {
                    using (Process.Start(new ProcessStartInfo(phrase.SourcePath) { UseShellExecute = true })) { }
                }
                catch (Win32Exception error)
                {
                    const int shellNoAssociation = 31, noAssociation = 1155;
                    if (error.NativeErrorCode != shellNoAssociation && error.NativeErrorCode != noAssociation) throw;
                    string notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    using (Process.Start(new ProcessStartInfo(notepad, "\"" + phrase.SourcePath + "\"") { UseShellExecute = true })) { }
                }
            }
            catch (Win32Exception error) { Notify("Could not open the source YAML. " + error.Message, ToolTipIcon.Warning); }
        }));
    }

    void ConfigurePreview()
    {
        if (showingDialog || actions.Busy) return;
        using (var settings = new PreviewSizeForm(preferences.MinimumPreviewLines, preferences.PreviewLines))
        {
            if (ShowDialog(settings) != DialogResult.OK) return;
            try { preferences.SetPreviewSize(settings.MinimumLines, settings.LineLimit); }
            catch (IOException) { Notify("Could not save the preview size. Try again.", ToolTipIcon.Warning); }
            catch (UnauthorizedAccessException) { Notify("Could not write the preview settings.", ToolTipIcon.Warning); }
        }
    }

    void ConfigureSettings()
    {
        if (showingDialog || actions.Busy) return;
        using (var settings = new TraySettingsForm(new PickerStartup(Application.ExecutablePath), shortcut, combination =>
        {
            if (!shortcut.TryChange(combination, () => preferences.SetShortcut(combination))) return false;
            UpdateMenuShortcut();
            return true;
        }, preferences, UpdateTrayMenuButton))
            ShowDialog(settings);
    }

    void UpdateMenuShortcut()
    {
        menu.SetShortcutHint(shortcut.Registered ? PickerHotkey.Display(shortcut.Combination) : "");
    }

    void OpenHelp()
    {
        if (showingDialog || actions.Busy) return;
        using (var help = new TrayHelpForm(shortcut, preferences.PhraseMenuButton)) ShowDialog(help);
    }

    DialogResult ShowDialog(Form dialog)
    {
        showingDialog = true;
        try { return dialog.ShowDialog(dispatcher); }
        finally { showingDialog = false; }
    }

    async Task ApplyPhrase(MatchPhrase phrase, PasteTarget target, bool paste)
    {
        try
        {
            var outcome = await actions.Use(phrase, target, paste, dispatcher);
            if (outcome == PhraseActionResult.CopiedInstead) Notify(PhraseActions.CopyFallback, ToolTipIcon.Info);
        }
        catch (ExternalException error) { Notify(error.Message, ToolTipIcon.Warning); }
        catch (InvalidOperationException error) { Notify(error.Message, ToolTipIcon.Warning); }
    }

    void Notify(string message, ToolTipIcon kind)
    {
        if (!dispatcher.IsDisposed) tray.ShowBalloonTip(3000, TrayProgram.Name, message, kind);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            shortcut.Dispose();
            picker.Dispose();
            if (matchEditor != null) matchEditor.Dispose();
            foreach (var editor in workingCopies.ToArray()) editor.Dispose();
            workingCopies.Clear();
            catalog.Dispose();
            colors.Dispose();
            dispatcher.Dispose();
            windows.Dispose();
            trayIcon.Dispose();
            icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
