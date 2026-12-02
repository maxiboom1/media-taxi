using MediaTaxi.Domain;

namespace MediaTaxi.Tests;

public sealed class HealthShutdownTests
{
    [Fact]
    public async Task DisposalDrainsAnAlreadyStartedLocalWriteProbeBeforeReleasingStorage()
    {
        using var fixture = new RecoveryFixture(); using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); var completed = false;
        FolderHealth Probe(string id, string path, bool write)
        {
            if (id == "Work") {
                entered.Set(); release.Wait(TimeSpan.FromSeconds(3));
                var temporary = Path.Combine(path, ".shutdown-check.tmp"); File.WriteAllText(temporary, "probe"); File.Delete(temporary); completed = true;
            }
            return new(id, path, true, true, null, null);
        }
        var engine = fixture.CreateEngine(folderProbe: Probe);
        await engine.ReconcileAsync(default); Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        var disposing = Task.Run(engine.Dispose);
        try { await Task.Delay(50); Assert.False(disposing.IsCompleted); }
        finally { release.Set(); await disposing; }
        Assert.True(completed); Assert.Empty(Directory.GetFiles(fixture.Options.Folders.Work, ".shutdown-check.tmp"));
    }
}
