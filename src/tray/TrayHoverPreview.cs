using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class TrayHoverPreview : IDisposable
{
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();

    internal const int DelayMilliseconds = 400;
    readonly ContextMenuStrip menu;
    readonly TrayPreferences preferences;
    readonly Timer timer = new Timer { Interval = 25 };
    readonly Stopwatch dwell = new Stopwatch();
    ToolStripMenuItem candidate;
    TrayPreviewPopup popup;
    Point lastPointer;
    bool usingPreview;

    internal TrayHoverPreview(ContextMenuStrip menu, TrayPreferences preferences)
    {
        this.menu = menu;
        this.preferences = preferences;
        menu.Opened += Start;
        menu.Closed += Stop;
        timer.Tick += Tick;
    }

    void Start(object sender, EventArgs args)
    {
        lastPointer = Cursor.Position;
        timer.Start();
        Tick(sender, args);
    }

    void Stop(object sender, ToolStripDropDownClosedEventArgs args)
    {
        timer.Stop();
        dwell.Reset();
        candidate = null;
        usingPreview = false;
        if (popup != null) popup.Hide();
    }

    void Tick(object sender, EventArgs args)
    {
        if (!menu.Visible) { Stop(sender, null); return; }

        var pointer = Cursor.Position;
        if (pointer != lastPointer)
        {
            lastPointer = pointer;
            usingPreview = popup != null && popup.Visible && popup.Bounds.Contains(pointer);
        }
        // A preview can cover part of an ancestor menu. Keep the phrase
        // fixed while the pointer is on the preview, even if WinForms changes the highlight.
        if (usingPreview) return;

        Rectangle occupied;
        ToolStripMenuItem current = FindHighlight(menu, out occupied);
        if (current != null && !(current.Tag is MatchPhrase)) current = null;
        if (candidate != current)
        {
            candidate = current;
            dwell.Restart();
        }
        // Give the pointer time to cross other rows on its way to the preview.
        if (dwell.ElapsedMilliseconds < DelayMilliseconds) return;
        if (current == null)
        {
            if (popup != null) popup.Hide();
            return;
        }

        if (popup == null) popup = new TrayPreviewPopup();
        popup.SetPhrase((MatchPhrase)current.Tag, preferences.MinimumPreviewLines, preferences.PreviewLines);
        var anchor = new Rectangle(current.Owner.PointToScreen(current.Bounds.Location), current.Bounds.Size);
        popup.ShowBeside(Screen.FromRectangle(anchor).WorkingArea, occupied, current.Owner.Bounds, anchor);
    }

    internal bool HandleInput(ref Message message)
    {
        if (popup == null || !popup.Visible) return false;
        const int mouseWheel = 0x020a, keyDown = 0x0100;
        if (message.Msg == mouseWheel && popup.Bounds.Contains(Cursor.Position))
        {
            popup.ScrollWheel(unchecked((short)(message.WParam.ToInt64() >> 16)));
            return true;
        }
        if (message.Msg == keyDown)
        {
            var key = (Keys)message.WParam.ToInt32();
            if (Control.ModifierKeys == Keys.None && (key == Keys.PageUp || key == Keys.PageDown))
            {
                popup.ScrollPage(key == Keys.PageDown ? 1 : -1);
                return true;
            }
            if (key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right ||
                key == Keys.Home || key == Keys.End)
            {
                usingPreview = false;
                lastPointer = Cursor.Position;
                popup.Hide();
            }
        }
        return false;
    }

    internal MatchPhrase EditTarget(Point point, out int caret)
    {
        caret = 0;
        return popup == null || !popup.Visible ? null : popup.EditTarget(point, out caret);
    }

    internal bool PopupHasFocus
    {
        get { return popup != null && popup.Visible && GetForegroundWindow() == popup.Handle; }
    }

    internal static ToolStripMenuItem FindHighlight(ToolStripDropDown menu, out Rectangle occupied)
    {
        occupied = menu.Bounds;
        ToolStripMenuItem highlight = null;
        bool followSelection = true;
        for (var strip = menu; strip != null; )
        {
            occupied = Rectangle.Union(occupied, strip.Bounds);
            ToolStripMenuItem open = null;
            ToolStripItem selected = null;
            foreach (ToolStripItem item in strip.Items)
            {
                if (item.Available && item.Selected && strip.ClientRectangle.IntersectsWith(item.Bounds)) selected = item;
                var branch = item as ToolStripMenuItem;
                if (branch != null && branch.HasDropDownItems && branch.DropDown.Visible) open = branch;
            }
            if (followSelection)
            {
                var current = selected ?? open;
                if (current != null) highlight = current as ToolStripMenuItem;
                // A previous selection's submenu can remain visible briefly while the highlight moves.
                followSelection = selected == null || selected == open;
            }
            strip = open == null ? null : open.DropDown;
        }
        return highlight;
    }

    public void Dispose()
    {
        menu.Opened -= Start;
        menu.Closed -= Stop;
        timer.Dispose();
        if (popup != null) popup.Dispose();
    }
}

internal sealed class TrayPreviewPopup : Form
{
    [DllImport("user32")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr horizontal, IntPtr vertical);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    readonly Label caption = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
    readonly TextBox body = new TextBox {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false,
        ScrollBars = ScrollBars.Both, BackColor = SystemColors.Window, TabStop = false, AccessibleName = "Phrase text"
    };
    readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly LinkLabel edit = new LinkLabel { Text = "Edit or copy text…", AutoSize = true,
        Anchor = AnchorStyles.Right, Cursor = Cursors.Hand };
    MatchPhrase phrase;
    int minimum, limit, preferredHeight, wheelRemainder;

