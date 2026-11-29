using System.Text.Json;
using MediaTaxi.Configuration;
using MediaTaxi.Media;
using MediaTaxi.Storage;

namespace MediaTaxi.Tests;

public sealed class RequiresXdcamAttribute : FactAttribute
{
    public RequiresXdcamAttribute() { if (!File.Exists(Environment.GetEnvironmentVariable("MEDIATAXI_XDCAM_MEDIA"))) Skip = "Set MEDIATAXI_XDCAM_MEDIA for offline production XDCAM qualification"; }
}

public sealed class BroadIngestTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "taxi-broad-" + Guid.NewGuid().ToString("N"));
    public BroadIngestTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);
    private string PathFor(string name) => Path.Combine(root, name);
    private static TaxiOptions Options(bool enabled = true) => new() { Media = new() { FfmpegPath = Environment.GetEnvironmentVariable("MEDIATAXI_FFMPEG")!, FfprobePath = Environment.GetEnvironmentVariable("MEDIATAXI_FFPROBE")!, AllowNormalization = enabled, Threads = 4, TimeoutSeconds = 300 } };
    private static readonly MediaProcessRunner Runner = new();

    [Theory]
    [InlineData("", 50, "Missing", 0)]
    [InlineData("00:00:00:00", 50, "Valid", 0)]
    [InlineData("00:00:00:00", 0, "Valid", 0)]
    [InlineData("broken", 25, "Corrupted", 0)]
    [InlineData("00:00:00:99", 25, "Corrupted", 0)]
    [InlineData("00:10:00;00", 29.97002997002997, "Valid", 30000)]
    [InlineData("00:10:00;00", 59.94005994005994, "Valid", 30000)]
    [InlineData("00:01:00;00", 29.97002997002997, "Corrupted", 0)]
    public async Task TimecodeFallbackIsExplicitAndSurvivesSerialization(string text, double rate, string status, long frames)
    {
        var resolved = await MediaInspector.ResolveTimecodeAsync("example.mov", text, rate, default);
        Assert.Equal(status, resolved.Status); Assert.Equal(frames, resolved.OutputFrames);
        var plan = new PreparationPlan(0, false, false, [], 0, "progressive", "bt709", "limited", resolved, resolved.Warning is null ? [] : [resolved.Warning], "mxf", "h264", 1920, 1080, "High 4:2:2 Intra");
        var probe = new MediaProbe(30, 50, 2, false, true, false, frames, "") { Preparation = plan };
        var restored = JsonSerializer.Deserialize<MediaProbe>(JsonSerializer.Serialize(probe, JobStore.JsonOptions), JobStore.JsonOptions)!;
        var label = SourceFormatLabel.Format(restored, "");
        Assert.StartsWith("MXF/ Intra 1920x1080 50fps / 2ch / Dur: 0:30", label);
        Assert.Equal(status == "Valid" ? "" : status == "Missing" ? " / Missing TC!" : " / Corrupted TC!", label["MXF/ Intra 1920x1080 50fps / 2ch / Dur: 0:30".Length..]);
    }

    private async Task<string> MakeAsync(bool native, bool compressed = false, bool mixed = false)
    {
        var source = PathFor(native ? "native.mxf" : "input.mov");
        var tones = string.Join('|', Enumerable.Range(0, 8).Select(i => $"0.05*sin(2*PI*{300 + i * 100}*t)"));
        var args = new List<string> { "-v", "error", "-nostdin", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=" + (native ? "50" : "25"), "-f", "lavfi", "-i", "aevalsrc=" + tones + ":s=48000:d=0.4", "-t", "0.4" };
        var groups = mixed ? new[] { 2, 1, 2, 3 } : Enumerable.Repeat(1, 8).ToArray();
        var graph = new List<string>(); var first = 0;
        for (var i = 0; i < groups.Length; i++)
        {
            graph.Add($"[1:a]pan={groups[i]}c|" + string.Join('|', Enumerable.Range(0, groups[i]).Select(c => $"c{c}=c{first + c}")) + $"[a{i}]"); first += groups[i];
        }
        args.AddRange(["-filter_complex", string.Join(';', graph), "-map", "0:v:0"]);
        for (var i = 0; i < groups.Length; i++) args.AddRange(["-map", $"[a{i}]"]);
        args.AddRange(["-c:v", "libx264", "-threads", "2", "-pix_fmt", native ? "yuv422p10le" : "yuv420p"]);
        if (native) args.AddRange(["-profile:v", "high422", "-x264-params", "avcintra-class=100"]);
        args.AddRange(["-c:a", compressed ? "aac" : "pcm_s24le"]);
        if (compressed) args.AddRange(["-ar", "44100"]);
        args.Add(source); await Runner.RunAsync(Options().Media.FfmpegPath, args, 120, default); return source;
    }

    private async Task VerifyChannelsAsync(string source, MediaInspection inspection, string wave)
    {
        var channel = 0;
        foreach (var stream in inspection.Probe!.Preparation!.Audio)
        for (var c = 0; c < stream.Channels; c++, channel++)
        {
            var reference = await Runner.RunAsync(Options().Media.FfmpegPath, ["-v", "error", "-i", source, "-map", $"0:{stream.Index}", "-af", $"pan=mono|c0=c{c}", "-c:a", "pcm_s32le", "-f", "hash", "-hash", "sha256", "-"], 120, default);
            var actual = await Runner.RunAsync(Options().Media.FfmpegPath, ["-v", "error", "-i", wave, "-map", "0:a", "-af", $"pan=mono|c0=c{channel}", "-c:a", "pcm_s32le", "-f", "hash", "-hash", "sha256", "-"], 120, default);
            Assert.Equal(reference.StandardOutput.Trim(), actual.StandardOutput.Trim());
        }
    }

    [RequiresFfmpeg]
    public async Task EightMonoNativeTracksRemainLosslessWithTranscodingDisabled()
    {
        var source = await MakeAsync(true); var service = new MediaService(Options(false)); var inspection = await service.InspectAsync(source, default);
        Assert.True(inspection.Native); Assert.Equal(8, inspection.Probe!.AudioChannels);
        var clip = PathFor("native.clip"); await service.WrapSourceAsync(source, inspection, PathFor("work"), clip, Guid.NewGuid().ToString("N"), null, default);
        var recovered = await ClipTestSupport.ExtractAsync(clip, PathFor("extract"), default);
        await VerifyChannelsAsync(source, inspection, recovered.AudioPath);
        Assert.Empty(Directory.GetFiles(PathFor("work"), "*.h264"));
    }

    [RequiresFfmpeg]
    public async Task MixedStreamsTranscodeWithExactChannelOrderAndSelectedProxyChannels()
    {
        var source = await MakeAsync(false, mixed: true); var service = new MediaService(Options()); var inspection = await service.InspectAsync(source, default);
        Assert.False(inspection.Native); Assert.Equal(8, inspection.Probe!.AudioChannels);
        await Assert.ThrowsAsync<MediaMismatchException>(() => new MediaService(Options(false)).WrapSourceAsync(source, inspection, PathFor("off"), PathFor("off.clip"), Guid.NewGuid().ToString("N"), null, default));
        var clip = PathFor("mixed.clip"); var result = await service.WrapSourceAsync(source, inspection, PathFor("work"), clip, Guid.NewGuid().ToString("N"), null, default);
        Assert.Equal(20, result.FrameCount); var extracted = await ClipTestSupport.ExtractAsync(clip, PathFor("extract"), default);
        await VerifyChannelsAsync(source, inspection, extracted.AudioPath);
        var options = Options(); options.Proxy.Channels = [7, 8]; var proxy = PathFor("preview.mp4");
        await new MediaService(options).CreateSourceProxyAsync(source, inspection, result.FrameCount, proxy, Guid.NewGuid().ToString("N"), null, default);
        var pcm = PathFor("preview.wav"); await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-i", proxy, "-vn", "-c:a", "pcm_s32le", pcm], 60, default);
        var info = PcmWave.ReadInfo(pcm); var bytes = await File.ReadAllBytesAsync(pcm);
        double Power(int ch, int hz) { double sin = 0, cos = 0; for (var i = 1000; i < Math.Min(info.Samples, 15000); i++) { var value = BitConverter.ToInt32(bytes, (int)info.DataOffset + (i * 2 + ch) * 4) / 2147483648d; sin += value * Math.Sin(2 * Math.PI * hz * i / 48000); cos += value * Math.Cos(2 * Math.PI * hz * i / 48000); } return sin * sin + cos * cos; }
        Assert.True(Power(0, 900) > 10 * Power(0, 300)); Assert.True(Power(1, 1000) > 10 * Power(1, 400));
    }

    [RequiresFfmpeg]
    public async Task NativeVideoWithCompressedAudioCopiesVideoAndRequiresOptIn()
    {
        var source = await MakeAsync(true); var remux = PathFor("audio-only.nut");
        await Runner.RunAsync(Options().Media.FfmpegPath, ["-v", "error", "-i", source, "-map", "0:v", "-map", "0:a", "-c:v", "copy", "-c:a", "aac", "-ar", "44100", remux], 60, default);
        var service = new MediaService(Options()); var inspection = await service.InspectAsync(remux, default);
        Assert.False(inspection.Native); Assert.True(inspection.Probe!.CopyVideo);
        var result = await service.WrapSourceAsync(remux, inspection, PathFor("work"), PathFor("audio.clip"), Guid.NewGuid().ToString("N"), null, default);
        Assert.Equal(20, result.FrameCount); Assert.Empty(Directory.GetFiles(PathFor("work"), "*.h264"));
        var extracted = await ClipTestSupport.ExtractAsync(PathFor("audio.clip"), PathFor("extract"), default);
        var reference = PathFor("reference.h264"); await Runner.RunAsync(Options().Media.FfmpegPath, ["-v", "error", "-i", remux, "-map", "0:v", "-c:v", "copy", "-an", "-bsf:v", "h264_mp4toannexb", "-f", "h264", reference], 60, default);
        Assert.Equal(await File.ReadAllBytesAsync(reference), await File.ReadAllBytesAsync(extracted.VideoPath));
    }

    [RequiresXdcam]
    public async Task ActualXdcamProduces1552DecodableFramesEightExactPcmChannelsAndProxy()
    {
        var source = Environment.GetEnvironmentVariable("MEDIATAXI_XDCAM_MEDIA")!;
        var original = await FileOperations.HashAsync(source, default); var options = Options(); var service = new MediaService(options);
        var inspection = await service.InspectAsync(source, default); Assert.False(inspection.Native); Assert.Equal(8, inspection.Probe!.AudioChannels);
        Assert.Equal("tt", inspection.Probe.Preparation!.FieldOrder); Assert.Equal("Valid", inspection.Probe.Preparation.Timecode.Status);
        var clip = PathFor("xdcam.clip"); var wrapped = await service.WrapSourceAsync(source, inspection, PathFor("work"), clip, Guid.NewGuid().ToString("N"), null, default);
        Assert.Equal(1552, wrapped.FrameCount); var extracted = await ClipTestSupport.ExtractAsync(clip, PathFor("extract"), default);
        Assert.Equal(0, extracted.TimecodeStartFrames); await VerifyChannelsAsync(source, inspection, extracted.AudioPath);
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-xerror", "-threads", "4", "-i", extracted.VideoPath, "-f", "null", "-"], 300, default);
        var proxy = PathFor("xdcam.mp4"); await service.CreateSourceProxyAsync(source, inspection, wrapped.FrameCount, proxy, Guid.NewGuid().ToString("N"), null, default);
        Assert.Equal(original, await FileOperations.HashAsync(source, default));
    }

    [RequiresFfmpeg]
    public async Task AudioOffsetsAndShortTracksAreAlignedIndividuallyBeforeJoining()
    {
        var source = PathFor("offset.mov"); var options = Options();
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25:duration=1", "-itsoffset", "0.1", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100:duration=0.9", "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=0.2", "-map", "0:v", "-map", "1:a", "-map", "2:a", "-c:v", "libx264", "-threads", "2", "-c:a", "pcm_s24le", source], 60, default);
        var service = new MediaService(options); var inspection = await service.InspectAsync(source, default);
        Assert.True(inspection.Probe!.Preparation!.ConvertAudio);
        await service.WrapSourceAsync(source, inspection, PathFor("work"), PathFor("offset.clip"), Guid.NewGuid().ToString("N"), null, default);
        var extracted = await ClipTestSupport.ExtractAsync(PathFor("offset.clip"), PathFor("extract"), default);
        var info = PcmWave.ReadInfo(extracted.AudioPath); var data = await File.ReadAllBytesAsync(extracted.AudioPath);
        double Energy(int channel, int start, int end) { double sum = 0; for (var i = start; i < end; i++) sum += Math.Abs((long)BitConverter.ToInt32(data, (int)info.DataOffset + (i * 8 + channel) * 4)); return sum; }
        Assert.Equal(48000, info.Samples); Assert.Equal(0, Energy(0, 0, 3800)); Assert.True(Energy(0, 7200, 8000) > 0);
        Assert.Equal(0, Energy(1, 15000, 16000)); Assert.True(Energy(0, 15000, 16000) > 0);
    }

    [RequiresFfmpeg]
    public async Task ExcessChannelsHdrAndCorruptionProduceSpecificFailures()
    {
        var source = await MakeAsync(false); var options = Options(); var service = new MediaService(options);
        var tooMany = PathFor("nine.mov");
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-i", source, "-map", "0", "-map", "0:a:0", "-c", "copy", tooMany], 60, default);
        Assert.Contains("eight total", (await Assert.ThrowsAsync<MediaMismatchException>(() => service.InspectAsync(tooMany, default))).Message);
        var hdr = PathFor("hdr.mov");
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-i", source, "-map", "0", "-c", "copy", "-bsf:v", "h264_metadata=colour_primaries=9:transfer_characteristics=16:matrix_coefficients=9", hdr], 60, default);
        Assert.Contains("HDR", (await Assert.ThrowsAsync<MediaMismatchException>(() => service.InspectAsync(hdr, default))).Message);
        var p3 = PathFor("wide-gamut.mov");
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-i", source, "-map", "0", "-c", "copy", "-bsf:v", "h264_metadata=colour_primaries=12:transfer_characteristics=1:matrix_coefficients=1", p3], 60, default);
        Assert.Contains("wide-gamut", (await Assert.ThrowsAsync<MediaMismatchException>(() => service.InspectAsync(p3, default))).Message);
        var broken = PathFor("broken.mxf"); await File.WriteAllTextAsync(broken, "not media");
        await Assert.ThrowsAsync<MediaProcessException>(() => service.InspectAsync(broken, default));
    }

    [RequiresFfmpeg]
    public async Task AnamorphicSdrAndVariableRateInputsProduceSquarePixel50FpsVideo()
    {
        var options = Options(); var source = PathFor("anamorphic.mov");
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=720x576:rate=25:duration=0.4", "-vf", "setsar=16/15,select='not(eq(n,3))'", "-fps_mode", "vfr", "-an", "-c:v", "libx264", "-threads", "2", source], 60, default);
        var service = new MediaService(options); var inspection = await service.InspectAsync(source, default); Assert.False(inspection.Native);
        var clip = PathFor("converted.clip"); var wrapped = await service.WrapSourceAsync(source, inspection, PathFor("work"), clip, Guid.NewGuid().ToString("N"), null, default);
        Assert.Equal(20, wrapped.FrameCount); var extracted = await ClipTestSupport.ExtractAsync(clip, PathFor("extract"), default);
        var black = PathFor("border.gray"); await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-i", extracted.VideoPath, "-frames:v", "1", "-vf", "crop=64:64:80:80,format=gray", "-f", "rawvideo", black], 60, default);
        Assert.All(await File.ReadAllBytesAsync(black), b => Assert.InRange(b, 0, 2));
        var result = await Runner.RunAsync(options.Media.FfprobePath, ["-v", "error", "-show_entries", "stream=sample_aspect_ratio,r_frame_rate,color_primaries,color_transfer,color_space", "-of", "json", extracted.VideoPath], 60, default);
        using var json = JsonDocument.Parse(result.StandardOutput); var video = json.RootElement.GetProperty("streams")[0];
        // Raw AVC-Intra lacks container timestamps; the qualified clip header owns its 50 Hz edit rate.
        Assert.Equal("1:1", video.GetProperty("sample_aspect_ratio").GetString()); Assert.Equal(20, (await FlatClip.ReadInfoAsync(clip)).FrameCount); Assert.Equal("bt709", video.GetProperty("color_primaries").GetString());
    }

    [RequiresFfmpeg]
    public async Task BottomFieldFirstMpeg2ConvertsAtFieldRate()
    {
        var options = Options(); var source = PathFor("bff.mxf");
        await Runner.RunAsync(options.Media.FfmpegPath, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=25:duration=0.2", "-vf", "setfield=bff", "-an", "-c:v", "mpeg2video", "-threads", "2", "-pix_fmt", "yuv422p", "-flags", "+ildct+ilme", "-b:v", "50M", "-field_order", "bb", source], 60, default);
        var service = new MediaService(options); var inspection = await service.InspectAsync(source, default);
        Assert.True(inspection.Probe!.Interlaced); Assert.Contains(inspection.Probe.Preparation!.FieldOrder, new[] { "bb", "tb" });
        var fields = await Runner.RunAsync(options.Media.FfprobePath, ["-v", "error", "-read_intervals", "%+#1", "-select_streams", "v", "-show_frames", "-show_entries", "frame=top_field_first", "-of", "json", source], 60, default);
        using var frameJson = JsonDocument.Parse(fields.StandardOutput); Assert.Equal(0, frameJson.RootElement.GetProperty("frames")[0].GetProperty("top_field_first").GetInt32());
        var result = await service.WrapSourceAsync(source, inspection, PathFor("work"), PathFor("bff.clip"), Guid.NewGuid().ToString("N"), null, default);
        Assert.Equal(10, result.FrameCount);
    }
}
