using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;

namespace MediaTaxi.Hosting;

public static class StartupSummary
{
    public static void Write(ActivityFeed feed, TaxiOptions o)
    {
        feed.Write("System", $"Media Taxi {AppVersion.Current}; INI: {o.ConfigPath}");
        feed.Write("Format", "Native target: AVC-Intra 100, 1920x1080p50, 10-bit 4:2:2; 48 kHz PCM; eight output channels.");
        feed.Write("Workers", $"Native/probe {o.Workers.Native}; normalization {o.Workers.Normalize}; proxy {o.Workers.Proxy}; copies {o.Workers.Copy}; per destination {o.Workers.CopiesPerDestination}.");
        feed.Write("Media", $"Normalization {(o.Media.AllowNormalization ? "enabled" : "disabled")}; FFmpeg threads {o.Media.Threads}; timeout {o.Media.TimeoutSeconds}s.");
        feed.Write("Proxy", $"{o.Proxy.Codec} {o.Proxy.Width}x{o.Proxy.Height} {o.Proxy.Fps}fps; {o.Proxy.RateControl}; bitrate {o.Proxy.VideoBitrate}; CRF {o.Proxy.Crf}; audio {o.Proxy.AudioBitrate}; channels {string.Join(',', o.Proxy.Channels)}; hires priority {o.Proxy.DeferWhileHiresBusy}.");
        foreach (var d in o.Destinations) feed.Write("Destination", $"{d.Name} ({d.Id}): {d.Path}; OGP {d.Host}:{d.Port}; inventory {d.InventoryFolder}.");
        foreach (var (name, path) in new[] { ("Watch",o.Folders.Watch),("Finished",o.Folders.Finished),("Failed",o.Folders.Failed),("Duplicates",o.Folders.Duplicates),("Proxy",o.Folders.Proxy),("Cache",o.Folders.Work),("State",o.Folders.State) }) feed.Write("Folders", $"{name}: {path}");
        feed.Write("Cache", $"Quota {o.Cache.MaxGiB} GiB; free reserve {o.Cache.MinFreeGiB} GiB.");
        feed.Write("System", $"Dashboard {o.Web.Listen}; time zone {o.Web.TimeZone}; stability {o.Timing.StabilitySeconds}s; reconciliation {o.Timing.ReconcileSeconds}s.");
        foreach (var warning in o.Warnings) feed.Write("Configuration", warning, Microsoft.Extensions.Logging.LogLevel.Warning);
    }
}
