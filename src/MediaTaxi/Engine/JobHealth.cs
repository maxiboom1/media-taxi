using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private sealed class HealthProbe<T> where T : class
    {
        public Task<(T Value, DateTimeOffset Completed, long Generation)>? Task;
        public DateTimeOffset Started;
        public DateTimeOffset NextCheck;
        public T? Value;
        public long Generation;
        public bool ReadFailure;
    }

    private T PollHealth<T>(HealthProbe<T> state, Func<Task<T>> action, Func<string, T> unavailable, Func<T, bool>? healthy = null) where T : class
    {
        var now = healthClock.GetUtcNow();
        if (state.Task?.IsCompleted == true)
        {
            try
            {
                var completed = state.Task.GetAwaiter().GetResult();
                state.Value = completed.Generation == state.Generation && completed.Completed - state.Started <= TimeSpan.FromSeconds(options.Timing.HealthCheckTimeoutSeconds)
                    ? completed.Value : unavailable("A fresh health check is required after an access failure or expired check.");
            }
            catch (Exception ex) { state.Value = unavailable(ex.Message); }
            state.Task = null;
            state.NextCheck = now.AddSeconds(healthy is not null && !healthy(state.Value!) ? options.Timing.RecoveryCheckSeconds : options.Timing.HealthCheckIntervalSeconds);
        }
        if (state.Task is null && now >= state.NextCheck)
        {
            state.Started = now;
            var generation = state.Generation;
            var cancellation = healthLifetime.Token;
            state.Task = Task.Run(async () => { cancellation.ThrowIfCancellationRequested(); return (await action(), healthClock.GetUtcNow(), generation); });
            _ = state.Task.ContinueWith(_ => wakeEngine?.Invoke(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        if (state.Task is not null && now - state.Started > TimeSpan.FromSeconds(options.Timing.HealthCheckTimeoutSeconds))
            return unavailable("Health check timed out; waiting for the existing check to finish.");
        return state.Value ?? unavailable("Health check pending.");
    }

    private FolderHealth PollFolder(string id, string path)
    {
        if (!folderProbes.TryGetValue(path, out var state)) folderProbes[path] = state = new();
        return PollHealth(state, () =>
        {
            var destination = options.Destinations.FirstOrDefault(d=>string.Equals(d.Path,path,StringComparison.OrdinalIgnoreCase));
            if(destination is not null) destinationAccess.Ensure(destination);
            return Task.FromResult(probeFolder(id,path,true));
        },
            error => new FolderHealth(id, path, false, false, null, error), h => h.Readable && h.Writable);
    }
    private void DrainHealthChecks()
    {
        // Local write probes must finish before test/runtime storage is released. Never wait indefinitely on SMB.
        var tasks = folderProbes.Values.Select(p => (Task?)p.Task).Append(mediaProbe.Task).Where(t => t is not null).Cast<Task>().ToArray();
        try { Task.WhenAll(tasks).Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { } // Health failures/cancellation were already represented in runtime health.
    }

    private void InvalidateFolder(string path)
    {
        if (!folderProbes.TryGetValue(path, out var state)) folderProbes[path] = state = new();
        if (state.ReadFailure) return;
        state.ReadFailure = true; state.Generation++; state.Value = null; state.NextCheck = healthClock.GetUtcNow();
    }

    private async Task<FolderScan> ScanBoundedAsync(CancellationToken ct)
    {
        // Completion time, not the next polling time, determines validity. Keep one OS call outstanding.
        if (sourceScanTask is null)
        {
            sourceScanStarted = DateTimeOffset.UtcNow;
            sourceScanTask = Task.Run(() => (scanSources(), DateTimeOffset.UtcNow));
        }
        try
        {
            var result = await sourceScanTask.WaitAsync(TimeSpan.FromSeconds(Math.Min(2, options.Timing.SourceScanTimeoutSeconds)), ct);
            sourceScanTask = null;
            if (result.Completed - sourceScanStarted <= TimeSpan.FromSeconds(options.Timing.SourceScanTimeoutSeconds))
            { if (result.Scan.Complete) lastSourceScanUtc = result.Completed; return result.Scan; }
        }
        catch (TimeoutException) { }
        return new(false, [], new[] { ("Watch", options.Folders.Watch), ("Finished", options.Folders.Finished), ("Failed", options.Folders.Failed) }
            .Select(p => new FolderHealth(p.Item1, p.Item2, false, false, null,
                "Source scan pending or exceeded its configured deadline; cleanup paused until a fresh complete scan succeeds.")).ToArray());
    }

    private void RefreshCacheMetrics()
    {
        JobRecord[] snapshot; lock (gate) snapshot = jobs.Values.Select(Snapshot).ToArray();
        long free = 0; try { free = cache.FreeBytes; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var metrics = new CacheSnapshot(options.Folders.Work, snapshot.Sum(cache.Usage), snapshot.Sum(j => j.CacheReservationBytes), options.Cache.MaxBytes, free, options.Cache.MinFreeBytes);
        lock (gate) cacheMetrics = metrics;
    }

}
