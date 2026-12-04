using MediaTaxi.Configuration;
using MediaTaxi.Domain;
using MediaTaxi.Engine;
using MediaTaxi.Media;
using MediaTaxi.Security;

namespace MediaTaxi.Tests;

public sealed class WorkerLoadTests
{
    private static async Task Until(Func<bool> condition)
    { using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8)); while (!condition()) await Task.Delay(20, deadline.Token); }
    [Theory]
    [InlineData(true, "native")]
    [InlineData(false, "normalize")]
    public async Task ProcessingWaitersExcludeActiveSlotsAndDrainOnCancellation(bool native, string worker)
    {
        using var fixture = new RecoveryFixture(); fixture.Options.Media.AllowNormalization = true;
        var media = new BlockingMedia { Native = native, BlockWrap = true }; using var cancellation = new CancellationTokenSource();
        for (var i = 0; i < 4; i++) fixture.Seed($"queued-{i}.mxf", SourceLocation.Watch, JobStage.Waiting);
        using var engine = fixture.CreateEngine(mediaOverride: media);
        try {
            for (var i = 0; i < 100 && engine.GetSystem().WorkerLoad![worker].Waiting != 3; i++) { await engine.ReconcileAsync(cancellation.Token); await Task.Delay(30); }
            var load = engine.GetSystem().WorkerLoad![worker]; Assert.Equal(1, load.Configured); Assert.Equal(1, load.Active); Assert.Equal(3, load.Waiting);
        } finally { cancellation.Cancel(); await Until(() => engine.WorkersStopped); }
        Assert.Equal(0, engine.GetSystem().WorkerLoad![worker].Waiting); Assert.Equal(0, engine.GetSystem().WorkerLoad![worker].Active);
    }
    private sealed class BlockedAccess : IDestinationAccess
    {
        public void Ensure(DestinationOptions destination) { }
        public Task EnsureAsync(DestinationOptions destination, CancellationToken ct = default) => Task.Delay(Timeout.Infinite, ct);
    }
    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 4)]
    public async Task CopyWaitersIncludeBothSemaphoreLayersOnce(int capacity, int waiting)
    {
        using var fixture = new RecoveryFixture(); fixture.Options.Workers.Copy = capacity;
        var second = Path.Combine(fixture.Options.Folders.Watch, "..", "target2"); Directory.CreateDirectory(second);
        fixture.Options.Destinations.Add(new() { Id = "second", Name = "Second", Path = second, Host = "127.0.0.1" }); fixture.RefreshInventory();
        for (var i = 0; i < 3; i++) fixture.Seed($"copy-{i}.mxf", SourceLocation.Watch, JobStage.Waiting);
        using var cancellation = new CancellationTokenSource(); using var engine = fixture.CreateEngine(access: new BlockedAccess());
        try {
            for (var i = 0; i < 100 && engine.GetSystem().WorkerLoad!["copy"].Waiting != waiting; i++) { await engine.ReconcileAsync(cancellation.Token); await Task.Delay(30); }
            var load = engine.GetSystem().WorkerLoad!["copy"]; Assert.Equal(capacity, load.Active); Assert.Equal(waiting, load.Waiting); Assert.Equal(capacity, load.Configured);
        } finally { cancellation.Cancel(); await Until(() => engine.WorkersStopped); }
        Assert.Equal(0, engine.GetSystem().WorkerLoad!["copy"].Waiting); Assert.Equal(0, engine.GetSystem().WorkerLoad!["copy"].Active);
    }
    [Fact]
    public async Task ProxyQueueIncludesPolicyDeferralAndRunningProxyContinuesWhenHiresArrives()
    {
        using var fixture = new RecoveryFixture(); var media = new BlockingMedia { BlockProxy = true };
        for (var i = 0; i < 4; i++) fixture.Seed($"proxy-{i}.mxf", SourceLocation.Watch, JobStage.Waiting);
        using var cancellation = new CancellationTokenSource(); using var engine = fixture.CreateEngine(mediaOverride: media);
        try {
            for (var i = 0; i < 100 && engine.GetSystem().WorkerLoad!["proxy"] is not { Active: 1, Waiting: 3 }; i++) { await engine.ReconcileAsync(cancellation.Token); await Task.Delay(30); }
            Assert.Equal(1, engine.GetSystem().WorkerLoad!["proxy"].Active); Assert.Equal(3, engine.GetSystem().WorkerLoad!["proxy"].Waiting);
            media.BlockWrap = true; File.WriteAllText(Path.Combine(fixture.Options.Folders.Watch, "new-hires.mxf"), "new source");
            for (var i = 0; i < 50 && engine.GetSystem().WorkerLoad!["native"].Active != 1; i++) { await engine.ReconcileAsync(cancellation.Token); await Task.Delay(30); }
            Assert.Equal(1, engine.GetSystem().WorkerLoad!["native"].Active); Assert.Equal(1, engine.GetSystem().WorkerLoad!["proxy"].Active);
            media.ProxyRelease.TrySetResult(); await Until(() => engine.GetSystem().WorkerLoad!["proxy"].Active == 0);
            await engine.ReconcileAsync(cancellation.Token); Assert.Equal(3, engine.GetSystem().WorkerLoad!["proxy"].Waiting); Assert.Equal(0, engine.GetSystem().WorkerLoad!["proxy"].Active);
        } finally { cancellation.Cancel(); await Until(() => engine.WorkersStopped); }
    }
}

internal sealed class BlockingMedia : IMediaService
{
    private readonly RecoveryMedia inner = new();
    public bool Native = true, BlockWrap, BlockProxy, FailProxy;
    public TaskCompletionSource WrapRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ProxyRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<MediaInspection> InspectAsync(string source, CancellationToken ct) => Task.FromResult(new MediaInspection(Native, "test media"));
    public async Task<WrappedSource> WrapSourceAsync(string source, MediaInspection inspection, string work, string output, string id, Action<double>? progress, CancellationToken ct)
    { if (BlockWrap) await WrapRelease.Task.WaitAsync(ct); return await inner.WrapSourceAsync(source, inspection, work, output, id, progress, ct); }
    public async Task<ProxyArtifact> CreateSourceProxyAsync(string source, MediaInspection? inspection, long frames, string output, string id, Action<double>? progress, CancellationToken ct)
    { if (BlockProxy) await ProxyRelease.Task.WaitAsync(ct); if (FailProxy) throw new IOException("Test proxy fault"); return await inner.CreateSourceProxyAsync(source, inspection, frames, output, id, progress, ct); }
    public Task<MediaHealth> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);
    public Task<bool> OwnsProxyAsync(string source, string id, CancellationToken ct) => inner.OwnsProxyAsync(source, id, ct);
}
