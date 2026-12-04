using MediaTaxi.Domain;
using MediaTaxi.Storage;
using Microsoft.Data.Sqlite;

namespace MediaTaxi.Tests;

public sealed class DailyStatisticsTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private static void Event(JobStore store, JobRecord job, string key, string kind, DateTimeOffset at) =>
        store.WriteBatch([JobCheckpoint.Save(job, operationEvents: [new(key, kind, job.Mode, at)])]);
    [Fact]
    public void CoverageIsDurableAndEventsAreIndependentOfLegacyCountersAndJobRetirement()
    {
        using var temp = new TemporaryFolder(); var start = DateTimeOffset.Parse("2026-12-04T10:00:00Z");
        var job = new JobRecord { Mode = "Native" };
        using (var store = new JobStore(temp.Path, new Clock(start)))
        {
            store.SaveWithEvent(job, "processed", start.AddHours(-1)); // Existing 24h footer remains truthful.
            Event(store, job, "processed", "dailyProcessed", start.AddMinutes(1));
            Event(store, job, "proxy", "dailyProxy", start.AddMinutes(2));
            Event(store, job, "copy:A", "dailyCopy", start.AddMinutes(3)); Event(store, job, "copy:B", "dailyCopy", start.AddMinutes(4));
            Event(store, job, "copy:A", "dailyCopy", start.AddDays(1)); // Replay cannot change its date.
            var snapshot = store.DailyStatistics("UTC", start.AddHours(1));
            Assert.Equal("Partial", snapshot.Days[0].Coverage); Assert.Equal(4, snapshot.Days[0].Total);
            Assert.Equal(2, snapshot.Days[0].Copies); Assert.All(snapshot.Days.Skip(1), d => { Assert.Null(d.Total); Assert.Equal("Unavailable", d.Coverage); });
            Assert.Equal(1, store.Statistics(start.AddHours(1)).Processed); store.Delete(job.Id);
        }
        using var restarted = new JobStore(temp.Path, new Clock(start.AddDays(1)));
        Assert.Equal(start, restarted.TrackingStartedUtc); Assert.Empty(restarted.Load());
        var next = restarted.DailyStatistics("UTC", start.AddDays(1).AddHours(1));
        Assert.Equal(0, next.Days[0].Total); Assert.Equal(4, next.Days[1].Total); Assert.Equal(7, next.Days.Count);
    }
    [Fact]
    public void RetentionKeepsSevenCalendarDaysAndRollingStatisticsStillUses24Hours()
    {
        using var temp = new TemporaryFolder(); var now = DateTimeOffset.Parse("2026-12-08T12:00:00Z");
        using var store = new JobStore(temp.Path, new Clock(now.AddDays(-10))); var job = new JobRecord { Mode = "Transcoded" };
        Event(store, job, "expired", "dailyProcessed", now.AddDays(-7));
        Event(store, job, "first", "dailyProcessed", DateTimeOffset.Parse("2026-12-02T00:00:00Z"));
        Event(store, job, "today", "dailyError", now);
        store.SaveWithEvent(job, "imported", now.AddHours(-25)); store.PruneStatistics(now, "UTC");
        var daily = store.DailyStatistics("UTC", now);
        Assert.Equal(new DateOnly(2026, 12, 2), daily.Days[6].Date); Assert.Equal(1, daily.Days[6].Transcoded);
        Assert.Equal(1, daily.Days[0].Errors); Assert.Equal(0, store.Statistics(now).Imported);
        using var connection = new SqliteConnection($"Data Source={Path.Combine(temp.Path, "media-taxi.db")};Pooling=False"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT count(*) FROM statistics WHERE id LIKE '%expired'";
        Assert.Equal(0L, command.ExecuteScalar());
    }
    [Theory]
    [InlineData("2026-03-08", 23)]
    [InlineData("2026-11-01", 25)]
    public void CalendarBoundariesRespectDstAndDoNotDoubleCountMidnight(string date, int hours)
    {
        var day = DateOnly.Parse(date); var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var start = JobStore.DayStart(day, zone); var end = JobStore.DayStart(day.AddDays(1), zone);
        Assert.Equal(hours, (end - start).TotalHours);
        using var temp = new TemporaryFolder(); using var store = new JobStore(temp.Path, new Clock(start.AddDays(-2)));
        var job = new JobRecord { Mode = "Native" };
        Event(store, job, "start", "dailyProxy", start); Event(store, job, "end", "dailyProxy", end);
        var result = store.DailyStatistics(zone.Id, end.AddMinutes(1));
        Assert.Equal(1, result.Days[0].Proxies); Assert.Equal(1, result.Days[1].Proxies);
    }
    [Fact]
    public void JerusalemDateGroupingUsesConfiguredZoneInsteadOfUtcDate()
    {
        using var temp = new TemporaryFolder(); var now = DateTimeOffset.Parse("2026-12-04T22:05:00Z");
        using var store = new JobStore(temp.Path, new Clock(now.AddDays(-2))); var job = new JobRecord();
        Event(store, job, "before", "dailyCopy", now.AddMinutes(-6)); Event(store, job, "after", "dailyCopy", now);
        var result = store.DailyStatistics("Asia/Jerusalem", now);
        Assert.Equal(new DateOnly(2026, 12, 5), result.Days[0].Date); Assert.Equal(1, result.Days[0].Copies); Assert.Equal(1, result.Days[1].Copies);
    }
    [Fact]
    public void DailyEventFailureRollsBackTheWholeCheckpointAndEarlierEvents()
    {
        using var temp = new TemporaryFolder(); using var store = new JobStore(temp.Path); var job = new JobRecord { Stage = JobStage.Wrapping };
        store.Save(job);
        using var connection = new SqliteConnection($"Data Source={Path.Combine(temp.Path, "media-taxi.db")};Pooling=False"); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "CREATE TRIGGER reject_copy BEFORE INSERT ON statistics WHEN NEW.kind='dailyCopy' BEGIN SELECT RAISE(ABORT,'test copy event fault'); END;"; command.ExecuteNonQuery();
        job.Stage = JobStage.Done; var at = DateTimeOffset.UtcNow;
        Assert.Throws<SqliteException>(() => store.WriteBatch([JobCheckpoint.Save(job, operationEvents: [new("native", "dailyProcessed", "Native", at), new("copy", "dailyCopy", "Native", at)])]));
        Assert.Equal(JobStage.Wrapping, Assert.Single(store.Load()).Stage); Assert.Equal(0, store.DailyStatistics("UTC").Days[0].Total);
    }
}
