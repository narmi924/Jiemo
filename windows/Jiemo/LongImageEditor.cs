using System.Drawing.Drawing2D;

namespace Jiemo;

internal sealed partial class CaptureOverlay
{
    private void ConfigureDocument()
    {
        Text = "截墨 · 长图标注"; TopMost = false; ShowInTaskbar = true;
        FormBorderStyle = FormBorderStyle.Sizable; Cursor = Cursors.Default;
        var work = Screen.FromRectangle(documentArea!.Value).WorkingArea;
        var size = new Size(Math.Min(work.Width, Math.Min(Px(1050), Math.Max(Px(620), frozen.Width + Px(24)))),
                            Math.Min(work.Height, Px(690)));
        Bounds = new Rectangle(work.Left + (work.Width - size.Width) / 2, work.Top + (work.Height - size.Height) / 2,
            size.Width, size.Height);
        scrollX = new HScrollBar(); scrollY = new VScrollBar();
        Controls.AddRange([scrollX, scrollY]);
        scrollX.ValueChanged += (_, _) => PositionDocument();
        scrollY.ValueChanged += (_, _) => PositionDocument();
        Resize += (_, _) => { if (toolbar != null) LayoutDocument(); };
        selection = ImageBounds; editing = true;
    }

    private void LayoutDocument()
    {
        int bar = toolbar.GetPreferredSize(Size.Empty).Height;
        int w = Math.Max(1, ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
        int h = Math.Max(1, ClientSize.Height - bar - SystemInformation.HorizontalScrollBarHeight);
        toolbar.Bounds = new Rectangle(0, h + SystemInformation.HorizontalScrollBarHeight, ClientSize.Width, bar);
        scrollX!.Bounds = new Rectangle(0, h, w, SystemInformation.HorizontalScrollBarHeight);
        scrollY!.Bounds = new Rectangle(w, 0, SystemInformation.VerticalScrollBarWidth, h);
        ConfigureScroll(scrollX, w, frozen.Width); ConfigureScroll(scrollY, h, frozen.Height);
        PositionDocument();
    }

    private static void ConfigureScroll(ScrollBar bar, int viewport, int extent)
    {
        bar.Maximum = Math.Max(extent, viewport) - 1;
        bar.LargeChange = viewport; bar.SmallChange = 32; bar.Enabled = extent > viewport;
        bar.Value = Math.Min(bar.Value, Math.Max(0, extent - viewport));
    }

    private void PositionDocument()
    {
        var old = selection.Location;
        selection = new Rectangle(-scrollX!.Value, -scrollY!.Value, frozen.Width, frozen.Height);
        if (input != null) input.Location = new Point(input.Left + selection.X - old.X, input.Top + selection.Y - old.Y);
        Invalidate();
    }

    private void PanDocument(int delta, bool across)
    {
        var bar = across || !scrollY!.Enabled ? (ScrollBar)scrollX! : scrollY;
        bar.Value = CaptureDrawing.Limit(bar.Value + delta, 0, Math.Max(0, bar.Maximum - bar.LargeChange + 1));
    }

    private void PaintDocument(Graphics g, Rectangle dirty)
    {
        g.Clear(SystemColors.AppWorkspace);
        var visible = Rectangle.Intersect(dirty, selection);
        if (visible.Width <= 0 || visible.Height <= 0) return;
        var src = visible; src.Offset(-selection.X, -selection.Y);
        g.DrawImage(frozen, visible, src, GraphicsUnit.Pixel);
        drawing.Paint(g, selection, draft, frozen, ImageBounds, drag == Drag.Mark ? selected : -1);
        if (selected >= 0)
        {
            var b = (draft ?? drawing[selected]).Bounds; b.Offset(selection.Location);
            using var pen = new Pen(Color.DeepSkyBlue) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, b); DrawHandles(g, b, Color.DeepSkyBlue);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (Document && !exported && e.CloseReason == CloseReason.UserClosing &&
            (drawing.CanUndo || input != null) &&
            MessageBox.Show(this, "放弃尚未导出的长图标注？", "截墨", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) e.Cancel = true;
        base.OnFormClosing(e);
    }
}
