using MediaTaxi.Domain;

namespace MediaTaxi.Tests;

public sealed class SkippedStatusTests
{
    [Fact]
    public void OnlyUnstartedDownstreamStagesOfTerminalInputAreProjectedSkipped()
    {
        using var fixture = new RecoveryFixture();
        var job = fixture.Seed("bad.lnk", SourceLocation.Failed, JobStage.Failed);
        job.TerminalFailure = true; job.HiresPhase = HiresState.Failed; job.Error = "Unsupported input"; fixture.Store.Save(job);
        using (var engine = fixture.CreateEngine())
        {
            var view = Assert.Single(engine.GetJobs("all").Jobs);
            Assert.Equal("Skipped", view.ProxyStatus); Assert.Equal("Skipped", Assert.Single(view.Destinations).CopyStatus);
            Assert.Contains("Unsupported input", view.DownstreamSkipReason); Assert.Contains("Unsupported input", view.Destinations[0].SkipReason);
            Assert.Equal("Errors", view.ActivityCategory); Assert.Equal(ProxyState.Pending, fixture.Store.Load()[0].ProxyStatus);
            Assert.Equal(CopyState.NotAttempted, fixture.Store.Load()[0].Destinations[0].CopyStatus);
        }
        job.ProxyStatus = ProxyState.Ready; job.Destinations[0].CopyStatus = CopyState.Succeeded; fixture.Store.Save(job);
        using var recovered = fixture.CreateEngine(); var actual = Assert.Single(recovered.GetJobs("all").Jobs);
        Assert.Equal("Ready", actual.ProxyStatus); Assert.Equal("Succeeded", actual.Destinations[0].CopyStatus);
    }
    [Theory]
    [InlineData(JobStage.Waiting)]
    [InlineData(JobStage.MoveFailed)]
    public void RecoverableWaitingRemainsPending(JobStage stage)
    {
        using var fixture = new RecoveryFixture(); fixture.Seed("waiting.mxf", SourceLocation.Watch, stage);
        using var engine = fixture.CreateEngine(); var view = Assert.Single(engine.GetJobs("all").Jobs);
        Assert.Equal("Pending", view.ProxyStatus); Assert.Equal("NotAttempted", view.Destinations[0].CopyStatus); Assert.Null(view.DownstreamSkipReason);
    }
}
