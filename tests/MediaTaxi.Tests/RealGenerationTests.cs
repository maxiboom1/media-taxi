using System.Security.Cryptography;
using System.Text.Json;
using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;
using MediaTaxi.Engine;
using MediaTaxi.Hosting;
using MediaTaxi.Inventory;
using MediaTaxi.Media;
using MediaTaxi.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Tests;

public sealed class RealGenerationTests
{
    private static TaxiOptions Options(string root, int port)
    {
        string Dir(string name) { var path = Path.Combine(root, name); Directory.CreateDirectory(path); return path; }
        return new() {
            ConfigPath = Path.Combine(root, "isolated.ini"),
            Folders = new() { Watch = Dir("Watch"), Finished = Dir("Done"), Failed = Dir("Failed"), Duplicates = Dir("Duplicates"), Proxy = Dir("Proxy"), State = Dir("state"), Work = Dir("work") },
            Media = new() { FfmpegPath = Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")!, FfprobePath = Environment.GetEnvironmentVariable("MEDIATAXI_FFPROBE")!, Threads = 2, TimeoutSeconds = 120 },
            Web = new() { Listen = "http://127.0.0.1:0" }, Timing = new() { StabilitySeconds = .1, ReconcileSeconds = .1, InventoryPollSeconds = .2, InventoryTimeoutSeconds = 2, ReconnectSeconds = .2 },
            FileLog = new() { Directory = Dir("logs") }, Cache = new() { MaxGiB = 4, MinFreeGiB = 1 },
            Destinations = [new() { Id = "local", Name = "Local simulator", Host = "127.0.0.1", Port = port, Path = Dir("target"), InventoryFolder = "IMPORTS" }]
        };
    }
    private static async Task<(string Stereo, string Silent)> Sources(string root)
    {
        var stereo = Path.Combine(root, "stereo.mxf"); var silent = Path.Combine(root, "silent.mxf"); var runner = new MediaProcessRunner();
        var ffmpeg = Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")!;
        await runner.RunAsync(ffmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=50",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "0.2", "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-threads", "2", "-pix_fmt", "yuv422p10le",
            "-profile:v", "high422", "-x264-params", "avcintra-class=100", "-c:a", "pcm_s24le", "-ac", "2", "-timecode", "00:09:49:02", "-f", "mxf", stereo], 120, default);
        await runner.RunAsync(ffmpeg, ["-nostdin", "-v", "error", "-i", stereo, "-map", "0:v", "-an", "-c:v", "copy", "-t", "0.12", "-f", "mxf", silent], 120, default);
        return (stereo, silent);
    }
    private static async Task Wait(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!condition()) await Task.Delay(100, timeout.Token);
    }
    private static async Task<(FlatClipInfo Info, bool Audio)> Output(string path)
    {
        var info = await FlatClip.ReadInfoAsync(path); using var input = File.OpenRead(path); input.Position = info.AudioOffset;
        var block = new byte[FlatClip.AudioStride]; await input.ReadExactlyAsync(block);
        return (info, block.AsSpan(32, 960 * 4).ContainsAnyExcept((byte)0));
    }
    private static void Evidence(string name, object value)
    {
        var directory = Environment.GetEnvironmentVariable("MEDIATAXI_EVIDENCE"); if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory); File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }

    [RequiresFfmpeg]
    public async Task RealShortcutTextAndZipAreSkippedAndDoNotBlockAValidControlOrReplayOnRestart()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Shortcut acceptance requires Windows.");
        using var temporary = new TemporaryFolder(); var sources = await Sources(temporary.Path);
        var target = Path.Combine(temporary.Path, "target"); Directory.CreateDirectory(target);
        await using var inventory = new SandboxAcceptanceTests.LocalInventory(target, default); var options = Options(temporary.Path, inventory.Port);
        var originalHash = await FileOperations.HashAsync(sources.Stereo, default);
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        object? shortcut = null;
        try {
            dynamic automation = shell; shortcut = automation.CreateShortcut(Path.Combine(options.Folders.Watch, "shortcut.lnk"));
            dynamic link = shortcut; link.TargetPath = sources.Stereo; link.Save();
        }
        finally {
            if (shortcut is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        await File.WriteAllTextAsync(Path.Combine(options.Folders.Watch, "plain.txt"), "This is not media");
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(options.Folders.Watch, "archive.zip"), System.IO.Compression.ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open()); writer.Write("Not media"); }
        File.Copy(sources.Stereo, Path.Combine(options.Folders.Watch, "control.mxf"));
        for (var attempt = 0; attempt < 2; attempt++) {
            await using var app = RuntimeFactory.Create(options, new ActivityFeed()); await app.StartAsync(); var engine = app.Services.GetRequiredService<JobEngine>();
            try {
                await Wait(() => engine.GetJobs("all").Jobs.Count == 4 && engine.GetJobs("all").Jobs.All(j => j.Stage is "Done" or "Failed"));
                var rejected = engine.GetJobs("all").Jobs.Where(j => j.Stage == "Failed").ToArray(); Assert.Equal(3, rejected.Length);
                Assert.All(rejected, j => { Assert.Equal("Skipped", j.ProxyStatus); Assert.All(j.Destinations, d => Assert.Equal("Skipped", d.CopyStatus)); Assert.NotNull(j.DownstreamSkipReason); });
                Assert.Equal("control.clip", Path.GetFileName(Assert.Single(Directory.GetFiles(target, "*.clip"))));
                Assert.Equal("control.mp4", Path.GetFileName(Assert.Single(Directory.GetFiles(options.Folders.Proxy, "*.mp4"))));
                Assert.Equal(1, engine.GetStatistics().Imported); Assert.Equal(1, engine.GetStatistics().ProxyCompletions);
                Evidence("invalid-inputs-" + attempt, new { result = "PASS", jobs = engine.GetJobs("all"), stats = engine.GetStatistics() });
            } finally { await app.StopAsync(); }
        }
        Assert.Equal(originalHash, await FileOperations.HashAsync(sources.Stereo, default));
    }

    [RequiresFfmpeg]
    public async Task ArchiveCheckpointProtectsRealStereoGenerationAndItsUuidAudioAndFinalFrame()
    {
        using var temporary = new TemporaryFolder(); var sources = await Sources(temporary.Path);
        var expectedHash = await FileOperations.HashAsync(sources.Stereo, default); var replacementHash = await FileOperations.HashAsync(sources.Silent, default);
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var root = Path.Combine(temporary.Path, "case-" + repeat); Directory.CreateDirectory(root); var target = Path.Combine(root, "target"); Directory.CreateDirectory(target);
            await using var inventory = new SandboxAcceptanceTests.LocalInventory(target, default); var options = Options(root, inventory.Port);
            using var reached = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var used = 0;
            await using var app = RuntimeFactory.Create(options, new ActivityFeed(), services => services.AddSingleton<JobEngine>(p =>
                new(options, p.GetRequiredService<JobStore>(), p.GetRequiredService<IMediaService>(), p.GetRequiredService<InventoryService>(), p.GetRequiredService<ILogger<JobEngine>>(),
                    checkpointOverride: batch => {
                        foreach (var cp in batch.Where(cp => cp.Payload is not null)) {
                            var job = JsonSerializer.Deserialize<JobRecord>(cp.Payload!, JobStore.JsonOptions)!;
                            if (job.Wrapped && !job.Archived && job.MoveTarget is not null && Interlocked.CompareExchange(ref used, 1, 0) == 0)
                            { reached.Set(); if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Real archive checkpoint gate"); }
                        }
                        p.GetRequiredService<JobStore>().WriteBatch(batch);
                    })));
            try
            {
                await app.StartAsync(); var engine = app.Services.GetRequiredService<JobEngine>(); await Wait(() => engine.IsReady);
                var source = Path.Combine(options.Folders.Watch, "generation.mxf"); File.Copy(sources.Stereo, source);
                Assert.True(await Task.Run(() => reached.Wait(TimeSpan.FromSeconds(30))));
                var oldId = Assert.Single(engine.GetJobs("all").Jobs).Id;
                Assert.Throws<IOException>(() => File.Move(source, Path.Combine(root, "aside.mxf")));
                Assert.Throws<IOException>(() => File.Copy(sources.Silent, source, true));
                release.Set(); await Wait(() => engine.GetJobs("all").Jobs.Any(j => j.Stage == "Done" && j.ProxyStatus == "Ready" && j.Destinations.All(d => d.Availability == "OK")));
                var output = await Output(Path.Combine(target, "generation.clip"));
                Assert.Equal(Guid.Parse(oldId), Guid.Parse(output.Info.Uuid)); Assert.Equal(10, output.Info.FrameCount); Assert.True(output.Audio);
                Assert.Equal(expectedHash, await FileOperations.HashAsync(Path.Combine(options.Folders.Finished, "generation.mxf"), default));
                Assert.Equal(replacementHash, await FileOperations.HashAsync(sources.Silent, default));
                Evidence("archive-protected-" + repeat, new { result = "PASS", mutationBlocked = true, oldId, expectedHash, replacementHash, output.Info, audioNonzero = output.Audio, version = MediaTaxi.AppVersion.Current });
            }
            finally { release.Set(); await app.StopAsync(); }
        }
    }

    [RequiresFfmpeg]
    public async Task ReplacementBeforeLeasePublishesOnlyTheFreshSilentGenerationAndSurvivesRestart()
    {
        using var temporary = new TemporaryFolder(); var sources = await Sources(temporary.Path); var root = Path.Combine(temporary.Path, "case"); Directory.CreateDirectory(root);
        var target = Path.Combine(root, "target"); Directory.CreateDirectory(target);
        await using var inventory = new SandboxAcceptanceTests.LocalInventory(target, default); var options = Options(root, inventory.Port);
        var source = Path.Combine(options.Folders.Watch, "generation.mxf"); File.Copy(sources.Stereo, source); var identity = SourceFileLease.Capture(source);
        var service = new MediaService(options); var inspection = await service.InspectAsync(source, default); var oldId = Guid.NewGuid().ToString("N");
        var old = new JobRecord { Id = oldId, OriginalName = "generation.mxf", ClipName = "generation", SourcePath = source, Location = SourceLocation.Watch,
            Stage = JobStage.Archiving, Mode = "Native", Inspection = inspection, SourceSize = identity.Size, SourceWriteUtc = identity.WriteUtc, SourceCreatedUtc = identity.CreatedUtc,
            SourceGeneration = identity, MediaSourceGeneration = identity, Wrapped = true, ProcessedCheckpoint = true, Destinations = [new() { Id = "local" }] };
        using (var cache = new WorkCache(options)) {
            cache.Prepare(old); old.ArtifactPath = Path.Combine(old.WorkPath!, "delivery.clip");
            using var lease = SourceFileLease.Read(source, identity);
            var wrapped = await service.WrapSourceAsync(source, inspection, old.WorkPath!, old.ArtifactPath, old.Id, null, default);
            old.ExpectedFrameCount = wrapped.FrameCount; old.HeaderSha256 = wrapped.Artifact.HeaderSha256; old.PayloadSha256 = wrapped.Artifact.PayloadSha256;
        }
        using (var store = new JobStore(options.Folders.State)) { Assert.True(store.Claim(old.ArtifactPath!, old.Id, "clip")); store.SaveWithEvent(old, "processed"); }
        var aside = Path.Combine(root, "original-aside.mxf"); File.Move(source, aside); File.Copy(sources.Silent, source);
        var replacementHash = await FileOperations.HashAsync(source, default); string currentId;
        await using (var app = RuntimeFactory.Create(options, new ActivityFeed())) {
            await app.StartAsync(); var engine = app.Services.GetRequiredService<JobEngine>();
            await Wait(() => engine.GetJobs("all").Jobs.Any(j => j.Stage == "Done" && j.ProxyStatus == "Ready"));
            var current = Assert.Single(engine.GetJobs("all").Jobs); currentId = current.Id; Assert.NotEqual(oldId, currentId);
            var output = await Output(Path.Combine(target, "generation.clip"));
            Assert.Equal(Guid.Parse(currentId), Guid.Parse(output.Info.Uuid)); Assert.False(output.Audio); Assert.Equal(6, output.Info.FrameCount);
            Assert.Equal(replacementHash, await FileOperations.HashAsync(Path.Combine(options.Folders.Finished, "generation.mxf"), default));
            Assert.Equal(await FileOperations.HashAsync(sources.Stereo, default), await FileOperations.HashAsync(aside, default));
            Evidence("replacement-before-lease", new { result = "PASS", oldId, currentId, replacementHash, output.Info, audioNonzero = output.Audio, statistics = engine.GetStatistics(), version = MediaTaxi.AppVersion.Current });
            await app.StopAsync();
        }
        var before = await FileOperations.HashAsync(Path.Combine(target, "generation.clip"), default);
        await using (var restarted = RuntimeFactory.Create(options, new ActivityFeed())) {
            await restarted.StartAsync(); var engine = restarted.Services.GetRequiredService<JobEngine>(); await Wait(() => engine.IsReady); await Task.Delay(600);
            Assert.Equal(currentId, Assert.Single(engine.GetJobs("all").Jobs).Id); Assert.Equal(1, engine.GetStatistics().Imported);
            Assert.Equal(before, await FileOperations.HashAsync(Path.Combine(target, "generation.clip"), default)); await restarted.StopAsync();
        }
    }
}
