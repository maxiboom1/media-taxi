using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;

namespace MediaTaxi.Hosting;

/// <summary>Serialized ownership. Stop/restart never admits overlapping media workers.</summary>
public sealed class RuntimeController(string configPath, ActivityFeed activity, Func<TaxiOptions, ActivityFeed, WebApplication>? create = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private WebApplication? host;
    public TaxiOptions? ActiveOptions { get; private set; }
    public string? ActiveConfigurationHash { get; private set; }
    public IApplicationView? View { get; private set; }
    public string State { get; private set; } = "Stopped";
    public string? Error { get; private set; }
    public void RefreshState()
    {
        if (State == "Running" && host?.Lifetime.ApplicationStopped.IsCancellationRequested == true)
        { State = "Faulted"; Error = "Runtime stopped unexpectedly. Review the activity log and restart after correcting the cause."; activity.Write("System", Error, LogLevel.Error); }
    }
    private async Task SerializeAsync(Func<Task> action)
    { await lifecycle.WaitAsync(); try { await action(); } finally { lifecycle.Release(); } }
    public Task StartAsync() => SerializeAsync(StartCoreAsync);
    public Task StopAsync() => SerializeAsync(StopCoreAsync);
    public Task RestartAsync() => SerializeAsync(async () => { await StopCoreAsync(); await StartCoreAsync(); });
    private async Task StartCoreAsync()
    {
        if (host is not null) return;
        State = "Starting"; Error = null;
        try
        {
            var configText = File.ReadAllText(configPath);
            var options = OptionsLoader.LoadText(configText, configPath);
            host = (create ?? ((o, f) => RuntimeFactory.Create(o, f)))(options, activity);
            var fileLogger = host.Services.GetRequiredService<RollingFileLogger>().CreateLogger("Activity");
            var level = Enum.Parse<LogLevel>(options.LogLevel, true); var zone = TimeZoneInfo.FindSystemTimeZoneById(options.Web.TimeZone);
            activity.SetFileWriter(e => { if (e.Severity >= level && level != LogLevel.None) fileLogger.Log(e.Severity, new EventId(0), e, null, (item, _) => item.Format(zone) + (item.Detail is null ? "" : Environment.NewLine + item.Detail)); });
            StartupSummary.Write(activity, options);
            await host.StartAsync();
            ActiveOptions = options; ActiveConfigurationHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(configText)));
            View = host.Services.GetRequiredService<IApplicationView>(); State = "Running";
            activity.Write("System", "Runtime and dashboard started.");
        }
        catch (Exception ex)
        {
            Error = ex.Message; State = "Faulted"; activity.Write("System", "Startup failed: " + ex.Message, LogLevel.Error, ex.ToString());
            try { await ReleaseHostAsync(); }
            catch (Exception stopError) { State = "Stop failed"; activity.Write("System", "Startup cleanup could not finish: " + stopError.Message, LogLevel.Error); }
        }
    }
    private async Task ReleaseHostAsync()
    {
        if (host is null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await host.StopAsync(timeout.Token);
        if (!host.Services.GetRequiredService<Engine.JobEngine>().WorkersStopped)
            throw new IOException("Media workers have not stopped. Restart was blocked to prevent overlapping work.");
        activity.SetFileWriter(null); await host.DisposeAsync(); host = null; View = null;
    }
    private async Task StopCoreAsync()
    {
        if (host is null) { State = "Stopped"; return; }
        State = "Stopping"; activity.Write("System", "Stopping runtime; cancelling owned media work and flushing state.");
        try { await ReleaseHostAsync(); State = "Stopped"; Error = null; activity.Write("System", "Runtime stopped; state and cache locks released."); }
        catch (Exception ex) { State = "Stop failed"; Error = ex.Message; activity.Write("System", ex.Message, LogLevel.Error, ex.ToString()); throw; }
    }
    public async ValueTask DisposeAsync() => await StopAsync();
}
