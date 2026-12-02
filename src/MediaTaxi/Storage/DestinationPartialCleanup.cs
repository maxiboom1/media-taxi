namespace MediaTaxi.Storage;

/// <summary>Remove only the persisted job-specific scratch name. Never inspect media contents.</summary>
public static class DestinationPartialCleanup
{
    public static void Remove(string path, string clipName, string jobId)
    {
        Validate(path, clipName, jobId);
        var full = Path.GetFullPath(path);
        if (!FileOperations.EntryPresent(full)) return;
        WorkCache.RejectLink(full);
        if (File.GetAttributes(full).HasFlag(FileAttributes.Directory)) throw new IOException("Destination partial is a directory; retained it.");
        File.Delete(full);
    }
    public static void Validate(string path, string clipName, string jobId)
    {
        if (!Guid.TryParseExact(jobId, "N", out _) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetFileName(path), clipName + ".clip." + jobId + ".partial", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Destination partial ownership mismatch; file was retained.");
    }
}
