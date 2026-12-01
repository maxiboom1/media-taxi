namespace MediaTaxi.Domain;

/// <summary>Attention categories describe outcomes, not the color of ordinary progress indicators.</summary>
public static class ActivityClassification
{
    public static string Category(JobRecord job)
    {
        if (job.TerminalFailure || job.Stage is JobStage.Failed or JobStage.MoveFailed || job.Stage == JobStage.Existing && job.Location == SourceLocation.Failed || job.WaitCode == SourceWaitCode.SourceBlocked ||
            job.ProxyStatus == ProxyState.Failed || job.Destinations.Any(d => d.CopyStatus == CopyState.Failed ||
                (d.CopyStatus == CopyState.Succeeded && d.InventoryConfirmed || d.CopyStatus == CopyState.Existing || job.Stage == JobStage.Existing) && d.Availability == Availability.Missing))
            return "Errors";
        if (job.IsDuplicate || job.Mode == "Transcoded" || job.Stage is JobStage.CleanupPending or JobStage.Existing || job.CacheState == CacheLifecycle.CleanupPending ||
            job.Inspection?.Probe?.Preparation?.Warnings.Length > 0 || job.Destinations.Any(d => d.CopyStatus == CopyState.Existing ||
                (d.CopyStatus is CopyState.Succeeded or CopyState.Existing || job.Stage == JobStage.Existing) && d.Availability is Availability.Removed or Availability.Unknown))
            return "Warnings";
        return "OK";
    }
}
