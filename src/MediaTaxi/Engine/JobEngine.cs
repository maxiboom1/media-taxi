using System.Collections.Concurrent;
using MediaTaxi.Configuration;
using MediaTaxi.Domain;
using MediaTaxi.Inventory;
using MediaTaxi.Media;
using MediaTaxi.Storage;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine : BackgroundService, IApplicationView
{
    private readonly TaxiOptions options;
    private readonly JobStore store;
    private readonly IMediaService media;
    private readonly InventoryService inventory;
    private readonly ILogger<JobEngine> logger;
    private readonly Diagnostics.ActivityFeed? activity;
    private readonly IReadOnlyDictionary<string, string> destinationNames;
    private readonly Func<FolderScan> scanSources;
    private readonly Func<string, string, bool, FolderHealth> probeFolder;
    private readonly object gate = new();
    private readonly SemaphoreSlim reconciliation = new(1, 1);
    private readonly Dictionary<string, JobRecord> jobs;
    private readonly ConcurrentDictionary<string, (Task Task, CancellationTokenSource Cancellation)> running = new();
    private readonly ConcurrentDictionary<string, (Task Task, CancellationTokenSource Cancellation)> proxyRunning = new();
    private readonly WorkCache cache;
    private readonly SemaphoreSlim cacheGate = new(1, 1);
    private readonly CheckpointWriter checkpoints;
    private StatisticsSnapshot statistics;
    private CacheSnapshot? cacheMetrics;
    private DateTimeOffset? lastSourceScanUtc;
    private DateTimeOffset nextHousekeeping;
    private readonly Diagnostics.RollingFileLogger? fileLog;
    private Action? wakeEngine;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> nameLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim nativeSlots, normalizeSlots, copySlots;
    private readonly Dictionary<string, SemaphoreSlim> destinationSlots;
    private readonly Dictionary<string, int> activeWorkers = new() { ["native"] = 0, ["normalize"] = 0, ["proxy"] = 0, ["copy"] = 0 };
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private TaskCompletionSource signal = NewSignal();
    private long revision;
    private MediaHealth mediaHealth = new(false, "Unknown", "Unknown", [], "Media health check pending.");
    private IReadOnlyList<FolderHealth> folders = [];
    private string? scanError;
    private bool sourceSnapshotComplete;
    private bool processingReady;
    private readonly CancellationTokenSource healthLifetime = new();
    private readonly Dictionary<string, HealthProbe<FolderHealth>> folderProbes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HealthProbe<MediaHealth> mediaProbe = new();
    private readonly ConcurrentDictionary<string, (IReadOnlyList<string> Paths, HashSet<string> Index)> inventoryIndexes = new();
    private Task<(FolderScan Scan, DateTimeOffset Completed)>? sourceScanTask;
    private Task<FolderScan>? duplicateScanTask;
    private DateTimeOffset nextDuplicateScanUtc;
    private bool duplicateScanFresh;
    private SourceFile[] archivedFiles = [];
    private DateTimeOffset sourceScanStarted;
    private readonly TimeProvider healthClock;
    private readonly Security.IDestinationAccess destinationAccess;
    private readonly Action<string, string, string> cleanupDestinationPartial;
    private readonly ConcurrentQueue<string> invalidFolders = new();
    private bool storageRecoveryPending = true;
    private DateTimeOffset? storageOutage;
    private int disposed;

    public JobEngine(TaxiOptions options, JobStore store, IMediaService media, InventoryService inventory, ILogger<JobEngine> logger,
        Func<FolderScan>? scanOverride = null, Func<string, string, bool, FolderHealth>? folderProbeOverride = null, Action<IReadOnlyList<JobCheckpoint>>? checkpointOverride = null, Diagnostics.RollingFileLogger? fileLog = null, Diagnostics.ActivityFeed? activity = null, TimeProvider? healthClock = null, Action<string, string, string>? partialCleanupOverride = null, Security.IDestinationAccess? destinationAccessOverride = null)
    {
        this.options = options; this.store = store; this.media = media; this.inventory = inventory; this.logger = logger;
        this.healthClock = healthClock ?? TimeProvider.System;
        destinationAccess = destinationAccessOverride ?? new Security.DestinationAccess(options);
        cleanupDestinationPartial = partialCleanupOverride ?? DestinationPartialCleanup.Remove;
        this.activity = activity; destinationNames = options.Destinations.ToDictionary(d => d.Id, d => d.Name);
        scanSources = scanOverride ?? new FolderScanner(options).Scan;
        var healthToken = healthLifetime.Token;
        probeFolder = folderProbeOverride ?? ((id, path, write) => FolderAccess.Check(id, path, write, healthToken));
        jobs = store.Load().ToDictionary(j => j.Id);
        cache = new(options); this.fileLog = fileLog;
        statistics = store.Statistics();
        checkpoints = new(batch => { (checkpointOverride ?? store.WriteBatch)(batch); Volatile.Write(ref statistics, store.Statistics()); });
        foreach (var job in jobs.Values.Where(j => j.Location == SourceLocation.Watch))
            job.WatchedSource ??= new(job.SourcePath, job.SourceSize, job.SourceWriteUtc, job.SourceCreatedUtc);
        foreach (var job in jobs.Values.Where(j => j.Managed))
        {
            if (job.CacheState == CacheLifecycle.Released && (job.WorkPath is not null || job.ArtifactPath is not null || job.CacheReservationBytes != 0))
            { WorkCache.ForgetReleasedPaths(job); store.Save(job); }
            job.ProcessedCheckpoint |= job.Wrapped;
            if (job.ProxyStatus == ProxyState.Working) job.ProxyStatus = ProxyState.Queued;
            if (job.DeliveryCompleted) job.HiresPhase = HiresState.Complete;
            if (job.MediaSourceGeneration is null && job.Wrapped && !job.TerminalFailure &&
                (!job.DeliveryCompleted || job.ProxyStatus is not (ProxyState.Ready or ProxyState.Failed)))
            {
                var operation = OperationStatistics.Capture(job);
                job.TerminalFailure = true; job.UnverifiedSource = true; job.Stage = JobStage.Failed; job.HiresPhase = HiresState.Failed;
                job.Error = "Interrupted media has no verified source identity. Preserve the source and reimport it explicitly.";
                store.WriteBatch([JobCheckpoint.Save(job, operationEvents: operation.Changes(job, DateTimeOffset.UtcNow))]);
            }
        }
        foreach (var job in jobs.Values.Where(j => j.Managed && j.Location == SourceLocation.Watch && !j.TerminalFailure && !j.Wrapped &&
                     j.Stage is JobStage.Probing or JobStage.Transcoding or JobStage.Wrapping))
        { job.Stage = JobStage.Queued; job.Progress = null; store.Save(job); }
        nativeSlots = new(options.Workers.Native); normalizeSlots = new(options.Workers.Normalize); copySlots = new(options.Workers.Copy);
        destinationSlots = options.Destinations.ToDictionary(d => d.Id, _ => new SemaphoreSlim(options.Workers.CopiesPerDestination));
    }
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public long Revision { get { lock (gate) return revision; } }
    public bool IsReady { get { lock (gate) return processingReady && checkpoints.Error is null; } }
    public bool WorkersStopped => running.IsEmpty && proxyRunning.IsEmpty;
    private void Changed()
    {
        revision++; var previous = signal; signal = NewSignal(); previous.TrySetResult();
    }
    private void Update(JobRecord job, Action action, bool persist = true, string? eventKind = null)
    {
        if (!persist) { lock (gate) { action(); Changed(); } return; }
        Diagnostics.ActivityEvent[] events = [];
        Mutate(batch =>
        {
            var before = activity is null ? null : Diagnostics.JobActivity.Capture(job);
            var operation = OperationStatistics.Capture(job);
            action(); batch.Add(JobCheckpoint.Save(job, eventKind, operation.Changes(job, DateTimeOffset.UtcNow)));
            if (before is not null) events = before.Changes(job, destinationNames).ToArray();
        });
        foreach (var item in events) activity?.Publish(item);
    }
    private void Mutate(Action<List<JobCheckpoint>> action)
    {
        using var lease = checkpoints.Reserve();
        Task durable;
        lock (gate)
        {
            var batch = new List<JobCheckpoint>(); action(batch);
            durable = lease.Submit(batch); Changed();
        }
        durable.GetAwaiter().GetResult();
    }
    private JobRecord Snapshot(JobRecord job)
    {
        lock (gate) return System.Text.Json.JsonSerializer.Deserialize<JobRecord>(
            System.Text.Json.JsonSerializer.Serialize(job, JobStore.JsonOptions), JobStore.JsonOptions)!;
    }
    private void DeleteJob(JobRecord job)
    {
        Mutate(batch => { jobs.Remove(job.Id); batch.Add(JobCheckpoint.Delete(job.Id)); });
        activity?.Write("Retention", $"\"{job.OriginalName}\" source removed; owned artifacts and tracking retired.");
    }
    public async Task WaitForChangeAsync(long since, CancellationToken cancellationToken)
    {
        Task wait; lock (gate) { if (revision != since) return; wait = signal.Task; }
        await wait.WaitAsync(cancellationToken);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (jobs.Count > 0) activity?.Write("Recovery", $"Loaded {jobs.Count} tracked sources. Reconciliation precedes resumed work; completed destination attempts are retained without resending.");
        using var wake = new SemaphoreSlim(0, 1);
        void Wake() { try { if (wake.CurrentCount == 0) wake.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { } }
        wakeEngine = Wake;
        inventory.Changed += Wake;
        using var watchers = new FolderWatchers([options.Folders.Watch, options.Folders.Finished, options.Folders.Failed, options.Folders.Duplicates], Wake,
            path => invalidFolders.Enqueue(path), message => logger.LogWarning("{Warning}", message));
        Task? watcherRefresh = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await ReconcileAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { lock (gate) { scanError = ex.Message; processingReady = false; Changed(); } logger.LogError(ex, "Reconciliation failed; destructive cleanup paused."); }
                if (sourceSnapshotComplete && (watcherRefresh is null || watcherRefresh.IsCompleted)) watcherRefresh = Task.Run(watchers.Refresh, stoppingToken);
                var interval = storageRecoveryPending ? Math.Min(options.Timing.ReconcileSeconds, options.Timing.RecoveryCheckSeconds) : options.Timing.ReconcileSeconds;
                if (await wake.WaitAsync(TimeSpan.FromSeconds(interval), stoppingToken))
                    await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            inventory.Changed -= Wake;
            await healthLifetime.CancelAsync();
            wakeEngine = null;
            foreach (var item in running.Values) item.Cancellation.Cancel();
            foreach (var item in proxyRunning.Values) item.Cancellation.Cancel();
            try { await Task.WhenAll(running.Values.Concat(proxyRunning.Values).Select(r => r.Task)).WaitAsync(TimeSpan.FromSeconds(12)); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { }
        }
    }
    public async Task ReconcileAsync(CancellationToken ct)
    {
        await reconciliation.WaitAsync(ct);
        try { await ReconcileCoreAsync(ct); }
        finally { reconciliation.Release(); }
    }
    private async Task ReconcileCoreAsync(CancellationToken ct)
    {
        var h = PollHealth(mediaProbe, () => media.CheckHealthAsync(healthLifetime.Token),
            error => new MediaHealth(false, "Unknown", "Unknown", [], error));
        lock (gate) mediaHealth = h;
        var scan = await ScanBoundedAsync(ct);
        var duplicateScan = PollDuplicateScan();
        while (invalidFolders.TryDequeue(out var invalid)) InvalidateFolder(invalid);
        foreach (var root in scan.Health)
        {
            if (!root.Readable) InvalidateFolder(root.Path);
            else if (folderProbes.TryGetValue(root.Path, out var probe)) probe.ReadFailure = false;
        }
        var outputHealth = new[] { ("Proxy", options.Folders.Proxy), ("Work", options.Folders.Work), ("State", options.Folders.State), ("Duplicates", options.Folders.Duplicates) }
            .Select(p => PollFolder(p.Item1, p.Item2)).Concat(options.Destinations.Select(d => PollFolder("Destination " + d.Name, d.Path))).ToArray();
        var sourceHealth = new[] { ("Watch", options.Folders.Watch), ("Finished", options.Folders.Finished), ("Failed", options.Folders.Failed) }
            .Select(p => PollFolder(p.Item1, p.Item2)).ToArray();
        var snapshots = inventory.GetSnapshots().ToDictionary(s => s.Id);
        var indexes = snapshots.Values.ToDictionary(snapshot => snapshot.Id, snapshot => inventoryIndexes.AddOrUpdate(snapshot.Id,
            _ => (snapshot.Paths, InventoryMatching.BuildIndex(snapshot)),
            (_, previous) => ReferenceEquals(previous.Paths, snapshot.Paths) ? previous : (snapshot.Paths, InventoryMatching.BuildIndex(snapshot))).Index);
        Mutate(batch =>
        {
            folders = scan.Health.Select(read =>
            {
                var write = sourceHealth.First(h => h.Id == read.Id);
                return read with { Writable = write.Writable, WriteCheckedUtc = write.WriteCheckedUtc, FreeBytes = write.FreeBytes, Error = read.Error ?? write.Error };
            }).Concat(outputHealth).ToArray(); sourceSnapshotComplete = scan.Complete;
            processingReady = scan.Complete && folders.Where(RequiredFolder).All(h => h.Readable && h.Writable) && mediaHealth.Ready;
            scanError = scan.Complete ? null : "A source folder is inaccessible or its enumeration is pending/failed. Cleanup is paused.";
            if (scan.Complete)
            {
                archivedFiles = scan.Files.Where(f => f.Location is SourceLocation.Finished or SourceLocation.Failed).ToArray();
                Discover(scan.Files, batch, scan.StartedUtc ?? sourceScanStarted);
            }
            if (scan.Complete && duplicateScan?.Complete == true) Discover(scan.Files.Concat(duplicateScan.Files).ToArray(), batch, scan.StartedUtc ?? sourceScanStarted);
            ApplyInventory(snapshots, indexes, batch);
        });
        RefreshCacheMetrics();
        var recovering = !scan.Complete || folders.Where(RequiredFolder).Any(f => !f.Readable || !f.Writable);
        if (recovering && storageOutage is null)
        { storageOutage = healthClock.GetUtcNow(); activity?.Write("Storage", "Required folder access unavailable or pending; recovery checks run every " + options.Timing.RecoveryCheckSeconds + " seconds."); }
        if (!recovering && storageOutage is { } since)
        { activity?.Write("Storage", $"Required folder checks restored after {(healthClock.GetUtcNow() - since).TotalSeconds:0.00} seconds; complete source scan verified."); storageOutage = null; }
        storageRecoveryPending = recovering;
        ReportHealthChanges();
        if (DateTimeOffset.UtcNow >= nextHousekeeping)
        { store.PruneStatistics(timeZone: options.Web.TimeZone); Volatile.Write(ref statistics, store.Statistics()); nextHousekeeping = DateTimeOffset.UtcNow.AddSeconds(60); }
        if (!scan.Complete) return;
        await RetireAbsentAsync(scan.Files.Concat(duplicateScan?.Complete == true ? duplicateScan.Files : []).ToArray(), ct);
        JobRecord[] current; lock (gate) current = jobs.Values.ToArray();
        foreach (var job in current.Where(j => j.Managed && !j.IsDuplicate && !j.Retiring && !running.ContainsKey(j.Id) &&
                     (j.DeliveryCompleted || j.TerminalFailure) && j.CacheState != CacheLifecycle.Released)) ReleaseDeliveryCache(job);
        if (!IsReady) return;
        List<JobRecord> eligible;
        lock (gate) eligible = jobs.Values.Where(j => !j.Retiring && j.Managed && !j.UnverifiedSource && j.AbsentScans == 0 &&
            (j.Location == SourceLocation.Watch && (j.Stage is JobStage.Waiting or JobStage.Queued or JobStage.MoveFailed or JobStage.Duplicate || j.Wrapped) || j.Location == SourceLocation.Finished && j.Wrapped && !j.DeliveryCompleted && !j.TerminalFailure) &&
            DateTimeOffset.UtcNow - j.StableSinceUtc >= TimeSpan.FromSeconds(options.Timing.StabilitySeconds)).OrderBy(j => j.FirstSeenUtc).ToList();
        foreach (var job in eligible)
        {
            if (running.ContainsKey(job.Id)) continue;
            if (!job.IsDuplicate && ReservationRetiring(job)) continue;
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!running.TryAdd(job.Id, (completion.Task, cancellation))) { cancellation.Dispose(); continue; }
            _ = RunOwnedAsync(job, completion, cancellation);
        }
        ScheduleProxies(ct);
    }
    private bool ReservationRetiring(JobRecord job)
    {
        var owner = store.Owner(Path.Combine(options.Folders.Proxy, job.ClipName + ".mp4"));
        lock (gate) return owner is not null && owner != job.Id && jobs.TryGetValue(owner, out var old) && (old.Retiring || old.AbsentScans > 0);
    }
    private async Task RunOwnedAsync(JobRecord job, TaskCompletionSource completion, CancellationTokenSource cancellation)
    {
        // File-system calls before media's first await may block in Windows SMB.
        // Always return admission to reconciliation before doing any owned work.
        await Task.Yield();
        try { await ProcessAsync(job, cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (CheckpointException ex) { logger.LogError(ex, "Processing paused for {Job}: state is unavailable", job.Id); }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected job error {Job}", job.Id);
            SetJobError(job, ex);
            Update(job, () => { job.Stage = JobStage.Failed; job.TerminalFailure = true; });
        }
        finally { running.TryRemove(job.Id, out _); cancellation.Dispose(); completion.TrySetResult(); wakeEngine?.Invoke(); }
    }
    private static bool RequiredFolder(FolderHealth health) => health.Id is "Watch" or "Finished" or "Failed" or "Proxy" or "Work" or "State";
    private void Discover(IReadOnlyList<SourceFile> files, List<JobCheckpoint> batch, DateTimeOffset scanStarted)
    {
        foreach (var f in files)
        {
            var existing = jobs.Values.FirstOrDefault(j => !j.Retiring && SameSourceGeneration(j, f));
            if (existing is not null) continue;
            // A producer may still grow/replace an unclaimed waiting source. Once processing
            // begins, a changed fingerprint is a different generation, never the old job's input.
            existing = jobs.Values.FirstOrDefault(j => !j.Retiring && j.Location == SourceLocation.Watch && !j.Wrapped && !j.TerminalFailure && j.Inspection is null &&
                (j.Stage is JobStage.Waiting or JobStage.Queued or JobStage.Duplicate or JobStage.MoveFailed) && !running.ContainsKey(j.Id) &&
                string.Equals(j.SourcePath, f.Path, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.SourceGeneration = null; existing.MediaSourceGeneration = null;
                RefreshSource(existing, f); existing.StableSinceUtc = DateTimeOffset.UtcNow; batch.Add(JobCheckpoint.Save(existing));
                continue;
            }
            // Interrupted archive move: ownership follows its committed target without re-ingestion.
            existing = jobs.Values.FirstOrDefault(j => !j.Retiring && MatchesMoveTarget(j, f) &&
                !files.Any(source => SameSourceGeneration(j, source)));
            if (existing is not null)
            {
                existing.SourceGeneration = existing.MoveTargetGeneration ?? existing.MoveSourceGeneration;
                if (f.Location == SourceLocation.Finished) existing.ArchivedMediaGeneration = existing.MoveSourceGeneration;
                RefreshSource(existing, f); existing.Archived = f.Location == SourceLocation.Finished;
                existing.Stage = existing.IsDuplicate ? JobStage.Duplicate : existing.Stage;
                existing.MoveTarget = null; existing.MoveLocation = null; existing.MoveSourceGeneration = null; existing.MoveTargetGeneration = null;
                batch.Add(JobCheckpoint.Save(existing)); continue;
            }
            // Publication may have committed just before a cross-volume move crashed.
            // Keep its target reserved while the original still exists, so the worker
            // can verify both copies and finish the existing move instead of ingesting it.
            if (jobs.Values.Any(j => !j.Retiring && string.Equals(j.MoveTarget, f.Path, StringComparison.OrdinalIgnoreCase) &&
                files.Any(source => SameSourceGeneration(j, source)))) continue;
            // Our archive move may finish after Watch was enumerated. Its stale
            // path is not another arrival. Once the old source is absent or retiring,
            // that historical fingerprint must not suppress a deliberate return.
            if (f.Location == SourceLocation.Watch && jobs.Values.Any(j => !j.Retiring && j.Location != SourceLocation.Watch && j.LastSourceMoveUtc >= scanStarted && j.WatchedSource is { } original &&
                string.Equals(original.Path, f.Path, StringComparison.OrdinalIgnoreCase) && original.Size == f.Size &&
                original.WriteUtc == f.WriteUtc && original.CreatedUtc == f.CreatedUtc)) continue;
            var j = new JobRecord { OriginalName = Path.GetFileName(f.Path), ClipName = Path.GetFileNameWithoutExtension(f.Path), SourcePath = f.Path, Location = f.Location, SourceSize = f.Size, SourceWriteUtc = f.WriteUtc, SourceCreatedUtc = f.CreatedUtc,
                Managed = f.Location == SourceLocation.Watch, Stage = f.Location == SourceLocation.Watch ? JobStage.Waiting : JobStage.Existing, ProxyStatus = f.Location == SourceLocation.Watch ? ProxyState.Pending : ProxyState.Untracked,
                Destinations = options.Destinations.Select(d => new DestinationRecord { Id = d.Id }).ToList() };
            if (j.Location == SourceLocation.Watch)
            {
                j.WatchedSource = new(f.Path, f.Size, f.WriteUtc, f.CreatedUtc);
                j.WaitCode = SourceWaitCode.Stability; j.WaitReason = "Waiting for stable source size/mtime"; j.WaitSinceUtc = j.FirstSeenUtc;
                var matches = ArchivedMatches(files, j.ClipName);
                if (matches.Length > 0) MarkDuplicate(j, matches);
            }
            else if (f.Location == SourceLocation.Duplicates) MarkDuplicate(j, []);
            jobs[j.Id] = j; batch.Add(JobCheckpoint.Save(j));
            if (j.Managed) activity?.Publish(new(DateTimeOffset.UtcNow, LogLevel.Information, "Watch", $"\"{j.OriginalName}\" detected.", j.Id, j.OriginalName));
            if (j.Managed && j.IsDuplicate) activity?.Publish(new(DateTimeOffset.UtcNow, LogLevel.Warning, "Duplicate",
                $"\"{j.OriginalName}\" clip name already exists in Done/Failed: {string.Join("; ", j.DuplicateMatches)}. Moving this incoming copy to Duplicates.", j.Id, j.OriginalName));
        }
    }
    private static bool SameSourceGeneration(JobRecord job, SourceFile file)
    {
        if (job.SourceSuperseded || !string.Equals(job.SourcePath, file.Path, StringComparison.OrdinalIgnoreCase) || job.SourceSize != file.Size ||
            job.SourceWriteUtc != file.WriteUtc || job.SourceCreatedUtc != file.CreatedUtc) return false;
        var activeIdentity = job.Location == SourceLocation.Watch || job.Managed && !job.TerminalFailure &&
            (!job.DeliveryCompleted || job.ProxyStatus is ProxyState.Pending or ProxyState.Queued or ProxyState.Working);
        return !activeIdentity || job.SourceGeneration is null || SourceMatches(job);
    }

    private static void RefreshSource(JobRecord job, SourceFile source)
    {
        job.SourcePath = source.Path; job.Location = source.Location; job.SourceSize = source.Size;
        job.SourceWriteUtc = source.WriteUtc; job.SourceCreatedUtc = source.CreatedUtc;
        if (source.Location == SourceLocation.Watch) job.WatchedSource = new(source.Path, source.Size, source.WriteUtc, source.CreatedUtc);
    }

    private void CompleteMove(JobRecord job, string target, SourceLocation location, SourceMoveReceipt receipt, Action finish)
    {
        var source = new SourceFile(Path.GetFullPath(target), location, receipt.Target.Size, receipt.Target.WriteUtc, receipt.Target.CreatedUtc);
        Update(job, () =>
        {
            job.SourceGeneration = receipt.Target;
            if (location == SourceLocation.Finished) job.ArchivedMediaGeneration = receipt.Source;
            job.MoveSourceGeneration = null; job.MoveTargetGeneration = null;
            RefreshSource(job, source); job.LastSourceMoveUtc = DateTimeOffset.UtcNow;
            if (location is SourceLocation.Finished or SourceLocation.Failed)
                archivedFiles = archivedFiles.Where(f => !string.Equals(f.Path, target, StringComparison.OrdinalIgnoreCase)).Append(source).ToArray();
            finish();
        });
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        healthLifetime.Cancel();
        DrainHealthChecks();
        healthLifetime.Dispose();
        foreach (var item in running.Values.Concat(proxyRunning.Values))
            try { item.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        checkpoints.Dispose(); cache.Dispose();
        base.Dispose();
    }
    private void ApplyInventory(IReadOnlyDictionary<string, InventorySnapshot> snapshots, IReadOnlyDictionary<string, HashSet<string>> indexes, List<JobCheckpoint> batch)
    {
        foreach (var j in jobs.Values.Where(j => !j.Retiring && !j.IsDuplicate))
        {
            var changed = false;
            foreach (var dest in options.Destinations)
            {
                var d = j.Destinations.FirstOrDefault(d => d.Id == dest.Id);
                if (d is null) { d = new() { Id = dest.Id }; j.Destinations.Add(d); changed = true; }
                var next = Availability.Unknown;
                if (snapshots.TryGetValue(dest.Id, out var s) && s.Ready)
                {
                    if (indexes[dest.Id].Contains(InventoryMatching.Key(dest.InventoryFolder, j.ClipName)))
                    {
                        next = Availability.OK;
                        if (!d.SeenOnline) { d.SeenOnline = true; changed = true; }
                        if (!d.InventoryConfirmed && (d.CopyStatus is CopyState.Succeeded or CopyState.Existing) &&
                            (d.PublishedUtc is null || s.LastInventoryUtc >= d.PublishedUtc))
                        { d.InventoryConfirmed = true; changed = true; activity?.Write(dest.Name + " / OGP", $"\"{j.OriginalName}\" presence confirmed."); }
                    }
                    else next = d.SeenOnline ? Availability.Removed : Availability.Missing;
                }
                if (next != d.Availability)
                {
                    if (next == Availability.Removed) activity?.Write(dest.Name + " / OGP", $"\"{j.OriginalName}\" removed from server inventory.");
                    d.Availability = next; changed = true;
                }
            }
            if (changed) batch.Add(JobCheckpoint.Save(j));
        }
    }
}
