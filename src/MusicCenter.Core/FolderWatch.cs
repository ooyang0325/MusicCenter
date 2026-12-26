namespace MusicCenter.Core;

/// <summary>Reports when watched folders have been quiet for a moment after a change.</summary>
public sealed class FolderWatch : IDisposable
{
    readonly List<FileSystemWatcher> _w = []; readonly Timer _timer; readonly Action _changed;
    public FolderWatch(Action changed) { _changed = changed; _timer = new Timer(_ => _changed()); }
    public void Set(IEnumerable<string> folders)
    {
        foreach (var w in _w) w.Dispose(); _w.Clear();
        foreach (var f in folders.Where(Directory.Exists))
            try
            {
                var w = new FileSystemWatcher(f) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size };
                void Kick(object s, EventArgs e) => _timer.Change(3000, Timeout.Infinite);
                w.Created += Kick; w.Changed += Kick; w.Renamed += Kick; w.Error += Kick; w.EnableRaisingEvents = true; _w.Add(w);
            }
            catch (Exception e) when (e is IOException or ArgumentException) { } // e.g. inotify limit reached: a rescan at start still finds files
    }
    public void Dispose() { foreach (var w in _w) w.Dispose(); _timer.Dispose(); }
}
