using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class FolderRecoveryTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(double seconds) => now = now.AddSeconds(seconds);
    }
    [Fact]
    public async Task FailedWriteProbeRecoversAfterTwoSecondsWithoutRepeatingHealthyChecks()
    {
        using var fixture = new RecoveryFixture(); var clock = new Clock(); var online = false; var calls = new Dictionary<string,int>(); var sync = new object();
        FolderHealth Probe(string id, string path, bool write)
        {
            lock (sync) calls[id] = calls.GetValueOrDefault(id) + 1;
            var available = id != "Proxy" || online;
            return new(id, path, available, available, 100, available ? null : "Offline");
        }
        using var engine = fixture.CreateEngine(folderProbe: Probe, clock: clock);
        await fixture.PumpUntilAsync(engine, () => engine.GetSystem().Folders.Any(f => f.Id == "Proxy" && f.Error == "Offline"));
        online = true; clock.Advance(1); await engine.ReconcileAsync(default);
        Assert.False(engine.IsReady); lock(sync) Assert.Equal(1,calls["Proxy"]);
        clock.Advance(1.1); await fixture.PumpUntilAsync(engine, () => engine.IsReady);
        lock(sync) { Assert.Equal(2,calls["Proxy"]); Assert.Equal(1,calls["Watch"]); Assert.Equal(1,calls["Work"]); }
    }
    [Fact]
    public async Task ReadFailureInvalidatesCachedWriteSuccessAndCannotRetireJobs()
    {
        using var fixture = new RecoveryFixture(); var clock = new Clock(); var offline = false; var writable = true;
        var job = fixture.Seed("retained.mxf", SourceLocation.Finished, JobStage.Existing);
        FolderScan Scan() => offline ? new(false, [], [new("Watch",fixture.Options.Folders.Watch,true,false,null,null),new("Finished",fixture.Options.Folders.Finished,false,false,null,"Disconnected"),new("Failed",fixture.Options.Folders.Failed,true,false,null,null)]) : new FolderScanner(fixture.Options).Scan();
        FolderHealth Probe(string id,string path,bool write) => new(id,path,true,id != "Finished" || writable,100,id == "Finished" && !writable ? "Write denied" : null);
        using var engine = fixture.CreateEngine(scan:Scan,folderProbe:Probe,clock:clock);
        await fixture.PumpUntilAsync(engine,()=>engine.IsReady);
        offline = true; writable = false; await engine.ReconcileAsync(default); Assert.False(engine.IsReady);
        offline = false; await engine.ReconcileAsync(default); await Task.Delay(30); await engine.ReconcileAsync(default);
        Assert.False(engine.IsReady); Assert.Contains(fixture.Store.Load(),j=>j.Id==job.Id);
        writable = true; clock.Advance(2.1); await fixture.PumpUntilAsync(engine,()=>engine.IsReady);
    }
    [Fact]
    public async Task MissingStartupFolderGetsWatcherAfterItAppears()
    {
        using var temporary = new TemporaryFolder(); var root = Path.Combine(temporary.Path,"later"); var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watchers = new FolderWatchers([root],()=>changed.TrySetResult(),_=>{},_=>{});
        watchers.Refresh(); Assert.Equal(0,watchers.Count);
        Directory.CreateDirectory(root); watchers.Refresh(); Assert.Equal(1,watchers.Count);
        File.WriteAllText(Path.Combine(root,"arrival.mxf"),"media");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(3)); watchers.Refresh(); Assert.Equal(1,watchers.Count);
    }
    [Fact]
    public async Task RealBackgroundLoopRecoversLocalFolderWithinFiveSecondsWithoutNormalTenSecondWait()
    {
        using var fixture = new RecoveryFixture(); fixture.Options.Timing.ReconcileSeconds = 10;
        using var engine = fixture.CreateEngine(); await engine.StartAsync(default);
        async Task Wait(Func<bool> condition)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (!condition()) await Task.Delay(25,deadline.Token);
        }
        var folder = fixture.Options.Folders.Finished;
        try
        {
            await Wait(()=>engine.IsReady);
            Directory.Move(folder,folder+"-offline");
            // Model the scan triggered by a storage notification. Subsequent recovery is the real background loop.
            await engine.ReconcileAsync(default); Assert.False(engine.IsReady);
            Directory.Move(folder+"-offline",folder);
            var elapsed = System.Diagnostics.Stopwatch.StartNew(); await Wait(()=>engine.IsReady);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5),"Recovery took "+elapsed.Elapsed);
        }
        finally { if(Directory.Exists(folder+"-offline")) Directory.Move(folder+"-offline",folder); await engine.StopAsync(default); }
    }
}
