using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class CatalogSession : IDisposable
{
    readonly Control dispatcher = new Control();
    readonly Timer debounce = new Timer { Interval = 300 };
    FileSystemWatcher watcher;
    bool pending, disposed;
    int folderVersion;

    internal string DirectoryPath { get; private set; }
    internal Catalog Current { get; private set; }
    internal bool Loading { get; private set; }
    internal event Action Changed;

    internal CatalogSession(string directory)
    {
        DirectoryPath = directory;
        Current = new Catalog();
        dispatcher.CreateControl();
        debounce.Tick += (s, e) => Reload();
    }

    internal void Start()
    {
        WatchFolder();
        Reload();
    }

    internal void UseFolder(string directory)
    {
        if (String.Equals(directory, DirectoryPath, StringComparison.OrdinalIgnoreCase)) return;
        DirectoryPath = directory;
        folderVersion++;
        Current = new Catalog();
        WatchFolder();
        if (Loading) ReportChange();
        Reload();
    }

    internal async void Reload()
    {
        debounce.Stop();
        if (disposed) return;
        if (Loading) { pending = true; return; }
        if (watcher == null) WatchFolder();
        pending = false;
        Loading = true;
        ReportChange();

        string source = DirectoryPath;
        int version = folderVersion;
        var next = await Task.Run(() =>
        {
            try { return Catalog.Load(source); }
            catch (IOException error) { return WithIssue(error.Message); }
            catch (UnauthorizedAccessException error) { return WithIssue(error.Message); }
        });
        if (disposed) return;
        if (version == folderVersion) Current = next;
        Loading = false;
        ReportChange();
        if (pending) Reload();
    }

    static Catalog WithIssue(string message)
    {
        var catalog = new Catalog();
        catalog.Issues.Add(message);
        return catalog;
    }

    void ReportChange()
    {
        var handler = Changed;
        if (handler != null) handler();
    }

    void WatchFolder()
    {
        if (watcher != null) { watcher.Dispose(); watcher = null; }
        if (!Directory.Exists(DirectoryPath)) return;
        FileSystemWatcher candidate = null;
        try
        {
            candidate = new FileSystemWatcher(DirectoryPath) { IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            candidate.Changed += (s, e) => { if (Catalog.IsYaml(e.FullPath)) ScheduleReload(); };
            candidate.Created += (s, e) => ScheduleReload();
            candidate.Deleted += (s, e) => ScheduleReload();
            candidate.Renamed += (s, e) => ScheduleReload();
            candidate.Error += (s, e) => ScheduleReload();
            candidate.EnableRaisingEvents = true;
            watcher = candidate;
        }
        catch (IOException) { if (candidate != null) candidate.Dispose(); }
        catch (UnauthorizedAccessException) { if (candidate != null) candidate.Dispose(); }
        catch (ArgumentException) { if (candidate != null) candidate.Dispose(); }
    }

    internal void ScheduleReload()
    {
        try
        {
            dispatcher.BeginInvoke((Action)(() =>
            {
                if (disposed) return;
                debounce.Stop();
                debounce.Start();
            }));
        }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        disposed = true;
        if (watcher != null) watcher.Dispose();
        debounce.Dispose();
        dispatcher.Dispose();
    }
}
