using System.Drawing;
using System.Windows.Forms;

internal sealed class TrayHelpForm : Form
{
    internal TrayHelpForm(PickerHotkey shortcut)
    {
        Text = "PhraseTrail help";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = SystemFonts.MessageBoxFont;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MinimumSize = new Size(460, 365);
        ClientSize = new Size(600, 450);
        Padding = new Padding(12);

        string open = shortcut.Registered
            ? "Press " + PickerHotkey.Display(shortcut.Combination) + " or left-click the tray icon."
            : "Left-click the tray icon to open the picker.";
        var guide = new RichTextBox { Dock = DockStyle.Fill, Font = Font, ReadOnly = true, DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical, BackColor = SystemColors.Window, AccessibleName = "PhraseTrail instructions" };
        using (var heading = new Font(Font, FontStyle.Bold))
        {
            AddSection(guide, heading, "Find and show the tray icon",
                "Open Tray.cmd to start PhraseTrail. Look next to the clock. If the icon is hidden, click the up arrow " +
                "and drag the PhraseTrail icon out next to the clock. " +
                "You can also right-click the taskbar and choose Taskbar settings. In Windows 11, use Other system tray icons. " +
                "In Windows 10, use Notification area > Select which icons appear on the taskbar. Turn on PhraseTrail.");
            AddSection(guide, heading, "Start with Windows",
                "Right-click the PhraseTrail icon, open Settings and tick Start PhraseTrail when I sign in to Windows. " +
                "Clear it to stop automatic startup. If Windows has disabled the app, check Windows Settings > Apps > Startup. " +
                "If you move PhraseTrail, launch it from its new location and turn the option off and back on.");
            AddSection(guide, heading, "Open the picker and change its shortcut",
                open + " To change the shortcut, right-click the icon and open Settings. Pick Ctrl, Alt or Shift and a key, " +
                "then click Apply shortcut. Use default selects Ctrl+Alt+Space. Click Apply shortcut to save it.");
            AddSection(guide, heading, "Find and use phrases",
                "Click where you want the phrase, then open the picker. Browse a folder or type in the search box. " +
                "Select a phrase and press Enter to paste or Ctrl+Enter to copy. In the main window, right-click an entry to rename it " +
                "or open its source in File Explorer. Right-click the tray icon to browse " +
                "the cascading menu, choose a Match folder, Reload phrases or Exit.");
        }
        guide.Select(0, 0);
        guide.ScrollToCaret();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(close);
        Controls.Add(guide);
        Controls.Add(buttons);
        CancelButton = close;
        ActiveControl = close;
    }

    static void AddSection(RichTextBox guide, Font heading, string title, string instructions)
    {
        if (guide.TextLength != 0) guide.AppendText("\n\n");
        int start = guide.TextLength;
        guide.AppendText(title + "\n" + instructions);
        guide.Select(start, title.Length);
        guide.SelectionFont = heading;
        guide.Select(guide.TextLength, 0);
    }
}
