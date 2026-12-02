using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private sealed record CleanupResult(string Id, string Path, string? Error);
    private enum CleanupDisposition { Complete, Pending, Deferred }
    private Task<CleanupResult[]>? destinationCleanupTask;
    private string? destinationCleanupJob;
    private async Task RetireAbsentAsync(IReadOnlyList<SourceFile> snapshot, CancellationToken ct)
    {
        List<JobRecord> candidates = [];
        var cancel = new List<CancellationTokenSource>();
        Mutate(batch =>
        {
            foreach (var job in jobs.Values)
            {
                if (job.Retiring) continue; // Already confirmed absent; dormant receipts need no repeated absence writes.
                // Quarantine storage is independently scanned. An inaccessible or
                // stale optional root never means its receipt was removed.
                if (job.IsDuplicate && (job.Location == SourceLocation.Duplicates || job.MoveLocation == SourceLocation.Duplicates) && !duplicateScanFresh) continue;
                var present = snapshot.Any(f => SameSourceGeneration(job, f));
                var movePresent = snapshot.Any(f => MatchesMoveTarget(job, f));
                if (present || movePresent) { job.AbsentScans = 0; job.LastAbsentScanUtc = null; continue; }
                if (job.LastAbsentScanUtc is null || DateTimeOffset.UtcNow - job.LastAbsentScanUtc >= TimeSpan.FromSeconds(options.Timing.ReconcileSeconds))
                { job.AbsentScans++; job.LastAbsentScanUtc = DateTimeOffset.UtcNow; batch.Add(JobCheckpoint.Save(job)); }
                if (job.AbsentScans >= 2)
                {
                    job.Retiring = true;
                    if (running.TryGetValue(job.Id, out var task)) cancel.Add(task.Cancellation);
                    if (proxyRunning.TryGetValue(job.Id, out var proxy)) cancel.Add(proxy.Cancellation);
                    batch.Add(JobCheckpoint.Save(job));
                }
            }
            candidates = jobs.Values.Where(j => j.Retiring && !running.ContainsKey(j.Id) && !proxyRunning.ContainsKey(j.Id)).ToList();
        });
        foreach (var c in cancel) { try { c.Cancel(); } catch (ObjectDisposedException) { } }
        foreach (var job in candidates)
        {
            var nameLock = nameLocks.GetOrAdd(job.ClipName, _ => new SemaphoreSlim(1));
            if (!await nameLock.WaitAsync(0, ct)) continue;
            try
            {
                if (!job.Managed || job.IsDuplicate)
                {
                    DeleteJob(job);
                    continue;
                }
                if (!job.LocalCleanupCompleted) await CleanupLocalArtifactsAsync(job, ct);
                // Remote housekeeping must not retain a deleted local output's name
                // reservation and prevent a deliberate new arrival from processing.
                store.ReleaseClaims(job.Id);
                var cleanup = RemoveOwnedDestinationPartials(job);
                if (cleanup == CleanupDisposition.Deferred)
                {
                    if (job.Stage != JobStage.CleanupDeferred)
                    {
                        Update(job, () => job.Stage = JobStage.CleanupDeferred);
                        activity?.Write("Cleanup", $"\"{job.OriginalName}\" destination cleanup deferred: " +
                            string.Join("; ", job.Destinations.Where(d => d.TempPath is not null).Select(d => d.Id + ": " + d.CleanupDeferredReason)));
                    }
                    continue;
                }
                if (cleanup == CleanupDisposition.Pending)
                {
                    if (job.Stage != JobStage.CleanupPending) Update(job, () => { job.Stage = JobStage.CleanupPending; job.Error = "Destination partial cleanup pending."; });
                    continue;
                }
                DeleteJob(job);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Update(job, () => { job.Stage = JobStage.CleanupPending; job.Error = ex.Message; }); }
            finally { nameLock.Release(); }
        }
    }
    private async Task CleanupLocalArtifactsAsync(JobRecord job, CancellationToken ct)
    {
        lock (gate)
        {
            foreach (var (id, path) in new[] { ("Work", job.ArtifactPath), ("Proxy", job.ProxyPath), ("Work", job.WorkPath) })
                if (path is not null && folders.FirstOrDefault(f => f.Id == id) is not { Readable: true, Writable: true })
                    throw new IOException($"{id} folder is unavailable; owned cleanup is deferred.");
        }
        if (job.ArtifactPath is not null && store.Owner(job.ArtifactPath) == job.Id && FileOperations.EntryPresent(job.ArtifactPath))
        {
            if (!FileOperations.ClipOwned(job.ArtifactPath, job.Id)) throw new IOException("Cleanup ownership mismatch: local clip retained.");
            File.Delete(job.ArtifactPath);
        }
        if (job.ProxyPath is not null && store.Owner(job.ProxyPath) == job.Id && FileOperations.EntryPresent(job.ProxyPath))
        {
            var owned = job.ProxySha256 is not null ? await FileOperations.HashAsync(job.ProxyPath, ct) == job.ProxySha256 : await media.OwnsProxyAsync(job.ProxyPath, job.Id, ct);
            if (!owned) throw new IOException("Cleanup ownership mismatch: MP4 retained.");
            File.Delete(job.ProxyPath);
        }
        RemoveOwnedPartials(job);
        if (!cache.Release(Snapshot(job), out var error)) throw new IOException(error);
        Update(job, () =>
        {
            job.CacheState = CacheLifecycle.Released; WorkCache.ForgetReleasedPaths(job);
            job.ProxyPath = null; job.LocalCleanupCompleted = true;
        });
    }
    private CleanupDisposition RemoveOwnedDestinationPartials(JobRecord job)
    {
        var receipts = job.Destinations.Where(d => d.TempPath is not null).ToArray();
        if (receipts.Length == 0) return CleanupDisposition.Complete;
        var reasons = receipts.Select(d => (Record: d, Reason: DestinationCleanupPolicy.DeferredReason(d, options.Destinations))).ToArray();
        if (reasons.Any(r => r.Record.CleanupDeferredReason != r.Reason))
            Update(job, () => { foreach (var item in reasons) item.Record.CleanupDeferredReason = item.Reason; });
        if (destinationCleanupTask is not null && destinationCleanupJob == job.Id)
        {
            if (!destinationCleanupTask.IsCompleted) return CleanupDisposition.Pending;
            var results = destinationCleanupTask.GetAwaiter().GetResult();
            destinationCleanupTask = null; destinationCleanupJob = null;
            Update(job, () =>
            {
                foreach (var result in results)
                {
                    var record = job.Destinations.FirstOrDefault(d => d.Id == result.Id && d.TempPath == result.Path);
                    if (record is null) continue;
                    record.CleanupError = result.Error;
                    if (result.Error is null) { record.TempPath = null; record.CleanupDeferredReason = null; }
                }
            });
            var errors = results.Where(r => r.Error is not null).Select(r => r.Error).ToArray();
            if (errors.Length > 0) throw new IOException(string.Join("; ", errors));
            return job.Destinations.All(d => d.TempPath is null) ? CleanupDisposition.Complete : CleanupDisposition.Deferred;
        }
        var eligible = reasons.Where(r => r.Reason is null).Select(r => (r.Record.Id, Path: r.Record.TempPath!, Destination: options.Destinations.First(d => d.Id.Equals(r.Record.Id, StringComparison.OrdinalIgnoreCase)))).ToArray();
        if (eligible.Length == 0) return CleanupDisposition.Deferred;
        if (destinationCleanupTask is not null) return CleanupDisposition.Pending;
        var id = job.Id; var name = job.ClipName;
        var cleanupCancellation = healthLifetime.Token;
        destinationCleanupJob = id;
        // One outstanding metadata/deletion operation, including when Windows SMB
        // is blocked. Reconciliation and new jobs never wait on that network call.
        destinationCleanupTask = Task.Run(async () =>
        {
            var results = new List<CleanupResult>();
            try
            {
                foreach (var item in eligible)
                {
                    try
                    {
                        DestinationPartialCleanup.Validate(item.Path, name, id);
                        await destinationAccess.EnsureAsync(item.Destination, cleanupCancellation)
                            .WaitAsync(TimeSpan.FromSeconds(options.Timing.HealthCheckTimeoutSeconds), cleanupCancellation);
                        cleanupDestinationPartial(item.Path, name, id);
                        results.Add(new(item.Id, item.Path, null));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or TimeoutException or OperationCanceledException)
                    { results.Add(new(item.Id, item.Path, ex.Message)); }
                }
                return results.ToArray();
            }
            finally { wakeEngine?.Invoke(); }
        });
        return CleanupDisposition.Pending;
    }
    private void RemoveOwnedPartials(JobRecord job)
    {
        if (!Guid.TryParseExact(job.Id, "N", out _)) throw new IOException("Invalid job identity for partial cleanup.");
        foreach (var output in new[] { job.ArtifactPath, job.ProxyPath })
        {
            if (output is null || store.Owner(output) != job.Id) continue;
            var partial = output + "." + job.Id + ".partial";
            if (!FileOperations.EntryPresent(partial)) continue;
            if (File.GetAttributes(partial).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Refusing cleanup of a partial-file link.");
            File.Delete(partial);
        }
    }
}
