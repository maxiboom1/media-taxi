using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class DuplicateRoutingTests
{
    [Theory]
    [InlineData(SourceLocation.Finished)]
    [InlineData(SourceLocation.Failed)]
    public async Task ArchivedClipStemRoutesOnlyIncomingToNumberedReceiptsWithoutMediaWork(SourceLocation originalLocation)
    {
        using var fixture = new RecoveryFixture();
        var original = fixture.Seed("NEWS.mxf", originalLocation, JobStage.Existing);
        var source = Path.Combine(fixture.Options.Folders.Watch, "news.mov");
        using var engine = fixture.CreateEngine();
        for (var n = 0; n < 3; n++)
        {
            File.WriteAllText(source, "duplicate " + n);
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Count(j => j.IsDuplicate && j.Location == SourceLocation.Duplicates) == n + 1);
        }
        Assert.Equal(new[] { "news (1).mov", "news (2).mov", "news.mov" }, Directory.GetFiles(fixture.Options.Folders.Duplicates).Select(Path.GetFileName).Order().ToArray());
        Assert.Equal("production source", File.ReadAllText(original.SourcePath)); Assert.Equal(0, fixture.Media.PrepareCalls);
        Assert.Equal(0, engine.GetStatistics().Processed); Assert.Equal(0, engine.GetStatistics().Imported); Assert.Equal(0, engine.GetStatistics().ProxyCompletions);
        Assert.All(fixture.Store.Load().Where(j => j.IsDuplicate), j => { Assert.Equal(JobStage.Duplicate, j.Stage); Assert.Empty(j.Destinations); Assert.Equal(ProxyState.Untracked, j.ProxyStatus); Assert.Null(j.ProxyPath); Assert.Null(j.WorkPath); });
    }

    [Fact]
    public async Task PersistentWatchAndDoneWithIdenticalMetadataIsVisibleAndQuarantined()
    {
        using var fixture = new RecoveryFixture();
        var original = fixture.Seed("same.mxf", SourceLocation.Finished, JobStage.Done);
        var watch = Path.Combine(fixture.Options.Folders.Watch, original.OriginalName);
        File.Copy(original.SourcePath, watch); File.SetCreationTimeUtc(watch, original.SourceCreatedUtc.UtcDateTime); File.SetLastWriteTimeUtc(watch, original.SourceWriteUtc.UtcDateTime);
        original.WatchedSource = new(watch, original.SourceSize, original.SourceWriteUtc, original.SourceCreatedUtc); fixture.Store.Save(original);
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.IsDuplicate && j.Location == SourceLocation.Duplicates));
        Assert.True(File.Exists(original.SourcePath)); Assert.False(File.Exists(watch)); Assert.Equal(0, fixture.Media.PrepareCalls);
        Assert.Equal(original.SourcePath, Assert.Single(fixture.Store.Load().Single(j => j.IsDuplicate).DuplicateMatches));
    }

    [Fact]
    public async Task GrowingDuplicateRemainsVisibleAndDoesNotEnterProbe()
    {
        using var fixture = new RecoveryFixture(); fixture.Seed("growing.mxf", SourceLocation.Finished, JobStage.Done);
        var watch = Path.Combine(fixture.Options.Folders.Watch, "growing.mxf");
        await using var writer = new FileStream(watch, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await writer.WriteAsync(new byte[] { 1, 2, 3 }); await writer.FlushAsync();
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.IsDuplicate && j.WaitCode == SourceWaitCode.SharingViolation));
        Assert.True(File.Exists(watch)); Assert.Equal(0, fixture.Media.PrepareCalls);
        await writer.DisposeAsync();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.IsDuplicate && j.Location == SourceLocation.Duplicates));
    }

    [Fact]
    public async Task FailedDuplicateMoveDoesNotBlockUnrelatedNativeIngest()
    {
        using var fixture = new RecoveryFixture(); fixture.Seed("duplicate.mxf", SourceLocation.Finished, JobStage.Done);
        File.WriteAllText(fixture.Options.Folders.Duplicates, "not a directory");
        File.WriteAllText(Path.Combine(fixture.Options.Folders.Watch, "duplicate.mxf"), "incoming");
        File.WriteAllText(Path.Combine(fixture.Options.Folders.Watch, "ordinary.mxf"), "ordinary");
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.ClipName == "ordinary" && j.Stage == JobStage.Done) &&
            fixture.Store.Load().Any(j => j.IsDuplicate && j.Stage == JobStage.MoveFailed));
        var duplicate = fixture.Store.Load().Single(j => j.IsDuplicate);
        Assert.Equal(JobStage.MoveFailed, duplicate.Stage); Assert.True(File.Exists(duplicate.SourcePath));
        Assert.Equal(1, fixture.Media.PrepareCalls); Assert.True(engine.IsReady);
    }

    [Fact]
    public async Task RestartResumesPersistedTargetAndRemovingReceiptOnlyRetiresDuplicateTracking()
    {
        using var fixture = new RecoveryFixture();
        var original = fixture.Seed("receipt.mxf", SourceLocation.Finished, JobStage.Existing);
        var duplicate = fixture.Seed("receipt.mxf", SourceLocation.Watch, JobStage.Duplicate);
        duplicate.IsDuplicate = true; duplicate.DuplicateMatches = [original.SourcePath]; duplicate.Destinations.Clear(); duplicate.ProxyStatus = ProxyState.Untracked;
        duplicate.MoveTarget = Path.Combine(fixture.Options.Folders.Duplicates, "receipt (1).mxf"); duplicate.MoveLocation = SourceLocation.Duplicates;
        Directory.CreateDirectory(fixture.Options.Folders.Duplicates); File.Copy(duplicate.SourcePath, duplicate.MoveTarget);
        duplicate.MoveSourceGeneration = duplicate.SourceGeneration; duplicate.MoveTargetGeneration = SourceFileLease.Capture(duplicate.MoveTarget);
        fixture.Store.Save(duplicate);
        using (var engine = fixture.CreateEngine())
        {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Single(j => j.Id == duplicate.Id).Location == SourceLocation.Duplicates);
            Assert.Single(Directory.GetFiles(fixture.Options.Folders.Duplicates));
        }
        using var restarted = fixture.CreateEngine();
        File.Delete(duplicate.MoveTarget);
        await fixture.PumpUntilAsync(restarted, () => fixture.Store.Load().All(j => j.Id != duplicate.Id));
        Assert.True(File.Exists(original.SourcePath)); Assert.Equal(0, fixture.Media.PrepareCalls);
    }
}