    internal TrayPreviewPopup()
    {
        AccessibleName = "Phrase preview";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Font = SystemFonts.MessageBoxFont;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Font.Height + 6));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Font.Height + 9));
        layout.Controls.Add(caption, 0, 0);
        layout.Controls.Add(body, 0, 1);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(edit, 1, 0);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            const int noActivate = 0x08000000, toolWindow = 0x80, topmost = 0x08, border = 0x00800000;
            // Keep WinForms from focusing the preview's text box as part of showing a TopMost form.
            parameters.ExStyle |= noActivate | toolWindow | topmost;
            parameters.Style |= border;
            return parameters;
        }
    }

    internal void SetPhrase(MatchPhrase current, int minimumLines, int lineLimit)
    {
        if (phrase == current && limit == lineLimit && minimum == minimumLines) return;
        minimum = minimumLines;
        phrase = current;
        limit = lineLimit;
        caption.Text = current.Label;
        caption.UseMnemonic = false;
        bool truncated;
        int shown;
        string text = LimitedText(current.Template, lineLimit, out truncated, out shown);
        body.Text = shown == 0 ? "No text preview available." : text;
        body.Select(0, 0);
        wheelRemainder = 0;
        status.Text = truncated ? String.Format("Showing the first {0} lines.", shown) :
            (current.Unavailable ?? (current.SourceLine > 0 ? current.File + " · line " + current.SourceLine : current.File) ?? "");
        // Measure the non-text space, including the caption, footer, borders and scrollbars.
        PerformLayout();
        preferredHeight = Height - body.ClientSize.Height + Math.Max(minimumLines, shown) * body.Font.Height + 4;
    }

    internal MatchPhrase EditTarget(Point point, out int caret)
    {
        caret = 0;
        if (edit.RectangleToScreen(edit.ClientRectangle).Contains(point)) return phrase;
        Point inBody = body.PointToClient(point);
        if (!body.ClientRectangle.Contains(inBody)) return null;
        if (!String.IsNullOrEmpty(phrase.Template))
        {
            int index = body.GetCharIndexFromPosition(inBody);
            string prefix = body.Text.Substring(0, Math.Min(index, body.TextLength));
            // RichTextBox uses a single character for each newline.
            caret = prefix.Replace("\r\n", "\n").Length;
        }
        return phrase;
    }

    internal static string LimitedText(string text, int lineLimit, out bool truncated, out int shown)
    {
        var lines = new List<string>();
        using (var reader = new StringReader(text))
        {
            string line;
            while (lines.Count < lineLimit && (line = reader.ReadLine()) != null)
                lines.Add(line);
            truncated = reader.Peek() >= 0;
        }
        shown = lines.Count;
        return String.Join(Environment.NewLine, lines);
    }

    int PageLines { get { return Math.Max(1, body.ClientSize.Height / body.Font.Height - 1); } }

    internal void ScrollPage(int direction)
    {
        ScrollLines(direction * PageLines);
    }

    internal void ScrollWheel(int delta)
    {
        const int wheelDetent = 120;
        wheelRemainder += delta;
        int steps = wheelRemainder / wheelDetent;
        wheelRemainder %= wheelDetent;
        int lines = SystemInformation.MouseWheelScrollLines;
        ScrollLines(-steps * (lines < 0 ? PageLines : lines));
    }

    void ScrollLines(int lines)
    {
        if (lines != 0) SendMessage(body.Handle, 0x00B6, IntPtr.Zero, new IntPtr(lines)); // EM_LINESCROLL
    }

    internal void ShowBeside(Rectangle workingArea, Rectangle menus, Rectangle leaf, Rectangle anchor)
    {
        var bounds = FindBounds(workingArea, menus, leaf, anchor, new Size(470, preferredHeight));
        if (bounds.IsEmpty) { Hide(); return; }
        if (Bounds != bounds) Bounds = bounds;
        if (!Visible)
        {
            Show();
            // Reopening an existing preview must raise it above the new cascade without taking focus.
            const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010;
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, noSize | noMove | noActivate); // HWND_TOPMOST
        }
    }

    internal static Rectangle FindBounds(Rectangle workingArea, Rectangle menus, Rectangle leaf, Rectangle anchor, Size preferred)
    {
        const int minimumWidth = 210, minimumHeight = 68;
        int left = leaf.Left - workingArea.Left;
        int right = workingArea.Right - leaf.Right;
        if (Math.Max(left, right) >= minimumWidth)
        {
            // Prefer an open side of the leaf before covering any of its ancestor menus.
            int clearLeft = leaf.Left == menus.Left ? left : 0;
            int clearRight = leaf.Right == menus.Right ? right : 0;
            bool toRight = Math.Max(clearLeft, clearRight) >= minimumWidth ? clearRight >= clearLeft : right >= left;
            int width = Math.Min(preferred.Width, toRight ? right : left);
            int height = Math.Min(preferred.Height, workingArea.Height);
            int x = toRight ? leaf.Right : leaf.Left - width;
            int y = Math.Max(workingArea.Top, Math.Min(anchor.Top, workingArea.Bottom - height));
            return new Rectangle(x, y, width, height);
        }

        // A wide leaf can leave no room on either side. Attach to the selected row.
        int above = anchor.Top - workingArea.Top;
        int below = workingArea.Bottom - anchor.Bottom;
        if (Math.Max(above, below) < minimumHeight) return Rectangle.Empty;
        bool underneath = below >= above;
        int panelHeight = Math.Min(preferred.Height, underneath ? below : above);
        int panelWidth = Math.Min(preferred.Width, workingArea.Width);
        int top = underneath ? anchor.Bottom : anchor.Top - panelHeight;
        int leftEdge = Math.Max(workingArea.Left, Math.Min(anchor.Left, workingArea.Right - panelWidth));
        return new Rectangle(leftEdge, top, panelWidth, panelHeight);
    }
}
