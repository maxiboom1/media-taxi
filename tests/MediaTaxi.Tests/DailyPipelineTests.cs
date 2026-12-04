using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class DailyPipelineTests
{
    [Fact]
    public async Task RestartWithCompletedSourcesRetainedDoesNotReplayOperationsOrWorkerQueues()
    {
        using var fixture = new RecoveryFixture(); var job = fixture.Seed("restart.mxf", SourceLocation.Watch, JobStage.Waiting);
        using (var engine = fixture.CreateEngine())
        {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.Done));
            Assert.Equal(3, engine.GetDailyStatistics().Days[0].Total);
        }
        using var restarted = fixture.CreateEngine();
        for (var i = 0; i < 4; i++) { await restarted.ReconcileAsync(default); await Task.Delay(30); }
        Assert.Equal(job.Id, Assert.Single(fixture.Store.Load()).Id); Assert.Equal(1, fixture.Media.PrepareCalls);
        Assert.Equal(3, restarted.GetDailyStatistics().Days[0].Total); Assert.Equal(1, restarted.GetStatistics().Imported);
        Assert.All(restarted.GetSystem().WorkerLoad!.Values, worker => { Assert.Equal(0, worker.Active); Assert.Equal(0, worker.Waiting); });
    }
    [Fact]
    public async Task ProxyFailureAddsOneErrorWithoutChangingSuccessfulWrapAndCopyCounters()
    {
        using var fixture = new RecoveryFixture(); fixture.Seed("proxy-fail.mxf", SourceLocation.Watch, JobStage.Waiting);
        using var engine = fixture.CreateEngine(mediaOverride: new BlockingMedia { FailProxy = true });
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.Done));
        var day = engine.GetDailyStatistics().Days[0]; Assert.Equal(1, day.Native); Assert.Equal(1, day.Copies);
        Assert.Equal(0, day.Proxies); Assert.Equal(1, day.Errors); Assert.Equal(3, day.Total);
    }
    [Theory]
    [InlineData(0, 2, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(2, 0, 2)]
    public async Task DestinationOutcomesCountOperationsOnceAndSurviveRetirementAndRestart(int missing, int copies, int errors)
    {
        using var fixture = new RecoveryFixture();
        var second = Path.Combine(fixture.Options.Folders.Watch, "..", "second"); Directory.CreateDirectory(second);
        fixture.Options.Destinations.Add(new() { Id = "second", Name = "Second", Path = second, Host = "127.0.0.1" }); fixture.RefreshInventory();
        if (missing >= 1) Directory.Delete(second); if (missing == 2) Directory.Delete(fixture.Options.Destinations[0].Path);
        var job = fixture.Seed("counters.mxf", SourceLocation.Watch, JobStage.Waiting);
        using (var engine = fixture.CreateEngine())
        {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.Done));
            var today = engine.GetDailyStatistics().Days[0]; Assert.Equal(1, today.Native); Assert.Equal(1, today.Proxies);
            Assert.Equal(copies, today.Copies); Assert.Equal(errors, today.Errors); Assert.Equal(4, today.Total);
            Assert.Equal(copies > 0 ? 1 : 0, engine.GetStatistics().Imported);
            File.Delete(Assert.Single(fixture.Store.Load()).SourcePath);
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Count == 0);
            Assert.Equal(4, engine.GetDailyStatistics().Days[0].Total);
        }
        using var restarted = fixture.CreateEngine(); Assert.Equal(4, restarted.GetDailyStatistics().Days[0].Total);
        Assert.Equal(copies, restarted.GetDailyStatistics().Days[0].Copies); Assert.Equal(1, fixture.Media.PrepareCalls);
    }
    [Fact]
    public async Task ExistingAndDuplicateAreNotCopiesOrErrorsAndTerminalMismatchCountsOnlyOnce()
    {
        using var fixture = new RecoveryFixture();
        File.WriteAllText(Path.Combine(fixture.Options.Destinations[0].Path, "existing.clip"), "protected existing media");
        fixture.Seed("existing.mxf", SourceLocation.Watch, JobStage.Waiting);
        using var engine = fixture.CreateEngine(); await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.Done));
        var existing = engine.GetDailyStatistics().Days[0]; Assert.Equal(2, existing.Total); Assert.Equal(0, existing.Copies); Assert.Equal(0, existing.Errors);
        File.WriteAllText(Path.Combine(fixture.Options.Folders.Watch, "existing.mxf"), "duplicate");
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.IsDuplicate && j.Location == SourceLocation.Duplicates));
        Assert.Equal(2, engine.GetDailyStatistics().Days[0].Total);
        fixture.Media.Native = false; File.WriteAllText(Path.Combine(fixture.Options.Folders.Watch, "mismatch.mxf"), "non-native source");
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.OriginalName == "mismatch.mxf" && j.Location == SourceLocation.Failed));
        for (var i = 0; i < 3; i++) await engine.ReconcileAsync(default);
        var today = engine.GetDailyStatistics().Days[0]; Assert.Equal(1, today.Errors); Assert.Equal(3, today.Total);
    }
}
