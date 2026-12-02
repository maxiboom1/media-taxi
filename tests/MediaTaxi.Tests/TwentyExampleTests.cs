using System.Text.Json;
using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Engine;
using MediaTaxi.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace MediaTaxi.Tests;

public sealed class RequiresExamplesAttribute : FactAttribute
{
    public RequiresExamplesAttribute()
    {
        if (!Directory.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_EXAMPLES")) ||
            !Directory.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_EVIDENCE")) ||
            !File.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")) || !File.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_FFPROBE")))
            Skip = "Set isolated example/evidence paths and qualified media tools for the twenty-file acceptance run.";
    }
}

public sealed class TwentyExampleTests
{
    [RequiresExamples]
    public async Task TwentyRealExamplesPreserveSourcesDeliverValidInputsAndRejectEmptyFiles()
    {
        var inputs = Directory.GetFiles(Environment.GetEnvironmentVariable("MEDIATAXI_EXAMPLES")!, "*.mxf").Order().ToArray();
        Assert.Equal(20, inputs.Length);
        var originals = inputs.Select(p => new { Path = p, Size = new FileInfo(p).Length, WriteUtc = File.GetLastWriteTimeUtc(p) }).ToArray();
        var expected = originals.Count(f => f.Size > 0);
        var evidence = Environment.GetEnvironmentVariable("MEDIATAXI_EVIDENCE")!;
        var root = Path.Combine(Path.GetDirectoryName(evidence)!, "twenty-media-" + Guid.NewGuid().ToString("N"));
        string Dir(string name) { var path = Path.Combine(root, name); Directory.CreateDirectory(path); return path; }
        var staging = Dir("staging"); var target = Dir("local-target");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        await using var inventory = new SandboxAcceptanceTests.LocalInventory(target, deadline.Token);
        var options = new TaxiOptions {
            ConfigPath = Path.Combine(root, "isolated.ini"),
            Folders = new() { Watch = Dir("Watch"), Finished = Dir("Watch/Done"), Failed = Dir("Watch/Failed"), Duplicates = Dir("Watch/Duplicates"), Proxy = Dir("Watch/Proxy"), Work = Dir("work"), State = Dir("state") },
            Media = new() { FfmpegPath = Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")!, FfprobePath = Environment.GetEnvironmentVariable("MEDIATAXI_FFPROBE")!, AllowNormalization = true, Threads = 2, TimeoutSeconds = 1200 },
            Web = new() { Listen = "http://127.0.0.1:0" }, Cache = new() { MaxGiB = 32, MinFreeGiB = 32 },
            Timing = new() { StabilitySeconds = 10, ReconcileSeconds = 10, InventoryPollSeconds = .5, InventoryTimeoutSeconds = 2, ReconnectSeconds = .5 },
            FileLog = new() { Directory = Dir("logs") },
            Destinations = [new() { Id = "local", Name = "Local simulator", Host = "127.0.0.1", Port = inventory.Port, Path = target, InventoryFolder = "IMPORTS" }]
        };
        OptionsLoader.Validate(options);
        // Fixture copying is outside arrival timing; all mutable inputs belong to this fresh run.
        foreach (var input in inputs) File.Copy(input, Path.Combine(staging, Path.GetFileName(input)));
        await File.WriteAllTextAsync(Path.Combine(evidence, "twenty-isolation.json"), JsonSerializer.Serialize(new { root, options, originals, inventoryHost = "127.0.0.1", inventoryPort = inventory.Port, layer = "real 1.0.9 codecs / local filesystem target / loopback OGP / no SCM" }), deadline.Token);
        await using var app = RuntimeFactory.Create(options, new ActivityFeed());
        try
        {
            await app.StartAsync(deadline.Token); var engine = app.Services.GetRequiredService<JobEngine>();
            while (!engine.IsReady) await Task.Delay(250, deadline.Token);
            var arrival = DateTimeOffset.UtcNow;
            foreach (var input in inputs) File.Move(Path.Combine(staging, Path.GetFileName(input)), Path.Combine(options.Folders.Watch, Path.GetFileName(input)));
            long peakCache = 0; DateTimeOffset? hiresComplete = null; var nextProgress = DateTimeOffset.MinValue;
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var jobs = engine.GetJobs("all").Jobs; var system = engine.GetSystem(); peakCache = Math.Max(peakCache, system.Cache?.UsageBytes ?? 0);
                var done = jobs.Count(j => j.Stage == "Done" && j.ProxyStatus == "Ready"); var failed = jobs.Count(j => j.Stage == "Failed");
                if (hiresComplete is null && jobs.Count == 20 && jobs.All(j => j.HiresPhase is "Complete" or "Failed")) hiresComplete = DateTimeOffset.UtcNow;
                if (DateTimeOffset.UtcNow >= nextProgress) {
                    await File.WriteAllTextAsync(Path.Combine(evidence, "twenty-progress.json"), JsonSerializer.Serialize(new { observedUtc = DateTimeOffset.UtcNow, root, arrival, total = jobs.Count, done, failed, system.Workers, peakCache, jobs = jobs.Select(j => new { j.OriginalName, j.Stage, j.ProxyStatus, j.Error }) }), deadline.Token);
                    nextProgress = DateTimeOffset.UtcNow.AddSeconds(10);
                }
                if (done == expected && failed == 20 - expected && jobs.All(j => j.Stage is "Done" or "Failed")) break;
                await Task.Delay(500, deadline.Token);
            }
            var result = engine.GetJobs("all"); var stats = engine.GetStatistics();
            Assert.Equal(expected, stats.Processed); Assert.Equal(expected, stats.Imported); Assert.Equal(expected, stats.ProxyCompletions);
            Assert.Equal(expected, Directory.GetFiles(target, "*.clip").Length); Assert.Equal(20 - expected, Directory.GetFiles(options.Folders.Failed, "*.mxf").Length);
            Assert.All(result.Jobs.Where(j => j.Stage == "Failed"), j => { Assert.Equal("Skipped", j.ProxyStatus); Assert.All(j.Destinations, d => Assert.Equal("Skipped", d.CopyStatus)); });
            await File.WriteAllTextAsync(Path.Combine(evidence, "twenty-result.json"), JsonSerializer.Serialize(new { result = "PASS", version = MediaTaxi.AppVersion.Current, root, inputs = originals, expectedValid = expected, expectedRejected = 20 - expected,
                arrival, hiresComplete, completedUtc = DateTimeOffset.UtcNow, peakCache, statistics = stats, jobs = result.Jobs }, new JsonSerializerOptions { WriteIndented = true }), deadline.Token);
        }
        finally { await app.StopAsync(CancellationToken.None); }
        foreach (var original in originals) { Assert.Equal(original.Size, new FileInfo(original.Path).Length); Assert.Equal(original.WriteUtc, File.GetLastWriteTimeUtc(original.Path)); }
    }
}
