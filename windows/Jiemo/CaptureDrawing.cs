using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Jiemo;

internal enum InkTool
{
    Select,
    Rectangle,
    Ellipse,
    Arrow,
    Pen,
    Highlighter,
    Text,
    Cover,
    Number,
    Spotlight
}
internal enum CoverMode
{
    黑色遮挡,
    马赛克,
    模糊
}
internal enum LabelStyle
{
    纯文字,
    色块标签,
    磨砂底卡
}

internal sealed class Stroke
{
    internal InkTool Tool { get; }
    internal Point Start { get; private set; }
    internal Point End { get; private set; }
    internal float Scale { get; }
    internal Color Color { get; set; }
    internal float Width = 3.5f, FontSize = 18, Strength = 3;
    internal bool Filled;
    internal LabelStyle Label;
    internal CoverMode Mode;
    internal string Text = "";
    private List<Point> path;
    internal Stroke(InkTool tool, Point start, float scale, Color color)
    {
        Tool = tool;
        Start = End = start;
        Scale = scale;
        Color = color;
        path = [start];
    }

    internal Stroke Copy()
    {
        var copy = (Stroke)MemberwiseClone();
        copy.path = new List<Point>(path);
        return copy;
    }

    internal void Move(Point point)
    {
        if (point == End)
            return;
        End = point;
        if (Tool is InkTool.Pen or InkTool.Highlighter)
            path.Add(point);
    }

    internal bool HasContent => Tool switch
    {
        InkTool.Rectangle or InkTool.Ellipse or InkTool.Spotlight =>
                                                  Start.X != End.X && Start.Y != End.Y,
        InkTool.Arrow or InkTool.Cover => Start != End,
        InkTool.Text => !string.IsNullOrWhiteSpace(Text),
        _ => true
    };

