using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Desktop;

internal sealed class MainForm : Form
{
    private readonly string configPath;
    private readonly ActivityFeed activity;
    private readonly ServiceClient runtime;
    private readonly SettingsPanel settings;
    private readonly StatusPanel status;
    private readonly NotifyIcon tray;
    private readonly ApplicationFooter footer;
    private Icon windowBrand = BrandAssets.LoadIcon(32), trayBrand = BrandAssets.LoadIcon(16);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private bool operation, allowClose, notified;
    private string? displayedHash;
    public MainForm(string configPath, ActivityFeed activity, string? initialError)
    {
        this.configPath = configPath; this.activity = activity; runtime = new(configPath, activity);
        Text = "Media Taxi Ingest " + AppVersion.Current; Icon = windowBrand;
        AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Segoe UI", 9); Size = new Size(1100, 720); MinimumSize = new Size(800, 550);
        StartPosition = FormStartPosition.CenterScreen;
        var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = "Administration tabs" };
        status = new(activity, () => ShellActions.Dashboard(runtime.ActiveOptions), () =>
        {
            var folder = runtime.ActiveOptions?.FileLog.Directory ?? Path.Combine(Path.GetDirectoryName(configPath)!, "runtime/logs"); ShellActions.Open(folder);
        }, () => ShellActions.Open(configPath));
        settings = new(configPath, activity);
        var statusTab = new TabPage("Status"); statusTab.Controls.Add(status); tabs.TabPages.Add(statusTab);
        var settingsTab = new TabPage("Settings"); settingsTab.Controls.Add(settings); tabs.TabPages.Add(settingsTab);
        footer = new(async () => { if (!operation && !settings.IsBusy) await settings.SaveAsync(); },
            async () => { if (!operation && !settings.IsBusy) await settings.RequestReloadAsync(); }, RestartAsync, () => ExitAsync());
        Controls.Add(tabs); Controls.Add(footer);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Media Taxi", null, (_, _) => Restore());
        menu.Items.Add("Open Dashboard", null, (_, _) => ShellActions.Dashboard(runtime.ActiveOptions));
        menu.Items.Add("Exit", null, async (_, _) => await ExitAsync());
        tray = new NotifyIcon { Icon = trayBrand, Text = "Media Taxi — Starting", ContextMenuStrip = menu, Visible = true };
        DpiChanged += (_, e) => UpdateBrandingDpi(e.DeviceDpiNew);
        tray.DoubleClick += (_, _) => Restore();
        timer.Tick += (_, _) => RefreshStatus();
        Shown += async (_, _) =>
        {
            UpdateBrandingDpi(DeviceDpi);
            var area = Screen.FromControl(this).WorkingArea; Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            await settings.ReloadAsync(); timer.Start();
            if (initialError is null) runtime.Start();
            else activity.Write("Configuration", initialError, LogLevel.Error);
        };
        FormClosing += async (_, e) =>
        {
            if (allowClose) return;
            // Signing out must never wait on settings dialogs or a service restart operation.
            if (e.CloseReason == CloseReason.WindowsShutDown) { allowClose = true; return; }
            e.Cancel = true;
            if (e.CloseReason == CloseReason.UserClosing)
            {
                Hide();
                if (!notified) { notified = true; tray.ShowBalloonTip(3000, "Media Taxi keeps running", "Use the tray menu to open the window or exit.", ToolTipIcon.Info); }
            }
            else await ExitAsync(confirm: e.CloseReason != CloseReason.WindowsShutDown);
        };
        FormClosed += (_, _) => { timer.Stop(); timer.Dispose(); runtime.Dispose(); tray.Visible = false; tray.Dispose(); menu.Dispose(); };
    }
    private void UpdateBrandingDpi(int dpi)
    {
        var nextWindow = BrandAssets.LoadIcon(BrandAssets.Pixels(32, dpi));
        var nextTray = BrandAssets.LoadIcon(BrandAssets.Pixels(16, dpi));
        Icon = nextWindow; tray.Icon = nextTray;
        windowBrand.Dispose(); trayBrand.Dispose(); windowBrand = nextWindow; trayBrand = nextTray;
        footer.UpdateBrandingDpi(dpi);
    }
    protected override void Dispose(bool disposing)
    {
        // A form can also be disposed without ever having been shown.
        if (disposing) { tray.Visible = false; tray.Dispose(); windowBrand.Dispose(); trayBrand.Dispose(); }
        base.Dispose(disposing);
    }
    private void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    public void RestoreWindow() => Restore();
    public Task<bool> PrepareUpdateAsync()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() =>
        {
            if (operation || settings.IsBusy || settings.IsDirty)
            { Restore(); activity.Write("Update", "Update blocked: save or discard unsaved settings and finish any current dialog, then run the update again.", LogLevel.Warning); completion.TrySetResult(false); return; }
            // Reply before disposing the window/pipe. The updater also waits for this process to exit.
            completion.TrySetResult(true); allowClose = true;
            var closeTimer = new System.Windows.Forms.Timer { Interval = 300 };
            closeTimer.Tick += (_, _) => { closeTimer.Stop(); closeTimer.Dispose(); Close(); }; closeTimer.Start();
        });
        return completion.Task;
    }
    private void RefreshStatus()
    {
        if (runtime.ActiveConfigurationHash is { } hash && hash != displayedHash) { displayedHash = hash; settings.Applied(hash); }
        var view = runtime.SystemStatus;
        if (runtime.ActiveOptions is { } options) status.Zone = TimeZoneInfo.FindSystemTimeZoneById(options.Web.TimeZone);
        status.RefreshEvents();
        var state = runtime.State == "Running" ? view?.ProcessingReady == true ? "Running" : "Processing paused" : runtime.State;
        footer.RefreshStatus(state, runtime.Snapshot?.UptimeSeconds, settings.RestartRequired, operation || settings.IsBusy, settings.CanSave);
        tray.Text = "Media Taxi — " + state;
    }
    private async Task RunOperationAsync(Func<Task> action)
    {
        if (operation) return;
        operation = true; RefreshStatus();
        try { await Task.Run(action); }
        catch (Exception ex) { activity.Write("System", ex.Message, LogLevel.Error, ex.ToString()); MessageBox.Show(this, ex.Message, "Media Taxi", MessageBoxButtons.OK, MessageBoxIcon.Error); Restore(); }
        finally { operation = false; RefreshStatus(); }
    }
    private async Task RestartAsync()
    {
        if (operation || settings.IsBusy || !await settings.ResolveDraftAsync("restarting")) return;
        try { await Task.Run(() => OptionsLoader.Load(configPath)); }
        catch (Exception ex) { activity.Write("Configuration", "Restart cancelled: " + ex.Message, LogLevel.Error, ex.ToString()); MessageBox.Show(this, ex.Message, "Invalid saved settings"); return; }
        var workers = runtime.SystemStatus?.Workers.Values.Sum() ?? 0;
        if (MessageBox.Show(this, $"Restart using the saved INI?\n{workers} active workers will be stopped. Interrupted stages resume through normal recovery; finished destination attempts are not repeated.", "Restart Media Taxi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await RunOperationAsync(async () => { activity.Write("System", "Administrator requested restart."); await runtime.RestartAsync(); });
        if (runtime.State == "Running" && runtime.ActiveConfigurationHash is { } hash) settings.Applied(hash);
    }
    private async Task ExitAsync(bool confirm = true)
    {
        if (operation || settings.IsBusy) return;
        var draft = settings.IsDirty;
        if (confirm && !await settings.ResolveDraftAsync("closing the management window")) return;
        if (confirm && !draft && MessageBox.Show(this, "Close the management window? The Windows service, ingest and dashboard keep running.", "Exit Media Taxi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        allowClose = true; Close();
    }
}
