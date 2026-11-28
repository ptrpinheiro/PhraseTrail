using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal sealed class PasteTarget
{
    internal IntPtr Window, Focus;
    internal uint Thread, Process;
}

internal sealed class WindowsPaste : IDisposable
{
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32")] static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEvent callback,
        uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);

    delegate void WinEvent(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)]
    struct ThreadInfo
    {
        internal int Size, Flags;
        internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int Left, Top, Right, Bottom;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        internal uint Type;
        internal InputData Data;
    }
    [StructLayout(LayoutKind.Explicit)]
    struct InputData
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct KeyboardInput
    {
        internal ushort Key, Scan;
        internal uint Flags, Time;
        internal UIntPtr ExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput
    {
        internal int X, Y;
        internal uint MouseData, Flags, Time;
        internal UIntPtr ExtraInfo;
    }

    static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
    static readonly int[] Modifiers = {0x10, 0x11, 0x12, 0x5b, 0x5c, 0x56};
    readonly WinEvent observer;
    readonly IntPtr foregroundHook, focusHook;
    PasteTarget previous;

    internal WindowsPaste()
    {
        observer = Observe;
        const uint skipOwnProcess = 2;
        foregroundHook = SetWinEventHook(3, 3, IntPtr.Zero, observer, 0, 0, skipOwnProcess);
        focusHook = SetWinEventHook(0x8005, 0x8005, IntPtr.Zero, observer, 0, 0, skipOwnProcess);
        Observe(IntPtr.Zero, 0, IntPtr.Zero, 0, 0, 0, 0);
    }

    void Observe(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time)
    {
        bool ignored;
        var target = CaptureForeground(out ignored);
        if (!ignored) previous = target;
    }

    internal PasteTarget Capture()
    {
        bool usePrevious;
        return CaptureForeground(out usePrevious) ?? (usePrevious ? previous : null);
    }

    static PasteTarget CaptureForeground(out bool usePrevious)
    {
        var window = GetForegroundWindow();
        uint process;
        uint thread = GetWindowThreadProcessId(window, out process);
        usePrevious = process == OwnProcess || (window != IntPtr.Zero && IsTray(window));
        if (usePrevious || thread == 0 || IsIconic(window)) return null;
        var info = new ThreadInfo { Size = Marshal.SizeOf(typeof(ThreadInfo)) };
        if (!GetGUIThreadInfo(thread, ref info) || info.Active != window ||
            (info.Flags & 0x1e) != 0 || info.Focus == IntPtr.Zero) return null;
        return new PasteTarget { Window = window, Focus = info.Focus, Thread = thread, Process = process };
    }

    static bool IsTray(IntPtr window)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        switch (name.ToString())
        {
            case "Shell_TrayWnd":
            case "Shell_SecondaryTrayWnd":
            case "NotifyIconOverflowWindow":
            case "TopLevelWindowForOverflowXamlIsland":
                return true;
            default:
                return false;
        }
    }

    internal static bool CanRestore(PasteTarget target)
    {
        if (target == null || IsIconic(target.Window)) return false;
        var foreground = GetForegroundWindow();
        uint process;
        GetWindowThreadProcessId(foreground, out process);
        if (foreground != target.Window && foreground != IntPtr.Zero && process != OwnProcess && !IsTray(foreground))
            return false;
        return GetWindowThreadProcessId(target.Window, out process) == target.Thread && process == target.Process;
    }

    internal static bool HasFocus(PasteTarget target)
    {
        bool ignored;
        var current = CaptureForeground(out ignored);
        return current != null && current.Window == target.Window && current.Focus == target.Focus &&
            current.Thread == target.Thread && current.Process == target.Process;
    }

    internal static bool ModifiersAreUp()
    {
        foreach (int key in Modifiers)
            if (GetAsyncKeyState(key) < 0) return false;
        return true;
    }

    internal static bool SendPaste(PasteTarget target, uint clipboardSequence, int cursorSteps)
    {
        if (!HasFocus(target) || !ModifiersAreUp() || clipboardSequence != GetClipboardSequenceNumber()) return false;
        const ushort control = 0x11, v = 0x56, left = 0x25;
        if (cursorSteps > 1024) cursorSteps = 0;
        var keys = new Input[4 + cursorSteps * 2];
        keys[0] = Key(control, 0);
        keys[1] = Key(v, 0);
        keys[2] = Key(v, 2);
        keys[3] = Key(control, 2);
        for (int i = 4; i < keys.Length; i += 2)
        {
            keys[i] = Key(left, 1);
            keys[i + 1] = Key(left, 3);
        }
        int size = Marshal.SizeOf(typeof(Input));
        uint sent = SendInput((uint)keys.Length, keys, size);
        if (sent > 0 && sent < 4)
        {
            var releases = sent == 2 ? new[] { Key(v, 2), Key(control, 2) } : new[] { Key(control, 2) };
            SendInput((uint)releases.Length, releases, size);
        }
        return sent >= 4;
    }

    static Input Key(ushort key, uint flags)
    {
        return new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Flags = flags } } };
    }

    internal static uint PutOnClipboard(IntPtr owner, Expansion phrase)
    {
        string plain = phrase.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        IntPtr text = ClipboardMemory(Encoding.Unicode.GetBytes(plain + "\0")), html = IntPtr.Zero;
        try
        {
            uint htmlFormat = 0;
            if (phrase.Html != null)
            {
                htmlFormat = RegisterClipboardFormat(DataFormats.Html);
                if (htmlFormat == 0) throw new ExternalException("Could not register the HTML clipboard format.");
                html = ClipboardMemory(Encoding.UTF8.GetBytes(ClipboardHtml(phrase.Html) + "\0"));
            }
            for (int attempt = 0; ; attempt++)
            {
                if (OpenClipboard(owner)) break;
                if (attempt == 9) throw new ExternalException("The clipboard is busy.");
                Thread.Sleep(25);
            }
            try
            {
                if (!EmptyClipboard()) throw new ExternalException("Could not open the clipboard for writing.");
                TransferClipboardData(13, ref text); // CF_UNICODETEXT
                if (html != IntPtr.Zero) TransferClipboardData(htmlFormat, ref html);
            }
            finally { CloseClipboard(); }
            // Closing the clipboard can publish additional formats and advance its sequence number.
            uint sequence = GetClipboardSequenceNumber();
            if (GetClipboardOwner() != owner || sequence != GetClipboardSequenceNumber())
                throw new InvalidOperationException("The clipboard changed. Choose Copy or try Paste again.");
            return sequence;
        }
        finally
        {
            if (text != IntPtr.Zero) GlobalFree(text);
            if (html != IntPtr.Zero) GlobalFree(html);
        }
    }

    static IntPtr ClipboardMemory(byte[] bytes)
    {
        const uint movable = 2;
        var memory = GlobalAlloc(movable, new UIntPtr((uint)bytes.Length));
        if (memory == IntPtr.Zero) throw new ExternalException("Could not allocate clipboard data.");
        var address = GlobalLock(memory);
        if (address == IntPtr.Zero)
        {
            GlobalFree(memory);
            throw new ExternalException("Could not write clipboard data.");
        }
        Marshal.Copy(bytes, 0, address, bytes.Length);
        GlobalUnlock(memory);
        return memory;
    }

    static void TransferClipboardData(uint format, ref IntPtr memory)
    {
        if (SetClipboardData(format, memory) == IntPtr.Zero) throw new ExternalException("Could not write clipboard data.");
        memory = IntPtr.Zero; // Windows owns the buffer after SetClipboardData succeeds.
    }

    internal static string ClipboardHtml(string html)
    {
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        const string layout = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var utf8 = Encoding.UTF8;
        int start = String.Format(CultureInfo.InvariantCulture, layout, 0, 0, 0, 0).Length;
        int startFragment = start + utf8.GetByteCount(prefix);
        int endFragment = startFragment + utf8.GetByteCount(html);
        return String.Format(CultureInfo.InvariantCulture, layout, start, endFragment + utf8.GetByteCount(suffix),
            startFragment, endFragment) + prefix + html + suffix;
    }

    public void Dispose()
    {
        if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
        if (focusHook != IntPtr.Zero) UnhookWinEvent(focusHook);
    }
}