    private Font TextFont() => new(SystemFonts.MessageBoxFont.FontFamily, FontSize * Scale, FontStyle.Regular,
                                   GraphicsUnit.Pixel);
    internal Rectangle Bounds
    {
        get
        {
            if (Tool == InkTool.Number)
            {
                int radius = (int)Math.Ceiling((11 + Width) * Scale);
                return new Rectangle(Start.X - radius, Start.Y - radius, radius * 2, radius * 2);
            }
            if (Tool == InkTool.Text)
            {
                using var font = TextFont();
                var size = TextRenderer.MeasureText(Text, font, Size.Empty,
                                                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                return new Rectangle(Start, Size.Add(size, new Size(8, 4)));
            }
            if (Tool is InkTool.Pen or InkTool.Highlighter)
                return Rectangle.FromLTRB(path.Min(p => p.X), path.Min(p => p.Y), path.Max(p => p.X) + 1,
                                          path.Max(p => p.Y) + 1);
            return CaptureDrawing.DraggedPixels(Start, End);
        }
    }

    internal void Transform(Rectangle from, Rectangle to)
    {
        Point Map(Point p) =>
            new(to.X + (int)Math.Round((double)(p.X - from.X) * to.Width / Math.Max(1, from.Width)),
                to.Y + (int)Math.Round((double)(p.Y - from.Y) * to.Height / Math.Max(1, from.Height)));
        var center = Map(new Point(from.X + from.Width / 2, from.Y + from.Height / 2));
        Start = Map(Start);
        End = Map(End);
        path = path.ConvertAll(Map);
        if (from.Size == to.Size)
            return;
        float ratio =
            Math.Min((float)to.Width / Math.Max(1, from.Width), (float)to.Height / Math.Max(1, from.Height));
        if (Tool == InkTool.Number)
        {
            Start = End = center;
            Width = Math.Max(1, (11 + Width) * ratio - 11);
        }
        if (Tool == InkTool.Text)
            FontSize = Math.Max(6, Math.Min(160, FontSize * ratio));
    }

    internal bool Hit(Point point, int tolerance)
    {
        var box = Bounds;
        box.Inflate(tolerance, tolerance);
        if (!box.Contains(point))
            return false;
        if (Tool is InkTool.Arrow or InkTool.Pen or InkTool.Highlighter)
        {
            var points = Tool == InkTool.Arrow ? new List<Point> { Start, End } : path;
            float radius = tolerance + Width * Scale * (Tool == InkTool.Highlighter ? 2 : 1);
            for (int i = 0; i < points.Count; i++)
            {
                Point a = points[Math.Max(0, i - 1)], b = points[i];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double t = Math.Max(0, Math.Min(1, ((point.X - a.X) * dx + (point.Y - a.Y) * dy) /
                                                       Math.Max(1, dx * dx + dy * dy)));
                if (Math.Pow(point.X - a.X - t * dx, 2) + Math.Pow(point.Y - a.Y - t * dy, 2) <= radius * radius)
                    return true;
            }
            return false;
        }
        if (Tool is InkTool.Rectangle or InkTool.Ellipse && !Filled)
        {
            using var outline = new GraphicsPath();
            if (Tool == InkTool.Rectangle)
                outline.AddRectangle(Bounds);
            else
                outline.AddEllipse(Bounds);
            using var pen = new Pen(System.Drawing.Color.Black, 2 * tolerance + Width * Scale);
            return outline.IsOutlineVisible(point, pen);
        }
        return true;
    }

    internal void Paint(Graphics g, int number, Bitmap? source, Rectangle crop)
    {
        var box = Bounds;
        using var pen = new Pen(Color, Width * Scale) { LineJoin = LineJoin.Round };
        using var ink = new SolidBrush(Color);
        switch (Tool)
        {
            case InkTool.Rectangle:
                if (Filled)
                    g.FillRectangle(ink, box);
                else
                    g.DrawRectangle(pen, box);
                break;
            case InkTool.Ellipse:
                if (Filled)
                    g.FillEllipse(ink, box);
                else
                    g.DrawEllipse(pen, box);
                break;
            case InkTool.Arrow:
                double angle = Math.Atan2(End.Y - Start.Y, End.X - Start.X);
                double length = Math.Sqrt(Math.Pow(End.X - Start.X, 2) + Math.Pow(End.Y - Start.Y, 2));
                float head = (float)Math.Min(length * 0.6, pen.Width * 5);
                PointF Side(Point p, float back, float side) =>
                    new((float)(p.X - back * Math.Cos(angle) - side * Math.Sin(angle)),
                        (float)(p.Y - back * Math.Sin(angle) + side * Math.Cos(angle)));
                g.FillPolygon(ink, [
                    Side(Start, 0, pen.Width * .18f), Side(End, head, pen.Width * .75f), Side(End, head, head * .48f),
                End, Side(End, head, -head * .48f), Side(End, head, -pen.Width * .75f),
                Side(Start, 0, -pen.Width * .18f)
                ]);
                break;
            case InkTool.Pen:
            case InkTool.Highlighter:
                if (Tool == InkTool.Highlighter)
                {
                    pen.Color = System.Drawing.Color.FromArgb(92, Color);
                    pen.Width = Math.Max(14, Width * 4.5f) * Scale;
                }
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (path.Count > 1)
                    g.DrawLines(pen, path.ToArray());
                else
                {
                    using var dot = new SolidBrush(pen.Color);
                    g.FillEllipse(dot, Start.X - pen.Width / 2, Start.Y - pen.Width / 2, pen.Width, pen.Width);
                }
                break;
            case InkTool.Text:
                using (var font = TextFont())
                {
                    if (Label != LabelStyle.纯文字)
                    {
                        var card = RectangleF.Inflate(box, 5 * Scale, 3 * Scale);
                        using var outline = WindowStyle.Rounded(card, Math.Min(9 * Scale, card.Height * .32f));
                        if (Label == LabelStyle.色块标签)
                            g.FillPath(ink, outline);
                        else
                        {
                            bool darkText = Color.R * .299 + Color.G * .587 + Color.B * .114 < 255 * .28;
                            var tone = darkText ? System.Drawing.Color.FromArgb(224, 247, 247, 247)
                                                : System.Drawing.Color.FromArgb(199, 23, 23, 23);
                            using var glass = new SolidBrush(tone);
                            using var edge = new Pen(System.Drawing.Color.FromArgb(65, System.Drawing.Color.White), Scale);
                            g.FillPath(glass, outline);
                            g.DrawPath(edge, outline);
                        }
                    }
                    g.DrawString(Text, font, Label == LabelStyle.色块标签 ? Contrast : ink, Start.X + 3, Start.Y + 1,
                                 StringFormat.GenericTypographic);
                }
                break;
            case InkTool.Number:
                g.FillEllipse(ink, box);
                using (var font = new Font(SystemFonts.MessageBoxFont.FontFamily, box.Height * .55f, FontStyle.Bold,
                                           GraphicsUnit.Pixel)) using (var centered = new StringFormat
                                           {
                                               Alignment = StringAlignment.Center,
                                               LineAlignment = StringAlignment.Center
                                           }) g.DrawString(number.ToString(), font, Contrast, box, centered);
                break;
            case InkTool.Cover:
                if (Mode != CoverMode.黑色遮挡 && source != null)
                    ImageEffects.Paint(g, source, crop, box, Mode, Math.Max(2, (int)(Strength * 3 * Scale)));
                else
                {
                    var smooth = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.None;
                    g.FillRectangle(Brushes.Black, box);
                    g.SmoothingMode = smooth;
                }
                break;
        }
    }
    private Brush Contrast =>
        Color.R * .299 + Color.G * .587 + Color.B * .114 > 152 ? Brushes.Black : Brushes.White;
}

internal sealed class CaptureDrawing
{
    private List<Stroke> strokes = [];
    private readonly Stack<(List<Stroke>, WindowStyle, Rectangle)> undo = [], redo = [];
    internal WindowStyle Style { get; set; } = new();
    internal Rectangle Crop { get; private set; }
    internal int Count => strokes.Count;
    internal Stroke this[int index] => strokes[index];
    internal bool CanUndo => undo.Count > 0;
    internal bool CanRedo => redo.Count > 0;
    internal CaptureDrawing Copy() => new()
    {
        strokes = new List<Stroke>(strokes),
        Style = Style.Copy(),
        Crop = Crop
    };
    internal void Reframe(Rectangle next)
    {
        int dx = Crop.X - next.X, dy = Crop.Y - next.Y;
        if (!Crop.IsEmpty && (dx != 0 || dy != 0))
        {
            strokes = strokes
                          .Select(s =>
                                  {
                                      var moved = s.Copy();
                                      var from = s.Bounds;
                                      var to = from;
                                      to.Offset(dx, dy);
                                      moved.Transform(from, to);
                                      return moved;
                                  })
                          .ToList();
        }
        Crop = next;
    }
    internal static int Limit(int n, int min, int max) => Math.Max(min, Math.Min(max, n));
    internal static Rectangle Between(Point a,
                                      Point b) => Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                                                                     Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    internal static Rectangle DraggedPixels(Point a, Point b)
    {
        if (a == b)
            return Rectangle.Empty;
        var box = Between(a, b);
        box.Width++;
        box.Height++;
        return box;
    }
    internal static Point PlaceToolbar(Rectangle selection, Rectangle screen, Size toolbar, int gap)
    {
        int x = Limit(selection.Left, screen.Left, screen.Right - toolbar.Width);
        int y = selection.Bottom + gap;
        if (y + toolbar.Height > screen.Bottom)
        {
            y = selection.Top - gap - toolbar.Height;
            if (y < screen.Top)
                y = selection.Bottom - gap - toolbar.Height;
        }
        return new Point(x, Limit(y, screen.Top, screen.Bottom - toolbar.Height));
    }
    internal void Remember()
    {
        undo.Push((new List<Stroke>(strokes), Style.Copy(), Crop));
        redo.Clear();
    }
    internal void Add(Stroke s)
    {
        if (s.HasContent)
        {
            Remember();
            strokes.Add(s);
        }
    }
    internal void Replace(int index, Stroke s, bool remember = true)
    {
        if (remember)
            Remember();
        strokes[index] = s;
    }
    internal void Remove(int index)
    {
        Remember();
        strokes.RemoveAt(index);
    }
    internal void Undo()
    {
        if (CanUndo)
        {
            redo.Push((strokes, Style, Crop));
            (strokes, Style, Crop) = undo.Pop();
        }
    }
    internal void Redo()
    {
        if (CanRedo)
        {
            undo.Push((strokes, Style, Crop));
            (strokes, Style, Crop) = redo.Pop();
        }
    }
    internal int Hit(Point p, int tolerance)
    {
        int best = -1, bestLayer = -1;
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            var stroke = strokes[i];
            int layer = stroke.Tool switch
            {
                InkTool.Cover => stroke.Mode == CoverMode.黑色遮挡 ? 1 : 0,
                InkTool.Spotlight => 2,
                InkTool.Highlighter => 3,
                _ => 4
            };
            if (layer <= bestLayer || !stroke.Hit(p, tolerance))
                continue;
            best = i;
            bestLayer = layer;
            if (layer == 4)
                break;
        }
        return best;
    }

