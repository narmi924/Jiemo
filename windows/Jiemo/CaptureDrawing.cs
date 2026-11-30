using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Jiemo;

internal enum InkTool { Rectangle, Ellipse, Arrow, Pen, Highlighter, Text, Number, Cover }

internal sealed class Stroke(InkTool tool, Point start, float scale, Color color)
{
    internal InkTool Tool { get; } = tool;
    internal Point Start { get; } = start;
    internal Point End { get; private set; } = start;
    internal float Scale { get; } = scale;
    internal string Text { get; set; } = "";
    private readonly List<Point> path = [start];

    internal void Move(Point point)
    {
        if (point == End) return;
        End = point;
        if (Tool is InkTool.Pen or InkTool.Highlighter) path.Add(point);
    }

    internal bool HasContent => Tool switch
    {
        InkTool.Rectangle or InkTool.Ellipse => Start.X != End.X && Start.Y != End.Y,
        InkTool.Arrow or InkTool.Cover => Start != End,
        InkTool.Text => !string.IsNullOrWhiteSpace(Text),
        _ => true
    };

    internal void Paint(Graphics graphics, int number)
    {
        var box = CaptureDrawing.Between(Start, End);
        using var pen = new Pen(color, 3 * Scale) { LineJoin = LineJoin.Round };
        switch (Tool)
        {
            case InkTool.Rectangle:
                graphics.DrawRectangle(pen, box);
                break;
            case InkTool.Ellipse:
                graphics.DrawEllipse(pen, box);
                break;
            case InkTool.Arrow:
                using (var head = new AdjustableArrowCap(4, 5))
                {
                    pen.CustomEndCap = head;
                    graphics.DrawLine(pen, Start, End);
                }
                break;
            case InkTool.Pen:
            case InkTool.Highlighter:
                if (Tool == InkTool.Highlighter)
                {
                    pen.Color = Color.FromArgb(110, Color.Gold);
                    pen.Width = 15 * Scale;
                }
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (path.Count > 1)
                    graphics.DrawLines(pen, CollectionsMarshal.AsSpan(path));
                else
                {
                    using var dot = new SolidBrush(pen.Color);
                    graphics.FillEllipse(dot, Start.X - pen.Width / 2, Start.Y - pen.Width / 2, pen.Width, pen.Width);
                }
                break;
            case InkTool.Text:
                using (var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 18 * Scale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var ink = new SolidBrush(color))
                    graphics.DrawString(Text, font, ink, Start, StringFormat.GenericTypographic);
                break;
            case InkTool.Number:
                float diameter = 30 * Scale;
                var badge = new RectangleF(Start.X - diameter / 2, Start.Y - diameter / 2, diameter, diameter);
                using (var background = new SolidBrush(color))
                    graphics.FillEllipse(background, badge);
                using (var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 16 * Scale, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    graphics.DrawString(number.ToString(), font, color.GetBrightness() > 0.65f ? Brushes.Black : Brushes.White, badge, centered);
                break;
            case InkTool.Cover:
                // 整像素不透明填充，遮挡边缘也不与底图混合。
                var smoothing = graphics.SmoothingMode;
                graphics.SmoothingMode = SmoothingMode.None;
                graphics.FillRectangle(Brushes.Black, CaptureDrawing.DraggedPixels(Start, End));
                graphics.SmoothingMode = smoothing;
                break;
        }
    }
}

internal sealed class CaptureDrawing
{
    private readonly List<Stroke> strokes = [];
    private readonly Stack<Stroke> undone = [];
    internal bool CanUndo => strokes.Count > 0;
    internal bool CanRedo => undone.Count > 0;

    internal static Rectangle Between(Point a, Point b) => Rectangle.FromLTRB(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    // 鼠标指向像素，裁切矩形的右、下边界却是开区间。拖到屏幕边缘也要截到最后一个像素。
    internal static Rectangle DraggedPixels(Point a, Point b)
    {
        if (a == b) return Rectangle.Empty;
        var bounds = Between(a, b);
        return new Rectangle(bounds.X, bounds.Y, bounds.Width + 1, bounds.Height + 1);
    }

    internal static Point PlaceToolbar(Rectangle selection, Rectangle screen, Size toolbar, int gap)
    {
        int x = Math.Clamp(selection.Left, screen.Left, Math.Max(screen.Left, screen.Right - toolbar.Width));
        int y = selection.Bottom + gap;
        if (y + toolbar.Height > screen.Bottom)
        {
            y = selection.Top - gap - toolbar.Height;
            if (y < screen.Top) y = selection.Bottom - gap - toolbar.Height;
        }
        return new Point(x, Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - toolbar.Height)));
    }

    internal void Add(Stroke stroke)
    {
        if (!stroke.HasContent) return;
        strokes.Add(stroke);
        undone.Clear();
    }

    internal void Undo()
    {
        if (!CanUndo) return;
        undone.Push(strokes[^1]);
        strokes.RemoveAt(strokes.Count - 1);
    }

    internal void Redo()
    {
        if (undone.TryPop(out var stroke)) strokes.Add(stroke);
    }

    // 屏幕原点、选区原点和导出原点可能不同。标注始终保存在选区内。
    internal void Paint(Graphics graphics, Rectangle destination, Stroke? draft = null)
    {
        var state = graphics.Save();
        graphics.SetClip(destination, CombineMode.Intersect);
        graphics.TranslateTransform(destination.X, destination.Y);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int number = 0;
        foreach (var stroke in strokes)
        {
            if (stroke.Tool == InkTool.Number) number++;
            stroke.Paint(graphics, number);
        }
        if (draft is { HasContent: true }) draft.Paint(graphics, number + 1);
        graphics.Restore(state);
    }

    internal Bitmap Export(Bitmap frozen, Rectangle selection)
    {
        var result = frozen.Clone(selection, PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(result);
        Paint(graphics, new Rectangle(Point.Empty, result.Size));
        return result;
    }
}
