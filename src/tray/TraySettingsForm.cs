using System;
using System.Drawing;
using System.IO;
using System.Security;
using System.Windows.Forms;

internal sealed class TraySettingsForm : Form
{
    readonly CheckBox startup = new CheckBox { Text = "Start PhraseTrail when I sign in to Windows", AutoSize = true };
    readonly CheckBox ctrl = new CheckBox { Text = "Ctrl", AutoSize = true };
    readonly CheckBox alt = new CheckBox { Text = "Alt", AutoSize = true };
    readonly CheckBox shift = new CheckBox { Text = "Shift", AutoSize = true };
    readonly ComboBox key = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true,
        Width = 104, AccessibleName = "Shortcut key" };
    readonly Label startupStatus = new Label { AutoSize = true, MaximumSize = new Size(424, 0), Visible = false };
    readonly Label shortcutStatus = new Label { AutoSize = true, MaximumSize = new Size(424, 0) };
    readonly Button apply = new Button { Text = "Apply shortcut", AutoSize = true };
    readonly CheckBox enabled = new CheckBox { Text = "Enable global shortcut", AutoSize = true };

    internal TraySettingsForm(PickerStartup windowsStartup, PickerHotkey shortcut, Func<Keys, bool> changeShortcut,
        TrayPreferences preferences, Action trayButtonChanged)
    {
        Text = "PhraseTrail settings";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(12),
            MinimumSize = new Size(460, 0), ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var startupLayout = AddSection(layout, "Windows startup");
        startupLayout.Controls.Add(startup);
        startupLayout.Controls.Add(startupStatus);
        ReadStartup(windowsStartup);

        var shortcutLayout = AddSection(layout, "Keyboard shortcut");
        shortcutLayout.Controls.Add(enabled);
        var combination = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        combination.Controls.AddRange(new Control[] { ctrl, alt, shift, key });
        shortcutLayout.Controls.Add(combination);
        key.Format += (sender, args) => args.Value = PickerHotkey.Display((Keys)args.ListItem);
        foreach (var choice in PickerHotkey.PrimaryKeys) key.Items.Add(choice);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var reset = new Button { Text = "Use default", AutoSize = true };
        buttons.Controls.AddRange(new Control[] { apply, reset });
        shortcutLayout.Controls.Add(buttons);
        shortcutLayout.Controls.Add(shortcutStatus);
        SetCombination(shortcut.Combination);
        enabled.CheckedChanged += (sender, args) => UpdateShortcutStatus(shortcut);
        UpdateShortcutStatus(shortcut);
        foreach (var modifier in new[] { ctrl, alt, shift })
            modifier.CheckedChanged += (sender, args) => UpdateShortcutStatus(shortcut);
        key.SelectedIndexChanged += (sender, args) => UpdateShortcutStatus(shortcut);
        reset.Click += (sender, args) => SetCombination(PickerHotkey.Default);
        apply.Click += (sender, args) => ApplyShortcut(shortcut, changeShortcut);

        ConfigureTrayClicks(AddSection(layout, "Tray icon clicks"), preferences, trayButtonChanged);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right };
        layout.Controls.Add(close);
        Controls.Add(layout);
        CancelButton = close;
        ActiveControl = startup.Enabled ? (Control)startup : key;
    }

    static FlowLayoutPanel AddSection(TableLayoutPanel layout, string title)
    {
        var group = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Padding = new Padding(9) };
        var content = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        group.Controls.Add(content);
        layout.Controls.Add(group);
        return content;
    }

    static void ConfigureTrayClicks(FlowLayoutPanel layout, TrayPreferences preferences, Action trayButtonChanged)
    {
        var swap = new CheckBox { Text = "Open the phrases menu with right-click", AutoSize = true,
            Checked = preferences.PhraseMenuButton == MouseButtons.Right };
        var hint = new Label { Text = "The other button opens the PhraseTrail window.", AutoSize = true };
        var status = new Label { AutoSize = true, Visible = false };
        layout.Controls.AddRange(new Control[] { swap, hint, status });
        swap.Click += (sender, args) =>
        {
            try
            {
                preferences.SetPhraseMenuButton(swap.Checked ? MouseButtons.Right : MouseButtons.Left);
                trayButtonChanged();
                status.Visible = false;
            }
            catch (IOException) { status.Text = "Could not save the tray click setting. Try again."; status.Visible = true; }
            catch (UnauthorizedAccessException) { status.Text = "Could not write to the PhraseTrail settings."; status.Visible = true; }
            swap.Checked = preferences.PhraseMenuButton == MouseButtons.Right;
        };
    }

    void ReadStartup(PickerStartup windowsStartup)
    {
        try { startup.Checked = windowsStartup.IsRegistered(); }
        catch (IOException) { StartupUnavailable(); }
        catch (UnauthorizedAccessException) { StartupUnavailable(); }
        catch (SecurityException) { StartupUnavailable(); }
        startup.Click += (sender, args) =>
        {
            try
            {
                windowsStartup.SetRegistered(startup.Checked);
                startupStatus.Visible = false;
            }
            catch (IOException error) { StartupSaveFailed(error.Message); }
            catch (UnauthorizedAccessException) { StartupSaveFailed("Windows denied access to the startup setting."); }
            catch (SecurityException) { StartupSaveFailed("Windows denied access to the startup setting."); }
        };
    }

    void StartupUnavailable()
    {
        startup.Enabled = false;
        startupStatus.Text = "Could not read the Windows startup setting.";
        startupStatus.Visible = true;
    }

    void StartupSaveFailed(string message)
    {
        startup.Checked = !startup.Checked;
        startupStatus.Text = message;
        startupStatus.Visible = true;
    }

    Keys Combination
    {
        get
        {
            if (!enabled.Checked) return Keys.None;
            var combination = key.SelectedItem is Keys ? (Keys)key.SelectedItem : Keys.None;
            if (ctrl.Checked) combination |= Keys.Control;
            if (alt.Checked) combination |= Keys.Alt;
            if (shift.Checked) combination |= Keys.Shift;
            return combination;
        }
    }

    void SetCombination(Keys combination)
    {
        enabled.Checked = combination != Keys.None;
        if (!enabled.Checked) combination = PickerHotkey.Default;
        ctrl.Checked = (combination & Keys.Control) != 0;
        alt.Checked = (combination & Keys.Alt) != 0;
        shift.Checked = (combination & Keys.Shift) != 0;
        key.SelectedItem = combination & Keys.KeyCode;
    }

    void UpdateShortcutStatus(PickerHotkey shortcut)
    {
        ctrl.Enabled = alt.Enabled = shift.Enabled = key.Enabled = enabled.Checked;
        string error = enabled.Checked ? PickerHotkey.ValidationError(Combination) : null;
        apply.Enabled = error == null;
        if (apply.Enabled) ShowShortcutStatus(shortcut);
        else shortcutStatus.Text = error;
    }

    void ShowShortcutStatus(PickerHotkey shortcut)
    {
        if (shortcut.Combination == Keys.None)
        {
            shortcutStatus.Text = "The global shortcut is disabled.";
            return;
        }
        string combination = PickerHotkey.Display(shortcut.Combination);
        shortcutStatus.Text = shortcut.Registered ? "Current shortcut: " + combination
            : combination + " is unavailable. Try another shortcut.";
    }

    void ApplyShortcut(PickerHotkey shortcut, Func<Keys, bool> changeShortcut)
    {
        string requested = PickerHotkey.Display(Combination);
        if (PickerHotkey.NeedsWarning(Combination) && (!shortcut.Registered || shortcut.Combination != Combination) &&
            MessageBox.Show(this, "Using " + requested + " globally can prevent it from working in other apps. Continue?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        try
        {
            if (changeShortcut(Combination)) ShowShortcutStatus(shortcut);
            else shortcutStatus.Text = requested + " is in use or reserved by Windows. Try another shortcut.";
        }
        catch (IOException) { shortcutStatus.Text = "Could not save the shortcut. Try again."; }
        catch (UnauthorizedAccessException) { shortcutStatus.Text = "Could not write to the PhraseTrail settings."; }
    }
}
