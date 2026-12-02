using System.Security.Cryptography;
using System.Xml.Linq;
using System.Diagnostics;

namespace MediaTaxi.Storage;

public sealed record CopyMeasurement(DateTimeOffset WriteStartedUtc, double WriteSeconds, DateTimeOffset VerifyStartedUtc, double VerifySeconds);

public static class FileOperations
{
    /// <summary>Confirm presence/absence by enumeration; unavailable storage throws instead of pretending a file is absent.</summary>
    public static bool EntryPresent(string path)
    {
        path = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(path) ?? throw new IOException("Cannot verify cleanup parent.");
        try
        {
            WorkCache.RejectLink(parent);
            return Directory.EnumerateFileSystemEntries(parent, Path.GetFileName(path), new EnumerationOptions
            {
                IgnoreInaccessible = false, AttributesToSkip = 0, MatchType = MatchType.Simple, MatchCasing = MatchCasing.CaseInsensitive
            }).Any();
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            // A deleted folder is confirmed through an accessible ancestor. Never
            // climb above a drive/UNC-share root when storage itself is unavailable.
            if (string.Equals(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), Path.GetPathRoot(path)!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) throw;
            if (EntryPresent(parent)) throw new IOException("Cleanup directory cannot be enumerated; retained its artifacts.", ex);
            return false;
        }
    }
    public static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
    }
    public static bool ClipOwned(string path, string jobId)
    {
        try
        {
            using var file = File.OpenRead(path); var header = new byte[32768]; file.ReadExactly(header);
            var text = System.Text.Encoding.UTF8.GetString(header);
            var end = text.IndexOf("</AbekasClipMeta1>", StringComparison.Ordinal);
            if (end < 0) return false;
            using var reader = System.Xml.XmlReader.Create(new StringReader(text[..(end + "</AbekasClipMeta1>".Length)]),
                new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 });
            var xml = XElement.Load(reader);
            return Guid.TryParse(xml.Element("UUID")?.Value, out var uuid) && Guid.TryParse(jobId, out var owner) && uuid == owner;
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or EndOfStreamException or FormatException)
        { return false; }
    }
    public static async Task CopyVerifiedAsync(string source, string destination, string partial, string expectedHash, CancellationToken ct,
        Action<CopyMeasurement>? measurement = null)
    {
        // A completed previous publication is the only safe repeat-success case.
        if (File.Exists(destination))
        {
            if (await HashAsync(destination, ct) == expectedHash) return;
            throw new IOException("Destination name conflict: different file already exists.");
        }
        try
        {
            if (File.Exists(partial)) File.Delete(partial);
            var writeStarted = DateTimeOffset.UtcNow;
            var clock = Stopwatch.GetTimestamp();
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await input.CopyToAsync(output, ct); await output.FlushAsync(ct); output.Flush(true);
            }
            var writeSeconds = Stopwatch.GetElapsedTime(clock).TotalSeconds;
            var verifyStarted = DateTimeOffset.UtcNow; clock = Stopwatch.GetTimestamp();
            if (await HashAsync(partial, ct) != expectedHash) throw new IOException("Transferred file checksum mismatch.");
            measurement?.Invoke(new(writeStarted, writeSeconds, verifyStarted, Stopwatch.GetElapsedTime(clock).TotalSeconds));
            ct.ThrowIfCancellationRequested();
            File.Move(partial, destination, overwrite: false);
        }
        catch { try { File.Delete(partial); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } throw; }
    }
}
