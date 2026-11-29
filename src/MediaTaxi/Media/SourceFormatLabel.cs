using System.Globalization;
using System.Text.RegularExpressions;

namespace MediaTaxi.Media;

/// <summary>Presentation of the inspector's stored metadata; performs no media I/O.</summary>
public static partial class SourceFormatLabel
{
    public static string Format(MediaProbe? probe, string fallback)
    {
        if (probe is null) return string.IsNullOrWhiteSpace(fallback) ? "—" : fallback;
        if (probe.Preparation is { } plan)
        {
            var container = plan.Container.ToUpperInvariant();
            if (container.Contains(',')) container = container.Contains("MP4", StringComparison.Ordinal) ? "MOV/MP4" : container.Split(',')[0];
            var codecName = plan.Codec == "h264" && plan.Profile.Contains("Intra", StringComparison.Ordinal) ? "Intra" : plan.Codec.ToUpperInvariant();
            var wholeSeconds = Math.Max(0, (long)Math.Floor(probe.Duration));
            var fps = probe.Rate > 0 ? probe.Rate.ToString("0.###", CultureInfo.InvariantCulture) + "fps" : "VFR";
            var warning = plan.Timecode.Status switch { "Missing" => " / Missing TC!", "Corrupted" => " / Corrupted TC!", _ => "" };
            return $"{container}/ {codecName} {plan.Width}x{plan.Height} {fps} / {probe.AudioChannels}ch / Dur: {wholeSeconds / 60}:{wholeSeconds % 60:00}{warning}";
        }
        var match = SummaryPattern().Match(probe.Summary);
        if (!match.Success) return fallback;
        var format = match.Groups["container"].Value.ToUpperInvariant();
        if (format.Contains(',')) format = format.Contains("MP4", StringComparison.Ordinal) ? "MOV/MP4" : format.Split(',')[0];
        var video = match.Groups["codec"].Value;
        var codec = video.StartsWith("h264 ", StringComparison.OrdinalIgnoreCase) && video.EndsWith(" Intra", StringComparison.OrdinalIgnoreCase)
            ? "Intra" : video.Split(' ')[0].ToUpperInvariant();
        var seconds = Math.Max(0, (long)Math.Floor(probe.Duration));
        return FormattableString.Invariant($"{format}/ {codec} {match.Groups["size"].Value} {probe.Rate:0.###}fps / {probe.AudioChannels}ch / Dur: {seconds / 60}:{seconds % 60:00}");
    }
    [GeneratedRegex(@"^(?<container>.+?) / (?<codec>.+?) (?<size>\d+x\d+) [\d.,]+fps / \d+ch$")]
    private static partial Regex SummaryPattern();
}
