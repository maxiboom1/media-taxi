using System.Globalization;
using System.Text.Json;

namespace MediaTaxi.Media;

public sealed partial class MediaInspector
{
    private async Task<MediaProbe> AnalyzeAsync(string path, JsonElement root, CancellationToken ct)
    {
        var streams = root.GetProperty("streams").EnumerateArray().ToArray();
        var videos = streams.Where(s => Text(s, "codec_type") == "video" && !(s.TryGetProperty("disposition", out var d) && Number(d, "attached_pic") == 1)).ToArray();
        if (videos.Length != 1) throw new MediaMismatchException("Exactly one non-attached video stream is required");
        var video = videos[0]; var index = Number(video, "index"); var field = Text(video, "field_order");
        var format = root.GetProperty("format"); var rate = Rational(Text(video, "avg_frame_rate"));
        var nominal = Rational(Text(video, "r_frame_rate")); if (rate <= 0) rate = nominal;
        var duration = Value(video, "duration");
        if (duration <= 0) duration = Value(video, "duration_ts") * Rational(Text(video, "time_base"));
        if (duration <= 0) duration = Value(format, "duration");
        if (duration <= 0 && rate > 0) duration = Value(video, "nb_frames") / rate;
        JsonElement[] frames = [];
        if (field is "" or "unknown" || rate <= 0 || streams.Any(s => Text(s, "codec_type") == "audio" && Number(s, "channels") == 0))
        {
            var sample = await runner.RunAsync(options.Media.FfprobePath, ["-v", "error", "-read_intervals", "%+1", "-show_frames", "-show_entries", "frame=media_type,stream_index,channels,interlaced_frame,top_field_first", "-of", "json", path], options.Media.TimeoutSeconds, ct);
            using var json = JsonDocument.Parse(sample.StandardOutput);
            frames = json.RootElement.GetProperty("frames").EnumerateArray().Select(f => f.Clone()).ToArray();
            var picture = frames.FirstOrDefault(f => Text(f, "media_type") == "video");
            if (field is "" or "unknown") field = Number(picture, "interlaced_frame") == 1 ? Number(picture, "top_field_first") == 1 ? "tt" : "bb" : "progressive";
        }
        if (!double.IsFinite(duration) || duration <= 0 || duration > 86400) throw new MediaMismatchException("Cannot establish a bounded video duration (maximum 24 hours)");
        if (!double.IsFinite(rate) || rate < 0) rate = 0;
        var transfer = Text(video, "color_transfer"); var primaries = Text(video, "color_primaries");
        if (transfer is "smpte2084" or "arib-std-b67" || primaries is "bt2020" or "smpte431" or "smpte432" || video.TryGetProperty("side_data_list", out var side) && side.ToString().Contains("DOVI", StringComparison.OrdinalIgnoreCase))
            throw new MediaMismatchException("HDR/wide-gamut input requires a separately qualified color conversion policy");
        var audio = streams.Where(s => Text(s, "codec_type") == "audio").OrderBy(s => Number(s, "index")).Select(s =>
        {
            var channels = Number(s, "channels");
            if (channels == 0) channels = Number(frames.FirstOrDefault(f => Number(f, "stream_index") == Number(s, "index") && Text(f, "media_type") == "audio"), "channels");
            return new AudioStreamPlan(Number(s, "index"), channels, Text(s, "codec_name"), Number(s, "sample_rate"), Value(s, "start_time"), Value(s, "duration"));
        }).ToArray();
        if (audio.Any(a => a.Channels <= 0) || audio.Sum(a => a.Channels) > 8) throw new MediaMismatchException("Audio mapping requires known channel counts and at most eight total channels; no downmix or channel discard is allowed");
        var start = Value(video, "start_time");
        var convertAudio = audio.Any(a => a.Codec is not ("pcm_s16le" or "pcm_s24le") || a.SampleRate != 48000 || Math.Abs(a.Start - start) > 1d / 48000 || a.Duration > 0 && Math.Abs(a.Duration - duration) > 1d / 48000);
        var copy = Text(video, "codec_name") == "h264" && Number(video, "width") == 1920 && Number(video, "height") == 1080 &&
            Math.Abs(Rational(Text(video, "avg_frame_rate")) - 50) < .0001 && Math.Abs(nominal - 50) < .0001 && field == "progressive" && Text(video, "pix_fmt") == "yuv422p10le" &&
            Text(video, "profile") == "High 4:2:2 Intra" && Text(video, "sample_aspect_ratio") is "" or "N/A" or "1:1";
        if (copy)
        {
            try
            {
                await runner.RunBinaryAsync(options.Media.FfmpegPath, ["-v", "error", "-nostdin", "-i", path, "-map", $"0:{index}", "-frames:v", "1", "-an", "-c:v", "copy", "-bsf:v", "h264_mp4toannexb", "-f", "h264", "pipe:1"], options.Media.TimeoutSeconds,
                    async (stream, token) => { var unit = new byte[AvciValidator.FrameBytes]; await stream.ReadExactlyAsync(unit, token); AvciValidator.ValidateFrame(unit); }, ct);
            }
            catch (Exception ex) when (ex is MediaMismatchException or EndOfStreamException) { copy = false; }
        }
        var tc = Tag(format, "timecode"); if (string.IsNullOrWhiteSpace(tc)) tc = Tag(video, "timecode");
        var timecode = await ResolveTimecodeAsync(path, tc, rate, ct); var warnings = new List<string>();
        if (timecode.Warning is not null) warnings.Add(timecode.Warning);
        var matrix = Text(video, "color_space");
        if (matrix is "" or "unknown" or "unspecified")
        {
            matrix = Text(video, "pix_fmt").Contains("rgb", StringComparison.Ordinal) || Text(video, "pix_fmt").StartsWith("gbr", StringComparison.Ordinal) ? "gbr" : Number(video, "height") >= 720 ? "bt709" : "bt601";
            if (!copy) warnings.Add("Untagged SDR color matrix: assuming " + matrix + ".");
        }
        if (matrix is not ("bt709" or "bt601" or "smpte170m" or "bt470bg" or "fcc" or "gbr")) throw new MediaMismatchException("Unsupported SDR color matrix: " + matrix);
        var range = Text(video, "color_range") == "pc" || matrix == "gbr" ? "full" : "limited";
        var summary = $"{Text(format, "format_name")} / {Text(video, "codec_name")} {Text(video, "profile")} {Number(video, "width")}x{Number(video, "height")} {rate.ToString("0.###", CultureInfo.InvariantCulture)}fps / {audio.Sum(a => a.Channels)}ch";
        return new(duration, rate, audio.Sum(a => a.Channels), copy && !convertAudio, audio.Length > 0, field is "tt" or "bb" or "tb" or "bt", timecode.OutputFrames, summary)
        { Preparation = new(index, copy, convertAudio, audio, start, field, matrix is "smpte170m" or "bt470bg" ? "bt601" : matrix, range, timecode, warnings.ToArray(), Text(format, "format_name"), Text(video, "codec_name"), Number(video, "width"), Number(video, "height"), Text(video, "profile"), primaries, transfer) };
    }
}
