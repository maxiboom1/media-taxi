using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using MediaTaxi.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Desktop;

internal sealed class MainForm : Form
{
    private readonly string configPath;
    private readonly ActivityFeed activity;
    private readonly RuntimeController runtime;
    private readonly SettingsPanel settings;
    private readonly StatusPanel status;
    private readonly NotifyIcon tray;
    private readonly Label summary = new() { Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(6), AutoEllipsis = true, AccessibleName = "Runtime status" };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private bool operation, allowClose, notified;
    private string? displayedHash;
    public MainForm(string configPath, ActivityFeed activity, string? initialError)
    {
        this.configPath = configPath; this.activity = activity; runtime = new(configPath, activity);
        Text = "Media Taxi Ingest " + AppVersion.Current; Icon = SystemIcons.Application;
        AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Segoe UI", 9); Size = new Size(1100, 720); MinimumSize = new Size(800, 550);
        StartPosition = FormStartPosition.CenterScreen;
        var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = "Administration tabs" };
        status = new(activity, () => ShellActions.Dashboard(runtime.ActiveOptions), () =>
        {
            var folder = runtime.ActiveOptions?.FileLog.Directory ?? Path.Combine(Path.GetDirectoryName(configPath)!, "runtime/logs"); ShellActions.Open(folder);
        });
        settings = new(configPath, activity, RestartAsync);
        var statusTab = new TabPage("Status"); statusTab.Controls.Add(status); tabs.TabPages.Add(statusTab);
        var settingsTab = new TabPage("Settings"); settingsTab.Controls.Add(settings); tabs.TabPages.Add(settingsTab);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 32 };
        var exit = new Button { Text = "Exit", Dock = DockStyle.Right, Width = 75, AccessibleName = "Exit Media Taxi" }; exit.Click += async (_, _) => await ExitAsync();
        summary.Dock = DockStyle.Fill; footer.Controls.Add(summary); footer.Controls.Add(exit);
        Controls.Add(tabs); Controls.Add(footer);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Media Taxi", null, (_, _) => Restore());
        menu.Items.Add("Open Dashboard", null, (_, _) => ShellActions.Dashboard(runtime.ActiveOptions));
        menu.Items.Add("Exit", null, async (_, _) => await ExitAsync());
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Media Taxi — Starting", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => Restore();
        timer.Tick += (_, _) => RefreshStatus();
        Shown += async (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea; Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            await settings.ReloadAsync(); timer.Start();
            if (initialError is null) await RunOperationAsync(runtime.StartAsync);
            else activity.Write("Configuration", initialError, LogLevel.Error);
        };
        FormClosing += async (_, e) =>
        {
            if (allowClose) return;
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing)
            {
                Hide();
                if (!notified) { notified = true; tray.ShowBalloonTip(3000, "Media Taxi keeps running", "Use the tray menu to open the window or exit.", ToolTipIcon.Info); }
            }
            else await ExitAsync(confirm: e.CloseReason != CloseReason.WindowsShutDown);
        };
        FormClosed += (_, _) => { timer.Stop(); timer.Dispose(); tray.Visible = false; tray.Dispose(); menu.Dispose(); };
    }
    private void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    public void RestoreWindow() => Restore();
    private void RefreshStatus()
    {
        runtime.RefreshState();
        if (runtime.ActiveConfigurationHash is { } hash && hash != displayedHash) { displayedHash = hash; settings.Applied(hash); }
        var view = runtime.View?.GetSystem();
        if (runtime.ActiveOptions is { } options) status.Zone = TimeZoneInfo.FindSystemTimeZoneById(options.Web.TimeZone);
        status.RefreshEvents();
        var state = runtime.State == "Running" ? view?.ProcessingReady == true ? "Running" : "Processing paused" : runtime.State;
        summary.Text = state + (view is null ? "" : $" | Queued {view.QueueCount} | " + string.Join("  ", view.Workers.Select(w => w.Key + ": " + w.Value))) + (settings.RestartRequired ? " | Saved settings pending restart" : "") + " | X minimizes to tray";
        tray.Text = "Media Taxi — " + state;
    }
    private async Task RunOperationAsync(Func<Task> action)
    {
        if (operation) return;
        operation = true;
        try { await Task.Run(action); }
        catch (Exception ex) { activity.Write("System", ex.Message, LogLevel.Error, ex.ToString()); MessageBox.Show(this, ex.Message, "Media Taxi", MessageBoxButtons.OK, MessageBoxIcon.Error); Restore(); }
        finally { operation = false; RefreshStatus(); }
    }
    private async Task RestartAsync()
    {
        if (operation || !await settings.ResolveDraftAsync("restarting")) return;
        try { await Task.Run(() => OptionsLoader.Load(configPath)); }
        catch (Exception ex) { activity.Write("Configuration", "Restart cancelled: " + ex.Message, LogLevel.Error, ex.ToString()); MessageBox.Show(this, ex.Message, "Invalid saved settings"); return; }
        var workers = runtime.View?.GetSystem().Workers.Values.Sum() ?? 0;
        if (MessageBox.Show(this, $"Restart using the saved INI?\n{workers} active workers will be stopped. Interrupted stages resume through normal recovery; finished destination attempts are not repeated.", "Restart Media Taxi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await RunOperationAsync(async () => { activity.Write("System", "Administrator requested restart."); await runtime.RestartAsync(); });
        if (runtime.State == "Running" && runtime.ActiveConfigurationHash is { } hash) settings.Applied(hash);
    }
    private async Task ExitAsync(bool confirm = true)
    {
        if (operation) return;
        var draft = settings.IsDirty;
        if (confirm && !await settings.ResolveDraftAsync("exiting and stopping ingest")) return;
        if (confirm && !draft && MessageBox.Show(this, "Exit Media Taxi and stop ingest, proxies and the dashboard?", "Exit Media Taxi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await RunOperationAsync(runtime.StopAsync);
        if (runtime.State == "Stopped") { allowClose = true; Close(); }
    }
}
