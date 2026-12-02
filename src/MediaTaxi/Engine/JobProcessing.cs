using MediaTaxi.Domain;
using MediaTaxi.Media;
using MediaTaxi.Storage;
using MediaTaxi.Inventory;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private async Task DeliverAsync(JobRecord job, Configuration.DestinationOptions destination, CancellationToken ct)
    {
        var record = job.Destinations.First(d => d.Id == destination.Id);
        if (record.CopyStatus is CopyState.Succeeded or CopyState.Existing or CopyState.Failed) return;
        await destinationSlots[destination.Id].WaitAsync(ct);
        try
        {
            // A job waiting for this server must not occupy a global copy slot.
            await using var slot = await AcquireAsync(copySlots, "copy", ct);
            ct.ThrowIfCancellationRequested();
            if (job.Retiring || !SourceMatches(job)) throw new OperationCanceledException("Source is no longer current.", ct);
            VerifyPublicationSource(job);
            if (record.CopyStatus == CopyState.NotAttempted && FreshPresence(destination, job.ClipName))
            {
                MarkExisting(job, record, true);
                return;
            }
            await destinationAccess.EnsureAsync(destination,ct).WaitAsync(TimeSpan.FromSeconds(options.Timing.HealthCheckTimeoutSeconds),ct);
            var target = Path.Combine(destination.Path, job.ClipName + ".clip");
            var partial = target + "." + job.Id + ".partial";
            var resumePublication = record.CopyStatus == CopyState.InProgress;
            Update(job, () => { record.CopyStatus = CopyState.InProgress; record.TempPath = partial; record.CopyProgress = 0; });
            var progressAt = System.Diagnostics.Stopwatch.GetTimestamp();
            await MeasureAsync(job, "delivery:" + destination.Id, () => ClipPublisher.PublishAsync(job.ArtifactPath!, target, partial, job.ArtifactSha256 ?? "", resumePublication, ct,
                measurement => Update(job, () =>
                {
                    job.Timings["copy-write:" + destination.Id] = new(measurement.WriteStartedUtc, measurement.VerifyStartedUtc, measurement.WriteSeconds, true);
                    job.Timings["copy-publish:" + destination.Id] = new(measurement.VerifyStartedUtc, DateTimeOffset.UtcNow, measurement.VerifySeconds, true);
                }), job.HeaderSha256, job.PayloadSha256, value =>
                {
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(progressAt).TotalMilliseconds < 250) return;
                    progressAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    Update(job, () => record.CopyProgress = value, persist: false);
                }));
            Update(job, () => { record.CopyStatus = CopyState.Succeeded; record.CopyProgress = 100; record.PublishedUtc = DateTimeOffset.UtcNow; record.TempPath = null; record.Error = null; }, eventKind: "imported");
            inventory.RequestRefresh(destination.Id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CheckpointException) { throw; }
        catch (DestinationExistsException)
        {
            MarkExisting(job, record, FreshPresence(destination, job.ClipName));
            inventory.RequestRefresh(destination.Id);
        }
        catch (Exception ex)
        { Update(job, () => { record.CopyStatus = CopyState.Failed; record.Error = DiagnosticText.Summary(ex.Message); record.ErrorDetail = DiagnosticText.Tail(ex.ToString()); }); }
        finally { destinationSlots[destination.Id].Release(); }
    }
    private bool FreshPresence(Configuration.DestinationOptions destination, string clipName)
    {
        var snapshot = inventory.GetSnapshots().FirstOrDefault(s => s.Id == destination.Id);
        if (snapshot is not { Ready: true }) return false;
        var cached = inventoryIndexes.AddOrUpdate(snapshot.Id,
            _ => (snapshot.Paths, InventoryMatching.BuildIndex(snapshot)),
            (_, previous) => ReferenceEquals(previous.Paths, snapshot.Paths) ? previous : (snapshot.Paths, InventoryMatching.BuildIndex(snapshot)));
        return cached.Index.Contains(InventoryMatching.Key(destination.InventoryFolder, clipName));
    }
    private void MarkExisting(JobRecord job, DestinationRecord record, bool confirmed) => Update(job, () =>
    {
        record.CopyStatus = CopyState.Existing; record.CopyProgress = null; record.PublishedUtc = null;
        record.Error = record.ErrorDetail = null; record.InventoryConfirmed = confirmed;
        if (confirmed) { record.Availability = Availability.OK; record.SeenOnline = true; }
        else if (record.Availability == Availability.OK) record.Availability = Availability.Unknown;
    });
    private async Task MoveFailedAsync(JobRecord job, CancellationToken ct)
    {
        if (job.Location != SourceLocation.Watch) return;
        if (!SourceMatches(job)) return;
        try
        {
            var resumePublished = job.MoveLocation == SourceLocation.Failed && job.MoveTarget is not null;
            var path = resumePublished ? job.MoveTarget! : Path.Combine(options.Folders.Failed, job.OriginalName);
            if (!resumePublished && File.Exists(path)) path = Path.Combine(options.Folders.Failed, $"{job.ClipName}__{DateTimeOffset.UtcNow:yyyyMMddTHHmmss}_{job.Id[..8]}{Path.GetExtension(job.OriginalName)}");
            await MoveSourceAsync(job, path, SourceLocation.Failed,
                () => { ClearWait(job); job.Stage = JobStage.Failed; job.MoveTarget = null; job.MoveLocation = null; }, ct);
            ReleaseDeliveryCache(job);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SourceGenerationChangedException)
        { Update(job, () => { job.SourceSuperseded = true; job.Stage = JobStage.Failed; }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Update(job, () => { job.Stage = JobStage.MoveFailed; job.Error = DiagnosticText.Summary($"{job.Diagnostic?.Summary ?? job.Error} | Could not move source to Failed: {ex.Message}"); }); }
    }
    private static bool SourceMatches(JobRecord j)
    {
        try
        {
            if (j.SourceSuperseded) return false;
            var f = new FileInfo(j.SourcePath);
            return f.Exists && f.Length == j.SourceSize && f.LastWriteTimeUtc == j.SourceWriteUtc.UtcDateTime && f.CreationTimeUtc == j.SourceCreatedUtc.UtcDateTime &&
                (j.SourceGeneration is null || SourceFileLease.Capture(j.SourcePath) == j.SourceGeneration);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    private void Progress(JobRecord job, double progress) => Update(job, () => job.Progress = Math.Clamp(progress, 0, 99), persist: false);
    private async Task<IAsyncDisposable> AcquireAsync(SemaphoreSlim semaphore, string name, CancellationToken ct)
    {
        await semaphore.WaitAsync(ct); lock (gate) { activeWorkers[name]++; Changed(); }
        return new Slot(() => { lock (gate) { activeWorkers[name]--; semaphore.Release(); Changed(); } });
    }
    private sealed class Slot(Action release) : IAsyncDisposable
    { public ValueTask DisposeAsync() { release(); return ValueTask.CompletedTask; } }
}
