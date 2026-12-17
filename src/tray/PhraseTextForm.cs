using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using YamlDotNet.Core;

internal sealed class PhraseTextForm : Form
{
    readonly RichTextBox body;
    readonly Button save;
    string savedText;
    bool pasting;
    PhraseSource source;

    internal PhraseTextForm(MatchPhrase phrase, int caret, Action<MatchPhrase> openYaml, Action saved, TrayPreferences preferences = null,
        Func<MatchPhrase, Control, Task<PhraseActionResult>> pasteCopy = null)
    {
        Text = phrase.Label + " — Working copy";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 500);
        MinimumSize = new Size(460, 220);
        ShowIcon = false;
        Font = SystemFonts.MessageBoxFont;

        body = new RichTextBox {
            Dock = DockStyle.Fill, DetectUrls = false, WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Both, HideSelection = false,
            AccessibleName = "Editable phrase text", Text = phrase.Template
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(body, 0, 0);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            FlowDirection = FlowDirection.RightToLeft };
        var close = new Button { Text = "Close", AutoSize = true };
        var copy = new Button { Text = "&Copy selection", AutoSize = true, Enabled = false };
        var yaml = new Button { Text = "Open source &YAML", AutoSize = true, Enabled = !String.IsNullOrEmpty(phrase.SourcePath) };
        save = new Button { Text = "&Save", AutoSize = true, Enabled = false };
        var paste = new Button { Text = "&Paste working copy", AutoSize = true, Visible = pasteCopy != null,
            Enabled = phrase.Unavailable == null && body.TextLength > 0 };
        buttons.Controls.Add(close);
        buttons.Controls.Add(paste);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(yaml);
        buttons.Controls.Add(save);
        layout.Controls.Add(buttons, 0, 1);
        var status = new Label { AutoSize = true };
        source = phrase.EditableSource;
        if (source == null && yaml.Enabled) status.Text = "Use Open source YAML to save changes to this match.";
        layout.Controls.Add(status, 0, 2);
        Controls.Add(layout);

        savedText = body.Text;
        close.Click += (s, e) => Close();
        copy.Click += (s, e) => body.Copy();
        paste.Click += async (s, e) =>
        {
            if (pasting || pasteCopy == null) return;
            pasting = true;
            buttons.Enabled = false;
            body.ReadOnly = true;
            try
            {
                var result = await pasteCopy(phrase.WorkingCopy(body.Text), this);
                if (result == PhraseActionResult.CopiedInstead)
                    status.Text = PhraseActions.CopyFallback;
                else if (result == PhraseActionResult.Completed)
                    status.Text = "Pasted the working copy without saving.";
            }
            catch (ExternalException error) { status.Text = error.Message; }
            catch (InvalidOperationException error) { status.Text = error.Message; }
            finally
            {
                pasting = false;
                body.ReadOnly = false;
                buttons.Enabled = true;
            }
        };
        yaml.Click += (s, e) => openYaml(phrase);
        body.TextChanged += (s, e) =>
        {
            paste.Enabled = phrase.Unavailable == null && body.TextLength > 0;
            save.Enabled = source != null && body.Text != savedText;
            if (source != null) status.Text = "";
        };
        save.Click += (s, e) =>
        {
            try
            {
                source = source.Save(body.Text, preferences);
                savedText = body.Text;
                save.Enabled = false;
                status.Text = "Saved to " + Path.GetFileName(phrase.SourcePath);
                saved();
            }
            catch (YamlException error) { ShowSaveError(error.Message); }
            catch (IOException error) { ShowSaveError(error.Message); }
            catch (UnauthorizedAccessException error) { ShowSaveError(error.Message); }
            catch (InvalidOperationException error) { ShowSaveError(error.Message); }
        };
        body.SelectionChanged += (s, e) => copy.Enabled = body.SelectionLength != 0;
        KeyPreview = true;
        KeyDown += (s, e) =>
        {
            if (e.KeyData != (Keys.Control | Keys.S)) return;
            e.SuppressKeyPress = true;
            save.PerformClick();
        };
        FormClosing += (s, e) => { if (!e.Cancel) e.Cancel = !ConfirmClose(); };
        CancelButton = close;
        ActiveControl = body;
        Shown += (s, e) =>
        {
            body.Select(Math.Max(0, Math.Min(caret, body.TextLength)), 0);
            body.ScrollToCaret();
        };
    }

    internal static int CaretFromPreview(TextBox preview, Point point)
    {
        int index = preview.GetCharIndexFromPosition(point);
        string text = preview.Text;
        string prefix = text.Substring(0, Math.Max(0, Math.Min(index, text.Length)));
        // RichTextBox uses a single character for each newline.
        return prefix.Replace("\r\n", "\n").Length;
    }

    internal bool ConfirmClose()
    {
        if (pasting) return false;
        if (body.Text == savedText) return true;
        using (var prompt = new Form { Text = "Unsaved changes", Font = Font, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent })
        {
            var layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1 };
            var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
            var keep = new Button { Text = "Keep editing", AutoSize = true, DialogResult = DialogResult.Cancel };
            if (source != null) buttons.Controls.Add(new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.Yes });
            buttons.Controls.Add(new Button { Text = "Discard", AutoSize = true, DialogResult = DialogResult.No });
            buttons.Controls.Add(keep);
            layout.Controls.Add(new Label { Text = "Keep the changes to " + Text + "?", UseMnemonic = false,
                AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(3, 3, 3, 12) }, 0, 0);
            layout.Controls.Add(buttons, 0, 1);
            prompt.Controls.Add(layout);
            prompt.AcceptButton = keep;
            prompt.CancelButton = keep;
            var decision = prompt.ShowDialog(this);
            if (decision == DialogResult.No) return true;
            if (decision != DialogResult.Yes) return false;
            save.PerformClick();
            return savedText == body.Text;
        }
    }

    void ShowSaveError(string message)
    {
        MessageBox.Show(this, message, "Could not save the phrase", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