    internal void Paint(Graphics g, Rectangle destination, Stroke? draft = null, Bitmap? source = null,
                        Rectangle crop = default, int replacing = -1)
    {
        if (strokes.Count == 0 && draft == null)
            return;
        var state = g.Save();
        g.SetClip(destination, CombineMode.Intersect);
        g.TranslateTransform(destination.X, destination.Y);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        IEnumerable<Stroke> marks = strokes;
        if (draft is { HasContent: true })
            marks = replacing >= 0 ? strokes.Select((s, i) => i == replacing ? draft : s)
                                   : strokes.Concat(new[] { draft });
        var ordered = marks as IList<Stroke> ?? marks.ToArray();
        foreach (var mask in ordered.Where(s => s.Tool == InkTool.Cover)
                     .OrderBy(s => s.Mode == CoverMode.黑色遮挡))
        {
            mask.Paint(g, 0, source, crop);
        }

        var spots = ordered.Where(s => s.Tool == InkTool.Spotlight).ToArray();
        if (spots.Length > 0)
        {
            using var shade = new Region(new Rectangle(Point.Empty, destination.Size));
            foreach (var spot in spots)
            {
                using var hole = SpotlightPath(spot);
                shade.Exclude(hole);
            }
            using var dim = new SolidBrush(Color.FromArgb(140, Color.Black));
            g.FillRegion(dim, shade);
            foreach (var spot in spots)
            {
                using var hole = SpotlightPath(spot);
                using var border = new Pen(Color.FromArgb(107, Color.White), spot.Scale);
                g.DrawPath(border, hole);
            }
        }

        foreach (var highlight in ordered.Where(s => s.Tool == InkTool.Highlighter))
            highlight.Paint(g, 0, source, crop);

        int number = 0;
        foreach (var s in ordered)
        {
            if (s.Tool is InkTool.Cover or InkTool.Spotlight or InkTool.Highlighter)
                continue;
            if (s.Tool == InkTool.Number)
                number++;
            s.Paint(g, number, source, crop);
        }
        g.Restore(state);
    }
    private static GraphicsPath SpotlightPath(Stroke spot)
    {
        var bounds = spot.Bounds;
        return WindowStyle.Rounded(bounds, Math.Min(6 * spot.Scale, Math.Min(bounds.Width, bounds.Height) * .2f));
    }

    internal Bitmap Export(Bitmap frozen, Rectangle selection)
    {
        var result = frozen.Clone(selection, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        Paint(g, new Rectangle(Point.Empty, result.Size), null, frozen, selection);
        return result;
    }
}
