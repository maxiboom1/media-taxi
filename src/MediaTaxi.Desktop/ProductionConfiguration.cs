using MediaTaxi.Configuration;
using MediaTaxi.Security;

namespace MediaTaxi.Desktop;

/// <summary>Prepares a separate writable production INI without exposing protected passwords.</summary>
internal sealed class ProductionConfiguration(ICredentialStore credentials)
{
    public void Prepare(string source, string target, string programDirectory)
    {
        source = Path.GetFullPath(source); target = Path.GetFullPath(target);
        if (File.Exists(target)) throw new IOException("Production configuration already exists; use the normal updater.");
        var original = new IniDocument(source); var options = original.Validate();
        var draft = new IniDocument(target, original.Render());
        foreach (var (key, value) in new[] { ("watch", options.Folders.Watch), ("finished", options.Folders.Finished), ("failed", options.Folders.Failed), ("proxy", options.Folders.Proxy) })
            draft.Set("folders:" + key, value);
        draft.Set("folders:state", "runtime/state"); draft.Set("folders:work", "runtime/work");
        draft.Set("logging:directory", "runtime/logs");
        draft.Set("media:ffmpeg", Path.Combine(programDirectory, "tools", "ffmpeg.exe"));
        draft.Set("media:ffprobe", Path.Combine(programDirectory, "tools", "ffprobe.exe"));
        foreach (var id in original.DestinationIds)
        {
            var key = "destinations:" + id + ":path"; var value = original.Get(key);
            if (!string.IsNullOrWhiteSpace(value)) draft.Set(key, Path.GetFullPath(value, Path.GetDirectoryName(source)!));
        }
        _ = draft.Validate();
        var secrets = new List<(string Target, DestinationSecret Secret)>();
        foreach (var id in original.DestinationIds)
        {
            var next = WindowsCredentialStore.Target(target, id);
            if (credentials.Read(next) is not null) throw new IOException("The new configuration location already has protected credentials; retained them unchanged.");
            var secret = credentials.Read(WindowsCredentialStore.Target(source, id));
            if (secret is not null) secrets.Add((next, secret));
            else if (options.Destinations.Any(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && d.UseCustomCredentials))
                throw new IOException("An enabled destination has no saved password for this Windows account. Run under the service/operator account.");
        }
        var written = new List<string>(); var published = false;
        try
        {
            foreach (var (next, secret) in secrets) { credentials.Write(next, secret); written.Add(next); }
            draft.Save(); published = true;
        }
        finally
        {
            if (!published) foreach (var next in written) credentials.Delete(next);
        }
    }

    public void Finish(string source, string target)
    {
        var ids = MatchingIds(source, target);
        // Verify all new entries before deleting any old entry. Original entries remain on failure.
        foreach (var id in ids)
        {
            var old = credentials.Read(WindowsCredentialStore.Target(source, id));
            if (old is null) continue;
            var next = credentials.Read(WindowsCredentialStore.Target(target, id));
            if (next is null || old.Username != next.Username || old.Password != next.Password)
                throw new IOException("Production credentials differ; retained original protected entries.");
        }
        foreach (var id in ids) credentials.Delete(WindowsCredentialStore.Target(source, id));
    }

    public void Abort(string source, string target)
    {
        foreach (var id in MatchingIds(source, target)) credentials.Delete(WindowsCredentialStore.Target(target, id));
    }
    private static string[] MatchingIds(string source, string target)
    {
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) throw new IOException("Configuration locations must be different.");
        var ids = new IniDocument(source).DestinationIds.ToArray();
        if (!ids.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(new IniDocument(target).DestinationIds)) throw new IOException("Destination identities changed during relocation.");
        return ids;
    }
    public static int Run(string[] args)
    {
        string Required(string key) { var index = Array.IndexOf(args, key); return index >= 0 && index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal) ? Path.GetFullPath(args[index + 1]) : throw new InvalidDataException(key + " requires a path."); }
        try
        {
            var source = Required("--source-config"); var target = Required("--config");
            var operation = new ProductionConfiguration(new WindowsCredentialStore());
            if (args.Contains("--prepare-production")) operation.Prepare(source, target, Required("--install-directory"));
            else if (args.Contains("--finish-production")) operation.Finish(source, target);
            else operation.Abort(source, target);
            Console.WriteLine("Production configuration/credential operation completed."); return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { Console.Error.WriteLine("Production preparation failed: " + ex.Message); return 2; }
    }
}
