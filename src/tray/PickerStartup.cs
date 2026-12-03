using System.IO;
using Microsoft.Win32;

internal sealed class PickerStartup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string Argument = "--startup";
    readonly string executable, keyPath;

    internal PickerStartup(string executable, string keyPath = RunKey)
    {
        this.executable = executable;
        this.keyPath = keyPath;
    }

    internal bool IsRegistered()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(keyPath))
            return key != null && key.GetValue(TrayProgram.Name) != null;
    }

    internal void SetRegistered(bool enabled)
    {
        if (enabled)
        {
            string command = "\"" + executable + "\" " + Argument;
            if (command.Length > 260)
                throw new IOException("The path to PhraseTrail is too long for Windows startup. Move it to a shorter path and try again.");
            using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
                key.SetValue(TrayProgram.Name, command, RegistryValueKind.String);
        }
        else
        {
            using (var key = Registry.CurrentUser.OpenSubKey(keyPath, true))
                if (key != null) key.DeleteValue(TrayProgram.Name, false);
        }
    }
}
