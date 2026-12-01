using MediaTaxi.Diagnostics;
using MediaTaxi.Domain;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Tests;

public sealed class ActivityTests
{
    [Fact]
    public void FiveHundredClipDayRetainsBoundedOrderedEventsWithFullDiagnostics()
    {
        var feed = new ActivityFeed(10000, 16 * 1024 * 1024);
        Parallel.For(0, 500, clip => { for (var stage = 0; stage < 24; stage++) feed.Write("Watch", $"clip_{clip}: stage {stage}"); });
        var events = feed.Snapshot(); Assert.Equal(10000, events.Count); Assert.Equal(12000, feed.Revision);
        Assert.Equal(events.Select(e => e.Sequence).Order(), events.Select(e => e.Sequence)); Assert.Equal(2001, events[0].Sequence);
        var small = new ActivityFeed(100, 10000); for (var i = 0; i < 100; i++) small.Write("Error", "failure", LogLevel.Error, new string('x', 3000));
        Assert.InRange(small.Snapshot().Count, 1, 4);
    }
    [Fact]
    public void OperationalEventsUseFilenamesAndKeepCopyCompletionSeparateFromInventory()
    {
        var job = new JobRecord { OriginalName = "BIBI-COVER-VO.MXF", Mode = "Native" };
        var before = JobActivity.Capture(job); var start = DateTimeOffset.UtcNow;
        job.Timings["wrap"] = new(start, null, null, null);
        Assert.Contains(before.Changes(job, new Dictionary<string,string>()), e => e.Component == "Native Wrapper" && e.Filename == job.OriginalName && e.Message.Contains("started"));
        before = JobActivity.Capture(job); job.Wrapped = true; job.Timings["wrap"] = new(start, start.AddSeconds(13.02), 13.02, true);
        Assert.Contains(before.Changes(job, new Dictionary<string,string>()), e => e.Message.Contains("13.02 seconds"));
        job.Destinations.Add(new() { Id = "tria", CopyStatus = CopyState.InProgress }); before = JobActivity.Capture(job);
        job.Destinations[0].CopyStatus = CopyState.Succeeded; job.Timings["delivery:tria"] = new(start, start.AddSeconds(8.06), 8.06, true);
        var copied = Assert.Single(before.Changes(job, new Dictionary<string,string> { ["tria"]="TLV1" }));
        Assert.Equal("TLV1", copied.Component); Assert.Contains("copied", copied.Message); Assert.DoesNotContain("confirmed", copied.Message);
    }
    [Fact]
    public void ErrorsPreserveBoundedDetailsAndTimestampsUseConfiguredZone()
    {
        var feed = new ActivityFeed(); feed.Write("Proxy", "failed", LogLevel.Error, new string('x', 100000));
        var error = Assert.Single(feed.Snapshot()); Assert.InRange(error.Detail!.Length, 1, 65536);
        var sample = new ActivityEvent(new(2026,11,29,17,38,4,TimeSpan.Zero), LogLevel.Information, "Watch", "Detected");
        Assert.StartsWith("29-11-26 19:38:04 ==> [Watch]", sample.Format(TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem")));
    }
    [Fact]
    public void DuplicateAndAlreadyPresentAreExpectedOutcomesWithoutExceptionDetails()
    {
        var job = new JobRecord { OriginalName = "repeat.mxf" };
        var before = JobActivity.Capture(job); job.IsDuplicate = true; job.DuplicateMatches.Add("Done/repeat.mxf");
        var duplicate = Assert.Single(before.Changes(job, new Dictionary<string,string>()));
        Assert.Equal(LogLevel.Warning, duplicate.Severity); Assert.Equal("Duplicate", duplicate.Component); Assert.Null(duplicate.Detail);
        before = JobActivity.Capture(job); job.Location = SourceLocation.Duplicates; job.SourcePath = "Duplicates/repeat (1).mxf";
        Assert.Contains("Duplicates/repeat (1).mxf", Assert.Single(before.Changes(job, new Dictionary<string,string>())).Message);
        job.Destinations.Add(new() { Id = "tria" }); before = JobActivity.Capture(job); job.Destinations[0].CopyStatus = CopyState.Existing;
        var existed = Assert.Single(before.Changes(job, new Dictionary<string,string>()));
        Assert.Equal(LogLevel.Warning, existed.Severity); Assert.Contains("already exists", existed.Message); Assert.Null(existed.Detail);
    }
    [Fact]
    public void NormalRemoteCleanupPendingIsInformationalButActualCleanupProblemsRemainWarnings()
    {
        var job = new JobRecord { OriginalName = "retire.mxf", Stage = JobStage.CleanupPending };
        var before = JobActivity.Capture(job); job.Error = "Destination partial cleanup pending.";
        Assert.Equal(LogLevel.Information, Assert.Single(before.Changes(job, new Dictionary<string,string>())).Severity);
        before = JobActivity.Capture(job); job.Error = "Access denied to cleanup destination";
        Assert.Equal(LogLevel.Warning, Assert.Single(before.Changes(job, new Dictionary<string,string>())).Severity);
    }
}
