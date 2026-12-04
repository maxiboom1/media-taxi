using MediaTaxi.Domain;
using Microsoft.Data.Sqlite;

namespace MediaTaxi.Storage;

public sealed partial class JobStore
{
    public DateTimeOffset TrackingStartedUtc { get; }
    private DateTimeOffset InitializeDailyStatistics(DateTimeOffset now)
    {
        Execute("CREATE TABLE IF NOT EXISTS metadata(key TEXT PRIMARY KEY,value TEXT NOT NULL); INSERT OR IGNORE INTO metadata(key,value) VALUES('daily_statistics_started',$at)", ("$at", now.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        using var command = connection.CreateCommand(); command.CommandText = "SELECT value FROM metadata WHERE key='daily_statistics_started'";
        return DateTimeOffset.FromUnixTimeMilliseconds(long.Parse((string)command.ExecuteScalar()!, System.Globalization.CultureInfo.InvariantCulture));
    }
    private void WriteOperationEvents(JobCheckpoint checkpoint, SqliteTransaction transaction)
    {
        foreach (var item in checkpoint.OperationEvents ?? [])
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "INSERT OR IGNORE INTO statistics(id,at,kind,mode) VALUES($id,$at,$kind,$mode)";
            command.Parameters.AddWithValue("$id", checkpoint.Id + ":operation:" + item.Key);
            command.Parameters.AddWithValue("$at", item.At.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$kind", item.Kind); command.Parameters.AddWithValue("$mode", item.Mode);
            command.ExecuteNonQuery();
        }
    }
    public DailyStatisticsSnapshot DailyStatistics(string timeZone, DateTimeOffset? now = null)
    {
        var current = now ?? DateTimeOffset.UtcNow; var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(current, zone).DateTime);
        lock (gate)
        {
            var days = new List<DailyStatisticsDay>();
            for (var index = 0; index < 7; index++)
            {
                var date = today.AddDays(-index); var start = DayStart(date, zone); var end = DayStart(date.AddDays(1), zone);
                if (TrackingStartedUtc >= end) { days.Add(new(date, "Unavailable", null, null, null, null, null)); continue; }
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT kind,mode,count(*) FROM statistics WHERE at >= $start AND at < $end AND kind LIKE 'daily%' GROUP BY kind,mode";
                command.Parameters.AddWithValue("$start", (start > TrackingStartedUtc ? start : TrackingStartedUtc).ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$end", Math.Min(end.ToUnixTimeMilliseconds(), current.ToUnixTimeMilliseconds() + 1));
                using var reader = command.ExecuteReader(); var counts = new Dictionary<(string, string), int>();
                while (reader.Read()) counts[(reader.GetString(0), reader.GetString(1))] = reader.GetInt32(2);
                int Count(string kind) => counts.Where(c => c.Key.Item1 == kind).Sum(c => c.Value);
                days.Add(new(date, TrackingStartedUtc > start ? "Partial" : "Full", counts.GetValueOrDefault(("dailyProcessed", "Native")),
                    counts.GetValueOrDefault(("dailyProcessed", "Transcoded")), Count("dailyProxy"), Count("dailyCopy"), Count("dailyError")));
            }
            return new(timeZone, TrackingStartedUtc, current, days);
        }
    }
    public void PruneStatistics(DateTimeOffset? now = null, string timeZone = "UTC")
    {
        var current = now ?? DateTimeOffset.UtcNow; var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(current, zone).DateTime);
        var cutoff = DayStart(today.AddDays(-6), zone);
        if (cutoff > current.AddHours(-24)) cutoff = current.AddHours(-24);
        lock (gate) Execute("DELETE FROM statistics WHERE at<$cutoff", ("$cutoff", cutoff.ToUnixTimeMilliseconds()));
    }
    public static DateTimeOffset DayStart(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
