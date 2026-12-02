using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;
using MediaTaxi.Engine;
using MediaTaxi.Hosting;
using MediaTaxi.Inventory;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace MediaTaxi.Tests;

public sealed class RequiresSandboxAttribute : FactAttribute
{
    public RequiresSandboxAttribute()
    {
        if (!Directory.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_SANDBOX")) ||
            !File.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")) ||
            !File.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_FFPROBE")))
            Skip = "Set MEDIATAXI_SANDBOX and MEDIATAXI_FFMPEG/FFPROBE for isolated four-file acceptance.";
    }
}

/// <summary>Opt-in real media acceptance. No SCM/GUI management, production paths or real Tria connections.</summary>
public sealed class SandboxAcceptanceTests
{
    [RequiresSandbox]
    public async Task FourRealMxfFilesDuplicateQuarantineAndExplicitReimportStayIsolated()
    {
        var sandbox = Path.GetFullPath(Environment.GetEnvironmentVariable("MEDIATAXI_SANDBOX")!);
        var inputs = Directory.GetFiles(sandbox, "*.mxf", SearchOption.TopDirectoryOnly).Order().Take(4).ToArray();
        Assert.Equal(4, inputs.Length);
        var originals = inputs.Select(p => (Path: p, Length: new FileInfo(p).Length, Write: File.GetLastWriteTimeUtc(p))).ToArray();
        var root = Path.Combine(sandbox, "taxi-acceptance-" + Guid.NewGuid().ToString("N"));
        string Folder(string name) { var path = Path.Combine(root, name); Directory.CreateDirectory(path); return path; }
        var watch = Folder("watch"); var finished = Folder("finished"); var failed = Folder("failed");
        var proxy = Folder("watch/proxy"); var duplicates = Folder("watch/duplicates");
        var target = Folder("local-target");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await using var ogp = new LocalInventory(target, deadline.Token);
        var options = new TaxiOptions
        {
            ConfigPath = Path.Combine(root, "sandbox.ini"),
            Folders = new() { Watch = watch, Finished = finished, Failed = failed, Proxy = proxy, Duplicates = duplicates, State = Folder("state"), Work = Folder("work") },
            Cache = new() { MinFreeGiB = 1, MaxGiB = 32 },
            Timing = new() { StabilitySeconds = .2, ReconcileSeconds = .2, InventoryPollSeconds = .2, InventoryTimeoutSeconds = 2, ReconnectSeconds = .2 },
            Web = new() { Listen = "http://127.0.0.1:0" },
            FileLog = new() { Directory = Folder("logs") },
            Media = new() { FfmpegPath = Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")!, FfprobePath = Environment.GetEnvironmentVariable("MEDIATAXI_FFPROBE")!, Threads = 2 },
            Destinations = [new() { Id = "sandbox", Name = "Local simulator", Host = "127.0.0.1", Port = ogp.Port, Path = target, InventoryFolder = "IMPORTS" }]
        };
        OptionsLoader.Validate(options);
        async Task Drop(string source)
        {
            var staged = Path.Combine(watch, Path.GetFileName(source) + ".partial");
            File.Copy(source, staged, false); File.Move(staged, staged[..^8]); await Task.Yield();
        }
        var app = RuntimeFactory.Create(options, new ActivityFeed());
        try
        {
            await app.StartAsync(deadline.Token);
            var engine = app.Services.GetRequiredService<JobEngine>();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            Assert.NotEqual(80, new Uri(address).Port);
            using var http = new HttpClient { BaseAddress = new Uri(address) };
            foreach (var input in inputs) await Drop(input);
            await Wait(() => engine.GetJobs("all").Jobs.Count(j => j.Stage == "Done" && j.ProxyStatus == "Ready" && j.Destinations.All(d => d.Availability == "OK")) == 4, deadline.Token);
            Assert.Equal(4, engine.GetStatistics().Processed); Assert.Equal(4, engine.GetStatistics().Imported);
            Assert.Equal(4, engine.GetStatistics().ProxyCompletions);
            var protectedOutputs = Directory.GetFiles(target).Select(p => (Path: p, Length: new FileInfo(p).Length, Write: File.GetLastWriteTimeUtc(p))).ToArray();
            for (var n = 1; n <= 2; n++)
            {
                await Drop(inputs[0]);
                await Wait(() => Directory.GetFiles(duplicates).Length == n && Directory.GetFiles(watch).Length == 0, deadline.Token);
            }
            Assert.Equal(4, engine.GetStatistics().Processed); Assert.Equal(4, engine.GetStatistics().Imported);
            Assert.Equal(4, engine.GetStatistics().ProxyCompletions);
            Assert.Contains(Directory.GetFiles(duplicates), p => Path.GetFileName(p).Contains("(1)", StringComparison.Ordinal));
            foreach (var output in protectedOutputs) { Assert.Equal(output.Length, new FileInfo(output.Path).Length); Assert.Equal(output.Write, File.GetLastWriteTimeUtc(output.Path)); }
            var duplicateRows = engine.GetJobs("all").Jobs.Where(j => j.Stage == "Duplicate").ToArray(); Assert.Equal(2, duplicateRows.Length);
            Assert.All(duplicateRows, row => { Assert.Equal("Warnings", row.ActivityCategory); Assert.Empty(row.Destinations); });
            Assert.Equal(6, (await http.GetFromJsonAsync<JobsSnapshot>("/api/jobs?view=all", deadline.Token))!.Jobs.Count);
            // Cut the original out of Finished: this is an explicit fresh ingest,
            // while the local simulated Tria clip must remain unchanged/Existed.
            File.Move(Path.Combine(finished, Path.GetFileName(inputs[0])), Path.Combine(watch, Path.GetFileName(inputs[0])));
            await Wait(() => engine.GetStatistics().Processed == 5 && engine.GetStatistics().ProxyCompletions == 5, deadline.Token);
            Assert.Equal(4, engine.GetStatistics().Imported);
            Assert.Contains(engine.GetJobs("all").Jobs, j => j.OriginalName == Path.GetFileName(inputs[0]) && j.Stage == "Done" && j.Destinations.Any(d => d.CopyStatus == "Existing" && d.Availability == "OK"));
            foreach (var output in protectedOutputs) Assert.Equal(output.Write, File.GetLastWriteTimeUtc(output.Path));
            await File.WriteAllTextAsync(Path.Combine(root, "acceptance.txt"), $"Four native inputs, nested proxy, two quarantined duplicates, explicit reimport/Existed passed. HTTP {address}; OGP 127.0.0.1:{ogp.Port}.\n", deadline.Token);
            await app.StopAsync(CancellationToken.None); await app.DisposeAsync();
            app = RuntimeFactory.Create(options, new ActivityFeed()); await app.StartAsync(deadline.Token);
            var recovered = app.Services.GetRequiredService<JobEngine>();
            await Wait(() => recovered.IsReady, deadline.Token); await Task.Delay(1500, deadline.Token);
            Assert.Equal(5, recovered.GetStatistics().Processed); Assert.Equal(4, recovered.GetStatistics().Imported);
            Assert.Equal(2, recovered.GetJobs("all").Jobs.Count(j => j.Stage == "Duplicate"));
        }
        finally { await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); }
        foreach (var input in originals) { Assert.Equal(input.Length, new FileInfo(input.Path).Length); Assert.Equal(input.Write, File.GetLastWriteTimeUtc(input.Path)); }
    }
    private static async Task Wait(Func<bool> predicate, CancellationToken ct)
    { while (!predicate()) await Task.Delay(200, ct); }

    internal sealed class LocalInventory : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop;
        private readonly Task server;
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public LocalInventory(string target, CancellationToken token)
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(token); listener.Start();
            server = Task.Run(async () =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        using var client = await listener.AcceptTcpClientAsync(stop.Token); using var stream = client.GetStream();
                        var framer = new OgpFramer(); var buffer = new byte[8192];
                        while (await stream.ReadAsync(buffer, stop.Token) is var read && read > 0)
                        foreach (var frame in framer.Push(buffer.AsSpan(0, read)))
                        {
                            _ = OgpProtocol.Decode(frame);
                            var paths = Directory.GetFiles(target, "*.clip").Select(p => new { clip_path = "IMPORTS/" + Path.GetFileNameWithoutExtension(p) }).ToArray();
                            await stream.WriteAsync(OgpProtocol.Encode("device", new { @params = new Dictionary<string, object> { ["_d_explorer.raw_clip_list"] = new { value = paths } } }), stop.Token);
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException) { }
            });
        }
        public async ValueTask DisposeAsync() { await stop.CancelAsync(); listener.Stop(); await server; stop.Dispose(); }
    }
}
