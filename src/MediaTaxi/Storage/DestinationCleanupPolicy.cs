using MediaTaxi.Configuration;
using MediaTaxi.Domain;
using MediaTaxi.Security;

namespace MediaTaxi.Storage;

public static class DestinationCleanupPolicy
{
    // Pure policy: disabled and changed endpoints must be rejected before ANY network or credential call.
    public static string? DeferredReason(DestinationRecord receipt, IReadOnlyList<DestinationOptions> enabled)
    {
        var destination = enabled.FirstOrDefault(d => d.Id.Equals(receipt.Id, StringComparison.OrdinalIgnoreCase));
        if (destination is null) return "Destination disabled or removed";
        if (receipt.TempPath is null) return null;
        static string Endpoint(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? DestinationAccess.Share(path) : "local";
        if (!Endpoint(receipt.TempPath).Equals(Endpoint(destination.Path), StringComparison.OrdinalIgnoreCase))
            return "Historical server/share differs from the enabled destination";
        return null;
    }
}
