using MediaTaxi.Configuration;

namespace MediaTaxi.Desktop;

internal sealed partial class SettingsPanel
{
    private void RenderFields(IEnumerable<SettingField> fields, Control parent)
    {
        var table = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, Padding = new Padding(4) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 45));
        var row = 0;
        foreach (var field in fields)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var key = field.FullKey; var value = document!.Get(key, field.Default);
            var label = new Label { Text = field.Label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 8) };
            Control input;
            if (field.Boolean)
            {
                var valid = bool.TryParse(value, out var enabled);
                var checkbox = new CheckBox { AutoSize = true, ThreeState = !valid, CheckState = valid ? enabled ? CheckState.Checked : CheckState.Unchecked : CheckState.Indeterminate, Text = valid ? "Enabled" : "Invalid value: " + value };
                checkbox.CheckStateChanged += (_, _) => { if (checkbox.CheckState != CheckState.Indeterminate) { checkbox.ThreeState = false; checkbox.Text = "Enabled"; Changed(key, checkbox.Checked ? "true" : "false"); } };
                input = checkbox;
            }
            else if (field.Choices.Length > 0)
            {
                var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
                combo.Items.AddRange(field.Choices); if (!combo.Items.Contains(value)) combo.Items.Add(value); combo.SelectedItem = value;
                combo.SelectedIndexChanged += (_, _) => Changed(key, combo.SelectedItem!.ToString()!); input = combo;
            }
            else
            {
                var text = new TextBox { Text = value, Dock = DockStyle.Fill }; text.TextChanged += (_, _) => Changed(key, text.Text); input = text;
            }
            input.AccessibleName = key; input.Name = key; input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            tips.SetToolTip(input, key + Environment.NewLine + field.Help); tips.SetToolTip(label, field.Help);
            table.Controls.Add(label, 0, row); table.Controls.Add(input, 1, row);
            if (field.Folder || field.Executable)
            {
                var browse = new Button { Text = "…", Width = 35, AccessibleName = "Browse " + key };
                browse.Click += (_, _) =>
                {
                    if (field.Folder) { using var dialog = new FolderBrowserDialog { Description = key, UseDescriptionForTitle = true }; if (dialog.ShowDialog() == DialogResult.OK) input.Text = dialog.SelectedPath; }
                    else { using var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*", CheckFileExists = true }; if (dialog.ShowDialog() == DialogResult.OK) input.Text = dialog.FileName; }
                };
                table.Controls.Add(browse, 2, row);
            }
            row++;
            if (field.Help.Length > 0)
            {
                var help = new Label { Text = field.Help, AutoSize = true, MaximumSize = new Size(650, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 12) };
                table.Controls.Add(help, 1, row++); table.SetColumnSpan(help, 2);
            }
        }
        if (fields.Any(f => f.Section == "media"))
        {
            var native = new Label { Text = "Native target (read-only): AVC-Intra100 / 1920×1080p50 / 10-bit 4:2:2 / 48 kHz PCM", AutoSize = true, Margin = new Padding(3, 12, 3, 8) };
            table.Controls.Add(native, 0, row); table.SetColumnSpan(native, 3);
        }
        parent.Controls.Add(table);
    }
    private void RenderDestinations()
    {
        var container = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var tools = new FlowLayoutPanel { AutoSize = true }; var idInput = new TextBox { Width = 150, AccessibleName = "New destination ID" };
        var add = new Button { Text = "Add destination", AutoSize = true };
        add.Click += (_, _) =>
        {
            var id = idInput.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_-]+$") || document!.DestinationIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            { MessageBox.Show("Use a unique ID containing letters, digits, dash or underscore.", "Destination ID"); return; }
            foreach (var field in SettingsCatalog.Destination(id)) document!.Set(field.FullKey, field.Key == "enabled" ? "false" : field.Default);
            SetNotice("Unsaved destination — configure and enable before saving."); RenderCategory();
        };
        tools.Controls.Add(new Label { Text = "New ID", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }); tools.Controls.Add(idInput); tools.Controls.Add(add); container.Controls.Add(tools);
        foreach (var id in document!.DestinationIds.ToArray())
        {
            var group = new GroupBox { Text = id + " — destination ID", MinimumSize = new Size(Math.Max(520, editor.ClientSize.Width - 35), 0), AutoSize = true, Padding = new Padding(10, 20, 10, 10) };
            RenderFields(SettingsCatalog.Destination(id), group);
            var remove = new Button { Text = "Remove " + id, Dock = DockStyle.Bottom, Height = 28 };
            remove.Click += (_, _) => { if (MessageBox.Show("Remove destination " + id + " from the draft?", "Remove destination", MessageBoxButtons.YesNo) == DialogResult.Yes) { document.RemoveDestination(id); SetNotice("Unsaved destination removal."); RenderCategory(); } };
            group.Controls.Add(remove); container.Controls.Add(group);
        }
        editor.Controls.Add(container);
    }
}
