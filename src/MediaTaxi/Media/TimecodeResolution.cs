namespace MediaTaxi.Media;

public sealed partial class MediaInspector
{
    public static async Task<TimecodeResult> ResolveTimecodeAsync(string path, string text, double rate, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return new("Missing", null, 0, "Missing TC! Source has no timecode; output starts at 00:00:00:00.");
        if (text == "00:00:00:00") return new("Valid", text, 0, null);
        try
        {
            var start = text.Contains(';') ? DropFrame(text, rate) : await ReadTimecodeAsync(path, text, rate, ct);
            if (start is < 0 or >= 4_320_000) throw new MediaMismatchException("Timecode is outside the 24-hour output range");
            return new("Valid", text, start, null);
        }
        catch (Exception ex) when (ex is MediaMismatchException or FormatException or OverflowException)
        { return new("Corrupted", text, 0, "Corrupted TC! " + ex.Message + "; output starts at 00:00:00:00."); }
    }
    private static long DropFrame(string text, double rate)
    {
        var nominal = Math.Abs(rate - 30000d / 1001) < .001 ? 30 : Math.Abs(rate - 60000d / 1001) < .001 ? 60 : 0;
        var parts = text.Replace(';', ':').Split(':');
        if (nominal == 0 || parts.Length != 4 || parts.Any(p => !int.TryParse(p, out _))) throw new MediaMismatchException("Unreliable drop-frame timecode base");
        var n = parts.Select(int.Parse).ToArray(); var drop = nominal / 15;
        if (n[0] is < 0 or > 23 || n[1] is < 0 or > 59 || n[2] is < 0 or > 59 || n[3] < 0 || n[3] >= nominal || n[1] % 10 != 0 && n[2] == 0 && n[3] < drop)
            throw new MediaMismatchException("Invalid drop-frame timecode");
        var minutes = n[0] * 60 + n[1];
        var frames = ((n[0] * 3600L + n[1] * 60 + n[2]) * nominal + n[3]) - drop * (minutes - minutes / 10);
        return (long)Math.Round(frames * 1001d / (nominal * 1000) * 50);
    }
}
