using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal sealed class EditorMessageException : IOException
{
    public EditorMessageException(string message) : base(message) { }
}

internal static class Native
{
    internal delegate bool EnumWindow(IntPtr window, IntPtr parameter);
    [DllImport("user32")] internal static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
    [DllImport("user32")] internal static extern bool EnumChildWindows(IntPtr window, EnumWindow callback, IntPtr parameter);
    [DllImport("user32")] internal static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] internal static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32")] internal static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] internal static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32")] internal static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder buffer, int length);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SendMessageTimeout(
        IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    public static string Class(IntPtr window)
    {
        var buffer = new StringBuilder(180);
        GetClassName(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static IntPtr Send(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        IntPtr result;
        if (window == IntPtr.Zero) throw new EditorMessageException("The editor control is unavailable.");
        // Large entries may occupy the UI thread for more than Windows' five-second
        // 'hung' threshold while it builds the editor or renders an RTF clipboard copy.
        if (SendMessageTimeout(window, message, wParam, lParam, 0, 25000, out result) == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            throw new EditorMessageException(String.Format("Editor request 0x{0:x} failed on {1} (Windows error {2}).",
                message, Class(window).Length == 0 ? "a closed control" : Class(window), error));
        }
        return result;
    }

    public static string Text(IntPtr window)
    {
        int size = Math.Max(256, checked((int)Send(window, 14, IntPtr.Zero, IntPtr.Zero).ToInt64() + 2));
        // Some Delphi controls under-report WM_GETTEXTLENGTH as their pane is being rebuilt.
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(checked(size * 2));
            try
            {
                int copied = Send(window, 13, new IntPtr(size), buffer).ToInt32();
                if (copied < 0 || copied >= size)
                    throw new EditorMessageException("The editor returned an inconsistent field length.");
                if (copied < size - 1) return Marshal.PtrToStringUni(buffer, copied);
            }
            finally { Marshal.FreeHGlobal(buffer); }
            if (size >= 16 * 1024 * 1024)
                throw new EditorMessageException("The editor field exceeds the supported length.");
            size = checked(size * 2);
        }
    }

    public static string PreviewText(IntPtr window)
    {
        const int size = 1025;
        var buffer = Marshal.AllocHGlobal(size * 2);
        try
        {
            int copied = Send(window, 13, new IntPtr(size), buffer).ToInt32();
            if (copied <= 0 || copied >= size) return "";
            string text = Marshal.PtrToStringUni(buffer, copied);
            return copied == size - 1 ? text.TrimEnd() + "…" : text;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}

internal sealed class Pane
{
    readonly Dictionary<IntPtr, string> controls = new Dictionary<IntPtr, string>();
    public Pane(IntPtr main)
    {
        Native.EnumChildWindows(main, delegate(IntPtr w, IntPtr unused) {
            if (Native.IsWindowVisible(w)) controls[w] = Native.Class(w);
            return true;
        }, IntPtr.Zero);
    }
    public IEnumerable<IntPtr> Of(string type) { return controls.Where(p => p.Value == type).Select(p => p.Key); }
    public bool Inside(IntPtr window, IntPtr ancestor)
    {
        for (var p = Native.GetParent(window); controls.ContainsKey(p); p = Native.GetParent(p))
            if (p == ancestor) return true;
        return false;
    }
    public bool UnderClass(IntPtr window, string part)
    {
        string type;
        for (var p = Native.GetParent(window); controls.TryGetValue(p, out type); p = Native.GetParent(p))
            if (type.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }
    public string[] Frames { get { return controls.Values.Where(c => c.EndsWith("Frame")).Distinct().ToArray(); } }
    public string Label()
    {
        // File and system rows put their display name directly on the frame.
        // Other TEdit descendants can hold search text, triggers or numeric settings.
        string titleFrame = IsFile ? "TFileFrame" :
            !IsFolder && !IsPhrase && Of("TExtendedFrame").Any() ? "TExtendedFrame" : null;
        if (titleFrame != null)
        {
            var frames = new HashSet<IntPtr>(Of(titleFrame));
            var titles = Of("TEdit").Where(w => frames.Contains(Native.GetParent(w))).ToArray();
            if (titles.Length == 1)
            {
                string title = Native.Text(titles[0]);
                if (!String.IsNullOrWhiteSpace(title)) return title;
            }
        }
        var edits = Of("TEdit").Where(w => Native.Class(Native.GetParent(w)) == "TPanel" && !UnderClass(w, "Trigger")).ToArray();
        if (edits.Length > 1) throw new EditorMessageException("The editor does not expose a unique description field.");
        string label = edits.Length == 1 ? Native.Text(edits[0]) : "";
        if (label.Length != 0 || !IsFile) return label;
        // A file root has no phrase description. Some layouts expose its filename
        // in a read-only field or the status bar; others only draw a tree caption.
        foreach (var control in controls)
        {
            if (control.Value != "TStatusBar" && control.Value != "msctls_statusbar32" &&
                !(UnderClass(control.Key, "TFileFrame") && control.Value.EndsWith("Edit") &&
                  !UnderClass(control.Key, "Trigger"))) continue;
            string file = Native.Text(control.Key).Trim().Trim('"');
            if (Regex.IsMatch(file, @"^[^\r\n]*\.(pexdb|pexsql|pxp)$", RegexOptions.IgnoreCase))
                return Path.GetFileNameWithoutExtension(file);
        }
        return "";
    }
    public bool IsFile { get { return Of("TFileFrame").Any(); } }
    public bool IsPhrase { get { return Of("TPhraseFrame").Any(); } }
    public bool IsFolder { get { return Frames.Any(c => Regex.IsMatch(c, "Folder|Database|FileFrame", RegexOptions.IgnoreCase)); } }
    public string Signature(string label)
    {
        // The tree can move before the editor replaces its controls or loads the new text.
        var frames = controls.Where(c => c.Value.EndsWith("Frame") || c.Value == "TRichViewEdit")
            .Select(c => c.Key.ToInt64()).OrderBy(id => id);
        var lengths = Of("TRichViewEdit").Select(w => Native.Send(w, 14, IntPtr.Zero, IntPtr.Zero).ToInt64());
        return label + "\0" + String.Join(",", frames) + "\0" + String.Join(",", lengths);
    }
    public bool IsSystem(string label)
    {
        return Frames.Any(c => Regex.IsMatch(c, "Trash|Recycle|LastUsed|Clipboard(Cache|History)|AutoLearn", RegexOptions.IgnoreCase))
            || (!IsPhrase && new[] {"Trash", "Recycle Bin", "Clipboard Cache", "Last Used", "Papierkorb"}.Contains(label, StringComparer.OrdinalIgnoreCase));
    }
    public void ReadTriggers(Phrase record)
    {
        var autotexts = new List<string>();
        var other = new List<string>();
        foreach (var frame in controls.Where(p => p.Value.StartsWith("TTrigger") && p.Value.EndsWith("SectionFrame")))
        {
            var values = Of("TEdit").Where(w => Inside(w, frame.Key)).Select(Native.Text).Where(s => s.Length > 0).ToArray();
            if (frame.Value == "TTriggerAtextSectionFrame") autotexts.AddRange(values);
            else other.Add(frame.Value + (values.Length == 0 ? "" : " " + String.Join(" ", values)));
        }
        record.Autotexts = autotexts.Distinct(StringComparer.Ordinal).ToArray();
        record.OtherTriggers = other.ToArray();
    }
}

internal sealed class Editor
{
    internal sealed class NotOpen : IOException
    {
        internal NotOpen() : base("The PhraseExpress editor is not open.") { }
    }
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();

    internal static Editor OpenInteractive()
    {
        try { return new Editor(true); }
        catch (NotOpen) { }
        string exe = null;
        foreach (var process in Process.GetProcessesByName("phraseexpress"))
        using (process)
        {
            try { exe = process.MainModule.FileName; } catch (System.ComponentModel.Win32Exception) { }
            if (File.Exists(exe)) break;
        }
        if (!File.Exists(exe))
            exe = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") }
                .Select(folder => Path.Combine(folder, "PhraseExpress", "phraseexpress.exe")).FirstOrDefault(File.Exists);
        if (exe == null)
        {
            using (var picker = new System.Windows.Forms.OpenFileDialog { Title = "Locate the installed PhraseExpress application",
                Filter = "PhraseExpress application (phraseexpress.exe)|phraseexpress.exe" })
            {
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
                exe = picker.FileName;
            }
        }
        Console.WriteLine("Opening PhraseExpress...");
        var launch = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
        using (Process.Start(launch)) { }
        var timer = Stopwatch.StartNew();
        bool reopened = false;
        while (timer.ElapsedMilliseconds < 15000)
        {
            Thread.Sleep(350);
            try { return new Editor(true, timer.ElapsedMilliseconds >= 1500); } catch (NotOpen) { }
            if (!reopened && timer.ElapsedMilliseconds >= 6000)
            {
                reopened = true;
                using (Process.Start(launch)) { }
            }
        }
        throw new IOException("PhraseExpress started, but its editor window did not appear. Open its editor from the tray and retry.");
    }
    readonly IntPtr main, tree;
    readonly uint process;
    readonly string version;
    IntPtr previewedRoot;
    static readonly Regex RichObjects = new Regex(@"\\(?:pict|object|shp|trowd|field)\b", RegexOptions.IgnoreCase);
    const int Sibling = 1, Parent = 3, Child = 4, NextVisible = 6, Caret = 9;
    public Library Progress { get; private set; }

    public Editor(bool restore = false, bool includeHidden = false)
    {
        var editors = new List<IntPtr>();
        Native.EnumWindows(delegate(IntPtr w, IntPtr unused) {
            if ((Native.IsWindowVisible(w) || includeHidden) && Native.Class(w) == "TpexMWnd4")
            {
                uint id;
                Native.GetWindowThreadProcessId(w, out id);
                using (var app = Process.GetProcessById((int)id))
                    if (String.Equals(app.ProcessName, "phraseexpress", StringComparison.OrdinalIgnoreCase)) editors.Add(w);
            }
            return true;
        }, IntPtr.Zero);
        if (editors.Any(Native.IsWindowVisible)) editors.RemoveAll(w => !Native.IsWindowVisible(w));
        if (editors.Count == 0) throw new NotOpen();
        if (editors.Count != 1) throw new IOException("More than one PhraseExpress editor is open. Close the extra editor and retry.");
        main = editors[0];
        if (restore && (Native.IsIconic(main) || !Native.IsWindowVisible(main)))
        {
            ShowWindowAsync(main, 9);
            for (int retry = 0; retry < 20 && (Native.IsIconic(main) || !Native.IsWindowVisible(main)); retry++) Thread.Sleep(50);
            if (!Native.IsWindowVisible(main)) throw new NotOpen();
        }
        Native.GetWindowThreadProcessId(main, out process);
        version = Native.Text(main);
        var trees = new Pane(main).Of("TVirtualStringTree").ToArray();
        if (restore && trees.Length != 1 && Native.IsWindowEnabled(main) && SetForegroundWindow(main) && GetForegroundWindow() == main)
        {
            System.Windows.Forms.SendKeys.SendWait("^2");
            for (int retry = 0; retry < 20 && trees.Length != 1; retry++)
            {
                Thread.Sleep(100);
                trees = new Pane(main).Of("TVirtualStringTree").ToArray();
            }
        }
        if (trees.Length != 1) throw new IOException("Use Ctrl+2 in PhraseExpress to show the two-column tree. Clear any search, then select the folder.");
        tree = trees[0];
    }

    IntPtr Node(int relation, IntPtr item)
    {
        try { return Native.Send(tree, 0x110a, new IntPtr(relation), item); }
        catch (EditorMessageException)
        {
            Thread.Sleep(300);
            return Native.Send(tree, 0x110a, new IntPtr(relation), item);
        }
    }
    IntPtr Selected { get { return Node(Caret, IntPtr.Zero); } }
    void Check(IntPtr expected)
    {
        uint pid;
        Native.GetWindowThreadProcessId(tree, out pid);
        if (pid != process || !Native.IsWindowVisible(main) || Native.IsIconic(main) ||
            !Native.IsWindowEnabled(main) || expected == IntPtr.Zero || Selected != expected)
            throw new IOException("The selection or editor changed. Close any dialog, select the desired folder and retry.");
    }
    void Key(int key, IntPtr from, IntPtr to)
    {
        Check(from);
        var waiting = Stopwatch.StartNew();
        bool announced = false;
        while (new[] {16, 17, 18}.Any(k => Native.GetAsyncKeyState(k) < 0))
        {
            if (!announced && waiting.ElapsedMilliseconds > 1800)
            {
                Console.WriteLine("Waiting for Shift, Ctrl and Alt to be released.");
                announced = true;
            }
            if (waiting.ElapsedMilliseconds > 120000 || (Program.Cancelled && waiting.ElapsedMilliseconds > 2000))
                throw new IOException("A modifier key is still held.");
            Thread.Sleep(70);
            Check(from);
        }
        Native.Send(tree, 0x100, new IntPtr(key), new IntPtr(1));
        Native.Send(tree, 0x101, new IntPtr(key), new IntPtr(unchecked((int)0xc0000001)));
        Check(to);
    }
    public void Describe()
    {
        var p = new Pane(main);
        var selected = Selected;
        Check(selected);
        Console.WriteLine("Editor: " + version);
        string name = p.Label();
        Console.WriteLine("Selected: " + (name.Length == 0 && p.IsFile ? "(selected phrase file, caption unavailable)" : name));
        Console.WriteLine("Visible panels: " + String.Join(", ", p.Frames));
        Console.WriteLine("Has children: " + (Node(Child, selected) != IntPtr.Zero));
        var indices = new List<int>();
        var seen = new HashSet<IntPtr>();
        for (var parent = selected; parent != IntPtr.Zero; parent = Node(Parent, parent))
        {
            int index = 0;
            for (var sibling = parent; sibling != IntPtr.Zero; sibling = Node(2, sibling))
            {
                if (!seen.Add(sibling)) throw new IOException("The tree changed while inspecting its position.");
                index++;
            }
            indices.Add(index);
        }
        indices.Reverse();
        Console.WriteLine("Tree position: " + String.Join(".", indices));
    }

    internal sealed class TreeChoice
    {
        internal IntPtr Id;
        internal string Caption;
        internal bool IsPhrase;
        internal string Preview;
        internal bool DirectOnly;
        internal bool Include;
        internal IntPtr ParentId;
        public override string ToString() { return Caption; }
    }

    // Keep each browsing action reversible, including temporary expansions. No
    // phrase bodies or clipboard formats are read to populate the folder tree.
    sealed class BrowserNavigation : IDisposable
    {
        readonly Editor editor;
        readonly CancellationToken cancel;
        readonly Stack<Action> undo = new Stack<Action>();
        internal BrowserNavigation(Editor editor, CancellationToken cancel = default(CancellationToken))
        { this.editor = editor; this.cancel = cancel; }
        void Step(int key, IntPtr from, IntPtr to, int inverse)
        {
            editor.Key(key, from, to);
            undo.Push(delegate { editor.Key(inverse, to, from); });
        }
        void Visible(IntPtr target)
        {
            IntPtr start = editor.Selected;
            if (start == target) return;
            // Search both ways so nearby siblings are cheap in a large open tree.
            IntPtr forward = start, backward = start;
            var seenForward = new HashSet<IntPtr>();
            var seenBackward = new HashSet<IntPtr>();
            int dir;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (forward != IntPtr.Zero && seenForward.Add(forward)) forward = editor.Node(NextVisible, forward);
                else forward = IntPtr.Zero;
                if (forward == target) { dir = 1; break; }
                if (backward != IntPtr.Zero && seenBackward.Add(backward)) backward = editor.Node(7, backward);
                else backward = IntPtr.Zero;
                if (backward == target) { dir = -1; break; }
                if (forward == IntPtr.Zero && backward == IntPtr.Zero) throw new IOException("The folder is no longer visible. Reopen Exporter.cmd to reload the tree.");
            }
            var route = dir == 1 ? seenForward : seenBackward;
            var ancestors = new HashSet<IntPtr>();
            for (var p = editor.Node(Parent,target); p != IntPtr.Zero; p = editor.Node(Parent,p))
                if (!ancestors.Add(p)) throw new IOException("The folder tree changed.");
            for (var p = start; p != target;)
            {
                cancel.ThrowIfCancellationRequested();
                if (!route.Remove(p)) throw new IOException("The folder tree changed during navigation.");
                if (dir == 1 && !ancestors.Contains(p) && editor.HasVisibleChild(p))
                    Step(109,p,p,107);
                var next = editor.Node(dir == 1 ? NextVisible : 7, p);
                if (next == IntPtr.Zero) throw new IOException("The folder tree changed during navigation.");
                Step(dir == 1 ? 40 : 38, p, next, dir == 1 ? 38 : 40);
                p = next;
            }
        }
        internal void Go(IntPtr target)
        {
            var chain = new Stack<IntPtr>();
            var seen = new HashSet<IntPtr>();
            for (var p = editor.Node(Parent,target); p != IntPtr.Zero; p = editor.Node(Parent,p))
            {
                if (!seen.Add(p)) throw new IOException("The folder tree changed.");
                chain.Push(p);
            }
            foreach (var p in chain)
            {
                if (editor.HasVisibleChild(p)) continue;
                Visible(p);
                Step(107,p,p,109);
                if (!editor.WaitForChild(p)) throw new IOException("PhraseExpress could not expand the folder.");
            }
            Visible(target);
        }
        public void Dispose() { while (undo.Count > 0) undo.Pop()(); }
    }

    internal IntPtr CurrentFile()
    {
        var p = Selected;
        Check(p);
        for (var parent = Node(Parent,p); parent != IntPtr.Zero; parent = Node(Parent,p)) p = parent;
        return p;
    }

    internal List<TreeChoice> BrowseItems(IntPtr parent, CancellationToken cancel, IProgress<TreeChoice> progress)
    {
        bool roots = parent == IntPtr.Zero;
        var choices = new List<TreeChoice>();
        var seen = new HashSet<IntPtr>();
        using (var nav = new BrowserNavigation(this, cancel))
        {
            int index = 0;
            for (var item = Node(roots ? 0 : Child, parent); item != IntPtr.Zero; item = Node(Sibling,item))
            {
                cancel.ThrowIfCancellationRequested();
                if (!seen.Add(item)) throw new IOException("The folder tree changed. Reopen Exporter.cmd.");
                index++;
                bool branch = Node(Child,item) != IntPtr.Zero;
                if (roots && !branch) continue;
                var before = Selected;
                string previous = before == item ? null : Snapshot(before).Signature;
                nav.Go(item);
                var view = WaitForView(item, previous, 500, cancel);
                if (view.Pane.IsSystem(view.Label)) continue;
                bool phrase = !roots && !branch && view.Pane.IsPhrase;
                if (!branch && !phrase) continue; // Separators and empty folders have no phrase to export.
                var caption = view.Label;
                if (roots && String.IsNullOrWhiteSpace(caption)) caption = "Phrase file " + index;
                if (phrase && String.IsNullOrWhiteSpace(caption)) caption = "Unnamed phrase (item " + index + ")";
                var choice = new TreeChoice { Id = item, ParentId = parent, Caption = caption, IsPhrase = phrase };
                if (phrase)
                {
                    var body = view.Pane.Of("TRichViewEdit").FirstOrDefault(w => view.Pane.UnderClass(w, "TPhraseFrame"));
                    if (body != IntPtr.Zero)
                    {
                        try { choice.Preview = Native.PreviewText(body); } catch (EditorMessageException) { }
                    }
                }
                choices.Add(choice);
                if (progress != null) progress.Report(choice);
            }
        }
        return choices;
    }

    BrowserNavigation returnFromSource;
    internal void SetSource(TreeChoice source)
    {
        returnFromSource = new BrowserNavigation(this);
        try { returnFromSource.Go(source.Id); }
        catch { RestoreSource(); throw; }
        previewedRoot = source.Id;
    }

    internal void RestoreSource()
    {
        var nav = returnFromSource;
        returnFromSource = null;
        if (nav != null) nav.Dispose();
    }
    sealed class EditorView
    {
        public Pane Pane;
        public string Label, Signature;
        public Phrase Record;
    }

    EditorView Snapshot(IntPtr current)
    {
        Check(current);
        var pane = new Pane(main);
        string label = pane.Label();
        return new EditorView { Pane = pane, Label = label, Signature = pane.Signature(label) };
    }

    EditorView WaitForView(IntPtr current, string previous, int delay, CancellationToken cancel = default(CancellationToken))
    {
        bool branch = Node(Child, current) != IntPtr.Zero;
        bool library = branch && Node(Parent, current) == IntPtr.Zero;
        var timer = Stopwatch.StartNew();
        string last = null;
        long changedAt = 0;
        while (timer.ElapsedMilliseconds < delay + 12000)
        {
            if (Program.Cancelled) throw new OperationCanceledException();
            cancel.ThrowIfCancellationRequested();
            var view = Snapshot(current);
            long elapsed = timer.ElapsedMilliseconds;
            if (last != view.Signature)
            {
                last = view.Signature;
                changedAt = elapsed;
            }
            // A genuinely identical adjacent item is possible. Give it longer to
            // settle before allowing a repeated signature from the previous item.
            bool ready = view.Pane.Frames.Length != 0;
            if (branch)
            {
                bool named = !String.IsNullOrWhiteSpace(view.Label);
                // The caret moves first. Its old file panel and an empty pane can
                // each look stable while the new folder description is loading.
                ready = library
                    ? (view.Pane.IsFile && (named || elapsed >= 2000)) ||
                        (named && view.Pane.Of("TExtendedFrame").Any()) || view.Pane.IsSystem(view.Label)
                    : !view.Pane.IsFile && !view.Pane.IsPhrase &&
                        ((view.Pane.IsFolder && named) || view.Pane.IsSystem(view.Label));
            }
            if (ready && elapsed >= (branch ? Math.Max(500, delay) : delay) && elapsed - changedAt >= 100 &&
                (previous != last || elapsed >= Math.Max(1400, delay))) return view;
            Thread.Sleep(50);
        }
        throw new EditorMessageException(branch
            ? "PhraseExpress did not supply a stable name for the selected folder. Retry after the editor finishes loading."
            : "The editor pane continued changing on the selected row.");
    }

    sealed class Visit
    {
        public IntPtr Id;
        public string[] Path;
        public int UndoExpansion;
    }

    bool HasVisibleChild(IntPtr id)
    {
        var next = Node(NextVisible, id);
        return next != IntPtr.Zero && Node(Parent, next) == id;
    }

    bool WaitForChild(IntPtr folder)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (Program.Cancelled) throw new OperationCanceledException();
            Check(folder);
            if (HasVisibleChild(folder)) return true;
            Thread.Sleep(50);
        } while (timer.ElapsedMilliseconds < 1000);
        return false;
    }

    // Count independently of keyboard traversal, including children of collapsed folders.
    List<IntPtr> TreeOrder(IntPtr root)
    {
        var nodes = new HashSet<IntPtr>();
        var order = new List<IntPtr>();
        var pending = new Stack<IntPtr>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            if (Program.Cancelled) throw new OperationCanceledException();
            var item = pending.Pop();
            if (!nodes.Add(item)) throw new IOException("The tree changed during enumeration.");
            order.Add(item);
            var siblings = new HashSet<IntPtr>();
            var children = new List<IntPtr>();
            for (var child = Node(Child, item); child != IntPtr.Zero; child = Node(Sibling, child))
            {
                if (!siblings.Add(child) || Node(Parent, child) != item) throw new IOException("Inconsistent tree links.");
                children.Add(child);
            }
            for (int i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        }
        return order;
    }

    string SessionKey(List<IntPtr> nodes)
    {
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        using (var app = Process.GetProcessById((int)process))
        using (var sha = SHA256.Create())
        {
            writer.Write(process);
            writer.Write(app.StartTime.ToUniversalTime().Ticks);
            foreach (var item in nodes) writer.Write(item.ToInt64());
            writer.Flush();
            return Convert.ToBase64String(sha.ComputeHash(stream.ToArray()));
        }
    }

    static void CopyCheckpointAssets(Library checkpoint, string source, string dest)
    {
        foreach (string file in checkpoint.Phrases.Select(p => p.RichTextFile).Where(s => s != null).Distinct())
        {
            if (!Regex.IsMatch(file, @"^assets/[0-9]+\.rtf$")) throw new InvalidDataException("Invalid checkpoint asset path.");
            Directory.CreateDirectory(Path.Combine(dest, "assets"));
            File.Copy(Path.Combine(Path.GetDirectoryName(source), file), Path.Combine(dest, file));
        }
    }

    public Library Capture(string directory, string expectedName, int delay, Library checkpoint, string source, int atRow, int treeSize,
        IEnumerable<TreeChoice> exclusions = null)
    {
        var start = Selected;
        var root = start;
        Check(start);
        if (previewedRoot != IntPtr.Zero && previewedRoot != start)
            throw new IOException("The selection changed after the destination dialog opened. Run Export.cmd again to preview the new selection.");
        var initialView = WaitForView(start, null, delay);
        var first = initialView.Pane;
        string name = initialView.Label;
        var visited = new Dictionary<IntPtr, Visit>();
        Phrase anchor = null;
        if (checkpoint == null)
        {
            if (first.IsSystem(name) || (!first.IsFolder && !first.IsPhrase))
                throw new IOException("Select a phrase file or a user folder, outside system history and trash.");
            if (expectedName != null && !String.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The visible name does not match --expect. Use inspect to see what the editor exposes.");
            if (name.Length == 0) name = first.IsFile ? "Selected phrase file" : first.IsFolder ? "Selected folder" : "Selected phrase";
        }
        else
        {
            anchor = checkpoint.Phrases.Last();
            if (!first.IsPhrase || anchor.Folder == null || name != anchor.Label || version != checkpoint.Source)
                throw new IOException("Select the last saved phrase in the same PhraseExpress editor before resuming.");
            for (int i = anchor.Folder.Length; i > 0; i--)
            {
                root = Node(Parent, root);
                if (root == IntPtr.Zero) throw new IOException("The selected phrase has different parent folders.");
                visited.Add(root, new Visit { Id = root, Path = anchor.Folder.Take(i).ToArray() });
            }
            name = checkpoint.Root;
        }
        var nodes = TreeOrder(root);
        var scope = new HashSet<IntPtr>(nodes);
        var positions = new Dictionary<IntPtr, int>();
        for (int i = 0; i < nodes.Count; i++) positions.Add(nodes[i], i + 1);
        int startRow = positions[start];
        string session = SessionKey(nodes);
        var order = new List<Visit>();
        var ignored = new HashSet<IntPtr>();
        var library = checkpoint ?? new Library { Source = version, Root = name, Complete = false };
        if (exclusions != null)
        {
            var rows = new List<int>();
            var directRows = new List<int>();
            var includedRows = new List<int>();
            var skippedPhrases = new List<int>();
            var includedPhrases = new List<int>();
            foreach (var item in exclusions)
            {
                int index;
                if (!positions.TryGetValue(item.Id, out index) || (!item.DirectOnly && item.Id == root) ||
                    Node(Parent, item.Id) != item.ParentId || (item.IsPhrase && Node(Child, item.Id) != IntPtr.Zero))
                    throw new IOException("The library changed after you selected its folders and phrases. Reopen Exporter.cmd to reload the tree.");
                if (item.IsPhrase && item.Include) includedPhrases.Add(index);
                else if (item.IsPhrase) skippedPhrases.Add(index);
                else if (item.Include) includedRows.Add(index);
                else if (item.DirectOnly) directRows.Add(index);
                else rows.Add(index);
            }
            if (rows.Count > 0) library.ExcludedFolderRows = rows.ToArray();
            if (directRows.Count > 0) library.OmitDirectRows = directRows.ToArray();
            if (includedRows.Count > 0) library.IncludedFolderRows = includedRows.ToArray();
            if (skippedPhrases.Count > 0) library.ExcludedPhraseRows = skippedPhrases.ToArray();
            if (includedPhrases.Count > 0) library.IncludedPhraseRows = includedPhrases.ToArray();
        }
        var excludedRows = new HashSet<int>(library.ExcludedFolderRows ?? new int[0]);
        var omitDirect = new HashSet<int>(library.OmitDirectRows ?? new int[0]);
        var included = new HashSet<int>(library.IncludedFolderRows ?? new int[0]);
        var excludedPhrases = new HashSet<int>(library.ExcludedPhraseRows ?? new int[0]);
        var selectedPhrases = new HashSet<int>(library.IncludedPhraseRows ?? new int[0]);
        if (excludedRows.Any(index => index <= 1 || index > nodes.Count) ||
            omitDirect.Any(index => index < 1 || index > nodes.Count) ||
            included.Any(index => index <= 1 || index > nodes.Count) ||
            included.Overlaps(excludedRows) || included.Overlaps(omitDirect) || excludedRows.Overlaps(omitDirect) ||
            selectedPhrases.Concat(excludedPhrases).Any(index => index <= 1 || index > nodes.Count) ||
            selectedPhrases.Overlaps(excludedPhrases) ||
            (anchor != null && (excludedRows.Count > 0 || omitDirect.Count > 0 || selectedPhrases.Count > 0 || excludedPhrases.Count > 0)
                && checkpoint.TreeSession != session))
            throw new IOException("The folders marked to skip do not match this checkpoint's tree.");
        if (anchor != null)
        {
            if ((checkpoint.TreeRows ?? treeSize) != nodes.Count || (checkpoint.LastPhraseRow ?? atRow) != startRow ||
                (checkpoint.TreeSession != null && checkpoint.TreeSession != session))
                throw new IOException(String.Format("Checkpoint tree or position differs. Selected row {0} of {1}.", startRow, nodes.Count));
            if (checkpoint.SkipsAtLastPhrase.HasValue && checkpoint.Skipped.Count > checkpoint.SkipsAtLastPhrase.Value)
                checkpoint.Skipped.RemoveRange(checkpoint.SkipsAtLastPhrase.Value, checkpoint.Skipped.Count - checkpoint.SkipsAtLastPhrase.Value);
            CopyCheckpointAssets(checkpoint, source, directory);
            ignored.UnionWith(nodes.Take(startRow - 1));
            Console.WriteLine("Resuming at tree row {0} of {1} with {2} saved definitions.", startRow, nodes.Count, library.Phrases.Count);
        }
        else Console.WriteLine("Reading the selected subtree ({0} tree rows). Leave the PhraseExpress selection and clipboard free.", scope.Count);
        library.TreeRows = nodes.Count;
        library.TreeSession = session;
        if (anchor == null) Progress = library;
        using (var clipboard = new ClipboardCopy(process))
        try
        {
            var current = start;
            string previous = null;
            while (true)
            {
                if (Program.Cancelled) throw new OperationCanceledException();
                Check(current);
                if (visited.ContainsKey(current)) throw new IOException("A tree row was visited twice.");
                var path = current == root ? new string[0] : visited[Node(Parent, current)].Path;
                var row = new Visit { Id = current };
                visited.Add(current, row);
                order.Add(row);
                bool atAnchor = current == start && anchor != null;
                int number = library.Phrases.Count + (atAnchor ? 0 : 1);
                bool excluded = excludedRows.Contains(positions[current]);
                bool omitItem = current != root && omitDirect.Count > 0 &&
                    omitDirect.Contains(positions[Node(Parent,current)]) &&
                    !omitDirect.Contains(positions[current]) && !included.Contains(positions[current]) &&
                    !selectedPhrases.Contains(positions[current]);
                bool skipPhrase = excludedPhrases.Contains(positions[current]);
                bool omitLeaf = skipPhrase || (omitItem && Node(Child,current) == IntPtr.Zero);
                excluded |= omitItem && !omitLeaf;
                var view = excluded || omitLeaf ? WaitForView(current, previous, delay) :
                    ReadRow(current, previous, delay, path, directory, number, clipboard);
                previous = view.Signature;
                var p = view.Pane;
                string label = current == root && !p.IsPhrase ? name : view.Label;
                if (String.IsNullOrWhiteSpace(label) && p.IsFolder) label = "Unnamed folder (row " + order.Count + ")";
                row.Path = path.Concat(new[] {label}).ToArray();
                if ((skipPhrase || selectedPhrases.Contains(positions[current])) && !p.IsPhrase)
                    throw new IOException("A selected phrase changed while the export was running. Reload the tree and retry.");
                if (skipPhrase && !omitItem) library.Skipped.Add(String.Join(" / ", row.Path) + " (phrase excluded by user)");
                if (omitDirect.Contains(positions[current]))
                    library.Skipped.Add(String.Join(" / ", row.Path) + " (direct entries omitted by user)");
                if (excluded && (p.IsPhrase || (!p.IsFolder && Node(Child, current) == IntPtr.Zero)))
                    throw new IOException("A folder marked to skip is no longer a folder. Reopen Export.cmd to check the selection.");
                if (excluded || p.IsSystem(label))
                {
                    library.Skipped.Add(String.Join(" / ", row.Path) + (excluded ? " (excluded by user)" : " (system folder)"));
                    ignored.UnionWith(TreeOrder(current));
                    if (HasVisibleChild(current)) { Key(109, current, current); row.UndoExpansion = 107; }
                }
                else if (!omitLeaf)
                {
                    if (atAnchor)
                    {
                        if (view.Record == null || view.Record.Label != anchor.Label || view.Record.Text != anchor.Text ||
                            !view.Record.Autotexts.SequenceEqual(anchor.Autotexts) || !view.Record.OtherTriggers.SequenceEqual(anchor.OtherTriggers))
                            throw new IOException("The selected definition does not match the saved checkpoint.");
                        library.Phrases[number - 1] = view.Record;
                        Progress = library;
                    }
                    else if (view.Record != null) library.Phrases.Add(view.Record);
                    else if (!p.IsFolder && Node(Child, current) == IntPtr.Zero)
                        library.Skipped.Add(String.Join(" / ", row.Path) + (p.Of("TSepFrame").Any() ?
                            " (separator)" : " (non-phrase row: " + String.Join(", ", p.Frames) + ")"));
                    if (view.Record != null)
                    {
                        library.LastPhraseRow = positions[current];
                        library.SkipsAtLastPhrase = library.Skipped.Count;
                    }
                    if (Node(Child, current) != IntPtr.Zero && !HasVisibleChild(current))
                    {
                        Key(107, current, current);
                        row.UndoExpansion = 109;
                        if (!WaitForChild(current))
                        {
                            Native.Send(tree, 0x1102, new IntPtr(2), current); // TVM_EXPAND, TVE_EXPAND
                            if (!WaitForChild(current))
                                throw new IOException("Could not open folder: " + String.Join(" / ", row.Path) +
                                    ". Expand it in PhraseExpress and clear any search before retrying.");
                        }
                    }
                }
                Check(current);
                var next = Node(NextVisible, current);
                int nextIndex = positions[current];
                while (nextIndex < nodes.Count && ignored.Contains(nodes[nextIndex])) nextIndex++;
                if (nextIndex < nodes.Count && next != nodes[nextIndex])
                    throw new IOException("The next row under the selected library is inaccessible after " +
                        String.Join(" / ", row.Path) + ". Check that its folders are visible and any search is cleared.");
                if (!scope.Contains(next)) break;
                Key(40, current, next); // Down, targeted to the tree only
                current = next;
                if (order.Count % 50 == 0) Console.WriteLine("Reached tree row {0} of {1}.", positions[current], nodes.Count);
            }
            if (!nodes.SequenceEqual(TreeOrder(root))) throw new IOException("The library tree changed during capture.");
            var unseen = nodes.Where(id => !visited.ContainsKey(id) && !ignored.Contains(id)).ToArray();
            if (unseen.Length > 0)
            {
                var hidden = new Dictionary<IntPtr, int>();
                foreach (var id in unseen)
                {
                    var parent = Node(Parent, id);
                    while (parent != IntPtr.Zero && !visited.ContainsKey(parent)) parent = Node(Parent, parent);
                    if (parent == IntPtr.Zero) throw new IOException("A hidden row could not be located in the tree.");
                    int count; hidden.TryGetValue(parent, out count); hidden[parent] = count + 1;
                }
                foreach (var item in hidden) library.Skipped.Add(String.Join(" / ", visited[item.Key].Path) +
                    " (" + item.Value + " hidden tree rows could not be selected)");
                throw new IOException(unseen.Length + " tree rows could not be selected. First affected folder: " +
                    String.Join(" / ", visited[hidden.Keys.First()].Path) + ". Check the editor's search and folder visibility.");
            }
            Console.WriteLine("Finished reading {0} phrases. Restoring the editor and clipboard.", library.Phrases.Count);
        }
        catch (IOException ex) { throw new IOException("At tree row " + (order.Count == 0 ? startRow : positions[order.Last().Id]) + ". " + ex.Message, ex); }
        finally
        {
            // Walk back over the same rows. Restore only expansion states that we changed.
            // Stop immediately if a person selected another item or the editor was closed.
            try
            {
                for (int i = order.Count - 1; i >= 0; i--)
                {
                    var row = order[i];
                    Check(row.Id);
                    if (row.UndoExpansion != 0) Key(row.UndoExpansion, row.Id, row.Id);
                    if (i > 0) Key(38, row.Id, order[i - 1].Id);
                }
                if (anchor != null && Progress != null && !Program.Cancelled)
                {
                    var restored = new HashSet<IntPtr>();
                    for (var here = start; here != root;)
                    {
                        if (!restored.Add(here)) throw new IOException("Unexpected cycle while returning to the selected library.");
                        var before = Node(7, here); // TVGN_PREVIOUSVISIBLE
                        if (!scope.Contains(before)) throw new IOException("The file root is no longer reachable.");
                        Key(38, here, before);
                        here = before;
                    }
                }
            }
            catch (IOException ex) { Console.Error.WriteLine("Selection restoration stopped: " + ex.Message); }
        }
        library.Complete = true;
        return library;
    }

    EditorView ReadRow(IntPtr current, string previous, int delay, string[] path, string directory, int number, ClipboardCopy clipboard)
    {
        EditorView view = null;
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                view = WaitForView(current, previous, delay);
                byte[] rich = null;
                if (view.Pane.IsPhrase && !view.Pane.IsSystem(view.Label))
                    view.Record = ReadPhrase(view.Pane, path, view.Label, clipboard, out rich);
                if (Snapshot(current).Signature != view.Signature)
                    throw new EditorMessageException("The editor refreshed while the definition was being copied.");
                if (view.Record != null && rich != null && rich.Length > 0)
                {
                    string file = number.ToString("D6") + ".rtf";
                    Directory.CreateDirectory(Path.Combine(directory, "assets"));
                    File.WriteAllBytes(Path.Combine(directory, "assets", file), rich);
                    view.Record.RichTextFile = "assets/" + file;
                }
                return view;
            }
            catch (EditorMessageException ex)
            {
                Check(current);
                if (attempt == 4)
                {
                    var observed = new Pane(main);
                    if (!observed.IsPhrase || Node(Child, current) != IntPtr.Zero) throw;
                    string label;
                    try { label = observed.Label(); } catch (EditorMessageException) { label = ""; }
                    view = new EditorView { Pane = observed, Label = label, Signature = null };
                    var record = new Phrase { Label = label, Folder = path, Autotexts = new string[0], OtherTriggers = new string[0], Text = "" };
                    var details = new List<string> {"The editor did not supply a stable definition after four attempts. Inspect the original. " + ex.Message};
                    var body = observed.Of("TRichViewEdit").Where(w => observed.UnderClass(w, "TPhraseFrame")).ToArray();
                    try
                    {
                        observed.ReadTriggers(record);
                        if (body.Length == 1) record.Text = Native.Text(body[0]);
                        if (record.Text.Length > 0) details.Add("The fallback editor text may omit inline macros and formatting.");
                    }
                    catch (EditorMessageException) { }
                    Check(current);
                    record.Review = details.ToArray();
                    view.Record = record;
                    Console.Error.WriteLine("Entry {0} needs review after four editor read attempts.", number);
                    return view;
                }
                Thread.Sleep(250 * attempt);
            }
        }
        throw new InvalidOperationException("Editor retry limit exceeded.");
    }

    Phrase ReadPhrase(Pane pane, string[] path, string label, ClipboardCopy clipboard, out byte[] rich)
    {
        rich = null;
        var result = new Phrase { Label = label, Folder = path, Text = "" };
        var review = new List<string>();
        pane.ReadTriggers(result);
        var body = pane.Of("TRichViewEdit").Where(w => pane.UnderClass(w, "TPhraseFrame")).ToArray();
        if (body.Length != 1) review.Add("The body uses a different editor (for example a Word document). Inspect the original.");
        else
        {
            result.Text = clipboard.Read(body[0], out rich);
            if (rich != null && rich.Length > 0 && RichObjects.IsMatch(Encoding.ASCII.GetString(rich)))
                review.Add(RichLinks.RichReview);
        }
        foreach (var combo in pane.Of("TComboBox").Where(w => pane.UnderClass(w, "TPasteTargetFrame")))
        {
            string target = Native.Text(combo);
            if (target.Length > 0 && target != "Current application")
                review.Add("PhraseExpress output target: " + target);
        }
        result.Review = review.ToArray();
        return result;
    }
}
