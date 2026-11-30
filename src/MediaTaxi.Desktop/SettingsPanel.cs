using MediaTaxi.Configuration;
using MediaTaxi.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Desktop;

internal sealed partial class SettingsPanel : UserControl
{
    private readonly string configPath, template;
    private readonly ActivityFeed activity;
    private readonly ListBox categories = new() { Dock = DockStyle.Left, Width = 170, IntegralHeight = false, AccessibleName = "Settings categories" };
    private readonly Panel editor = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12), AccessibleName = "Settings fields" };
    private readonly Label notice = new() { AutoSize = false, Dock = DockStyle.Top, Height = 58, AutoEllipsis = true, Padding = new Padding(8), AccessibleName = "Settings state" };
    private readonly ToolTip tips = new();
    private readonly IReadOnlyList<SettingField> catalog;
    private IniDocument? document;
    private bool busy;
    private string? activeHash;
    private string? selectedDestinationId;
    public bool IsBusy => busy;
    public bool CanSave => document is not null && !busy;
    public bool IsDirty => document?.IsDirty == true;
    public bool RestartRequired { get; private set; }
    public string? SavedTimeZone { get; private set; }
    public SettingsPanel(string path, ActivityFeed activity)
    {
        configPath = path; this.activity = activity; Dock = DockStyle.Fill;
        var templatePath = Path.Combine(AppContext.BaseDirectory, "media-taxi.example.ini");
        template = File.Exists(templatePath) ? File.ReadAllText(templatePath) : ""; catalog = SettingsCatalog.Read(template);
        categories.Items.AddRange(OperatorSettings.Categories.Cast<object>().ToArray());
        categories.SelectedIndexChanged += (_, _) => RenderCategory();
        Controls.Add(editor); Controls.Add(categories); Controls.Add(notice);
        categories.SelectedIndex = 0;
    }
    public async Task ReloadAsync()
    {
        SetBusy(true);
        try { document = await Task.Run(() => new IniDocument(configPath, template)); credentials.Clear(); RestartRequired = activeHash is not null && document.SavedTextHash != activeHash; SetNotice(RestartRequired ? "Saved settings; restart required to apply." : "Edit settings, then Save. Changes apply on Restart."); RenderCategory(); }
        catch (Exception ex)
        {
            document = null; Report(ex); editor.Controls.Clear();
            var recover = new Button { Text = "Open INI to correct configuration", AutoSize = true, Dock = DockStyle.Top };
            recover.Click += (_, _) => ShellActions.Open(configPath); editor.Controls.Add(recover);
        }
        finally { SetBusy(false); }
    }
    public async Task<bool> SaveAsync()
    {
        if (document is null || busy) return false;
        SetBusy(true);
        try
        {
            var options = await Task.Run(()=>credentials.Save(document)); RestartRequired = activeHash is null || document.SavedTextHash != activeHash; SavedTimeZone = options.Web.TimeZone; RenderCategory();
            activity.Write("Configuration", RestartRequired ? "INI saved; restart required. Running settings are unchanged." : "INI saved; these settings are already active."); SetNotice(RestartRequired ? "Saved — restart required" : "Saved settings are active."); return true;
        }
        catch (Exception ex) { Report(ex); return false; }
        finally { SetBusy(false); }
    }
    public async Task RequestReloadAsync()
    {
        if (!busy && (!IsDirty || MessageBox.Show("Discard unsaved edits and reload the INI?", "Reload settings", MessageBoxButtons.YesNo) == DialogResult.Yes)) await ReloadAsync();
    }
    public async Task<bool> ResolveDraftAsync(string action)
    {
        if (!IsDirty) return true;
        var result = MessageBox.Show($"Save unsaved settings before {action}?\nYes: save; No: discard edits; Cancel: keep working.", "Unsaved settings", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (result == DialogResult.Cancel) return false;
        if (result == DialogResult.Yes) return await SaveAsync();
        await ReloadAsync(); return true;
    }
    public void Applied(string hash) { activeHash = hash; RestartRequired = document is not null && document.SavedTextHash != hash; SetNotice(IsDirty ? "Unsaved changes — Save, then Restart to apply." : RestartRequired ? "Saved — restart required" : "Saved settings are active."); }
    private void SetNotice(string text) { notice.Text = configPath + Environment.NewLine + text; notice.ForeColor = SystemColors.ControlText; }
    private void Report(Exception ex) { notice.Text = configPath + Environment.NewLine + ex.Message; notice.ForeColor = Color.Firebrick; activity.Write("Configuration", ex.Message, LogLevel.Error, ex.ToString()); }
    private void SetBusy(bool value) { busy = value; editor.Enabled = !value; categories.Enabled = !value; }
    private void Changed(string key, string value) { document!.Set(key, value); SetNotice(IsDirty ? "Unsaved changes — Save, then Restart to apply." : "Edit settings, then Save."); }
    private void RenderCategory()
    {
        editor.SuspendLayout(); foreach (Control control in editor.Controls.Cast<Control>().ToArray()) control.Dispose(); editor.Controls.Clear();
        if (document is not null)
        {
            var name = categories.SelectedItem?.ToString() ?? "Folders";
            // Fill-docked destination tabs own their scrolling. Do not give the outer panel a second scrollbar.
            editor.AutoScroll = name != "Destinations";
            editor.AutoScrollPosition = Point.Empty;
            if (name == "Destinations") RenderDestinations();
            else RenderFields(OperatorSettings.Fields(name, catalog), editor);
        }
        editor.ResumeLayout();
    }
    protected override void Dispose(bool disposing) { if (disposing) tips.Dispose(); base.Dispose(disposing); }
}
