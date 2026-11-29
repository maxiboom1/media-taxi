namespace MediaTaxi.Media;

public sealed record AudioStreamPlan(int Index, int Channels, string Codec, int SampleRate, double Start, double Duration);
public sealed record TimecodeResult(string Status, string? Source, long OutputFrames, string? Warning);
public sealed record PreparationPlan(int VideoIndex, bool CopyVideo, bool ConvertAudio, AudioStreamPlan[] Audio,
    double VideoStart, string FieldOrder, string ColorMatrix, string InputRange, TimecodeResult Timecode,
    string[] Warnings, string Container, string Codec, int Width, int Height, string Profile = "", string Primaries = "", string Transfer = "");

/// <summary>Explicit numeric channel order, shared by wrapping and source proxies.</summary>
public static class AudioPreparation
{
    public static string Graph(MediaProbe probe, long? frames, string output = "audio")
    {
        var streams = probe.Preparation?.Audio ?? (probe.HasAudio ? [new AudioStreamPlan(1, probe.AudioChannels, "", 48000, 0, probe.Duration)] : []);
        var filters = new List<string>(); var inputs = new List<string>(); var channel = 0;
        if (streams.Length == 0)
            return $"anullsrc=r=48000:cl=7.1,atrim=end_sample={frames * 960 ?? (long)Math.Round(probe.Duration * 48000)}[{output}]";
        var align = frames is not null;
        for (var i = 0; i < streams.Length; i++)
        {
            var stream = streams[i];
            var filter = $"[0:{stream.Index}]aresample=48000,aformat=sample_fmts=s32,asetpts=PTS-STARTPTS";
            if (align)
            {
                var origin = (probe.Preparation?.VideoStart ?? 0).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                filter = $"[0:{stream.Index}]asetpts=PTS-{origin}/TB,aresample=48000:async=1:first_pts=0,aformat=sample_fmts=s32,apad,atrim=end_sample={frames!.Value * 960}";
            }
            filters.Add(filter + ",channelmap=map=" + string.Join('|', Enumerable.Range(0, stream.Channels)) + $":channel_layout={stream.Channels}c,asetnsamples=n=960:p=0[a{i}]"); inputs.Add($"[a{i}]");
            channel += stream.Channels;
        }
        if (channel < 8)
        {
            filters.Add("anullsrc=r=48000:cl=7.1" + (frames is null ? "" : $",atrim=end_sample={frames * 960}") + ",asetnsamples=n=960:p=0[silence]");
            inputs.Add("[silence]");
        }
        // Reset mode concatenates channel indexes without speaker-layout reordering.
        // amerge consumes all samples, including the final partial input frame.
        var merge = inputs.Count == 1 ? "anull" : $"amerge=inputs={inputs.Count}:layout_mode=reset";
        filters.Add(string.Concat(inputs) + merge + ",pan=8c|" + string.Join('|', Enumerable.Range(0, 8).Select(c => $"c{c}=c{c}")) + $"[{output}]");
        return string.Join(';', filters);
    }
}
