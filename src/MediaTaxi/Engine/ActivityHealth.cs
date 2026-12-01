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
        static bool Pending(string? value) => value is "Health check pending." or "Access checks pending." or "Checks pending." or "folder/tool checks pending";
        var pause = checkpoints.Error ?? scanError ?? mediaHealth.Error ?? "folder/tool checks pending";
        Report("System", IsReady ? "Processing available." : "Processing paused: " + pause, !IsReady && !Pending(pause));
        foreach (var folder in folders) Report("Folder " + folder.Id, folder.Error ?? (folder.Readable && folder.Writable ? "Accessible." : "Access checks pending."), folder.Error is not null && !Pending(folder.Error));
        Report("FFmpeg", mediaHealth.Ready ? $"{mediaHealth.FfmpegVersion}; {mediaHealth.FfprobeVersion}; capabilities: {string.Join(", ", mediaHealth.Capabilities)}" : mediaHealth.Error ?? "Checks pending.", !mediaHealth.Ready && !Pending(mediaHealth.Error));
        if (fileLog?.Health is { } log) Report("Logging", log.Error ?? $"Dropped messages: {log.DroppedMessages}", log.Error is not null || log.DroppedMessages > 0);
    }
}
