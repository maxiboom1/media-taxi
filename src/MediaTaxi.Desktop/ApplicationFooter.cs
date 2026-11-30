namespace MediaTaxi.Desktop;

internal sealed class ApplicationFooter : UserControl
{
    private readonly PictureBox logo = new() { Name = "brand-mark", AccessibleName = "Media Taxi", AccessibleRole = AccessibleRole.Graphic, TabStop = false, SizeMode = PictureBoxSizeMode.Zoom, Anchor = AnchorStyles.Left, BackColor = Color.Transparent, Margin = new Padding(6, 0, 8, 0) };
    private readonly Label state = new() { AutoSize = true, Anchor = AnchorStyles.Left, AccessibleName = "Runtime status", Margin = new Padding(0, 0, 8, 0) };
    private readonly Label restart = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, AccessibleName = "Restart required to apply", Text = "Restart required to apply", Visible = false };
    private readonly Button save, reload, restartButton, exit;
    private readonly ToolTip tips = new();

    public ApplicationFooter(Func<Task> saveAction, Func<Task> reloadAction, Func<Task> restartAction, Func<Task> exitAction)
    {
        Dock = DockStyle.Bottom; Height = 40;
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 3, 3, 3) };
        Button Add(string text, Func<Task> action)
        {
            var button = new Button { Text = text, Width = 70, Height = 28, AccessibleName = text == "Exit" ? "Exit Media Taxi" : text, Margin = new Padding(2, 0, 2, 0) };
            button.Click += async (_, _) => await action(); buttons.Controls.Add(button); return button;
        }
        save = Add("Save", saveAction); reload = Add("Reload", reloadAction); restartButton = Add("Restart", restartAction); exit = Add("Exit", exitAction);
        var labels = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        labels.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); labels.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); labels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        labels.Controls.Add(logo, 0, 0); labels.Controls.Add(state, 1, 0); labels.Controls.Add(restart, 2, 0); tips.SetToolTip(restart, restart.Text);
        Controls.Add(labels); Controls.Add(buttons);
        UpdateBrandingDpi(DeviceDpi);
    }

    internal void UpdateBrandingDpi(int dpi)
    {
        var replacement = BrandAssets.LoadMark(dpi); var previous = logo.Image;
        logo.Size = new Size(BrandAssets.Pixels(24, dpi), BrandAssets.Pixels(24, dpi));
        logo.Margin = new Padding(BrandAssets.Pixels(6, dpi), 0, BrandAssets.Pixels(8, dpi), 0);
        logo.Image = replacement; previous?.Dispose();
    }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateBrandingDpi(DeviceDpi); }

    public void RefreshStatus(string text, double? uptimeSeconds, bool restartRequired, bool busy, bool canSave)
    {
        var uptime = TimeSpan.FromSeconds(Math.Max(0, uptimeSeconds ?? 0));
        state.Text = text + (uptimeSeconds is null ? "" : $" ({(int)uptime.TotalDays} days, {uptime.Hours} hours, {uptime.Minutes} minutes)");
        restart.Visible = restartRequired;
        var pulse = SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast && Environment.TickCount64 / 1500 % 2 == 0;
        restart.ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : pulse ? Color.FromArgb(195, 94, 0) : Color.FromArgb(160, 72, 0);
        save.Enabled = !busy && canSave; reload.Enabled = restartButton.Enabled = exit.Enabled = !busy;
    }
    protected override void Dispose(bool disposing) { if (disposing) { tips.Dispose(); var image = logo.Image; logo.Image = null; image?.Dispose(); } base.Dispose(disposing); }
}
