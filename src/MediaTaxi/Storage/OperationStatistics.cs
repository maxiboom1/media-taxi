using MediaTaxi.Domain;

namespace MediaTaxi.Storage;

/// <summary>Capture terminal operation transitions, independently of log messages and current inventory.</summary>
public sealed record OperationStatistics(bool Processed, bool Failed, ProxyState Proxy, Dictionary<string, CopyState> Copies)
{
    public static OperationStatistics Capture(JobRecord job) => new(job.ProcessedCheckpoint, job.TerminalFailure,
        job.ProxyStatus, job.Destinations.ToDictionary(d => d.Id, d => d.CopyStatus));

    public IReadOnlyList<StatisticEvent> Changes(JobRecord job, DateTimeOffset at)
    {
        if (job.IsDuplicate || job.Retiring) return [];
        var events = new List<StatisticEvent>();
        void Add(string key, string kind) => events.Add(new("daily:" + key, kind, job.Mode, at));
        if (!Processed && job.ProcessedCheckpoint) Add("processed", "dailyProcessed");
        if (!Failed && job.TerminalFailure) Add("ingest", "dailyError");
        if (Proxy != job.ProxyStatus && job.ProxyStatus is ProxyState.Ready or ProxyState.Failed)
            Add("proxy", job.ProxyStatus == ProxyState.Ready ? "dailyProxy" : "dailyError");
        foreach (var destination in job.Destinations)
            if (Copies.GetValueOrDefault(destination.Id) != destination.CopyStatus && destination.CopyStatus is CopyState.Succeeded or CopyState.Failed)
                Add("copy:" + destination.Id, destination.CopyStatus == CopyState.Succeeded ? "dailyCopy" : "dailyError");
        return events;
    }
}
