using MediaTaxi.Configuration;

namespace MediaTaxi.Desktop;

internal sealed partial class SettingsPanel
{
    private void RenderFields(IEnumerable<SettingField> fields, Control parent, Action<SettingField, string>? edited = null, Action<TableLayoutPanel,int>? extra = null, bool showHelp=true)
    {
        var items = fields.ToArray(); var scale = DeviceDpi / 96f;
        var labelWidth = Math.Min((int)(180 * scale), items.Where(f => !f.Boolean).Select(f => TextRenderer.MeasureText(f.Label, Font).Width).DefaultIfEmpty(0).Max()) + (int)(8 * scale);
        var table = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, Padding = new Padding(4) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, items.Any(f => f.Folder || f.Executable) ? 42 * scale : 0));
        var row = 0;
        var updatingAutomaticDuplicates = false;
        foreach (var field in items)
        {
            var key = field.FullKey; var value = OperatorSettings.Value(document!, field);
            void Edit(string text)
            {
                if (updatingAutomaticDuplicates) return;
                Changed(key, text); edited?.Invoke(field, text);
                if (key == "folders:watch" && string.IsNullOrWhiteSpace(document!.Get("folders:duplicates")))
                {
                    var target = table.Controls.OfType<TextBox>().FirstOrDefault(c => c.Name == "folders:duplicates");
                    var duplicates = items.FirstOrDefault(f => f.FullKey == "folders:duplicates");
                    if (target is null || duplicates is null) return;
                    updatingAutomaticDuplicates = true;
                    try { target.Text = OperatorSettings.Value(document, duplicates); }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { target.Text = ""; }
                    finally { updatingAutomaticDuplicates = false; }
                }
            }
            Control input;
            if (field.Boolean)
            {
                var valid = bool.TryParse(value, out var enabled);
                var checkbox = new CheckBox { AutoSize = true, ThreeState = !valid, CheckState = valid ? enabled ? CheckState.Checked : CheckState.Unchecked : CheckState.Indeterminate, Text = field.Label + (valid ? "" : " — invalid value: " + value) };
                checkbox.CheckStateChanged += (_, _) => { if (checkbox.CheckState != CheckState.Indeterminate) { checkbox.ThreeState = false; checkbox.Text = field.Label; Edit(checkbox.Checked ? "true" : "false"); } };
                input = checkbox; table.Controls.Add(input, 0, row); table.SetColumnSpan(input, 3);
            }
            else
            {
                var label = new Label { Text = field.Label, AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, MaximumSize = new Size(labelWidth, 0), Margin = new Padding(0, 5, (int)(8 * scale), 5) };
                table.Controls.Add(label, 0, row); tips.SetToolTip(label, field.Help);
                if (field.Choices.Length > 0)
                {
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                    combo.Items.AddRange(field.Choices); if (!combo.Items.Contains(value)) combo.Items.Add(value); combo.SelectedItem = value;
                    combo.SelectedIndexChanged += (_, _) => Edit(combo.SelectedItem!.ToString()!); input = combo;
                }
                else { var text = new TextBox { Text = value }; text.TextChanged += (_, _) => Edit(text.Text); input = text; }
                table.Controls.Add(input, 1, row);
            }
            input.AccessibleName = key; input.Name = key; input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            input.Margin = new Padding(0, 5, 0, 5); tips.SetToolTip(input, field.Help);
            if (field.Folder || field.Executable)
            {
                var browse = new Button { Text = "…", Dock = DockStyle.Fill, AccessibleName = "Browse " + key, Margin = new Padding(5, 3, 0, 3) };
                browse.Click += (_, _) =>
                {
                    if (field.Folder) { using var dialog = new FolderBrowserDialog { Description = field.Label, UseDescriptionForTitle = true }; if (dialog.ShowDialog() == DialogResult.OK) input.Text = dialog.SelectedPath; }
                    else { using var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*", CheckFileExists = true }; if (dialog.ShowDialog() == DialogResult.OK) input.Text = dialog.FileName; }
                };
                table.Controls.Add(browse, 2, row);
            }
            row++;
            if (showHelp && field.Help.Length > 0)
            {
                var help = new Label { Text = field.Help, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 6) };
                var column = field.Boolean ? 0 : 1;
                table.Controls.Add(help, column, row++); table.SetColumnSpan(help, 3 - column);
                void WrapHelp() => help.MaximumSize = new Size(Math.Max(120, table.ClientSize.Width - (column == 0 ? 8 : labelWidth + 8)), 0);
                table.SizeChanged += (_, _) => WrapHelp(); WrapHelp();
            }
        }
        extra?.Invoke(table,row);
        // A top-docked AutoSize table can retain a stale virtual height after long help
        // text wraps during initial layout. Size to its content before enabling scrolling.
        table.AutoSize = false;
        var arranging = false;
        void Fit()
        {
            if (arranging || table.IsDisposed || parent.IsDisposed) return;
            arranging = true;
            try
            {
                table.PerformLayout();
                var height = table.GetPreferredSize(new Size(Math.Max(1, parent.ClientSize.Width - parent.Padding.Horizontal), 0)).Height;
                table.Height = height;
                if (parent is Panel panel) panel.AutoScroll = height + parent.Padding.Vertical > parent.ClientSize.Height;
            }
            finally { arranging = false; }
        }
        parent.Controls.Add(table);
        EventHandler resized = (_, _) => Fit();
        parent.SizeChanged += resized; table.Disposed += (_, _) => parent.SizeChanged -= resized;
        table.Layout += (_, _) => Fit(); Fit();
    }
}
