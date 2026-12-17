using System.Drawing;
using System.Windows.Forms;

internal sealed class TrayHelpForm : Form
{
    internal TrayHelpForm(PickerHotkey shortcut, MouseButtons phraseMenuButton)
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

        string phrasesClick = phraseMenuButton == MouseButtons.Left ? "Left-click" : "Right-click";
        string pickerClick = phraseMenuButton == MouseButtons.Left ? "Right-click" : "Left-click";
        string open = pickerClick + " the tray icon to open the PhraseTrail window.";
        if (shortcut.Registered) open += " You can also press " + PickerHotkey.Display(shortcut.Combination) + ".";
        var guide = new RichTextBox { Dock = DockStyle.Fill, Font = Font, ReadOnly = true, DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical, BackColor = SystemColors.Window, AccessibleName = "PhraseTrail instructions" };
        using (var heading = new Font(Font, FontStyle.Bold))
        {
            AddSection(guide, heading, "Find and show the tray icon",
                "Open Tray.cmd to start PhraseTrail. Look next to the clock. If the icon is hidden, click the up arrow " +
                "and drag the PhraseTrail icon out next to the clock. " +
                "You can also right-click the taskbar and choose Taskbar settings. In Windows 11, use Other system tray icons. " +
                "In Windows 10, use Notification area > Select which icons appear on the taskbar. Turn on PhraseTrail.");
            AddSection(guide, heading, "Tray icon clicks",
                phrasesClick + " the tray icon to open the phrases menu. " + open +
                " Open Settings from the phrases menu to swap the two buttons.");
            AddSection(guide, heading, "Start with Windows",
                "Open Settings from the phrases menu and tick Start PhraseTrail when I sign in to Windows. " +
                "Clear it to stop automatic startup. If Windows has disabled the app, check Windows Settings > Apps > Startup. " +
                "If you move PhraseTrail, launch it from its new location and turn the option off and back on.");
            AddSection(guide, heading, "Change the keyboard shortcut",
                "Open Settings from the phrases menu. Choose a key combination or clear Enable global shortcut. " +
                "Use default selects Ctrl+Alt+Space. Click Apply shortcut to save your choice.");
            AddSection(guide, heading, "Find and use phrases",
                "Click where you want the phrase, then open the picker. Browse a folder or type in the search box. " +
                "Select a phrase and press Enter to paste or Ctrl+Enter to copy. Click the preview to open the working copy, " +
                "then choose Paste working copy to use your edits as plain text without saving. " +
                "Right-click an entry to rename it or open its source in File Explorer.");
            AddSection(guide, heading, "Arrange the picker",
                "Use Folders to show or hide the folder tree. Drag either divider to resize the panes. " +
                "PhraseTrail remembers the window and pane sizes. Choose Organize to move entries or add separators. " +
                "Edit opens the working copy, Espanso entry or source YAML. More lets you reload or choose a match folder.");
            AddSection(guide, heading, "Recent phrases",
                "Recent shows the last 20 phrases copied or pasted from this library. Only identifiers are saved. " +
                "Choose Recently used > Clear recent history from the tray menu to clear the list.");
            AddSection(guide, heading, "Create a phrase from copied text",
                "Choose New from clipboard, then select an existing YAML file or enter a new filename in the match folder. " +
                "Review the text, enter a label and choose Save to add the phrase.");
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
