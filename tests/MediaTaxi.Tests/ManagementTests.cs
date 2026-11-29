using MediaTaxi.Diagnostics;
using MediaTaxi.Management;

namespace MediaTaxi.Tests;

public sealed class ManagementTests
{
    private static ManagementSnapshot Snapshot(string instance, long first, params long[] sequences) =>
        new(instance, "1.0.0", "C:/MediaTaxi/media-taxi.ini", "Running", null, "hash", null, null, first,
            sequences.LastOrDefault(), sequences.Select(n => new ActivityEvent(DateTimeOffset.UtcNow, Microsoft.Extensions.Logging.LogLevel.Information, "Watch", "Event " + n, Sequence: n)).ToArray(), 123, 60);
    [Fact]
    public async Task ProtocolRoundTripsSnapshotsAndRejectsOversizeOrIncompleteFrames()
    {
        using var stream = new MemoryStream(); var original = Snapshot("a", 1, 1, 2);
        await ServiceProtocol.WriteAsync(stream, original, default); stream.Position = 0;
        var received = await ServiceProtocol.ReadAsync<ManagementSnapshot>(stream, default);
        Assert.Equal(original.ConfigPath, received.ConfigPath); Assert.Equal(2, received.Events.Count);
        using var malicious = new MemoryStream(BitConverter.GetBytes(ServiceProtocol.MaximumMessageBytes + 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => ServiceProtocol.ReadAsync<ManagementRequest>(malicious, default));
        using var shortFrame = new MemoryStream(new byte[] { 10, 0, 0, 0, 1 });
        await Assert.ThrowsAsync<EndOfStreamException>(() => ServiceProtocol.ReadAsync<ManagementRequest>(shortFrame, default));
    }
    [Fact]
    public void ReconnectDoesNotDuplicateEventsAndRestartResetsOnlyServiceCursor()
    {
        var feed = new ActivityFeed(); var journal = new ManagementJournal(feed);
        journal.Accept(Snapshot("first", 1, 1, 2)); journal.Accept(Snapshot("first", 1, 1, 2, 3));
        Assert.Equal(3, feed.Snapshot().Count); Assert.Equal(3, journal.After);
        journal.Accept(Snapshot("second", 1, 1));
        Assert.Equal(1, journal.After); Assert.Equal("second", journal.Instance);
        Assert.Equal(5, feed.Snapshot().Count); Assert.Equal(5, feed.Revision);
    }
    [Fact]
    public void BoundedJournalGapIsReportedOnceAndDoesNotSkipUndeliveredPages()
    {
        var feed = new ActivityFeed(); var journal = new ManagementJournal(feed);
        journal.Accept(Snapshot("first", 100, 100, 101) with { LastSequence = 2000 });
        Assert.Equal(101, journal.After);
        journal.Accept(Snapshot("first", 100, 102, 103));
        Assert.Equal(103, journal.After); Assert.Single(feed.Snapshot(), e => e.Severity == Microsoft.Extensions.Logging.LogLevel.Warning);
    }
}
