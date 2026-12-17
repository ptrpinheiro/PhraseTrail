using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;

internal enum PhraseActionResult { Cancelled, Completed, CopiedInstead }

internal sealed class PhraseActions
{
    internal const string CopyFallback = "The phrase was copied. Click your destination and press Ctrl+V.";
    internal bool Busy { get; private set; }
    readonly Action<MatchPhrase> used;

    internal PhraseActions(Action<MatchPhrase> used = null) { this.used = used; }

    internal async Task<PhraseActionResult> Use(MatchPhrase phrase, PasteTarget target, bool paste, Control owner)
    {
        if (Busy || phrase.Unavailable != null) return PhraseActionResult.Cancelled;
        Busy = true;
        try
        {
            var result = await Deliver(phrase, target, paste, owner);
            if (result != PhraseActionResult.Cancelled && used != null) used(phrase);
            return result;
        }
        finally { Busy = false; }
    }

    static async Task<PhraseActionResult> Deliver(MatchPhrase phrase, PasteTarget target, bool paste, Control owner)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (phrase.Fields.Count != 0)
        {
            using (var form = new PhraseInputForm(phrase))
            {
                if (form.ShowDialog(owner) != DialogResult.OK) return PhraseActionResult.Cancelled;
                values = form.Values();
            }
        }

        var value = phrase.Render(values, DateTime.Now);
        if (value.Text.Length == 0 && value.Html == null)
            throw new InvalidOperationException("The expanded phrase is empty.");

        if (!paste)
        {
            WindowsPaste.PutOnClipboard(owner.Handle, value);
            if (WindowsPaste.CanRestore(target)) WindowsPaste.SetForegroundWindow(target.Window);
            return PhraseActionResult.Completed;
        }

        uint? sequence = null;
        if (WindowsPaste.CanRestore(target))
        {
            WindowsPaste.SetForegroundWindow(target.Window);
            for (int attempt = 0; attempt < 18 && WindowsPaste.CanRestore(target); attempt++)
            {
                if (WindowsPaste.HasFocus(target) && WindowsPaste.ModifiersAreUp())
                {
                    sequence = WindowsPaste.PutOnClipboard(owner.Handle, value);
                    if (WindowsPaste.SendPaste(target, sequence.Value, value.CursorSteps)) return PhraseActionResult.Completed;
                    break;
                }
                await Task.Delay(30);
            }
        }
        if (sequence.HasValue && sequence.Value != WindowsPaste.GetClipboardSequenceNumber())
            throw new InvalidOperationException("The clipboard changed. Choose Copy or try Paste again.");
        if (!sequence.HasValue) WindowsPaste.PutOnClipboard(owner.Handle, value);
        return PhraseActionResult.CopiedInstead;
    }
}
