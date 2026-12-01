using MediaTaxi.Domain;

namespace MediaTaxi.Tests;

public sealed class ExistingDestinationTests
{
    [Fact]
    public void DuplicateProjectionDoesNotInventConfiguredDestinationWork()
    {
        using var fixture = new RecoveryFixture();
        var duplicate = fixture.Seed("duplicate.mxf", SourceLocation.Watch, JobStage.Duplicate);
        duplicate.IsDuplicate = true; duplicate.Destinations.Clear(); duplicate.ProxyStatus = ProxyState.Untracked;
        duplicate.DuplicateMatches = [Path.Combine(fixture.Options.Folders.Finished, duplicate.OriginalName)];
        fixture.Store.Save(duplicate);
        using var engine = fixture.CreateEngine();
        var view = Assert.Single(engine.GetJobs("all").Jobs);
        Assert.True(view.IsDuplicate); Assert.Empty(view.Destinations); Assert.Equal("Warnings", view.ActivityCategory);
        Assert.Equal(duplicate.DuplicateMatches, view.DuplicateMatches); Assert.Equal("Untracked", view.ProxyStatus);
    }

    [Fact]
    public async Task ExistingFinalIsRetainedCreatesProxyAndDoesNotCountAsDeliveredOrRetryOnRestart()
    {
        using var fixture = new RecoveryFixture();
        var source = fixture.Seed("banner.mxf", SourceLocation.Watch, JobStage.Waiting);
        var final = Path.Combine(fixture.Options.Destinations[0].Path, "banner.clip");
        File.WriteAllText(final, "protected existing file");
        using (var engine = fixture.CreateEngine())
        {
            await fixture.PumpUntilAsync(engine, () => fixture.Store.Load().Any(j => j.Stage == JobStage.Done));
            var job = Assert.Single(fixture.Store.Load());
            Assert.Equal(CopyState.Existing, Assert.Single(job.Destinations).CopyStatus);
            Assert.Equal(ProxyState.Ready, job.ProxyStatus); Assert.Equal(SourceLocation.Finished, job.Location);
            Assert.Equal(0, engine.GetStatistics().Imported); Assert.Equal(0, engine.GetStatistics().DeliveryFailures);
            Assert.Equal("Warnings", Assert.Single(engine.GetJobs("all").Jobs).ActivityCategory);
            Assert.Equal("protected existing file", File.ReadAllText(final));
        }
        File.Delete(final);
        using var restarted = fixture.CreateEngine();
        for (var n = 0; n < 4; n++) { await restarted.ReconcileAsync(default); await Task.Delay(25); }
        Assert.False(File.Exists(final)); Assert.Equal(1, fixture.Media.PrepareCalls);
        Assert.Equal(CopyState.Existing, Assert.Single(Assert.Single(fixture.Store.Load()).Destinations).CopyStatus);
    }

    [Fact]
    public void CategoriesUseCurrentMeaningWithErrorsTakingPrecedenceOverWarnings()
    {
        var job = new JobRecord { Stage = JobStage.Delivering, Mode = "Native", Destinations = [new() { CopyStatus = CopyState.InProgress }] };
        Assert.Equal("OK", ActivityClassification.Category(job));
        job.Mode = "Transcoded"; Assert.Equal("Warnings", ActivityClassification.Category(job));
        job.Destinations[0].CopyStatus = CopyState.Failed; Assert.Equal("Errors", ActivityClassification.Category(job));
        job.Destinations.Clear(); job.IsDuplicate = true; job.Mode = "Unknown"; job.Stage = JobStage.Duplicate;
        Assert.Equal("Warnings", ActivityClassification.Category(job));
        job.Stage = JobStage.MoveFailed; Assert.Equal("Errors", ActivityClassification.Category(job));
        job.IsDuplicate = false; job.Stage = JobStage.Done; job.Destinations.Add(new() { CopyStatus = CopyState.Existing, Availability = Availability.OK, InventoryConfirmed = true });
        Assert.Equal("Warnings", ActivityClassification.Category(job));
        job.Destinations[0].Availability = Availability.Missing; Assert.Equal("Errors", ActivityClassification.Category(job));
    }
}
