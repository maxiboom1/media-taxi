using System.Globalization;
using System.Text;
using MediaTaxi.Media;

namespace MediaTaxi.Diagnostics;

public sealed record ActivityEvent(DateTimeOffset Timestamp, LogLevel Severity, string Component, string Message,
    string? JobId = null, string? Filename = null, string? Destination = null, double? Seconds = null, string? Detail = null, long Sequence = 0, bool Diagnostic = false)
{
    public string Format(TimeZoneInfo zone) => $"{TimeZoneInfo.ConvertTime(Timestamp, zone):dd-MM-yy HH:mm:ss} ==> [{Component}] {Message}";
}

/// <summary>Memory-only bounded journal. Producers never call UI code or wait for a subscriber.</summary>
public sealed class ActivityFeed(int maximumEntries = 10000, long maximumBytes = 16 * 1024 * 1024)
{
    private readonly object gate = new();
    private readonly Queue<(ActivityEvent Event, int Bytes)> events = new();
    private long bytes, sequence;
    private Action<ActivityEvent>? fileWriter;
    public void SetFileWriter(Action<ActivityEvent>? writer) => Volatile.Write(ref fileWriter, writer);
    public long Revision { get { lock (gate) return sequence; } }
    public void Publish(ActivityEvent item)
    {
        item = item with { Message = DiagnosticText.Summary(item.Message), Detail = item.Detail is null ? null : DiagnosticText.Tail(item.Detail) };
        var size = 2 * (item.Message.Length + (item.Detail?.Length ?? 0) + item.Component.Length + (item.JobId?.Length ?? 0) + (item.Filename?.Length ?? 0) + (item.Destination?.Length ?? 0)) + 512;
        lock (gate)
        {
            item = item with { Sequence = ++sequence }; events.Enqueue((item, size)); bytes += size;
            while (events.Count > maximumEntries || bytes > maximumBytes && events.Count > 0) bytes -= events.Dequeue().Bytes;
        }
        if (!item.Diagnostic) Volatile.Read(ref fileWriter)?.Invoke(item);
    }
    public void Write(string component, string message, LogLevel severity = LogLevel.Information, string? detail = null) =>
        Publish(new(DateTimeOffset.UtcNow, severity, component, message, Detail: detail));
    public IReadOnlyList<ActivityEvent> Snapshot(long after = 0)
    { lock (gate) return events.Where(e => e.Event.Sequence > after).Select(e => e.Event).ToArray(); }
    public static string Duration(double? seconds) => seconds?.ToString("0.00", CultureInfo.InvariantCulture) ?? "0.00";
}
