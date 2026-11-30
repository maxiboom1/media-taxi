using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;

namespace MediaTaxi.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(arg => arg is "--prepare-production" or "--finish-production" or "--abort-production")) return ProductionConfiguration.Run(args);
        if (args.Contains("--version")) { Console.WriteLine("Media Taxi " + AppVersion.Current); return 0; }
        var index = Array.IndexOf(args, "--config");
        var path = Path.Combine(AppContext.BaseDirectory, "media-taxi.ini");
        string? error = null;
        if (index < 0 && !args.Contains("--version") && !args.Contains("--validate-config"))
        {
            try { path = ServiceRegistration.ConfigurationPath() ?? path; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { error = ex.Message; }
        }
        if (index >= 0)
        {
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal)) error = "--config requires a path.";
            else try { path = Path.GetFullPath(args[index + 1]); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { error = ex.Message; }
        }
        if (args.Contains("--validate-config"))
        {
            try { if (error is not null) throw new InvalidDataException(error); var options = OptionsLoader.Load(path); Console.WriteLine("Configuration valid: " + options.ConfigPath); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("Configuration error: " + ex.Message); return 2; }
        }
        ApplicationConfiguration.Initialize();
        using var instance = new SingleInstance(path);
        if (!instance.Owner) return 0;
        var feed = new ActivityFeed();
        Application.ThreadException += (_, e) => { feed.Write("GUI", e.Exception.Message, Microsoft.Extensions.Logging.LogLevel.Error, e.Exception.ToString()); MessageBox.Show(e.Exception.Message, "Media Taxi error", MessageBoxButtons.OK, MessageBoxIcon.Error); };
        using var form = new MainForm(path, feed, error);
        form.Shown += (_, _) => instance.Listen(() => { if (!form.IsDisposed) form.BeginInvoke(form.RestoreWindow); }, form.PrepareUpdateAsync);
        Application.Run(form);
        return 0;
    }
}
