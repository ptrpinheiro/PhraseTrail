using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using YamlDotNet.Core;
using YamlDotNet.Core.Tokens;

internal sealed class YamlHighlighter
{
    readonly RichTextBox box;
    readonly Timer delay = new Timer { Interval = 240 };
    bool painting;

    internal YamlHighlighter(RichTextBox box)
    {
        this.box = box;
        box.VisibleChanged += (sender, args) => { if (box.Visible) Highlight(); else delay.Stop(); };
        box.TextChanged += (sender, args) => Schedule();
        box.VScroll += (sender, args) => Schedule();
        box.Resize += (sender, args) => Schedule();
        box.Disposed += (sender, args) => delay.Dispose();
        delay.Tick += (sender, args) => Highlight();
    }

    void Schedule()
    {
        if (painting || !box.Visible) return;
        delay.Stop();
        delay.Start();
    }

    internal void Highlight()
    {
        delay.Stop();
        if (painting || !box.Visible || !box.IsHandleCreated || box.TextLength == 0 || SystemInformation.HighContrast) return;
        int start = box.SelectionStart, length = box.SelectionLength;
        var scroll = new Point();
        IntPtr handle = box.Handle;
        SendMessage(handle, EM_GETSCROLLPOS, IntPtr.Zero, ref scroll);
        // Keep RichEdit formatting work bounded even for libraries with thousands of matches.
        int first = Math.Max(0, box.GetCharIndexFromPosition(Point.Empty) - 2000);
        int last = Math.Min(box.TextLength, box.GetCharIndexFromPosition(
            new Point(box.ClientSize.Width - 1, box.ClientSize.Height - 1)) + 2000);
        if (last <= first) return;
        var document = TextDocument(handle);
        if (document == null) return;
        painting = true;
        try
        {
            document.Undo(tomSuspend);
            SendMessage(handle, WM_SETREDRAW, IntPtr.Zero, ref scroll);
            Paint(first, last);
        }
        catch (YamlException) { } // An unfinished quote or collection is normal while typing.
        finally
        {
            box.Select(start, length);
            SendMessage(handle, EM_SETSCROLLPOS, IntPtr.Zero, ref scroll);
            SendMessage(handle, WM_SETREDRAW, new IntPtr(1), ref scroll);
            document.Undo(tomResume);
            Marshal.ReleaseComObject(document);
            painting = false;
            box.Invalidate();
        }
    }

    void Paint(int first, int last)
    {
        box.Select(first, last - first);
        box.SelectionColor = box.ForeColor;
        var scanner = new Scanner(new StringReader(box.Text), false);
        bool key = false;
        while (scanner.MoveNext())
        {
            var token = scanner.Current;
            if (token.Start.Index >= last) break;
            if (token is Key) { key = true; continue; }
            var scalar = token as Scalar;
            Color color;
            if (token is Comment) color = Color.FromArgb(86, 116, 87);
            else if (scalar != null && key) color = Color.FromArgb(21, 86, 160);
            else if (scalar != null && scalar.Style != ScalarStyle.Plain) color = Color.FromArgb(151, 64, 15);
            else if (token is Anchor || token is AnchorAlias || token is Tag ||
                (scalar != null && (scalar.Value == "true" || scalar.Value == "false" || scalar.Value == "null")))
                color = Color.FromArgb(130, 55, 152);
            else { key = false; continue; }
            if (!(token is Comment)) key = false;
            int from = Math.Max(first, (int)token.Start.Index), to = Math.Min(last, (int)token.End.Index);
            if (from >= to) continue;
            box.Select(from, to - from);
            box.SelectionColor = color;
        }
    }

    // Suspend RichEdit's undo recording only for formatting, preserving the user's text undo history.
    const int EM_GETOLEINTERFACE = 0x43C, EM_GETSCROLLPOS = 0x4DD, EM_SETSCROLLPOS = 0x4DE, WM_SETREDRAW = 11;
    const int tomSuspend = -9999995, tomResume = -9999994;

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, ref Point point);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, out IntPtr pointer);

    static ITextDocument TextDocument(IntPtr handle)
    {
        IntPtr pointer;
        SendMessage(handle, EM_GETOLEINTERFACE, IntPtr.Zero, out pointer);
        if (pointer == IntPtr.Zero) return null;
        try { return Marshal.GetObjectForIUnknown(pointer) as ITextDocument; }
        finally { Marshal.Release(pointer); }
    }

    [ComImport, Guid("8CC497C0-A1DF-11CE-8098-00AA0047BE5D"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface ITextDocument
    {
        // Unused TOM methods preceding Undo in the ITextDocument vtable.
        void GetName(); void GetSelection(); void GetStoryCount(); void GetStoryRanges();
        void GetSaved(); void SetSaved(); void GetDefaultTabStop(); void SetDefaultTabStop();
        void New(); void Open(); void Save(); void Freeze(); void Unfreeze();
        void BeginEditCollection(); void EndEditCollection();
        int Undo(int count);
    }
}
