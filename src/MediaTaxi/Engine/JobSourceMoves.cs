using MediaTaxi.Domain;
using MediaTaxi.Storage;

namespace MediaTaxi.Engine;

public sealed partial class JobEngine
{
    private static bool MatchesMetadata(JobRecord job, SourceGeneration generation) => job.SourceSize == generation.Size &&
        job.SourceWriteUtc == generation.WriteUtc && job.SourceCreatedUtc == generation.CreatedUtc;

    private void BindMediaSource(JobRecord job, SourceGeneration generation)
    {
        if (!MatchesMetadata(job, generation) || job.SourceGeneration is { } expected && expected != generation)
            throw new SourceGenerationChangedException();
        if (job.MediaSourceGeneration is { } mediaGeneration && mediaGeneration != generation && !job.Archived)
            throw new SourceGenerationChangedException();
        if (job.MediaSourceGeneration is null && job.ProcessedCheckpoint)
            throw new SourceIdentityException("Interrupted media has no verified source identity. Preserve the source and reimport it explicitly.");
        Update(job, () =>
        {
            if (job.MediaSourceGeneration is null && job.Inspection is not null) job.Inspection = null;
            job.SourceGeneration = generation; job.MediaSourceGeneration = generation;
            if (job.Archived) job.ArchivedMediaGeneration = generation;
        });
    }
    private async Task MoveSourceAsync(JobRecord job, string target, SourceLocation location, Action finish, CancellationToken ct)
    {
        target = Path.GetFullPath(target);
        if (location == SourceLocation.Finished) Update(job, () => { job.Stage = JobStage.Archiving; job.HiresPhase = HiresState.Archiving; });
        using var lease = SourceFileLease.Move(job.SourcePath, job.SourceGeneration);
        if (!MatchesMetadata(job, lease.Generation)) throw new SourceGenerationChangedException();
        if (location == SourceLocation.Finished && (job.MediaSourceGeneration is null || job.MediaSourceGeneration != lease.Generation))
            throw new SourceIdentityException("Archive source does not match the inspected media generation; source retained.");
        var resume = job.MoveLocation == location && string.Equals(job.MoveTarget, target, StringComparison.OrdinalIgnoreCase);
        Update(job, () =>
        {
            job.SourceGeneration = lease.Generation; job.MoveSourceGeneration = lease.Generation;
            job.MoveTarget = target; job.MoveLocation = location;
            if (!resume) job.MoveTargetGeneration = null;
            if (location == SourceLocation.Finished) { job.Stage = JobStage.Archiving; job.HiresPhase = HiresState.Archiving; }
        });
        using var receipt = await VerifiedSourceMove.MoveAsync(lease, target, job.Id, job.MoveTargetGeneration, resume,
            generation => Update(job, () => job.MoveTargetGeneration = generation), ct);
        CompleteMove(job, target, location, receipt, finish);
    }
    private static bool MatchesMoveTarget(JobRecord job, SourceFile file)
    {
        if (job.MoveTarget is null || !string.Equals(job.MoveTarget, file.Path, StringComparison.OrdinalIgnoreCase)) return false;
        var expected = job.MoveTargetGeneration ?? job.MoveSourceGeneration;
        if (expected is null) return false;
        try { return SourceFileLease.Capture(file.Path) == expected; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    private void VerifyPublicationSource(JobRecord job)
    {
        if (!job.Archived || job.MediaSourceGeneration is null || job.ArchivedMediaGeneration != job.MediaSourceGeneration)
            throw new SourceIdentityException("Cached media has no verified archive-generation association; explicit reimport is required.");
        if (!SourceMatches(job)) throw new SourceGenerationChangedException();
    }
}
