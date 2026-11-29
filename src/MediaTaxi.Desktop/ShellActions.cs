using System.Diagnostics;
using MediaTaxi.Configuration;

namespace MediaTaxi.Desktop;

internal static class ShellActions
{
    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Could not open", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
    public static void Dashboard(TaxiOptions? options)
    {
        if (options is null) return;
        var uri = new UriBuilder(options.Web.Listen);
        if (uri.Host is "0.0.0.0" or "::" or "[::]") uri.Host = "localhost";
        Open(uri.Uri.AbsoluteUri);
    }
}
