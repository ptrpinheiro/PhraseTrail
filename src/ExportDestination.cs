using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;

internal static class ExportDestination
{
    internal static string NewRun(string parent)
    {
        return Path.Combine(parent, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
    }

    internal static string DefaultMatchFolder()
    {
        string config = Environment.GetEnvironmentVariable("ESPANSO_CONFIG_DIR");
        if (String.IsNullOrWhiteSpace(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "espanso");
        return Path.GetFullPath(Path.Combine(config, "match"));
    }

    static Label Line(string text)
    {
        return new Label { Text = text, AutoSize = true, UseMnemonic = false,
            MaximumSize = new Size(548, 0), Margin = new Padding(0, 2, 0, 4) };
    }

    static TreeNode ItemNode(Editor.TreeChoice choice, bool included)
    {
        var node = new TreeNode(choice.Caption) { Tag = choice, Checked = included };
        if (!choice.IsPhrase) node.Nodes.Add(new TreeNode("Loading…"));
        return node;
    }

    static IEnumerable<TreeNode> Descendants(TreeNode node)
    {
        foreach (TreeNode child in node.Nodes)
        {
            if (child.Tag == null) continue;
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    static bool HasSelection(TreeNode node)
    {
        return node.Checked || Descendants(node).Any(child => child.Checked);
    }

    static void CollectExclusions(TreeNode node, List<Editor.TreeChoice> output)
    {
        var choice = (Editor.TreeChoice)node.Tag;
        if (choice.IsPhrase)
        {
            if (node.Checked != node.Parent.Checked)
                output.Add(new Editor.TreeChoice { Id = choice.Id, ParentId = choice.ParentId, IsPhrase = true, Include = node.Checked });
            return;
        }
        if (!node.Checked || (node.Parent != null && !node.Parent.Checked))
        {
            bool mixed = HasSelection(node);
            output.Add(new Editor.TreeChoice { Id = choice.Id, ParentId = choice.ParentId, Caption = choice.Caption,
                DirectOnly = !node.Checked && mixed, Include = node.Checked });
            if (!mixed) return;
        }
        foreach (TreeNode child in node.Nodes)
            if (child.Tag != null) CollectExclusions(child, output);
    }
    internal static bool Choose(Editor editor, List<Editor.TreeChoice> exclusions, out string archive, out string matchFolder,
        out bool skipDuplicates, out bool byFolder)
    {
        archive = null;
        matchFolder = null;
        skipDuplicates = false;
        byFolder = true;
        var currentFile = editor.CurrentFile();
        string project = Path.GetFullPath("exports"), customFolder = null, espansoFolder = DefaultMatchFolder();
        Application.EnableVisualStyles();
        using (var form = new Form {
            Text = "Export from PhraseExpress", StartPosition = FormStartPosition.CenterScreen,
            Font = SystemFonts.MessageBoxFont, AutoScaleMode = AutoScaleMode.Font,
            FormBorderStyle = FormBorderStyle.Sizable, MinimizeBox = true, MaximizeBox = true,
            ClientSize = new Size(640, 720), MinimumSize = new Size(420, 380)
        })
        using (var bold = new Font(form.Font, FontStyle.Bold))
        {
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
                Padding = new Padding(16, 8, 16, 8), GrowStyle = TableLayoutPanelGrowStyle.AddRows };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            scroll.Controls.Add(layout);
            Action<string> heading = title => {
                var label = Line(title);
                label.Font = bold;
                label.Margin = new Padding(0, 9, 0, 2);
                layout.Controls.Add(label);
            };
            heading("PhraseExpress library");
            var libraries = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "PhraseExpress library" };
            layout.Controls.Add(libraries);
            heading("Folders and phrases to export");
            layout.Controls.Add(Line("Expand a folder to see its phrases and subfolders. Select a phrase to preview its text. Check the items you want to export."));
            var tree = new TreeView { CheckBoxes = true, Dock = DockStyle.Fill, Height = 224,
                HideSelection = false, AccessibleName = "Folders and phrases to export" };
            layout.Controls.Add(tree);
            heading("Phrase preview");
            var preview = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill, Height = 54, AccessibleName = "Phrase preview" };
            layout.Controls.Add(preview);
            tree.AfterSelect += delegate(object sender, TreeViewEventArgs args) {
                var item = args.Node.Tag as Editor.TreeChoice;
                preview.Text = item == null || !item.IsPhrase ? "" :
                    String.IsNullOrWhiteSpace(item.Preview) ? "The editor has no plain-text preview for this phrase." : item.Preview;
            };
            var status = Line("Loading libraries from PhraseExpress…");
            layout.Controls.Add(status);
            var roots = new Dictionary<IntPtr, TreeNode>();
            var export = new Button { Text = "&Export", AutoSize = true, Enabled = false };
            CancellationTokenSource reading = null;
            bool closeAfterRead = false;
            Func<IntPtr, IProgress<Editor.TreeChoice>, Task<List<Editor.TreeChoice>>> load = async (parent, progress) => {
                using (var source = new CancellationTokenSource())
                {
                    reading = source;
                    tree.Enabled = libraries.Enabled = export.Enabled = false;
                    try { return await Task.Run(() => editor.BrowseItems(parent, source.Token, progress)); }
                    catch (OperationCanceledException) { return null; }
                    catch (IOException ex) { status.Text = ex.Message; return null; }
                    finally
                    {
                        reading = null;
                        tree.Enabled = libraries.Enabled = true;
                        export.Enabled = tree.Nodes.Count > 0;
                        if (closeAfterRead) form.BeginInvoke(new Action(form.Close));
                    }
                }
            };
            form.FormClosing += delegate(object sender, FormClosingEventArgs args) {
                if (reading == null) return;
                args.Cancel = true;
                closeAfterRead = true;
                status.Text = "Restoring the editor before closing…";
                reading.Cancel();
            };
            bool cascading = false;
            tree.AfterCheck += delegate(object sender, TreeViewEventArgs args) {
                if (cascading) return;
                cascading = true;
                try { foreach (var child in Descendants(args.Node)) child.Checked = args.Node.Checked; }
                finally { cascading = false; }
            };
            tree.BeforeExpand += async delegate(object sender, TreeViewCancelEventArgs args) {
                var node = args.Node;
                if (node.Nodes.Count != 1 || node.Nodes[0].Tag != null) return;
                if (reading != null) { args.Cancel = true; return; }
                var choice = (Editor.TreeChoice)node.Tag;
                status.Text = "Reading phrases and folders in " + choice.Caption + "…";
                var placeholder = node.Nodes[0];
                var shown = new HashSet<IntPtr>();
                bool finished = false;
                Action<Editor.TreeChoice> append = child => {
                    if (!finished && !closeAfterRead && shown.Add(child.Id))
                        node.Nodes.Insert(placeholder.Index, ItemNode(child, node.Checked));
                };
                var children = await load(choice.Id, new Progress<Editor.TreeChoice>(append));
                if (children == null || closeAfterRead)
                {
                    finished = true;
                    node.Nodes.Clear();
                    node.Nodes.Add(new TreeNode("Expand again to retry."));
                    node.Collapse();
                    return;
                }
                foreach (var child in children) append(child);
                finished = true;
                placeholder.Remove();
                status.Text = children.Count == 0 ? "This folder contains no exportable items." :
                    children.Count(c => c.IsPhrase) + " phrases and " + children.Count(c => !c.IsPhrase) + " folders in " + choice.Caption + ".";
            };
            libraries.SelectedIndexChanged += delegate {
                var file = libraries.SelectedItem as Editor.TreeChoice;
                preview.Clear();
                tree.Nodes.Clear();
                if (file == null) return;
                TreeNode root;
                if (!roots.TryGetValue(file.Id, out root)) roots.Add(file.Id, root = ItemNode(file, true));
                tree.Nodes.Add(root);
                root.Expand();
            };
            form.Shown += async delegate {
                var files = await load(IntPtr.Zero, null);
                if (files == null || closeAfterRead) return;
                if (files.Count == 0)
                {
                    status.Text = "No phrase files with entries are visible. Clear any search in PhraseExpress and reopen Exporter.cmd.";
                    return;
                }
                libraries.Items.AddRange(files.Cast<object>().ToArray());
                libraries.SelectedItem = files.FirstOrDefault(file => file.Id == currentFile) ?? files[0];
                export.Enabled = reading == null;
            };

            heading("Destination");
            var destination = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Export destination" };
            destination.Items.AddRange(new object[] { "Project exports folder", "Custom export folder", "Install matches in Espanso" });
            layout.Controls.Add(destination);
            var paths = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var location = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "Destination path" };
            var browse = new Button { Text = "&Browse…", AutoSize = true };
            paths.Controls.Add(location, 0, 0);
            paths.Controls.Add(browse, 1, 0);
            layout.Controls.Add(paths);
            var hint = Line("");
            layout.Controls.Add(hint);
            Action showPath = () => {
                int mode = destination.SelectedIndex;
                browse.Enabled = mode != 0;
                location.Text = mode == 0 ? project : mode == 1 ? customFolder ?? "" : espansoFolder;
                hint.Text = mode == 2 ? "Choose Espanso's match folder. The archive and review.txt go in the project exports folder." :
                    mode == 1 && customFolder == null ? "Click Browse to select a folder for your export." :
                    "A new folder here will contain the archive, Espanso matches and review.txt.";
            };
            destination.SelectedIndexChanged += delegate { showPath(); };
            destination.SelectedIndex = 0;
            browse.Click += delegate {
                bool install = destination.SelectedIndex == 2;
                using (var dialog = new FolderBrowserDialog { Description = install ? "Choose Espanso's match folder." :
                    "Choose a folder for the export.", ShowNewFolderButton = !install, SelectedPath = location.Text })
                {
                    if (dialog.ShowDialog(form) != DialogResult.OK) return;
                    if (install) espansoFolder = dialog.SelectedPath;
                    else customFolder = dialog.SelectedPath;
                    showPath();
                }
            };
            heading("Espanso options");
            var folders = new CheckBox { Text = "Keep PhraseExpress folder structure", AutoSize = true, Checked = true };
            var skip = new CheckBox { Text = "Skip duplicate matches", AutoSize = true };
            layout.Controls.Add(folders);
            layout.Controls.Add(skip);
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };

            export.Click += delegate {
                try
                {
                    if (destination.SelectedIndex == 1 && customFolder == null)
                        throw new IOException("Click Browse and choose a destination before exporting.");
                    if (destination.SelectedIndex == 2) CheckMatchFolder(espansoFolder);
                    if (tree.Nodes.Count == 0 || !HasSelection(tree.Nodes[0]))
                        throw new IOException("Check at least one folder or phrase to export.");
                    editor.SetSource((Editor.TreeChoice)tree.Nodes[0].Tag);
                    form.DialogResult = DialogResult.OK;
                }
                catch (IOException ex) { MessageBox.Show(form, ex.Message, "Check export settings", MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
            footer.Controls.AddRange(new Control[] { cancel, export });
            form.Controls.Add(scroll);
            form.Controls.Add(footer);
            form.CancelButton = cancel;
            form.AcceptButton = export;
            if (form.ShowDialog() != DialogResult.OK) return false;
            CollectExclusions(tree.Nodes[0], exclusions);
            if (destination.SelectedIndex == 1) archive = NewRun(customFolder);
            if (destination.SelectedIndex == 2) matchFolder = espansoFolder;
            skipDuplicates = skip.Checked;
            byFolder = folders.Checked;
            return true;
        }
    }

    internal static void CheckMatchFolder(string matchFolder)
    {
        if (!Directory.Exists(matchFolder) || Path.GetDirectoryName(matchFolder) == null)
            throw new IOException("Choose an existing Espanso match folder. Run espanso path to locate its Config directory: " + matchFolder);
        string target = Path.Combine(matchFolder, "PhraseExpress");
        string flat = Path.Combine(matchFolder, "phraseexpress.yml");
        if (Directory.Exists(target) || File.Exists(target) || File.Exists(flat))
            throw new IOException("An existing PhraseExpress import was found. Move it outside the Espanso match folder before exporting again: " + matchFolder);
    }

    internal static string Publish(string archive, string matchFolder, bool byFolder)
    {
        CheckMatchFolder(matchFolder);
        string source = Path.Combine(archive, "match");
        if (byFolder) source = Path.Combine(source, "PhraseExpress");
        string target = Path.Combine(matchFolder, "PhraseExpress");
        // Build the complete YAML tree outside Espanso's watched match folder.
        string staging = Path.Combine(Path.GetDirectoryName(matchFolder), ".phraseexpress-publish-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (string file in Directory.EnumerateFiles(source, "*.yml", SearchOption.AllDirectories))
            {
                if (Program.Cancelled) throw new OperationCanceledException();
                string copy = Path.Combine(staging, file.Substring(source.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                File.Copy(file, copy);
            }
            if (Program.Cancelled) throw new OperationCanceledException();
            CheckMatchFolder(matchFolder);
            Directory.Move(staging, target);
            return target;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }
}
