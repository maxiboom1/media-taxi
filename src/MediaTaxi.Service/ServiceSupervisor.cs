using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Hosting;
using MediaTaxi.Management;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Service;

internal sealed record ServiceSettings(string Config, string Name);

internal sealed class ServiceSupervisor(ServiceSettings settings, ILogger<ServiceSupervisor> logger) : BackgroundService
{
    private readonly ActivityFeed feed = new();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = DateTimeOffset.UtcNow; var instance = Guid.NewGuid().ToString("N");
        await using var runtime = new RuntimeController(settings.Config, feed);
        ManagementSnapshot Snapshot(ManagementRequest request)
        {
            runtime.RefreshState();
            var all = feed.Snapshot(); var after = request.Instance == instance ? request.After : 0;
            return new(instance, AppVersion.Current, settings.Config, runtime.State, runtime.Error, runtime.ActiveConfigurationHash,
                runtime.ActiveOptions, runtime.View?.GetSystem(), all.FirstOrDefault()?.Sequence ?? 0, feed.Revision,
                all.Where(e => e.Sequence > after).Take(1000).ToArray(), Environment.ProcessId, (DateTimeOffset.UtcNow - started).TotalSeconds);
        }
        using var managementStop = new CancellationTokenSource();
        var management = ManagementServer.RunAsync(settings.Name, Snapshot, logger, managementStop.Token);
        try
        {
            feed.Write("Service", "Starting as " + System.Security.Principal.WindowsIdentity.GetCurrent().Name + "; configuration: " + settings.Config);
            await runtime.StartAsync();
            while (!stoppingToken.IsCancellationRequested)
            {
                if (management.IsCompleted) await management;
                await Task.Delay(500, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            // Keep management alive until shutdown has flushed the runtime and released its locks.
            try { await runtime.StopAsync(); }
            finally { managementStop.Cancel(); await management; }
        }
    }
}
