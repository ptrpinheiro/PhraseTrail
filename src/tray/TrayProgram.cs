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
        bool first;
        using (var instance = new Mutex(true, @"Local\EspansoPhrasePicker", out first))
        {
            if (!first)
            {
                MessageBox.Show("The picker is running in the notification area.", Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                string folder = args.Length == 0 ? DefaultFolder() : Path.GetFullPath(args[0]);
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
    readonly PhraseActions actions = new PhraseActions();
    readonly List<PhraseTextForm> workingCopies = new List<PhraseTextForm>();
    readonly NotifyIcon tray;
    readonly TrayBrowseMenu menu;
    readonly PickerForm picker;
    readonly CatalogSession catalog;
    readonly PickerHotkey shortcut;
    readonly Icon icon;
    PasteTarget menuTarget;
    bool showingDialog;

    internal TrayContext(string folder)
    {
        dispatcher.CreateControl();
        icon = CreateIcon();
        colors = new PhraseColors(preferences);
        catalog = new CatalogSession(folder);
        picker = new PickerForm(catalog, colors, preferences, actions, ChooseFolder, OpenTextEditor);
        shortcut = new PickerHotkey(ShowPicker);
        menu = new TrayBrowseMenu(colors, preferences, SaveMenuLayout, shortcut.Registered, OpenSearchFromMenu,
            () => dispatcher.BeginInvoke((Action)ChooseFolder), catalog.Reload, RequestExit, UseFromMenu,
            (phrase, choice) => SaveColor(() => colors.Set(phrase, choice)),
            (category, choice) => SaveColor(() => colors.Set(category, choice)), OpenYaml, OpenTextEditor,
            () => dispatcher.BeginInvoke((Action)ConfigurePreview), (phrase) =>
            {
                var target = menuTarget;
                dispatcher.BeginInvoke((Action)(() => picker.OpenContainingFolder(phrase, target)));
            }, folderToSearch =>
            {
                var target = menuTarget;
                dispatcher.BeginInvoke((Action)(() => picker.OpenFolderSearch(folderToSearch, target)));
            });
        menu.Opening += (sender, args) =>
        {
            if (actions.Busy || showingDialog) { args.Cancel = true; return; }
            if (!menu.RestoringLocation) menuTarget = windows.Capture();
            string message = catalog.Loading ? "Loading phrases…" : (catalog.Current.Issues.Count == 0
                ? "No phrases in the match folder" : "Could not load the match folder");
            menu.Prepare(catalog.Current, message);
        };
        tray = new NotifyIcon { Icon = icon, Text = TrayBuild.Tooltip, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (sender, args) => { if (args.Button == MouseButtons.Left) ShowPicker(); };
        catalog.Start();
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
            catalog.UseFolder(dialog.SelectedPath);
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
            if (CanCloseWorkingCopies(workingCopies.ToArray())) ExitThread();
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

    void OpenTextEditor(MatchPhrase phrase, int caret)
    {
        dispatcher.BeginInvoke((Action)(() =>
        {
            var editor = new PhraseTextForm(phrase, caret, OpenYaml, catalog.ScheduleReload, preferences);
            workingCopies.Add(editor);
            editor.FormClosed += (s, e) => workingCopies.Remove(editor);
            editor.Show();
        }));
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

    static Icon CreateIcon()
    {
        using (var bitmap = new Bitmap(32, 32))
        using (var graphic = Graphics.FromImage(bitmap))
        using (var background = new SolidBrush(Color.FromArgb(25, 100, 132)))
        {
            graphic.FillRectangle(background, 2, 2, 28, 26);
            graphic.FillPolygon(background, new[] { new Point(7, 27), new Point(7, 32), new Point(13, 27) });
            graphic.FillRectangle(Brushes.White, 8, 9, 16, 3);
            graphic.FillRectangle(Brushes.White, 8, 16, 12, 3);
            var native = bitmap.GetHicon();
            try { using (var wrapper = Icon.FromHandle(native)) return (Icon)wrapper.Clone(); }
            finally { DestroyIcon(native); }
        }
    }

    [DllImport("user32")] static extern bool DestroyIcon(IntPtr iconHandle);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            shortcut.Dispose();
            picker.Dispose();
            foreach (var editor in workingCopies.ToArray()) editor.Dispose();
            workingCopies.Clear();
            catalog.Dispose();
            colors.Dispose();
            dispatcher.Dispose();
            windows.Dispose();
            icon.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class PickerHotkey : NativeWindow, IDisposable
{
    [DllImport("user32")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr window, int id);
    readonly Action open;
    internal readonly bool Registered;

    internal PickerHotkey(Action open)
    {
        this.open = open;
        CreateHandle(new CreateParams());
        Registered = RegisterHotKey(Handle, 1, 0x4003, 0x20); // No repeat, Ctrl+Alt+Space
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x312 && message.WParam.ToInt32() == 1) open();
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (Registered) UnregisterHotKey(Handle, 1);
        DestroyHandle();
    }
}
