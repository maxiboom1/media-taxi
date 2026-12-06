using MediaTaxi.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MediaTaxi.Desktop;

internal sealed class StatusPanel : UserControl
{
    private readonly ActivityFeed feed;
    private readonly ActivityList list = new() { Dock = DockStyle.Fill, View = View.Details, VirtualMode = true, FullRowSelect = true, HideSelection = false, Font = new Font("Consolas", 9), AccessibleName = "Live activity log" };
    private readonly TextBox detail = new() { Dock = DockStyle.Bottom, Height = 120, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, AccessibleName = "Selected event details" };
    private readonly ComboBox filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, AccessibleName = "Log filter" };
    private readonly CheckBox follow = new() { Text = "Auto-scroll", Checked = true, AutoSize = true };
    private List<ActivityEvent> visible = [];
    private long revision = -1, clearedThrough;
    private bool rebinding;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public TimeZoneInfo Zone { get => zone; set { if (zone.Id != value.Id) { zone = value; revision = -1; } } }
    private TimeZoneInfo zone = TimeZoneInfo.Local;
    public StatusPanel(ActivityFeed feed, Action dashboard, Action logs, Action openConfig)
    {
        this.feed = feed; Dock = DockStyle.Fill;
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(4), WrapContents = false };
        filter.Items.AddRange(["All", "Warnings", "Errors"]); filter.SelectedIndex = 0;
        tools.Controls.Add(filter); tools.Controls.Add(follow);
        void Button(string text, Action action) { var b = new Button { Text = text, AutoSize = true }; b.Click += (_, _) => action(); tools.Controls.Add(b); }
        Button("Copy selected", Copy); Button("Clear view", () => { clearedThrough = feed.Revision; revision = -1; RefreshEvents(); });
        Button("Open log folder", logs); Button("Open Dashboard", dashboard); Button("Open config file", openConfig);
        list.Columns.Add("Activity — select a line for full details", 2400);
        list.RetrieveVirtualItem += (_, e) =>
        {
            if (e.ItemIndex >= visible.Count) { e.Item = new ListViewItem(""); return; }
            var item = visible[e.ItemIndex];
            e.Item = new ListViewItem(item.Format(Zone)) { ForeColor = item.Severity >= LogLevel.Error ? Color.Firebrick : item.Severity == LogLevel.Warning ? Color.DarkGoldenrod : SystemColors.WindowText };
        };
        list.SelectedIndexChanged += (_, _) => { if (!rebinding) ShowDetails(); };
        list.ManualScroll += () => follow.Checked = false;
        filter.SelectedIndexChanged += (_, _) => { revision = -1; RefreshEvents(); };
        follow.CheckedChanged += (_, _) => { if (follow.Checked && visible.Count > 0) list.EnsureVisible(visible.Count - 1); };
        Controls.Add(list); Controls.Add(detail); Controls.Add(tools);
    }
    public void RefreshEvents()
    {
        var next = feed.Revision; if (revision == next) return; revision = next;
        var minimum = filter.SelectedIndex == 2 ? LogLevel.Error : filter.SelectedIndex == 1 ? LogLevel.Warning : LogLevel.Trace;
        var selected = list.SelectedIndices.Count > 0 && list.SelectedIndices[0] < visible.Count ? visible[list.SelectedIndices[0]].Sequence : -1;
        var top = list.TopItem?.Index ?? 0;
        var topSequence = top < visible.Count ? visible[top].Sequence : -1;
        list.BeginUpdate(); list.SuppressPause = true; rebinding = true;
        try
        {
            list.SelectedIndices.Clear(); visible = feed.Snapshot(clearedThrough).Where(e => e.Severity >= minimum).ToList();
            list.VirtualListSize = visible.Count; list.Invalidate();
            if (visible.Count > 0) list.EnsureVisible(follow.Checked ? visible.Count - 1 : Math.Max(0, visible.FindIndex(e => e.Sequence == topSequence)));
            var selectedIndex = visible.FindIndex(e => e.Sequence == selected);
            if (selectedIndex >= 0) list.SelectedIndices.Add(selectedIndex);
        }
        finally { rebinding = false; list.SuppressPause = false; list.EndUpdate(); }
        ShowDetails();
    }
    private IEnumerable<ActivityEvent> Selected() => list.SelectedIndices.Cast<int>().Where(i => i < visible.Count).Select(i => visible[i]);
    private void Copy() { var text = string.Join(Environment.NewLine, Selected().Select(e => e.Format(Zone) + (e.Detail is null ? "" : Environment.NewLine + e.Detail))); if (text.Length > 0) Clipboard.SetText(text); }
    private void ShowDetails()
    {
        var text = string.Join(Environment.NewLine, Selected().Select(e => e.Format(Zone) + (e.Detail is null ? "" : Environment.NewLine + e.Detail)));
        if (detail.Text != text) detail.Text = text;
    }
    private sealed class ActivityList : ListView
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool SuppressPause { get; set; }
        public event Action? ManualScroll;
        protected override void WndProc(ref Message m) { if (!SuppressPause && m.Msg == 0x115) ManualScroll?.Invoke(); base.WndProc(ref m); }
        protected override void OnMouseWheel(MouseEventArgs e) { if (e.Delta > 0) ManualScroll?.Invoke(); base.OnMouseWheel(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Home or Keys.PageUp or Keys.Up) ManualScroll?.Invoke(); base.OnKeyDown(e); }
    }
}
