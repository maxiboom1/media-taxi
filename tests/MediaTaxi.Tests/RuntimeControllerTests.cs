using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Hosting;
using MediaTaxi.Domain;
using MediaTaxi.Media;
using MediaTaxi.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MediaTaxi.Tests;

public sealed class RuntimeControllerTests
{
    [Fact]
    public async Task SaveDoesNotApplyUntilRestartAndEveryStopReleasesLocks()
    {
        using var fixture = new DesktopConfigFixture(); var feed = new ActivityFeed();
        await using var runtime = new RuntimeController(fixture.Path, feed);
        await runtime.StartAsync(); Assert.Equal("Running", runtime.State); Assert.NotNull(runtime.View);
        var oldWorkers = runtime.ActiveOptions!.Workers.Native;
        var oldHash = runtime.ActiveConfigurationHash;
        var draft = new IniDocument(fixture.Path); draft.Set("workers:native", "3"); draft.Save();
        Assert.Equal(oldWorkers, runtime.ActiveOptions.Workers.Native);
        Assert.Equal(oldHash, runtime.ActiveConfigurationHash);
        await runtime.RestartAsync(); Assert.Equal("Running", runtime.State); Assert.Equal(3, runtime.ActiveOptions!.Workers.Native);
        Assert.NotEqual(oldHash, runtime.ActiveConfigurationHash);
        await runtime.StopAsync(); Assert.Equal("Stopped", runtime.State); Assert.Null(runtime.View);
        using var stateLock = new FileStream(System.IO.Path.Combine(fixture.Root,"state/instance.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var cacheLock = new FileStream(System.IO.Path.Combine(fixture.Root,"work/cache.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.Contains(feed.Snapshot(), e => e.Component == "Workers" && e.Message.Contains("Native/probe 3"));
    }
    [Fact]
    public async Task BadConfigurationLeavesControllerAvailableForCorrection()
    {
        using var fixture = new DesktopConfigFixture(); var original = File.ReadAllText(fixture.Path);
        File.WriteAllText(fixture.Path, "[folders]\nwatch=bad\n"); var feed = new ActivityFeed();
        await using var runtime = new RuntimeController(fixture.Path, feed);
        await runtime.StartAsync(); Assert.Equal("Faulted", runtime.State); Assert.Null(runtime.View);
        Assert.Contains(feed.Snapshot(), e => e.Severity == Microsoft.Extensions.Logging.LogLevel.Error);
        File.WriteAllText(fixture.Path, original); await runtime.RestartAsync(); Assert.Equal("Running", runtime.State);
    }
    [Theory]
    [InlineData("wrap")]
    [InlineData("proxy")]
    public async Task RestartCancelsAnActiveStageBeforeAdmittingItsReplacement(string phase)
    {
        using var fixture = new DesktopConfigFixture(); var media = new BlockingMedia(phase); var feed = new ActivityFeed();
        await using var runtime = new RuntimeController(fixture.Path, feed, (o, f) => RuntimeFactory.Create(o, f, services => services.AddSingleton<IMediaService>(media)));
        await File.WriteAllTextAsync(System.IO.Path.Combine(fixture.Root, "watch/active.mxf"), "input");
        await runtime.StartAsync(); await media.Started.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await runtime.RestartAsync(); Assert.True(media.Cancelled); Assert.False(media.Overlapped); Assert.Equal("Running", runtime.State);
        await runtime.StopAsync(); Assert.False(media.Overlapped);
        Assert.Contains(feed.Snapshot(), e => e.Filename == "active.mxf" && e.Message.Contains("started"));
    }
    [Theory]
    [InlineData(CopyState.Succeeded)]
    [InlineData(CopyState.Failed)]
    public async Task RestartAndAddingADestinationNeverResendsCompletedInitialAttempts(CopyState outcome)
    {
        using var fixture = new DesktopConfigFixture(); var path = System.IO.Path.Combine(fixture.Root,"finished/done.mxf");
        await File.WriteAllTextAsync(path,"archived source"); var info = new FileInfo(path);
        var job = new JobRecord { OriginalName="done.mxf",ClipName="done",SourcePath=info.FullName,SourceSize=info.Length,SourceWriteUtc=info.LastWriteTimeUtc,SourceCreatedUtc=info.CreationTimeUtc,
            Location=SourceLocation.Finished,Stage=JobStage.Done,Wrapped=true,Archived=true,DeliveryCompleted=true,CacheState=CacheLifecycle.Released,ProxyStatus=ProxyState.Ready,Destinations=[new(){Id="test",CopyStatus=outcome}] };
        using (var store = new JobStore(System.IO.Path.Combine(fixture.Root,"state"))) store.Save(job);
        var media = new BlockingMedia("none");
        await using var runtime = new RuntimeController(fixture.Path,new(),(o,f)=>RuntimeFactory.Create(o,f,services=>services.AddSingleton<IMediaService>(media)));
        await runtime.StartAsync();
        var draft=new IniDocument(fixture.Path); foreach(var field in SettingsCatalog.Destination("new"))draft.Set(field.FullKey,field.Default);
        var newTarget=System.IO.Path.Combine(fixture.Root,"new-target");Directory.CreateDirectory(newTarget);
        draft.Set("destinations:new:path",newTarget);draft.Set("destinations:new:host","127.0.0.1");draft.Set("destinations:new:port","1");draft.Save();
        await runtime.RestartAsync(); await Task.Delay(300); await runtime.StopAsync();
        Assert.Equal(0,media.WrapCalls);Assert.Empty(Directory.GetFiles(newTarget));
        using var restored=new JobStore(System.IO.Path.Combine(fixture.Root,"state"));var saved=Assert.Single(restored.Load());
        Assert.True(saved.DeliveryCompleted);Assert.Equal(outcome,saved.Destinations.Single(d=>d.Id=="test").CopyStatus);
    }
    [Fact]
    public async Task ConcurrentRestartRequestsAreSerializedAndOperationalEventsReachRotatingFiles()
    {
        using var fixture=new DesktopConfigFixture();var draft=new IniDocument(fixture.Path);draft.Set("logging:file_enabled","true");draft.Set("logging:directory","logs");draft.Set("logging:level","Information");draft.Save();
        await using var runtime=new RuntimeController(fixture.Path,new());await runtime.StartAsync();
        await Task.WhenAll(runtime.RestartAsync(),runtime.RestartAsync());Assert.Equal("Running",runtime.State);await runtime.StopAsync();
        var logs=await File.ReadAllTextAsync(System.IO.Path.Combine(fixture.Root,"logs/media-taxi.log"));Assert.Contains("==> [Workers]",logs);Assert.Contains("Native target",logs);
    }
    private sealed class BlockingMedia(string phase) : IMediaService
    {
        public TaskCompletionSource Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled,Overlapped;public int WrapCalls;private int active,blocked;
        private async Task Block(string stage,CancellationToken ct)
        {
            if(phase!=stage||Interlocked.Exchange(ref blocked,1)!=0)return;
            if(Interlocked.Increment(ref active)>1)Overlapped=true;Started.TrySetResult();
            try{await Task.Delay(Timeout.Infinite,ct);}catch(OperationCanceledException){Cancelled=true;throw;}finally{Interlocked.Decrement(ref active);}
        }
        public Task<MediaInspection> InspectAsync(string source,CancellationToken ct)=>Task.FromResult(new MediaInspection(true,"native fixture"));
        public Task<MediaHealth> CheckHealthAsync(CancellationToken ct)=>Task.FromResult(new MediaHealth(true,"test ffmpeg","test ffprobe",["libx264","handle"],null));
        public async Task<WrappedSource> WrapSourceAsync(string source,MediaInspection inspection,string work,string output,string id,Action<double>? progress,CancellationToken ct)
        {
            if(Volatile.Read(ref active)>0)Overlapped=true;Interlocked.Increment(ref WrapCalls);await Block("wrap",ct);
            var bytes=new byte[32768];System.Text.Encoding.UTF8.GetBytes($"<AbekasClipMeta1><UUID>{Guid.Parse(id):D}</UUID></AbekasClipMeta1>").CopyTo(bytes,0);
            await File.WriteAllBytesAsync(output,bytes,ct);return new(new(output,await FileOperations.HashAsync(output,ct),id),1);
        }
        public async Task<ProxyArtifact> CreateSourceProxyAsync(string source,MediaInspection? inspection,long frames,string output,string id,Action<double>? progress,CancellationToken ct)
        {if(Volatile.Read(ref active)>0)Overlapped=true;await Block("proxy",ct);await File.WriteAllTextAsync(output,"proxy:"+id,ct);return new(output,await FileOperations.HashAsync(output,ct));}
        public Task<bool> OwnsProxyAsync(string proxy,string id,CancellationToken ct)=>Task.FromResult(false);
    }
}
