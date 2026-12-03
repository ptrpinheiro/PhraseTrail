using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class RenameEntryForm : Form
{
    internal RenameEntryForm(string kind, string name, Action<string> rename)
    {
        Text = "Rename " + kind;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size(420, 108);

        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
        var caption = new Label { Text = "&New name", Dock = DockStyle.Top, AutoSize = true };
        var input = new TextBox { Text = name, Dock = DockStyle.Top, AccessibleName = "New name" };
        content.Controls.Add(input);
        content.Controls.Add(caption);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Rename" };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        Controls.Add(content);
        Controls.Add(buttons);
        CancelButton = cancel;
        AcceptButton = save;
        ActiveControl = input;
        input.SelectAll();
        input.TextChanged += (sender, args) => save.Enabled = !String.IsNullOrWhiteSpace(input.Text);
        save.Click += (sender, args) =>
        {
            string requested = input.Text.Trim();
            if (requested.Any(Char.IsControl))
            {
                MessageBox.Show(this, "Enter a name on one line.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                if (requested != name) rename(requested);
                DialogResult = DialogResult.OK;
            }
            catch (System.IO.IOException error) { ShowError(error.Message); }
            catch (UnauthorizedAccessException error) { ShowError(error.Message); }
            catch (InvalidOperationException error) { ShowError(error.Message); }
            catch (YamlDotNet.Core.YamlException) { ShowError("The new name could not be saved in the source YAML."); }
        };
    }

    void ShowError(string message)
    {
        MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
