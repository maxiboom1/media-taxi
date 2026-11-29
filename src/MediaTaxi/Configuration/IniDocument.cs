using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaTaxi.Configuration;

/// <summary>Draft editor retaining comments, unknown keys, spelling and relative paths.</summary>
public sealed partial class IniDocument
{
    public string Path { get; }
    private string original;
    private byte[]? fingerprint;
    private readonly bool bom;
    private readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> changes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> removed = new(StringComparer.OrdinalIgnoreCase);
    public bool IsDirty => changes.Count > 0 || removed.Count > 0;
    public string SavedTextHash => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(original)));
    public IEnumerable<string> DestinationIds => original.Split('\n').Select(line => SectionPattern().Match(line.TrimEnd('\r')))
        .Where(m => m.Success && m.Groups[1].Value.StartsWith("destinations:", StringComparison.OrdinalIgnoreCase)).Select(m => m.Groups[1].Value[13..])
        .Concat(changes.Keys.Where(k => k.StartsWith("destinations:", StringComparison.OrdinalIgnoreCase)).Select(k => k.Split(':')[1]))
        .Where(id => !removed.Contains("destinations:" + id)).Distinct(StringComparer.OrdinalIgnoreCase);
    public IniDocument(string path, string missingTemplate = "")
    {
        Path = System.IO.Path.GetFullPath(path);
        var bytes = File.Exists(Path) ? File.ReadAllBytes(Path) : null;
        bom = bytes?.AsSpan().StartsWith(Encoding.UTF8.Preamble) == true;
        fingerprint = bytes is null ? null : SHA256.HashData(bytes);
        original = bytes is null ? missingTemplate : Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        Parse();
    }
    private void Parse()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(original));
        using var config = (ConfigurationRoot)new ConfigurationBuilder().AddIniStream(stream).Build();
        foreach (var item in config.AsEnumerable().Where(k => k.Value is not null)) values[item.Key] = item.Value!;
    }
    public string Get(string key, string fallback = "") => changes.GetValueOrDefault(key, values.GetValueOrDefault(key, fallback));
    public void Set(string key, string value)
    {
        removed.Remove(key[..key.LastIndexOf(':')]);
        if (values.TryGetValue(key, out var previous) && value == previous) changes.Remove(key);
        else changes[key] = value;
    }
    public void RemoveDestination(string id)
    {
        var section = "destinations:" + id; removed.Add(section);
        foreach (var key in changes.Keys.Where(k => k.StartsWith(section + ":", StringComparison.OrdinalIgnoreCase)).ToArray()) changes.Remove(key);
    }
    public string AddDestination()
    {
        if (DestinationIds.Count() >= 4) throw new InvalidOperationException("A maximum of four destinations can be configured.");
        var id = "destination_" + Guid.NewGuid().ToString("N");
        foreach (var field in SettingsCatalog.Destination(id)) Set(field.FullKey, field.Key switch { "enabled" => "false", "name" => "", _ => field.Default });
        return id;
    }
    public string Render()
    {
        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var pending = new Dictionary<string, string>(changes, StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>(); var section = "";
        foreach (var line in original.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var header = SectionPattern().Match(line);
            if (header.Success) section = header.Groups[1].Value;
            if (removed.Contains(section)) continue;
            var entry = EntryPattern().Match(line);
            var key = section + ":" + entry.Groups[2].Value.Trim();
            if (entry.Success && pending.Remove(key, out var value)) lines.Add(entry.Groups[1].Value + value);
            else lines.Add(line);
        }
        foreach (var group in pending.GroupBy(k => k.Key[..k.Key.LastIndexOf(':')], StringComparer.OrdinalIgnoreCase))
        {
            var start = lines.FindIndex(line => SectionPattern().Match(line) is { Success: true } match && match.Groups[1].Value.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            if (start < 0) { lines.Add(""); lines.Add("[" + group.Key + "]"); start = lines.Count - 1; }
            var end = lines.FindIndex(start + 1, line => SectionPattern().IsMatch(line));
            if (end < 0) end = lines.Count;
            lines.InsertRange(end, group.Select(k => k.Key[(k.Key.LastIndexOf(':') + 1)..] + " = " + k.Value));
        }
        return string.Join(newline, lines);
    }
    public TaxiOptions Validate() => OptionsLoader.LoadText(Render(), Path);
    private void CheckUnchanged()
    {
        var current = File.Exists(Path) ? SHA256.HashData(File.ReadAllBytes(Path)) : null;
        if (!(current is null && fingerprint is null || current is not null && fingerprint is not null && current.AsSpan().SequenceEqual(fingerprint)))
            throw new IOException("The INI changed outside this editor. Reload before saving; no changes were written.");
    }
    public TaxiOptions Save()
    {
        var options = Validate(); CheckUnchanged();
        var text = Render(); var temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encoding = new UTF8Encoding(bom);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                var preamble = encoding.GetPreamble(); file.Write(preamble); file.Write(encoding.GetBytes(text)); file.Flush(true);
            }
            CheckUnchanged();
            if (fingerprint is null) File.Move(temporary, Path, false); else File.Replace(temporary, Path, null);
            original = text; fingerprint = SHA256.HashData(File.ReadAllBytes(Path)); changes.Clear(); removed.Clear(); values.Clear(); Parse(); return options;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    [GeneratedRegex(@"^\s*\[([^\]]+)\]\s*$")] private static partial Regex SectionPattern();
    [GeneratedRegex(@"^(\s*([^;#=]+?)\s*=\s*).*$")] private static partial Regex EntryPattern();
}
