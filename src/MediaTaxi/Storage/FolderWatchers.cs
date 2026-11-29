using System.Collections.Concurrent;

namespace MediaTaxi.Storage;

/// <summary>Scans are authoritative. Watchers are disposable hints and are recreated after storage returns.</summary>
public sealed class FolderWatchers(IEnumerable<string> paths, Action wake, Action<string> failed, Action<string> warning) : IDisposable
{
    private readonly string[] roots = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private readonly ConcurrentDictionary<string, FileSystemWatcher> watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> invalid = new();
    private readonly HashSet<string> warned = new(StringComparer.OrdinalIgnoreCase);
    private int disposed;
    public int Count => watchers.Count;
    public void Refresh()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        while (invalid.TryDequeue(out var path))
            if (watchers.TryRemove(path, out var old)) old.Dispose();
        foreach (var path in roots.Where(p => !watchers.ContainsKey(p)))
        {
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new(path) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
                watcher.Created += (_, e) => { if (!FolderScanner.Temporary(e.FullPath)) wake(); };
                watcher.Changed += (_, e) => { if (!FolderScanner.Temporary(e.FullPath)) wake(); };
                watcher.Deleted += (_, e) => { if (!FolderScanner.Temporary(e.FullPath)) wake(); };
                watcher.Renamed += (_, e) => { if (!FolderScanner.Temporary(e.FullPath) || !FolderScanner.Temporary(e.OldFullPath)) wake(); };
                watcher.Error += (_, _) => { invalid.Enqueue(path); failed(path); wake(); };
                watcher.EnableRaisingEvents = true;
                if (Volatile.Read(ref disposed) != 0 || !watchers.TryAdd(path, watcher)) watcher.Dispose();
                else if (Volatile.Read(ref disposed) != 0 && watchers.TryRemove(path, out var removed)) removed.Dispose();
                warned.Remove(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { watcher?.Dispose(); if (warned.Add(path)) warning($"Watcher unavailable for {path}: {ex.Message}; scans remain active."); }
        }
    }
    public void Dispose()
    {
        Interlocked.Exchange(ref disposed, 1);
        foreach (var path in watchers.Keys) if (watchers.TryRemove(path, out var watcher)) watcher.Dispose();
    }
}
