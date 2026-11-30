using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class ReturnedSourceRecoveryTests
{
    [Fact]
    public async Task FourReturnedSourcesRecoverPersistedCleanupAfterDeletedDestinationAndConfigurationChange()
    {
        using var fixture = new RecoveryFixture();
        var removed = Path.Combine(fixture.Options.Destinations[0].Path, "deleted-test");
        Directory.CreateDirectory(removed); Directory.Delete(removed);
        var oldIds = new HashSet<string>();
        for (var i = 0; i < 4; i++)
        {
            var old = fixture.Seed($"returned-{i}.mxf", SourceLocation.Finished, JobStage.CleanupPending);
            oldIds.Add(old.Id); old.Wrapped = old.Archived = old.DeliveryCompleted = true;
            old.Mode = "Native"; old.CacheState = CacheLifecycle.Released; old.ProxyStatus = ProxyState.Ready;
            old.Retiring = true; old.AbsentScans = 4; old.Error = "Destination partial ownership mismatch; file was retained.";
            var watch = Path.Combine(fixture.Options.Folders.Watch, old.OriginalName);
            old.WatchedSource = new(watch, old.SourceSize, old.SourceWriteUtc, old.SourceCreatedUtc);
            old.ProxyPath = Path.Combine(fixture.Options.Folders.Proxy, old.ClipName + ".mp4");
            Assert.True(fixture.Store.Claim(old.ProxyPath, old.Id, "proxy"));
            old.Destinations[0].CopyStatus = CopyState.Failed;
            old.Destinations[0].TempPath = Path.Combine(removed, old.ClipName + ".clip." + old.Id + ".partial");
            fixture.Store.Save(old); File.Move(old.SourcePath, watch);
        }
        var protectedClip = Path.Combine(fixture.Options.Destinations[0].Path, "protected-banner.clip");
        File.WriteAllText(protectedClip, "protected");
        using (var engine = fixture.CreateEngine())
        {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load() is { Count: 4 } jobs && jobs.All(j => !oldIds.Contains(j.Id) && j.Stage == JobStage.Done));
            Assert.Empty(engine.GetSystem().CleanupPending); Assert.Equal(4, engine.GetStatistics().Imported);
            Assert.All(fixture.Store.Load(), j => Assert.Equal(CopyState.Succeeded, Assert.Single(j.Destinations).CopyStatus));
            Assert.Equal(4, fixture.Media.PrepareCalls); Assert.Equal("protected", File.ReadAllText(protectedClip));
        }
        using var restarted = fixture.CreateEngine();
        for (var n = 0; n < 4; n++) { await restarted.ReconcileAsync(default); await Task.Delay(25); }
        Assert.Equal(4, fixture.Media.PrepareCalls); Assert.Equal(4, fixture.Store.Load().Count);
        Assert.Equal(4, restarted.GetStatistics().Imported); Assert.Empty(restarted.GetSystem().CleanupPending);
    }

    [Theory]
    [InlineData(SourceLocation.Finished)]
    [InlineData(SourceLocation.Failed)]
    public async Task CutBackIntoWatchIsANewArrivalEvenWhenFileFingerprintIsUnchanged(SourceLocation location)
    {
        using var fixture = new RecoveryFixture();
        var old = fixture.Seed("return.mxf", location, location == SourceLocation.Failed ? JobStage.Failed : JobStage.Done);
        old.DeliveryCompleted = true; old.TerminalFailure = location == SourceLocation.Failed;
        old.CacheState = CacheLifecycle.Released; old.ProxyStatus = ProxyState.Untracked;
        var watch = Path.Combine(fixture.Options.Folders.Watch, old.OriginalName);
        old.WatchedSource = new(watch, old.SourceSize, old.SourceWriteUtc, old.SourceCreatedUtc);
        fixture.Store.Save(old); File.Move(old.SourcePath, watch);
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Id != old.Id && j.Stage == JobStage.Done));
        Assert.Equal(1, fixture.Media.PrepareCalls);
        Assert.Equal(CopyState.Succeeded, Assert.Single(fixture.Store.Load().Single(j => j.Id != old.Id).Destinations).CopyStatus);
    }

    [Fact]
    public async Task DeletedConfiguredDestinationDoesNotRetainAPartialThatWasNeverCreated()
    {
        using var fixture = new RecoveryFixture();
        var parent = fixture.Options.Destinations[0].Path;
        fixture.Options.Destinations[0].Path = Path.Combine(parent, "deleted-test");
        var old = fixture.Seed("missing-target.mxf", SourceLocation.Finished, JobStage.Done);
        old.Destinations[0].CopyStatus = CopyState.Failed;
        old.Destinations[0].TempPath = Path.Combine(fixture.Options.Destinations[0].Path, old.ClipName + ".clip." + old.Id + ".partial");
        fixture.Store.Save(old); File.Delete(old.SourcePath);
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Count == 0);
        Assert.Empty(engine.GetSystem().CleanupPending); Assert.False(Directory.Exists(fixture.Options.Destinations[0].Path));
    }

    [Fact]
    public async Task ChangedDestinationCleansOnlyPersistedOwnedPartialAtOriginalLocation()
    {
        using var fixture = new RecoveryFixture();
        var old = fixture.Seed("old.mxf", SourceLocation.Finished, JobStage.Done);
        var directory = fixture.Options.Destinations[0].Path;
        var final = Path.Combine(directory, "old.clip");
        var partial = final + "." + old.Id + ".partial";
        var foreign = final + "." + Guid.NewGuid().ToString("N") + ".partial";
        File.WriteAllText(partial, "scratch"); File.WriteAllText(foreign, "foreign"); File.WriteAllText(final, "final");
        old.Destinations[0].TempPath = partial; fixture.Store.Save(old); File.Delete(old.SourcePath);
        fixture.Options.Destinations[0].Path = Path.Combine(directory, "new-target"); Directory.CreateDirectory(fixture.Options.Destinations[0].Path);
        using var engine = fixture.CreateEngine();
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Count == 0);
        Assert.False(File.Exists(partial)); Assert.Equal("foreign", File.ReadAllText(foreign)); Assert.Equal("final", File.ReadAllText(final));
    }

    [Fact]
    public async Task BlockedRemoteCleanupReleasesLocalNamesAndDoesNotBlockNewWorkOrMultiplyCalls()
    {
        using var fixture = new RecoveryFixture();
        var old = fixture.Seed("blocked.mxf", SourceLocation.Finished, JobStage.Done);
        old.CacheState = CacheLifecycle.Released;
        old.ProxyPath = Path.Combine(fixture.Options.Folders.Proxy, old.ClipName + ".mp4");
        Assert.True(fixture.Store.Claim(old.ProxyPath, old.Id, "proxy"));
        old.Destinations[0].TempPath = Path.Combine(fixture.Options.Destinations[0].Path, old.ClipName + ".clip." + old.Id + ".partial");
        fixture.Store.Save(old); File.Delete(old.SourcePath);
        using var release = new ManualResetEventSlim(); var calls = 0;
        void Cleanup(string path, string name, string id) { Interlocked.Increment(ref calls); release.Wait(); DestinationPartialCleanup.Remove(path, name, id); }
        using var engine = fixture.CreateEngine(partialCleanup: Cleanup);
        try
        {
            await fixture.PumpUntilAsync(engine, () => Volatile.Read(ref calls) == 1);
            Assert.Null(fixture.Store.Owner(old.ProxyPath));
            File.WriteAllText(Path.Combine(fixture.Options.Folders.Watch, old.OriginalName), "intentional new arrival");
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Id != old.Id && j.Stage == JobStage.Done));
            Assert.Equal(1, Volatile.Read(ref calls)); Assert.Equal(1, fixture.Media.PrepareCalls);
            Assert.True(fixture.Store.Load().Single(j => j.Id == old.Id).LocalCleanupCompleted);
        }
        finally { release.Set(); }
        await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().All(j => j.Id != old.Id));
    }

    [Fact]
    public void InvalidPartialOwnershipNeverDeletesTheRecordedFile()
    {
        using var temporary = new TemporaryFolder();
        var path = Path.Combine(temporary.Path, "protected.clip"); File.WriteAllText(path, "protected");
        Assert.Throws<IOException>(() => DestinationPartialCleanup.Remove(path, "protected", Guid.NewGuid().ToString("N")));
        Assert.Equal("protected", File.ReadAllText(path));
    }
    [Fact]
    public void CleanupConfirmsNestedDeletedDirectoriesThroughAccessibleAncestor()
    {
        using var temporary = new TemporaryFolder();
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(temporary.Path, "deleted", "nested", "clip.clip." + id + ".partial");
        Assert.False(FileOperations.EntryPresent(path)); DestinationPartialCleanup.Remove(path, "clip", id);
        var existing = Path.Combine(temporary.Path, "present"); File.WriteAllText(existing, "keep");
        Assert.True(FileOperations.EntryPresent(existing)); Assert.Equal("keep", File.ReadAllText(existing));
    }
}
