using System.Collections.Concurrent;
using MediaTaxi.Configuration;
using MediaTaxi.Domain;
using MediaTaxi.Security;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class DeferredCleanupTests
{
    private sealed class Access : IDestinationAccess
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public string? FailId { get; set; }
        public void Ensure(DestinationOptions destination) { }
        public Task EnsureAsync(DestinationOptions destination, CancellationToken ct = default)
        { Calls.Enqueue("auth:" + destination.Id); return destination.Id == FailId ? Task.FromException(new IOException("Test credentials unavailable")) : Task.CompletedTask; }
    }
    [Fact]
    public async Task FailedAuthenticationPreservesOnlyFailedReceiptAndMakesNoMetadataCall()
    {
        using var fixture = new RecoveryFixture(); var access = new Access { FailId = "blocked" };
        fixture.Options.Destinations.Add(new() { Id = "blocked", Name = "Blocked", Path = Path.Combine(fixture.Options.Destinations[0].Path, "blocked"), Host = "127.0.0.1" });
        fixture.RefreshInventory();
        var job = fixture.Seed("auth-failure.mxf", SourceLocation.Finished, JobStage.Done);
        var first = Path.Combine(fixture.Options.Destinations[0].Path, "auth-failure.clip." + job.Id + ".partial");
        var second = Path.Combine(fixture.Options.Destinations[1].Path, "auth-failure.clip." + job.Id + ".partial");
        job.Destinations[0].TempPath = first; job.Destinations[0].CopyStatus = CopyState.Succeeded;
        job.Destinations.Add(new() { Id = "blocked", TempPath = second, CopyStatus = CopyState.Failed });
        fixture.Store.Save(job); File.Delete(job.SourcePath);
        var metadata = new ConcurrentQueue<string>();
        using var engine = fixture.CreateEngine(access: access, partialCleanup: (path, _, _) => metadata.Enqueue(path));
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Destinations[1].CleanupError is not null));
        var retained = Assert.Single(fixture.Store.Load());
        Assert.Null(retained.Destinations[0].TempPath); Assert.Equal(second, retained.Destinations[1].TempPath);
        Assert.Equal(CopyState.Succeeded, retained.Destinations[0].CopyStatus); Assert.Equal(CopyState.Failed, retained.Destinations[1].CopyStatus);
        Assert.Equal(new[] { first }, metadata.ToArray()); Assert.Contains("Test credentials", retained.Destinations[1].CleanupError);
        Assert.Contains(engine.GetSystem().CleanupPending, message => message.Contains("Test credentials"));
    }
    [Fact]
    public async Task DisabledReceiptMakesNoRemoteCallsAndSurvivesRestartWithoutActiveError()
    {
        using var fixture = new RecoveryFixture(); var access = new Access(); var cleanupCalls = 0;
        var job = fixture.Seed("historical.mxf", SourceLocation.Finished, JobStage.Done);
        var path = @"\\192.0.2.123\share\Video\historical.clip." + job.Id + ".partial";
        job.Destinations = [new() { Id = "disabled", CopyStatus = CopyState.Failed, TempPath = path }];
        job.ProxyPath = Path.Combine(fixture.Options.Folders.Proxy, "historical.mp4");
        Assert.True(fixture.Store.Claim(job.ProxyPath, job.Id, "proxy"));
        fixture.Store.Save(job); File.Delete(job.SourcePath);
        for (var repeat = 0; repeat < 2; repeat++)
        {
            using var engine = fixture.CreateEngine(partialCleanup: (_, _, _) => Interlocked.Increment(ref cleanupCalls), access: access);
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.CleanupDeferred));
            var retained = Assert.Single(fixture.Store.Load());
            Assert.Equal(path, retained.Destinations[0].TempPath); Assert.True(retained.LocalCleanupCompleted);
            Assert.Equal(CopyState.Failed, retained.Destinations[0].CopyStatus);
            Assert.Empty(engine.GetSystem().CleanupPending); Assert.Single(engine.GetSystem().CleanupDeferred!);
            Assert.Empty(engine.GetSystem().CleanupDeferredVisible!);
            Assert.Empty(engine.GetJobs("all").Jobs); Assert.Null(fixture.Store.Owner(job.ProxyPath));
        }
        Assert.Equal(0, cleanupCalls); Assert.Empty(access.Calls); Assert.Equal(0, fixture.Media.PrepareCalls);
    }
    [Fact]
    public async Task EnabledReceiptAuthenticatesFirstAndAcknowledgesOnlyItsOwnPath()
    {
        using var fixture = new RecoveryFixture(); var access = new Access();
        var job = fixture.Seed("mixed.mxf", SourceLocation.Finished, JobStage.Done);
        var path = Path.Combine(fixture.Options.Destinations[0].Path, "mixed.clip." + job.Id + ".partial");
        File.WriteAllText(path, "owned scratch"); job.Destinations[0].TempPath = path;
        var dormant = @"\\192.0.2.123\share\mixed.clip." + job.Id + ".partial";
        job.Destinations.Add(new() { Id = "disabled", TempPath = dormant, CopyStatus = CopyState.Failed });
        fixture.Store.Save(job); File.Delete(job.SourcePath);
        void Cleanup(string target, string name, string id)
        {
            Assert.Equal("auth:tria", access.Calls.Last()); access.Calls.Enqueue("metadata:tria");
            DestinationPartialCleanup.Remove(target, name, id);
        }
        using var engine = fixture.CreateEngine(partialCleanup: Cleanup, access: access);
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.CleanupDeferred));
        var retained = Assert.Single(fixture.Store.Load());
        Assert.Null(retained.Destinations[0].TempPath); Assert.Equal(dormant, retained.Destinations[1].TempPath);
        Assert.Equal(new[] { "auth:tria", "metadata:tria" }, access.Calls.ToArray());
        Assert.False(File.Exists(path)); Assert.Empty(engine.GetSystem().CleanupPending);
    }
    [Fact]
    public async Task ReenableResumesOnlyMatchingPartialHousekeepingWithoutDeliveryReplay()
    {
        using var fixture = new RecoveryFixture(); var access = new Access(); var cleanupCalls = 0;
        var job = fixture.Seed("old.mxf", SourceLocation.Finished, JobStage.Done);
        job.Destinations = [new() { Id = "disabled", CopyStatus = CopyState.Failed, TempPath = @"\\192.0.2.123\share\old.clip." + job.Id + ".partial" }];
        fixture.Store.Save(job); File.Delete(job.SourcePath);
        using (var engine = fixture.CreateEngine(access: access))
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.CleanupDeferred));
        fixture.Options.Destinations.Add(new() { Id = "disabled", Name = "Old target", Path = @"\\192.0.2.123\share\new-folder", Host = "127.0.0.1" });
        fixture.RefreshInventory();
        using var restarted = fixture.CreateEngine(folderProbe: (id, path, write) => new(id, path, true, true, null, null),
            partialCleanup: (_, _, _) => Interlocked.Increment(ref cleanupCalls), access: access);
        await fixture.PumpUntilAsync(restarted, () => fixture.Store.Load().Count == 0);
        Assert.Equal(1, cleanupCalls); Assert.Equal(new[] { "auth:disabled" }, access.Calls.ToArray()); Assert.Equal(0, fixture.Media.PrepareCalls);
    }
    [Fact]
    public void ChangedServerDefersWithoutAuthenticatingHistoricalEndpoint()
    {
        var receipt = new DestinationRecord { Id = "tria", TempPath = @"\\old-server\share\clip.clip.uuid.partial" };
        var configured = new[] { new DestinationOptions { Id = "tria", Path = @"\\new-server\share\Video" } };
        Assert.Contains("Historical", DestinationCleanupPolicy.DeferredReason(receipt, configured));
        configured[0].Path = @"\\old-server\share\new-folder";
        Assert.Null(DestinationCleanupPolicy.DeferredReason(receipt, configured));
    }
}
