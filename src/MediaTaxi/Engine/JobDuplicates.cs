using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private readonly SemaphoreSlim duplicateMoveSlots = new(1, 1);
    private static string[] ArchivedMatches(IEnumerable<SourceFile> files, string clipName) => files
        .Where(f => f.Location is SourceLocation.Finished or SourceLocation.Failed &&
            string.Equals(Path.GetFileNameWithoutExtension(f.Path), clipName, StringComparison.OrdinalIgnoreCase))
        .Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private string[] ArchivedMatches(string clipName)
    { lock (gate) return ArchivedMatches(archivedFiles, clipName); }

    private static void MarkDuplicate(JobRecord job, string[] matches)
    {
        job.IsDuplicate = true; job.DuplicateMatches = matches.ToList(); job.Stage = JobStage.Duplicate;
        job.ProxyStatus = ProxyState.Untracked; job.Destinations.Clear(); job.DeliveryCompleted = true;
        job.HiresPhase = HiresState.Complete; job.Error = null; job.Diagnostic = null;
    }

    private async Task RouteDuplicateAsync(JobRecord job, CancellationToken ct)
    {
        await duplicateMoveSlots.WaitAsync(ct);
        try
        {
            if (job.Location != SourceLocation.Watch || !SourceMatches(job)) return;
            // Deny writes while allowing this owned move, including cross-volume
            // verification. An editor's still-open writer prevents this guard.
            await using var guard = new FileStream(job.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (!SourceMatches(job)) return;
            var directory = options.Folders.Duplicates;
            var parent = Path.GetDirectoryName(directory) ?? throw new IOException("Duplicates folder requires an existing parent.");
            WorkCache.RejectLink(parent);
            if (!File.GetAttributes(parent).HasFlag(FileAttributes.Directory)) throw new IOException("Duplicates parent is not a directory.");
            Directory.CreateDirectory(directory); WorkCache.RejectLink(directory);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var resume = job.MoveLocation == SourceLocation.Duplicates && job.MoveTarget is not null;
                var target = resume ? job.MoveTarget! : DuplicateTarget(job, directory);
                if (!resume) Update(job, () => { job.MoveTarget = target; job.MoveLocation = SourceLocation.Duplicates; });
                try { await FileOperations.MoveVerifiedAsync(job.SourcePath, target, job.Id, ct, resume); }
                catch (IOException) when (!resume && FileOperations.EntryPresent(target) && SourceMatches(job))
                {
                    // A concurrently created filename is never adopted. Persist a
                    // fresh target before trying the next free number.
                    Update(job, () => { job.MoveTarget = null; job.MoveLocation = null; }); continue;
                }
                CompleteMove(job, target, SourceLocation.Duplicates, () =>
                {
                    job.Stage = JobStage.Duplicate; job.MoveTarget = null; job.MoveLocation = null;
                    job.Error = null; job.Diagnostic = null; ClearWait(job);
                });
                return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        { WaitForSource(job, SourceWaitCode.SharingViolation, "Duplicate is still open for writing; waiting for the producer"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Update(job, () =>
            {
                job.Stage = JobStage.MoveFailed; job.Error = Media.DiagnosticText.Summary("Could not move duplicate: " + ex.Message);
                job.Diagnostic = new("Duplicate move", job.Error, Media.DiagnosticText.Tail(ex.ToString()));
            });
        }
        finally { duplicateMoveSlots.Release(); }
    }

    private static string DuplicateTarget(JobRecord job, string directory)
    {
        var stem = Path.GetFileNameWithoutExtension(job.OriginalName); var extension = Path.GetExtension(job.OriginalName);
        for (var n = 0; ; n++)
        {
            var target = Path.Combine(directory, n == 0 ? job.OriginalName : $"{stem} ({n}){extension}");
            if (!FileOperations.EntryPresent(target)) return target;
        }
    }

    private FolderScan? PollDuplicateScan()
    {
        duplicateScanFresh = false;
        if (duplicateScanTask?.IsCompleted == true)
        {
            FolderScan result;
            try { result = duplicateScanTask.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { result = new(false, [], [new("Duplicates", options.Folders.Duplicates, false, false, null, ex.Message)]); }
            duplicateScanTask = null;
            nextDuplicateScanUtc = DateTimeOffset.UtcNow.AddSeconds(options.Timing.ReconcileSeconds);
            duplicateScanFresh = result.Complete;
            return result;
        }
        if (duplicateScanTask is null && DateTimeOffset.UtcNow >= nextDuplicateScanUtc)
        {
            duplicateScanTask = Task.Run(new FolderScanner(options).ScanDuplicates);
            _ = duplicateScanTask.ContinueWith(_ => wakeEngine?.Invoke(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        return null;
    }
}
