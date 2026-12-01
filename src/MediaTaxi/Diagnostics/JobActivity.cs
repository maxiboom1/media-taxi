using MediaTaxi.Domain;

namespace MediaTaxi.Diagnostics;

public sealed record JobActivity(bool Probed, bool Wrapped, bool Archived, ProxyState Proxy, CacheLifecycle Cache,
    string? Error, string? CacheError, string? Wait, Dictionary<string, DateTimeOffset> Started, Dictionary<string, CopyState> Copies,
    bool Duplicate, SourceLocation Location)
{
    public static JobActivity Capture(JobRecord j) => new(j.Inspection is not null, j.Wrapped, j.Archived, j.ProxyStatus, j.CacheState,
        j.Error, j.CacheError, j.WaitReason, j.Timings.ToDictionary(t => t.Key, t => t.Value.StartedUtc), j.Destinations.ToDictionary(d => d.Id, d => d.CopyStatus), j.IsDuplicate, j.Location);
    public IEnumerable<ActivityEvent> Changes(JobRecord j, IReadOnlyDictionary<string, string> names)
    {
        ActivityEvent Event(string component, string message, LogLevel severity = LogLevel.Information, double? seconds = null, string? detail = null, string? destination = null) =>
            new(DateTimeOffset.UtcNow, severity, component, $"\"{j.OriginalName}\" {message}", j.Id, j.OriginalName, destination, seconds, detail);
        string Duration(string phase) => ActivityFeed.Duration(j.Timings.GetValueOrDefault(phase)?.Seconds);
        if (!Duplicate && j.IsDuplicate) yield return Event("Duplicate", "same clip name already exists in Done/Failed: " + string.Join("; ", j.DuplicateMatches) + ". This arrival will be moved to Duplicates without media processing.", LogLevel.Warning);
        if (Location != SourceLocation.Duplicates && j.Location == SourceLocation.Duplicates)
            yield return Event("Duplicate", "moved to Duplicates: " + j.SourcePath + ". To reprocess, cut the original from Done/Failed back into Watch.", LogLevel.Information);
        foreach (var (phase, timing) in j.Timings)
        {
            if (timing.FinishedUtc is not null || Started.GetValueOrDefault(phase) == timing.StartedUtc) continue;
            if (phase == "probe") yield return Event("Probe", "inspection started.");
            if (phase == "wrap") yield return Event(j.Mode == "Native" ? "Native Wrapper" : "Normalizer", j.Mode == "Native" ? "native rewrap started." : "normalization and wrapping started.");
            if (phase == "archive") yield return Event("Archive", "moving source to Finished.");
            if (phase == "proxy") yield return Event("Proxy", "creation started.");
            if (phase.StartsWith("delivery:", StringComparison.Ordinal)) { var id = phase[9..]; yield return Event(names.GetValueOrDefault(id, id), "copy started.", destination: id); }
        }
        if (!Probed && j.Inspection is not null)
        {
            var plan = j.Inspection.Probe?.Preparation;
            yield return Event("Probe", j.Inspection.Native ? "matches native Tria format." : plan?.CopyVideo == true ? "video copied; audio conversion required." : "requires transcoding.", detail: j.Inspection.Summary);
            if (plan is not null) foreach (var warning in plan.Warnings) yield return Event("Probe", warning, LogLevel.Warning);
        }
        if (!Wrapped && j.Wrapped) yield return Event(j.Mode == "Native" ? "Native Wrapper" : "Normalizer", $"ready in cache. Completed in {Duration("wrap")} seconds.", seconds: j.Timings.GetValueOrDefault("wrap")?.Seconds);
        if (!Archived && j.Archived) yield return Event("Archive", "source moved to Finished.");
        if (Proxy != ProxyState.Ready && j.ProxyStatus == ProxyState.Ready) yield return Event("Proxy", $"ready. Completed in {Duration("proxy")} seconds.", seconds: j.Timings.GetValueOrDefault("proxy")?.Seconds);
        if (Cache != CacheLifecycle.Released && j.CacheState == CacheLifecycle.Released) yield return Event("Cache", "temporary delivery files released.");
        if (j.CacheError is not null && CacheError != j.CacheError) yield return Event("Cache", j.CacheError, LogLevel.Warning);
        if (j.WaitReason is not null && Wait != j.WaitReason) yield return Event("Wait", j.WaitReason, j.WaitCode == SourceWaitCode.SourceBlocked ? LogLevel.Warning : LogLevel.Information);
        if (j.Error is not null && Error != j.Error)
        {
            var cleanup = j.Stage == JobStage.CleanupPending;
            var severity = cleanup ? j.Error == "Destination partial cleanup pending." ? LogLevel.Information : LogLevel.Warning : LogLevel.Error;
            yield return Event(j.Stage.ToString(), j.Error, severity, detail: cleanup ? null : j.Diagnostic?.Detail);
        }
        foreach (var d in j.Destinations)
        {
            if (Copies.GetValueOrDefault(d.Id) == d.CopyStatus) continue;
            var name = names.GetValueOrDefault(d.Id, d.Id);
            if (d.CopyStatus == CopyState.Succeeded) yield return Event(name, $"copied. Completed in {Duration("delivery:" + d.Id)} seconds.", seconds: j.Timings.GetValueOrDefault("delivery:" + d.Id)?.Seconds, destination: d.Id);
            if (d.CopyStatus == CopyState.Existing) yield return Event(name, "already exists; existing destination media was retained. OGP reports availability independently.", LogLevel.Warning, destination: d.Id);
            if (d.CopyStatus == CopyState.Failed) yield return Event(name, "copy failed: " + d.Error, LogLevel.Error, detail: d.ErrorDetail, destination: d.Id);
        }
    }
}
