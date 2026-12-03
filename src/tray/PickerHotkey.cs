using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class PickerHotkey : NativeWindow, IDisposable
{
    const int HotkeyMessage = 0x0312;
    const uint AltModifier = 0x0001, ControlModifier = 0x0002, ShiftModifier = 0x0004;
    const uint NoRepeat = 0x4000;
    const Keys ModifierMask = Keys.Control | Keys.Alt | Keys.Shift;
    internal const Keys Default = Keys.Control | Keys.Alt | Keys.Space;
    internal static readonly Keys[] PrimaryKeys = new[] { Keys.Space }
        .Concat(Enumerable.Range((int)Keys.A, 26).Select(key => (Keys)key))
        .Concat(Enumerable.Range((int)Keys.D0, 10).Select(key => (Keys)key))
        .Concat(Enumerable.Range((int)Keys.F1, 24).Select(key => (Keys)key).Where(key => key != Keys.F12))
        .Concat(new[] { Keys.Insert, Keys.Delete, Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown,
            Keys.Left, Keys.Up, Keys.Right, Keys.Down }).ToArray();

    [DllImport("user32")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr window, int id);

    readonly Action open;
    int activeId;
    internal Keys Combination { get; private set; }
    internal bool Registered { get { return activeId != 0; } }

    internal PickerHotkey(Action open, Keys combination)
    {
        this.open = open;
        Combination = combination;
        CreateHandle(new CreateParams());
        TryChange(combination, () => { });
    }

    internal static bool IsValid(Keys combination)
    {
        return (combination & ModifierMask) != Keys.None &&
            (combination & ~(ModifierMask | Keys.KeyCode)) == Keys.None &&
            Array.IndexOf(PrimaryKeys, combination & Keys.KeyCode) >= 0;
    }

    static uint Modifiers(Keys combination)
    {
        uint flags = 0;
        if ((combination & Keys.Alt) != 0) flags |= AltModifier;
        if ((combination & Keys.Control) != 0) flags |= ControlModifier;
        if ((combination & Keys.Shift) != 0) flags |= ShiftModifier;
        return flags;
    }

    internal bool TryChange(Keys combination, Action save)
    {
        if (!IsValid(combination)) throw new ArgumentOutOfRangeException("combination");
        if (Registered && Combination == combination) return true;

        // Keep the old registration until both the replacement and its settings are ready.
        int nextId = activeId == 1 ? 2 : 1;
        if (!RegisterHotKey(Handle, nextId, Modifiers(combination) | NoRepeat, (uint)(combination & Keys.KeyCode)))
            return false;
        try { save(); }
        catch
        {
            UnregisterHotKey(Handle, nextId);
            throw;
        }
        if (Registered) UnregisterHotKey(Handle, activeId);
        activeId = nextId;
        Combination = combination;
        return true;
    }

    internal static string Display(Keys keys)
    {
        return new KeysConverter().ConvertToInvariantString(keys);
    }

    protected override void WndProc(ref Message message)
    {
        if (Registered && message.Msg == HotkeyMessage && message.WParam.ToInt32() == activeId)
        {
            uint data = unchecked((uint)message.LParam.ToInt64());
            uint modifiers = data & (AltModifier | ControlModifier | ShiftModifier);
            if ((Keys)(data >> 16) == (Combination & Keys.KeyCode) && modifiers == Modifiers(Combination)) open();
        }
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (Registered) UnregisterHotKey(Handle, activeId);
        activeId = 0;
        DestroyHandle();
    }
}
