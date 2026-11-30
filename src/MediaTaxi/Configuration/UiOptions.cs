using System.Globalization;

namespace MediaTaxi.Configuration;

/// <summary>Public dashboard presentation settings; never contains paths or credentials.</summary>
public sealed class UiOptions
{
    public bool AnimationEnabled { get; set; } = true;
    public double DurationSeconds { get; set; } = 4;
    public double IntervalSeconds { get; set; } = 20;
    public double TailLengthPx { get; set; } = 48;
    public double StartIntensity { get; set; } = 1;
    public double EndIntensity { get; set; } = 25;

    public static UiOptions Load(IConfiguration configuration)
    {
        double Number(string key, double fallback) => double.TryParse(configuration["ui:" + key] ?? fallback.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, out var number)
            ? number : throw new InvalidDataException($"ui:{key} must be a number (use a decimal point).");
        if (!bool.TryParse(configuration["ui:animation_enabled"] ?? "true", out var enabled))
            throw new InvalidDataException("ui:animation_enabled must be true or false.");
        var settings = new UiOptions
        {
            AnimationEnabled = enabled,
            DurationSeconds = Number("duration_seconds", 4), IntervalSeconds = Number("interval_seconds", 20),
            TailLengthPx = Number("tail_length_px", 48), StartIntensity = Number("start_intensity", 1), EndIntensity = Number("end_intensity", 25)
        };
        settings.Validate(); return settings;
    }
    public void Validate()
    {
        static void Range(double value, double min, double max, string key)
        {
            if (!double.IsFinite(value) || value < min || value > max)
                throw new InvalidDataException($"ui:{key} must be {min}..{max}.");
        }
        Range(DurationSeconds, 1, 60, "duration_seconds"); Range(IntervalSeconds, 2, 3600, "interval_seconds");
        Range(TailLengthPx, 0, 80, "tail_length_px"); Range(StartIntensity, 0, 25, "start_intensity"); Range(EndIntensity, 0, 25, "end_intensity");
        if (IntervalSeconds < DurationSeconds + .5)
            throw new InvalidDataException("ui:interval_seconds must allow the complete lap and its 0.5-second tail fade (at least duration_seconds + 0.5).");
    }
}
