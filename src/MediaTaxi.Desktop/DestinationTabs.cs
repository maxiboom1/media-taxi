namespace MediaTaxi.Desktop;

/// <summary>Native tabs with a close affordance; Ctrl+Delete also removes the selected draft.</summary>
internal sealed class DestinationTabs : TabControl
{
    public event Action<TabPage>? CloseRequested;
    public DestinationTabs()
    {
        DrawMode = TabDrawMode.OwnerDrawFixed; Padding = new Point(22, 5);
        AccessibleDescription = "Destination tabs. Press Control+Delete to remove the selected destination.";
    }
    private Rectangle CloseRect(int index)
    {
        var rect = GetTabRect(index); var width = (int)(18 * DeviceDpi / 96f);
        return new Rectangle(rect.Right - width - 3, rect.Top + 2, width, rect.Height - 4);
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var rect = GetTabRect(e.Index); var close = CloseRect(e.Index);
        using var background = new SolidBrush(e.Index == SelectedIndex ? SystemColors.Window : SystemColors.Control);
        e.Graphics.FillRectangle(background, rect);
        var text = Rectangle.FromLTRB(rect.Left + 5, rect.Top, close.Left - 3, rect.Bottom);
        TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, Font, text, SystemColors.ControlText, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (close.Contains(PointToClient(Cursor.Position)))
        { using var hover = new SolidBrush(SystemColors.ControlLight); e.Graphics.FillRectangle(hover, close); }
        TextRenderer.DrawText(e.Graphics, "×", Font, close, SystemColors.ControlText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (Focused && e.Index == SelectedIndex) ControlPaint.DrawFocusRectangle(e.Graphics, text);
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        for (var i = 0; i < TabCount; i++)
            if (e.Button == MouseButtons.Left && CloseRect(i).Contains(e.Location)) { CloseRequested?.Invoke(TabPages[i]); return; }
        base.OnMouseDown(e);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.Delete && SelectedTab is { } page)
        { e.Handled = e.SuppressKeyPress = true; CloseRequested?.Invoke(page); return; }
        base.OnKeyDown(e);
    }
}
