using MediaTaxi.Domain;
using MediaTaxi.Media;
using MediaTaxi.Storage;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private async Task ProcessAsync(JobRecord job, CancellationToken ct)
    {
        var nameLock = nameLocks.GetOrAdd(job.ClipName, _ => new SemaphoreSlim(1));
        await nameLock.WaitAsync(ct);
        try
        {
            if (job.Retiring) return;
            if (job.IsDuplicate) { await RouteDuplicateAsync(job, ct); return; }
            if (job.TerminalFailure) { await MoveFailedAsync(job, ct); return; }
            if (job.Location == SourceLocation.Watch && !job.Archived &&
                !(job.MoveLocation == SourceLocation.Finished && job.MoveTargetGeneration is not null))
            {
                string[] duplicates;
                try { duplicates = ArchivedMatches(job.ClipName); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { WaitForSource(job, SourceWaitCode.SourceBlocked, "Done/Failed comparison unavailable: " + Media.DiagnosticText.Summary(ex.Message)); return; }
                if (duplicates.Length > 0)
                {
                    if (job.WorkPath is not null || job.ArtifactPath is not null || job.CacheReservationBytes != 0)
                    {
                        ReleaseDeliveryCache(job);
                        if (job.CacheState != CacheLifecycle.Released) return;
                    }
                    store.ReleaseClaims(job.Id);
                    Update(job, () => { job.ProxyPath = null; MarkDuplicate(job, duplicates); });
                    await RouteDuplicateAsync(job, ct); return;
                }
            }
            var needsDelivery = job.Destinations.Any(d => d.CopyStatus is CopyState.NotAttempted or CopyState.InProgress);
            if (job.Wrapped && needsDelivery && (job.ArtifactPath is null || !File.Exists(job.ArtifactPath)))
                Update(job, () => { job.Wrapped = false; job.CacheState = CacheLifecycle.Lost; });
            if (!job.Wrapped)
            {
                SourceFileLease sourceGuard;
                try { sourceGuard = SourceFileLease.Read(job.SourcePath, job.SourceGeneration); }
                catch (Exception ex) when (ex is SourceGenerationChangedException or SourceIdentityException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var sharing = ex is IOException && (ex.HResult & 0xffff) is 32 or 33;
                    WaitForSource(job, sharing ? SourceWaitCode.SharingViolation : SourceWaitCode.SourceBlocked,
                        sharing ? "Source is still open for writing; waiting for the producer" : "Source blocked: " + Media.DiagnosticText.Summary(ex.Message));
                    return;
                }
                using (sourceGuard)
                {
                    if (!SourceMatches(job)) return;
                    BindMediaSource(job, sourceGuard.Generation);
                    var proxyPath = Path.Combine(options.Folders.Proxy, job.ClipName + ".mp4");
                    var finishedPath = Path.Combine(options.Folders.Finished, job.OriginalName);
                    if (!job.Archived && File.Exists(finishedPath)) throw new IOException("An archive appeared during processing; it was retained.");
                    Update(job, () => { if (job.WaitCode != SourceWaitCode.CacheCapacity) ClearWait(job); job.ProxyPath = proxyPath; job.Stage = JobStage.Queued; job.Error = null; });
                    await using (var probing = await AcquireAsync(nativeSlots, "native", ct))
                    {
                        if (job.Inspection is null)
                        {
                            Update(job, () => { job.Stage = JobStage.Probing; job.HiresPhase = HiresState.Probing; });
                            var inspection = await MeasureAsync(job, "probe", () => media.InspectAsync(job.SourcePath, ct));
                            Update(job, () => { job.Inspection = inspection; job.MediaSummary = inspection.Summary; job.Mode = inspection.Native ? "Native" : "Transcoded"; });
                        }
                        if (!job.Inspection!.Native && !options.Media.AllowNormalization)
                            throw new MediaMismatchException("Format mismatch: incoming normalization is disabled.");
                        bool reserved;
                        await cacheGate.WaitAsync(ct);
                        try
                        {
                            JobRecord[] all; lock (gate) all = jobs.Values.Select(Snapshot).ToArray();
                            var candidate = Snapshot(job); reserved = cache.Reserve(candidate, all);
                            Update(job, () => { if (reserved) ClearWait(job); job.CacheReservationBytes = candidate.CacheReservationBytes; job.CacheState = candidate.CacheState; job.CacheWaitReason = candidate.CacheWaitReason; });
                        }
                        finally { cacheGate.Release(); }
                        if (!reserved) { WaitForSource(job, SourceWaitCode.CacheCapacity, job.CacheWaitReason!); Update(job, () => { job.Stage = JobStage.Queued; job.HiresPhase = HiresState.WaitingForCache; }); return; }
                        RemoveOwnedPartials(job);
                        var preparedCache = Snapshot(job); cache.Prepare(preparedCache);
                        Update(job, () => job.WorkPath = preparedCache.WorkPath);
                        var clip = Path.Combine(job.WorkPath!, "delivery.clip");
                        if (!store.Claim(clip, job.Id, "clip")) throw new IOException("Cache output ownership conflict.");
                        Update(job, () => { job.ArtifactPath = clip; });
                        RemoveOwnedPartials(job);
                        cache.DeleteEssence(job);
                        if (File.Exists(clip))
                        {
                            if (!FileOperations.ClipOwned(clip, job.Id)) throw new IOException("Cache clip ownership mismatch.");
                            var info = await FlatClip.ReadInfoAsync(clip, ct);
                            var sha = await FileOperations.HashAsync(clip, ct);
                            var recordProcessed = !job.ProcessedCheckpoint;
                            Update(job, () => { job.ExpectedFrameCount = info.FrameCount; job.ArtifactSha256 = sha; job.HeaderSha256 = null; job.PayloadSha256 = null;
                                job.Wrapped = true; job.ProcessedCheckpoint = true; job.CacheState = CacheLifecycle.Ready; }, eventKind: recordProcessed ? "processed" : null);
                        }
                        else if (job.Inspection.Native) await WrapSourceAsync(job, ct);
                    }
                    if (!job.Wrapped)
                    {
                        await using var normalizing = await AcquireAsync(normalizeSlots, "normalize", ct);
                        await WrapSourceAsync(job, ct);
                    }
                }
            }
            if (needsDelivery)
            {
                if (job.ArtifactPath is null || !FileOperations.ClipOwned(job.ArtifactPath, job.Id)) throw new IOException("Owned delivery cache is missing or changed.");
                if (job.HeaderSha256 is null && job.ArtifactSha256 is null)
                {
                    var sha = await FileOperations.HashAsync(job.ArtifactPath, ct);
                    Update(job, () => job.ArtifactSha256 = sha);
                }
            }
            if (!job.Archived)
            {
                ct.ThrowIfCancellationRequested();
                if (!SourceMatches(job)) throw new SourceGenerationChangedException();
                var target = Path.Combine(options.Folders.Finished, job.OriginalName);
                await MeasureAsync(job, "archive", () => MoveSourceAsync(job, target, SourceLocation.Finished,
                    () => { ClearWait(job); job.Archived = true; job.Error = null; job.Diagnostic = null; job.MoveTarget = null; job.MoveLocation = null; }, ct));
            }
            if (needsDelivery) VerifyPublicationSource(job);
            await DeliverOutputsAsync(job, ct);
            ReleaseDeliveryCache(job);
            Update(job, () => { job.HiresPhase = HiresState.Complete; job.Stage = job.ProxyStatus is ProxyState.Ready or ProxyState.Failed ? JobStage.Done : JobStage.Proxy; job.ProxyEligibleUtc ??= DateTimeOffset.UtcNow; job.Progress = null; });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CheckpointException) { throw; }
        catch (SourceGenerationChangedException ex)
        {
            SetJobError(job, ex);
            Update(job, () => { ClearWait(job); job.SourceSuperseded = true; job.TerminalFailure = true; job.Stage = JobStage.Failed; job.HiresPhase = HiresState.Failed; job.Progress = null; });
            ReleaseDeliveryCache(job);
        }
        catch (SourceIdentityException ex)
        {
            SetJobError(job, ex);
            Update(job, () => { ClearWait(job); job.UnverifiedSource = true; job.TerminalFailure = true; job.Stage = JobStage.Failed; job.HiresPhase = HiresState.Failed; job.Progress = null; });
            ReleaseDeliveryCache(job);
        }
        catch (Exception ex) when (job.Stage == JobStage.Archiving && (ex is IOException or UnauthorizedAccessException))
        {
            SetJobError(job, ex);
            WaitForSource(job, SourceWaitCode.SourceBlocked, "Could not archive source: " + DiagnosticText.Summary(ex.Message));
            Update(job, () => job.Stage = JobStage.MoveFailed);
        }
        catch (Exception ex)
        {
            if (job.Retiring) return;
            SetJobError(job, ex);
            Update(job, () => { ClearWait(job); job.TerminalFailure = true; job.HiresPhase = HiresState.Failed; job.Progress = null; }, eventKind: "processingFailure");
            if (!job.Archived) await MoveFailedAsync(job, ct);
            else Update(job, () => job.Stage = JobStage.Failed);
            ReleaseDeliveryCache(job);
            logger.LogWarning(new EventId(Diagnostics.ActivityLoggerProvider.AlreadyReported), "Job {Job}: {Error}", job.Id, ex.Message);
        }
        finally { nameLock.Release(); }
    }

    private async Task WrapSourceAsync(JobRecord job, CancellationToken ct)
    {
        using var source = SourceFileLease.Read(job.SourcePath, job.MediaSourceGeneration ?? throw new SourceIdentityException("Media source identity is unavailable."));
        Update(job, () => { job.Stage = job.Inspection!.Native ? JobStage.Wrapping : JobStage.Transcoding; job.HiresPhase = job.Inspection!.Native ? HiresState.Wrapping : HiresState.Transcoding; job.CacheState = CacheLifecycle.Working; });
        using var quota = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var operation = MeasureAsync(job, "wrap", () => media.WrapSourceAsync(job.SourcePath, job.Inspection!, job.WorkPath!, job.ArtifactPath!, job.Id, p => Progress(job, p), quota.Token));
        try
        {
            while (!operation.IsCompleted)
            {
                await Task.WhenAny(operation, Task.Delay(200, ct));
                ct.ThrowIfCancellationRequested();
                if (cache.Usage(job) > job.CacheReservationBytes || cache.FreeBytes < options.Cache.MinFreeBytes)
                {
                    await quota.CancelAsync();
                    try { await operation; } catch (OperationCanceledException) { }
                    throw new IOException("Cache limit/free-space reserve reached while processing.");
                }
            }
            var wrapped = await operation;
            if (!SourceMatches(job)) throw new SourceGenerationChangedException();
            var artifact = wrapped.Artifact;
            var recordProcessed = !job.ProcessedCheckpoint;
            Update(job, () => { job.ArtifactSha256 = string.IsNullOrEmpty(artifact.Sha256) ? null : artifact.Sha256; job.HeaderSha256 = artifact.HeaderSha256;
                job.PayloadSha256 = artifact.PayloadSha256; job.ExpectedFrameCount = wrapped.FrameCount;
                job.Wrapped = true; job.ProcessedCheckpoint = true; job.CacheState = CacheLifecycle.Ready; }, eventKind: recordProcessed ? "processed" : null);
            try { cache.DeleteEssence(job); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Update(job, () => job.CacheError = ex.Message); }
        }
        finally
        {
            await quota.CancelAsync();
            try { await operation; } catch (OperationCanceledException) { }
        }
    }
}
