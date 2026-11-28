using System.Drawing;
using System.Windows.Forms;

internal sealed class PreviewSizeForm : Form
{
    readonly NumericUpDown minimum, lines;

    internal PreviewSizeForm(int currentMinimum, int currentLimit)
    {
        Text = "Preview size";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(330, 145);

        var layout = new TableLayoutPanel { Dock = DockStyle.Top, Padding = new Padding(12), AutoSize = true, ColumnCount = 2 };
        minimum = AddSetting(layout, 0, "Minimum height (lines)", currentMinimum);
        lines = AddSetting(layout, 1, "Maximum text lines", currentLimit);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Save", DialogResult = DialogResult.OK };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        Controls.Add(layout);
        Controls.Add(buttons);
        CancelButton = cancel;
        AcceptButton = save;
        ActiveControl = minimum;
    }

    static NumericUpDown AddSetting(TableLayoutPanel layout, int row, string label, int current)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        var input = new NumericUpDown { Minimum = 1, Maximum = TrayPreferences.MaxPreviewLines,
            Value = current, Width = 65, AccessibleName = label };
        layout.Controls.Add(input, 1, row);
        return input;
    }

    internal int MinimumLines { get { return (int)minimum.Value; } }
    internal int LineLimit { get { return (int)lines.Value; } }
}
