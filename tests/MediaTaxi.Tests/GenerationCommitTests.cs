using System.Text.Json;
using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class GenerationCommitTests
{
    [Fact]
    public async Task ArchiveConflictAfterWrappingRoutesDuplicateWithoutRewrappingOrPublishing()
    {
        using var fixture = new RecoveryFixture(); var job = fixture.Seed("late-conflict.mxf", SourceLocation.Watch, JobStage.Waiting);
        var reader = new FileStream(job.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var engine = fixture.CreateEngine();
        try { await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.MoveFailed)); }
        finally { reader.Dispose(); }
        var archive = Path.Combine(fixture.Options.Folders.Finished, job.OriginalName); File.WriteAllText(archive, "unrelated archive");
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Id == job.Id && j.Location == SourceLocation.Duplicates));
        var duplicate = fixture.Store.Load().Single(j => j.Id == job.Id);
        Assert.True(duplicate.IsDuplicate); Assert.Equal(CacheLifecycle.Released, duplicate.CacheState);
        Assert.Equal("production source", File.ReadAllText(duplicate.SourcePath)); Assert.Equal("unrelated archive", File.ReadAllText(archive));
        Assert.Empty(Directory.GetFiles(fixture.Options.Destinations[0].Path)); Assert.Equal(1, fixture.Media.PrepareCalls);
    }
    [Fact]
    public async Task NestedMixedSeparatorArchiveKeepsManagedGenerationAfterRepeatedScans()
    {
        using var fixture = new RecoveryFixture();
        fixture.Options.Folders.Finished = Path.Combine(fixture.Options.Folders.Watch, "Done").Replace('\\', '/');
        Directory.CreateDirectory(fixture.Options.Folders.Finished);
        var job = fixture.Seed("nested.mxf", SourceLocation.Watch, JobStage.Waiting);
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Id == job.Id && j.Stage == JobStage.Done));
        for (var i = 0; i < 4; i++) { await engine.ReconcileAsync(default); await Task.Delay(30); }
        var retained = Assert.Single(fixture.Store.Load()); Assert.Equal(job.Id, retained.Id); Assert.True(retained.Managed);
        Assert.Equal(Path.GetFullPath(retained.SourcePath), retained.SourcePath); Assert.Equal(1, engine.GetStatistics().Imported);
    }
    [Fact]
    public async Task TemporaryReaderBlockingDeleteWaitsForArchiveWithoutRewrapping()
    {
        using var fixture = new RecoveryFixture(); var job = fixture.Seed("reader.mxf", SourceLocation.Watch, JobStage.Waiting);
        var reader = new FileStream(job.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var engine = fixture.CreateEngine();
        try {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.MoveFailed));
            var waiting = Assert.Single(fixture.Store.Load()); Assert.False(waiting.TerminalFailure); Assert.True(waiting.Wrapped);
            Assert.Equal(1, fixture.Media.PrepareCalls);
        } finally { reader.Dispose(); }
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.Done));
        Assert.Equal(1, fixture.Media.PrepareCalls); Assert.Null(Assert.Single(fixture.Store.Load()).Error);
    }
    [Theory]
    [InlineData(SourceLocation.Finished)]
    [InlineData(SourceLocation.Failed)]
    [InlineData(SourceLocation.Duplicates)]
    public async Task DurableMoveIntentHoldsTheExactSourceAgainstReplacement(SourceLocation destination)
    {
        using var fixture = new RecoveryFixture();
        if (destination == SourceLocation.Failed) fixture.Media.Native = false;
        if (destination == SourceLocation.Duplicates) File.WriteAllText(Path.Combine(fixture.Options.Folders.Finished, "generation.mxf"), "archived original");
        var source = Path.Combine(fixture.Options.Folders.Watch, "generation.mxf");
        File.WriteAllText(source, "claimed source bytes"); var identity = SourceFileLease.Capture(source);
        using var reached = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var gated = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        void Checkpoint(IReadOnlyList<JobCheckpoint> batch)
        {
            foreach (var cp in batch.Where(cp => cp.Payload is not null))
            {
                var job = JsonSerializer.Deserialize<JobRecord>(cp.Payload!, JobStore.JsonOptions)!;
                if (job.MoveTarget is not null && job.MoveLocation == destination && Interlocked.CompareExchange(ref gated, 1, 0) == 0)
                { reached.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test move gate not released"); }
            }
            fixture.Store.WriteBatch(batch);
        }
        using var engine = fixture.CreateEngine(checkpoint: Checkpoint);
        var pump = Task.Run(async () => { while (!cancellation.IsCancellationRequested) { await engine.ReconcileAsync(cancellation.Token); await Task.Delay(20, cancellation.Token); } });
        try
        {
            Assert.True(await Task.Run(() => reached.Wait(TimeSpan.FromSeconds(10))), "Did not reach durable move intent");
            Assert.Throws<IOException>(() => File.Move(source, Path.Combine(fixture.Options.Folders.State, "original-aside.mxf")));
            Assert.Throws<IOException>(() => File.WriteAllText(source, "no-audio replacement with different length"));
            Assert.Equal(identity, SourceFileLease.Capture(source));
            release.Set();
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.OriginalName == "generation.mxf" && j.Location == destination &&
                (destination != SourceLocation.Finished || j.Stage == JobStage.Done)));
            var moved = fixture.Store.Load().Single(j => j.OriginalName == "generation.mxf" && j.Location == destination && j.Managed);
            Assert.True(identity.SameFile(moved.SourceGeneration!)); Assert.Equal("claimed source bytes", File.ReadAllText(moved.SourcePath));
            if (destination == SourceLocation.Finished)
            {
                Assert.Equal(moved.MediaSourceGeneration, moved.ArchivedMediaGeneration);
                Assert.True(FileOperations.ClipOwned(Path.Combine(fixture.Options.Destinations[0].Path, "generation.clip"), moved.Id));
            }
        }
        finally { release.Set(); cancellation.Cancel(); try { await pump; } catch (OperationCanceledException) { } }
    }
    [Fact]
    public async Task ReplacementBeforeMoveLeaseIsProcessedAsANewGenerationWithoutPublishingOldCache()
    {
        using var fixture = new RecoveryFixture();
        var old = fixture.Seed("replacement.mxf", SourceLocation.Watch, JobStage.Archiving);
        fixture.ReserveOutputs(old); old.Wrapped = true; old.Mode = "Native";
        await RecoveryMedia.WriteClipAsync(old.ArtifactPath!, old.Id); old.ArtifactSha256 = await FileOperations.HashAsync(old.ArtifactPath!, default);
        fixture.Store.Save(old);
        var preserved = Path.Combine(fixture.Options.Folders.State, "original-aside.mxf"); File.Move(old.SourcePath, preserved);
        File.WriteAllText(old.SourcePath, "replacement no-audio media with different size");
        using (var engine = fixture.CreateEngine())
        {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Id != old.Id && j.Stage == JobStage.Done));
            var current = fixture.Store.Load().Single(j => !j.Retiring);
            Assert.NotEqual(old.Id, current.Id); Assert.Equal("replacement no-audio media with different size", File.ReadAllText(current.SourcePath));
            var target = Path.Combine(fixture.Options.Destinations[0].Path, "replacement.clip");
            Assert.True(FileOperations.ClipOwned(target, current.Id)); Assert.False(FileOperations.ClipOwned(target, old.Id));
            Assert.Equal("production source", File.ReadAllText(preserved)); Assert.Equal(1, fixture.Media.PrepareCalls);
        }
        using var restarted = fixture.CreateEngine();
        for (var i = 0; i < 3; i++) { await restarted.ReconcileAsync(default); await Task.Delay(30); }
        Assert.Equal(1, fixture.Media.PrepareCalls); Assert.Equal(1, restarted.GetStatistics().Imported);
    }
    [Fact]
    public async Task UnverifiedInterruptedCacheIsNotAdoptedOrPublished()
    {
        using var fixture = new RecoveryFixture(); var job = fixture.Seed("unverified.mxf", SourceLocation.Watch, JobStage.Archiving);
        fixture.ReserveOutputs(job); job.Wrapped = true; job.MediaSourceGeneration = null; job.SourceGeneration = null;
        await RecoveryMedia.WriteClipAsync(job.ArtifactPath!, job.Id); fixture.Store.Save(job);
        using var engine = fixture.CreateEngine();
        for (var i = 0; i < 4; i++) { await engine.ReconcileAsync(default); await Task.Delay(30); }
        var retained = Assert.Single(fixture.Store.Load()); Assert.True(retained.UnverifiedSource); Assert.True(retained.TerminalFailure);
        Assert.Equal(1, engine.GetDailyStatistics().Days[0].Errors);
        Assert.True(File.Exists(job.SourcePath)); Assert.Empty(Directory.GetFiles(fixture.Options.Destinations[0].Path)); Assert.Equal(0, fixture.Media.PrepareCalls);
        Assert.Equal("Skipped", Assert.Single(engine.GetJobs("all").Jobs).ProxyStatus);
    }
}
