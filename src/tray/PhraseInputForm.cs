using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed class PhraseInputForm : Form
{
    readonly Dictionary<string, Control> inputs = new Dictionary<string, Control>(StringComparer.Ordinal);

    internal PhraseInputForm(MatchPhrase phrase)
    {
        Text = phrase.Label;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(500, Math.Min(490, 85 + phrase.Fields.Count * 56));
        MinimumSize = new Size(430, 160);
        Font = SystemFonts.MessageBoxFont;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true, Padding = new Padding(8), WrapContents = false };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var submit = new Button { Text = "Continue", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(submit);
        CancelButton = cancel;
        AcceptButton = submit;

        var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12, 8, 12, 4) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var field in phrase.Fields)
        {
            layout.Controls.Add(new Label { Text = field.Prompt, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(450, 0) });
            Control input;
            if (field.Choices == null)
            {
                var text = new TextBox { Text = field.Default, Multiline = field.Multiline, AcceptsReturn = field.Multiline };
                if (field.Multiline) { text.Height = 70; text.ScrollBars = ScrollBars.Vertical; }
                input = text;
            }
            else
            {
                var choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                choice.Items.AddRange(field.Choices);
                int initial = Array.IndexOf(field.Choices, field.Default);
                choice.SelectedIndex = initial < 0 ? 0 : initial;
                input = choice;
            }
            input.Dock = DockStyle.Top;
            input.AccessibleName = field.Prompt;
            inputs.Add(field.Key, input);
            layout.Controls.Add(input);
        }
        panel.Controls.Add(layout);
        Controls.Add(panel);
        Controls.Add(buttons);
        ActiveControl = inputs[phrase.Fields[0].Key];
    }

    internal Dictionary<string, string> Values()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in inputs) values.Add(input.Key, input.Value.Text);
        return values;
    }
}
