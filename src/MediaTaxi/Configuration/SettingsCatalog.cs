using System.Text.RegularExpressions;

namespace MediaTaxi.Configuration;

public sealed record SettingField(string Section, string Key, string Default, string Help)
{
    public string FullKey => Section + ":" + Key;
    public string? Caption { get; init; }
    public string Label => Caption ?? char.ToUpperInvariant(Key[0]) + Key[1..].Replace('_', ' ');
    public bool Boolean => Default is "true" or "false";
    public bool Folder => Section == "folders" || Key == "directory" || Section.StartsWith("destinations:", StringComparison.Ordinal) && Key == "path";
    public bool Executable => Key is "ffmpeg" or "ffprobe";
    public string[] Choices => Key switch
    {
        "codec" => ["h264", "h265"], "rate_control" => ["bitrate", "crf"],
        "preset" => ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"],
        "level" => ["Trace", "Debug", "Information", "Warning", "Error", "Critical", "None"], _ => []
    };
}
public static partial class SettingsCatalog
{
    public static IReadOnlyList<SettingField> Read(string template)
    {
        var fields = new List<SettingField>(); var comments = new List<string>(); var section = "";
        foreach (var raw in template.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(';')) { comments.Add(line[1..].Trim()); continue; }
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1]; comments.Clear(); continue; }
            var entry = Entry().Match(line);
            if (entry.Success) { fields.Add(new(section, entry.Groups[1].Value, entry.Groups[2].Value, string.Join(" ", comments))); comments.Clear(); }
            else if (line.Length == 0) comments.Clear();
        }
        return fields;
    }
    public static IReadOnlyList<SettingField> Destination(string id) => new[]
    {
        new SettingField("destinations:"+id,"enabled","true","Enable this destination; one to four enabled destinations are required."),
        new("destinations:"+id,"name",id,"Display name used in the dashboard and activity log."),
        new("destinations:"+id,"path","","Destination share folder. Existing different files are never overwritten."),
        new("destinations:"+id,"host","","Tria IP address or host name for read-only OGP inventory."),
        new("destinations:"+id,"port","5254","OGP TCP port, 1..65535; normally 5254."),
        new("destinations:"+id,"inventory_folder","IMPORTS","Logical Tria inventory folder matching the destination share."),
        new("destinations:"+id,"use_custom_credentials","false","Use a separate Windows account for this Tria share. Save and Restart to apply; OGP is unchanged."),
        new("destinations:"+id,"username","","Bare usernames such as abekas are accepted. TRIA-COMPUTER-NAME\\abekas explicitly selects the Tria local account.")
    };
    [GeneratedRegex(@"^([^=\s]+)\s*=\s*(.*?)\s*$")] private static partial Regex Entry();
}
