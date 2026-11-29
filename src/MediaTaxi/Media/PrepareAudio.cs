namespace MediaTaxi.Media;

public sealed partial class MediaService
{
    private async Task PrepareAudioAsync(string source, MediaProbe probe, long frames, string audio, CancellationToken ct)
    {
        if (!probe.HasAudio) { await WriteSilenceAsync(audio, frames * 960, ct); return; }
        var arguments = CommonArguments();
        arguments.AddRange(["-copyts", "-i", source, "-filter_complex", AudioPreparation.Graph(probe, frames), "-map", "[audio]", "-vn", "-c:a", "pcm_s32le", "-rf64", "auto", audio]);
        await runner.RunAsync(options.Media.FfmpegPath, arguments, options.Media.TimeoutSeconds, ct);
        var info = PcmWave.ReadInfo(audio);
        if (info.Samples != frames * 960) throw new MediaMismatchException($"Audio/video duration mismatch: expected {frames * 960} PCM samples, got {info.Samples}");
        await QuantizeAudioAsync(audio, info, ct);
    }
}
