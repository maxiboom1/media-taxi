namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private readonly Dictionary<string, string> activityHealth = new();
    private void ReportHealthChanges()
    {
        if (activity is null) return;
        void Report(string name, string value, bool error)
        {
            if (activityHealth.GetValueOrDefault(name) == value) return;
            activityHealth[name] = value;
            activity.Write(name, value, error ? LogLevel.Warning : LogLevel.Information);
        }
        Report("System", IsReady ? "Processing available." : "Processing paused: " + (checkpoints.Error ?? scanError ?? mediaHealth.Error ?? "folder/tool checks pending"), !IsReady);
        foreach (var folder in folders) Report("Folder " + folder.Id, folder.Error ?? (folder.Readable && folder.Writable ? "Accessible." : "Access checks pending."), folder.Error is not null);
        Report("FFmpeg", mediaHealth.Ready ? $"{mediaHealth.FfmpegVersion}; {mediaHealth.FfprobeVersion}; capabilities: {string.Join(", ", mediaHealth.Capabilities)}" : mediaHealth.Error ?? "Checks pending.", !mediaHealth.Ready);
        if (fileLog?.Health is { } log) Report("Logging", log.Error ?? $"Dropped messages: {log.DroppedMessages}", log.Error is not null || log.DroppedMessages > 0);
    }
}
