namespace MediaTaxi.Configuration;

/// <summary>The desktop projection is deliberately smaller than the complete INI catalog.</summary>
public static class OperatorSettings
{
    public static IReadOnlyList<string> Categories { get; } = Array.AsReadOnly(new[] { "Folders", "Workers", "Proxy", "Web", "UI", "Logging", "Destinations" });

    public static IReadOnlyList<SettingField> Fields(string category, IReadOnlyList<SettingField> catalog)
    {
        var keys = category switch
        {
            "Folders" => new[] { "folders:watch", "folders:finished", "folders:failed", "folders:duplicates", "folders:proxy" },
            "Workers" => ["workers:native", "workers:normalize", "workers:proxy", "workers:copy", "workers:copies_per_destination", "media:allow_normalization", "media:threads"],
            "Proxy" => catalog.Where(f => f.Section == "proxy").Select(f => f.FullKey).ToArray(),
            "Web" => ["web:listen"],
            "UI" => catalog.Where(f => f.Section == "ui").Select(f => f.FullKey).ToArray(),
            "Logging" => ["logging:file_enabled", "logging:level", "logging:max_files", "logging:max_mib"],
            _ => []
        };
        return keys.Select(key => Describe(catalog.Single(f => f.FullKey == key))).ToArray();
    }

    public static SettingField Describe(SettingField field)
    {
        var (caption, help) = field.FullKey switch
        {
            "folders:watch" => ("Watch folder", "Incoming media is detected here and waits until copying has finished."),
            "folders:finished" => ("Finished folder", "Successfully processed source files are moved here."),
            "folders:failed" => ("Failed folder", "Rejected source files are moved here, with the reason recorded in Status."),
            "folders:duplicates" => ("Duplicates folder", "Incoming clips whose names already exist in Done/Failed are moved here without processing. Blank uses a Duplicates child of Watch. Existing files receive numbered names; nothing is overwritten."),
            "folders:proxy" => ("Proxy folder", "Completed low-resolution MP4 files are written here."),
            "workers:native" => ("Native workers", "How many native processing jobs can run at the same time, including probing and rewrapping."),
            "workers:normalize" => ("Transcode workers", "If incoming media is not native, how many files can be transcoded at the same time."),
            "workers:proxy" => ("Proxy workers", "How many low-resolution MP4 files can be created at the same time."),
            "workers:copy" => ("Total copy workers", "Maximum simultaneous file copies across all destinations."),
            "workers:copies_per_destination" => ("Copies per destination", "Maximum simultaneous file copies to each individual Tria destination."),
            "media:allow_normalization" => ("Allow incoming media transcode", "Convert supported incoming media that does not match the native Tria format. When off, these files go to Failed with Format mismatch."),
            "media:threads" => ("Video threads per transcode", "CPU parallelism requested within each video transcode, including proxies. Workers control the number of files; threads control work within each file. This is not a total CPU limit and does not control native rewrap concurrency. Default: 4."),
            "proxy:defer_while_hires_busy" => ("Start proxy only after all Hi-Res finished", "Wait until Hi-Res processing and delivery queues are empty before starting another proxy. A proxy already running continues normally."),
            "proxy:fps" => ("Frame rate (FPS)", field.Help),
            "proxy:crf" => ("Quality (CRF)", field.Help),
            "proxy:channels" => ("Audio channels", field.Help),
            "web:listen" => ("Dashboard address / port", "HTTP listening address, for example http://0.0.0.0:8080. Changes apply after Restart."),
            "ui:animation_enabled" => ("Animate dashboard logo", "Show the star and fading tail on the dashboard logo, even when Windows visual effects are disabled. Hidden browser tabs pause it. Save and Restart to apply."),
            "ui:duration_seconds" => ("Lap duration (seconds)", "Time for the star to travel once around the logo. Larger values move more slowly. Valid range: 1–60; default: 4."),
            "ui:interval_seconds" => ("Repeat interval (seconds)", "Time between the starts of two laps, including the lap and its 0.5-second tail fade. Valid range: 2–3600; default: 20."),
            "ui:tail_length_px" => ("Tail length (pixels)", "Length of the fading tail at the dashboard logo's displayed size. Valid range: 0–80; default: 48."),
            "ui:start_intensity" => ("Start intensity", "Glow intensity at the beginning of the lap. Changes gradually to End intensity. Valid range: 0–25; default: 1."),
            "ui:end_intensity" => ("End intensity", "Glow intensity at the end of the lap. Valid range: 0–25; approved default: 25."),
            "logging:file_enabled" => ("Create log files", "Write rotating diagnostic log files. Turning this off does not disable the live Status log."),
            "logging:level" => ("Level", "Minimum severity written to diagnostic log files. The live Status log continues to show activity and errors."),
            "logging:max_files" => ("Max files", "Maximum number of log files, including the current file. Valid range: 1–20."),
            "logging:max_mib" => ("Max megabytes per file", "Rotate each log file at this size in MiB (1 MiB = 1,048,576 bytes). Valid range: 1–100."),
            _ => (field.Label, field.Help)
        };
        if (field.Section.StartsWith("destinations:", StringComparison.Ordinal))
            caption = field.Key switch { "enabled" => "Enable destination", "name" => "Display name", "path" => "Destination folder", "host" => "Tria address", "port" => "OGP port", "inventory_folder" => "Inventory folder", "username" => "Username", _ => caption };
        return field with { Caption = caption, Help = help };
    }
    public static string Value(IniDocument document, SettingField field)
    {
        var value = document.Get(field.FullKey, field.Default);
        if (field.FullKey != "folders:duplicates" || !string.IsNullOrWhiteSpace(value)) return value;
        var watch = Path.GetFullPath(document.Get("folders:watch"), Path.GetDirectoryName(document.Path)!);
        return Path.Combine(watch, "Duplicates");
    }
}
