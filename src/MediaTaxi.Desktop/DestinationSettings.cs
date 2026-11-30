using MediaTaxi.Configuration;

namespace MediaTaxi.Desktop;

internal sealed partial class SettingsPanel
{
    private void RenderDestinations()
    {
        var tabs = new DestinationTabs { Dock = DockStyle.Fill, AccessibleName = "Destinations" };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        var ids = document!.DestinationIds.ToArray();
        var add = new Button { Text = "Add Destination", AutoSize = true, Enabled = ids.Length < 4 };
        add.Click += (_, _) => { selectedDestinationId = document.AddDestination(); SetNotice("Unsaved destination — configure and enable before saving."); RenderCategory(); };
        tools.Controls.Add(add);
        foreach (var id in ids)
        {
            var fallback = "Destination " + (Array.IndexOf(ids, id) + 1);
            string Title() { var name = document.Get("destinations:" + id + ":name"); return string.IsNullOrWhiteSpace(name) ? fallback : name; }
            var page = new TabPage(Title()) { Name = id, Padding = new Padding(8) };
            var fields = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            RenderFields(SettingsCatalog.Destination(id).Select(OperatorSettings.Describe), fields, (field, _) => { if (field.Key == "name") page.Text = Title(); }, (table,row)=>RenderPassword(table,row,id), showHelp:false);
            tabs.CloseRequested += selected =>
            {
                if (selected != page) return;
                if (MessageBox.Show("Remove " + Title() + " from the settings draft? Media files are unaffected.", "Remove destination", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                var index = Array.IndexOf(ids, id); document.RemoveDestination(id);
                var remaining = document.DestinationIds.ToArray(); selectedDestinationId = remaining.ElementAtOrDefault(Math.Min(index, remaining.Length - 1));
                SetNotice("Unsaved destination removal."); RenderCategory();
            };
            page.Controls.Add(fields); tabs.TabPages.Add(page);
            if (id == selectedDestinationId) tabs.SelectedTab = page;
        }
        tabs.SelectedIndexChanged += (_, _) => selectedDestinationId = tabs.SelectedTab?.Name;
        editor.Controls.Add(tabs); editor.Controls.Add(tools);
    }
}
