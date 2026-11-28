using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Read the editor's own copy of a definition. WM_GETTEXT on its rich editor
// substitutes spaces for macros, even when surrounded by ordinary text.
internal sealed class ClipboardCopy : IDisposable
{
    [DllImport("user32", SetLastError = true)] static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32")] static extern uint EnumClipboardFormats(uint previous);
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32")] static extern IntPtr SetClipboardData(uint format, IntPtr value);
    [DllImport("user32")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string format);
    [DllImport("ole32")] static extern IntPtr OleDuplicateData(IntPtr handle, uint format, uint flags);
    [DllImport("ole32")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("kernel32")] static extern UIntPtr GlobalSize(IntPtr handle);
    [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr handle);

    const uint UnicodeFormat = 13;
    readonly uint richFormat = RegisterClipboardFormat("Rich Text Format");
    readonly List<KeyValuePair<uint, IntPtr>> previous = new List<KeyValuePair<uint, IntPtr>>();
    readonly Control clipboardWindow = new Control();
    readonly uint process;
    uint sequence;
    bool changed;

    public ClipboardCopy(uint process)
    {
        this.process = process;
        Open();
        try
        {
            for (uint format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
            {
                if (format == 0x80 || (format >= 0x300 && format <= 0x3ff))
                    throw new IOException("The current clipboard contains owner-managed data that cannot be restored. Copy ordinary text and retry.");
                IntPtr original = GetClipboardData(format);
                IntPtr duplicate = original == IntPtr.Zero ? IntPtr.Zero : OleDuplicateData(original, format, 0);
                if (original != IntPtr.Zero && duplicate == IntPtr.Zero)
                    throw new IOException("Could not preserve the current clipboard. Copy ordinary text and retry.");
                previous.Add(new KeyValuePair<uint, IntPtr>(format, duplicate));
            }
            sequence = GetClipboardSequenceNumber();
        }
        catch { ReleaseCopies(); clipboardWindow.Dispose(); throw; }
        finally { CloseClipboard(); }
    }

    void Open()
    {
        for (int i = 0; i < 30; i++)
        {
            if (OpenClipboard(clipboardWindow.Handle)) return;
            Thread.Sleep(20);
        }
        throw new IOException("Another application is holding the clipboard.");
    }

    byte[] ReadBytes(uint format)
    {
        IntPtr handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        int length = checked((int)GlobalSize(handle).ToUInt64());
        if (length == 0) return new byte[0];
        IntPtr address = GlobalLock(handle);
        if (address == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var bytes = new byte[length];
            Marshal.Copy(address, bytes, 0, length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    internal string Read(IntPtr editor, out byte[] rtf)
    {
        rtf = null;
        if (GetClipboardSequenceNumber() != sequence) throw new IOException("The clipboard changed outside the export. Run again when the clipboard is free.");
        Native.Send(editor, 0x00b1, IntPtr.Zero, new IntPtr(-1)); // EM_SETSEL: entire definition
        try { Native.Send(editor, 0x0301, IntPtr.Zero, IntPtr.Zero); } // WM_COPY
        catch (EditorMessageException)
        {
            uint currentOwner;
            Native.GetWindowThreadProcessId(GetClipboardOwner(), out currentOwner);
            if (GetClipboardSequenceNumber() == sequence || currentOwner != process) throw;
        }
        uint fresh = GetClipboardSequenceNumber();
        if (sequence == fresh)
        {
            if (Native.Text(editor).Length == 0) return "";
            throw new EditorMessageException("The editor did not finish copying the selected definition.");
        }
        uint owner;
        Native.GetWindowThreadProcessId(GetClipboardOwner(), out owner);
        if (owner != process) throw new IOException("Another application took the clipboard during the export.");
        sequence = fresh;
        changed = true;
        Open();
        try
        {
            Native.GetWindowThreadProcessId(GetClipboardOwner(), out owner);
            if (owner != process) throw new IOException("The clipboard owner changed.");
            rtf = ReadBytes(richFormat);
            if (rtf != null)
            {
                int length = rtf.Length;
                while (length > 0 && rtf[length - 1] == 0) length--;
                if (length != rtf.Length) Array.Resize(ref rtf, length);
            }
            byte[] bytes = ReadBytes(UnicodeFormat);
            if (bytes == null && rtf != null && rtf.Length > 0) return "";
            if (bytes == null || bytes.Length % 2 != 0) throw new EditorMessageException("The editor did not supply Unicode text.");
            int end = 0;
            while (end + 1 < bytes.Length && (bytes[end] != 0 || bytes[end + 1] != 0)) end += 2;
            return Encoding.Unicode.GetString(bytes, 0, end);
        }
        finally { sequence = GetClipboardSequenceNumber(); CloseClipboard(); }
    }

    void ReleaseCopies()
    {
        foreach (var item in previous)
        {
            if (item.Value == IntPtr.Zero) continue;
            TYMED type = TYMED.TYMED_HGLOBAL;
            if (item.Key == 2 || item.Key == 9 || item.Key == 0x82) type = TYMED.TYMED_GDI;
            if (item.Key == 3 || item.Key == 0x83) type = TYMED.TYMED_MFPICT;
            if (item.Key == 14 || item.Key == 0x8e) type = TYMED.TYMED_ENHMF;
            var medium = new STGMEDIUM { tymed = type, unionmember = item.Value };
            ReleaseStgMedium(ref medium);
        }
        previous.Clear();
    }

    public void Dispose()
    {
        try
        {
            if (!changed || GetClipboardSequenceNumber() != sequence) return;
            Open();
            try
            {
                if (GetClipboardSequenceNumber() != sequence) return;
                if (!EmptyClipboard()) throw new IOException("Could not restore clipboard ownership.");
                for (int i = 0; i < previous.Count; i++)
                {
                    var item = previous[i];
                    if (SetClipboardData(item.Key, item.Value) == IntPtr.Zero && item.Value != IntPtr.Zero)
                        throw new IOException("Could not restore a previous clipboard format.");
                    previous[i] = new KeyValuePair<uint, IntPtr>(item.Key, IntPtr.Zero);
                }
            }
            finally { CloseClipboard(); }
        }
        finally { ReleaseCopies(); clipboardWindow.Dispose(); }
    }
}
