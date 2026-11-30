using System.ServiceProcess;
using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;
using MediaTaxi.Management;

namespace MediaTaxi.Desktop;

internal sealed class ServiceClient(string configPath, ActivityFeed feed) : IDisposable
{
    private readonly ManagementJournal journal = new(feed);
    private readonly CancellationTokenSource lifetime = new();
    private Task? polling;
    private ManagementSnapshot? current;
    private string state = "Connecting";
    private string? reportedError;
    public ManagementSnapshot? Snapshot => Volatile.Read(ref current);
    public TaxiOptions? ActiveOptions => Snapshot?.Options;
    public string? ActiveConfigurationHash => Snapshot?.ConfigurationHash;
    public SystemSnapshot? SystemStatus => Snapshot?.System;
    public string State => Volatile.Read(ref state);
    public void Start() => polling ??= Task.Run(PollAsync);
    private async Task PollAsync()
    {
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); deadline.CancelAfter(TimeSpan.FromSeconds(4));
                var next = await ServiceProtocol.QueryAsync(journal.Request, deadline.Token);
                if (!string.Equals(Path.GetFullPath(next.ConfigPath), Path.GetFullPath(configPath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Configuration mismatch. The installed service uses " + next.ConfigPath + ". Open Media Taxi with that INI.");
                journal.Accept(next); Volatile.Write(ref current, next); Volatile.Write(ref state, next.State); reportedError = null;
                if (next.Events.Count == 1000) continue;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException or System.Text.Json.JsonException)
            {
                Volatile.Write(ref current, null);
                var error = ex is InvalidDataException ? ex.Message : "Service unavailable. Install/start the MediaTaxi Windows service. " + ex.Message;
                Volatile.Write(ref state, ex is InvalidDataException ? "Configuration mismatch" : "Service disconnected");
                if (error != reportedError) { feed.Write("Service", error, Microsoft.Extensions.Logging.LogLevel.Warning); reportedError = error; }
            }
            try { await Task.Delay(500, lifetime.Token); } catch (OperationCanceledException) { break; }
        }
    }
    public async Task RestartAsync()
    {
        if (State == "Configuration mismatch") throw new InvalidOperationException("Open the configuration registered with the installed service before restarting.");
        var registered = ServiceRegistration.ConfigurationPath();
        if (registered is null || !string.Equals(registered, Path.GetFullPath(configPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The installed service configuration does not match this window. Reopen Media Taxi using its registered INI before restarting.");
        await Task.Run(() =>
        {
            using var service = new ServiceController(ServiceProtocol.ServiceName);
            System.Diagnostics.Process? process = null;
            try
            {
                // SCM remains authoritative even when the management pipe is unavailable.
                process = ServiceProcess.Find(service);
                if (service.Status != ServiceControllerStatus.Stopped)
                {
                    if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45));
                    if (process is not null && !ServiceProcess.WaitForExit(process.Id,TimeSpan.FromSeconds(10))) throw new IOException("The service process has not exited. Restart blocked to prevent overlapping workers.");
                }
                service.Start(); service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
            finally { process?.Dispose(); }
        });
    }
    public void Dispose()
    {
        lifetime.Cancel();
        // No SCM stop: closing the client never stops ingest.
        _ = polling?.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        if (polling is null) lifetime.Dispose();
    }
}
