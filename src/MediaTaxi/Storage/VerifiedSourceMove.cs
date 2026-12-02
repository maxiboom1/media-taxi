using System.Security.Cryptography;
using MediaTaxi.Domain;

namespace MediaTaxi.Storage;

public sealed record SourceMoveReceipt(SourceGeneration Source, SourceGeneration Target) : IDisposable
{
    internal SourceFileLease? TargetLease { get; init; }
    public void Dispose() => TargetLease?.Dispose();
}

public static class VerifiedSourceMove
{
    public static async Task<SourceMoveReceipt> MoveAsync(SourceFileLease source, string target, string jobId,
        SourceGeneration? preparedTarget, bool resume, Action<SourceGeneration> prepared, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (FileOperations.EntryPresent(target))
        {
            if (!resume || preparedTarget is null) throw new IOException("Archive name conflict: unverified existing target was retained.");
            var destination = SourceFileLease.Move(target, preparedTarget);
            try
            {
                source.Stream.Position = 0;
                var originalHash = await SHA256.HashDataAsync(source.Stream, ct);
                var targetHash = await SHA256.HashDataAsync(destination.Stream, ct);
                if (!originalHash.AsSpan().SequenceEqual(targetHash)) throw new IOException("Interrupted archive target differs from the source; both were retained.");
                ct.ThrowIfCancellationRequested(); source.Delete();
                return new(source.Generation, destination.Generation) { TargetLease = destination };
            }
            catch { destination.Dispose(); throw; }
        }
        try { return new(source.Generation, source.Rename(target)); }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 17) { } // ERROR_NOT_SAME_DEVICE only: no arbitrary fallback.
        return await CopyAcrossVolumesAsync(source, target, jobId, preparedTarget, prepared, ct);
    }
    public static async Task<SourceMoveReceipt> CopyAcrossVolumesAsync(SourceFileLease source, string target, string jobId,
        SourceGeneration? preparedTarget, Action<SourceGeneration> prepared, CancellationToken ct)
    {
        var partial = target + "." + jobId + ".partial";
        if (!Guid.TryParseExact(jobId, "N", out _)) throw new IOException("Invalid archive partial ownership.");
        if (FileOperations.EntryPresent(partial) && preparedTarget is null)
        {
            // Durable move intent owns only this exact UUID scratch name. Preserve foreign names/links.
            using var abandoned = SourceFileLease.Move(partial); abandoned.Delete();
        }
        if (FileOperations.EntryPresent(partial))
        {
            var recovering = SourceFileLease.Move(partial, preparedTarget);
            try
            {
                source.Stream.Position = 0;
                var originalHash = await SHA256.HashDataAsync(source.Stream, ct);
                var partialHash = await SHA256.HashDataAsync(recovering.Stream, ct);
                if (!originalHash.AsSpan().SequenceEqual(partialHash))
                    throw new IOException("Interrupted archive partial differs from the source; both retained.");
                ct.ThrowIfCancellationRequested(); var final = recovering.Rename(target); source.Delete();
                return new(source.Generation, final) { TargetLease = recovering };
            }
            catch { recovering.Dispose(); throw; }
        }
        source.Stream.Position = 0;
        byte[] copiedHash;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            await using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough);
            var buffer = new byte[1024 * 1024]; int read;
            while ((read = await source.Stream.ReadAsync(buffer, ct)) != 0) { hash.AppendData(buffer, 0, read); await output.WriteAsync(buffer.AsMemory(0, read), ct); }
            await output.FlushAsync(ct); output.Flush(true); copiedHash = hash.GetHashAndReset();
        }
        var copy = SourceFileLease.Move(partial);
        try
        {
            var verifiedHash = await SHA256.HashDataAsync(copy.Stream, ct);
            if (!copiedHash.AsSpan().SequenceEqual(verifiedHash)) throw new IOException("Archive copy verification failed; source retained.");
            prepared(copy.Generation); // Durable target identity BEFORE publication; no overwrite.
            ct.ThrowIfCancellationRequested();
            var final = copy.Rename(target); source.Delete();
            return new(source.Generation, final) { TargetLease = copy };
        }
        catch { copy.Dispose(); throw; }
    }
}
