using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.ComponentModel;

namespace Jiemo;

internal static class ImageEffects
{
    // 同一冻结图的打码网格共用。移动标注只改变裁切位置，网格始终以截图原点对齐。
    private sealed class GridCache
    {
        internal readonly Dictionary<int, Bitmap> Grids = [];
    }
    private static readonly ConditionalWeakTable<Bitmap, GridCache> Cache = new();
    internal static void Paint(Graphics graphics, Bitmap source, Rectangle crop, Rectangle local, CoverMode mode,
                               int step)
    {
        var grids = Cache.GetOrCreateValue(source).Grids;
        if (!grids.TryGetValue(step, out var reduced))
        {
            if (grids.Count >= 4)
            {
                int key = grids.Keys.First();
                grids[key].Dispose();
                grids.Remove(key);
            }
            reduced = new Bitmap((source.Width + step - 1) / step, (source.Height + step - 1) / step,
                                 PixelFormat.Format24bppRgb);
            using var down = Graphics.FromImage(reduced);
            down.InterpolationMode = InterpolationMode.HighQualityBilinear;
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            down.DrawImage(source, new Rectangle(Point.Empty, reduced.Size), 0, 0, reduced.Width * step,
                           reduced.Height * step, GraphicsUnit.Pixel, edges);
            grids.Add(step, reduced);
        }
        var state = graphics.Save();
        graphics.SetClip(local, CombineMode.Intersect);
        graphics.InterpolationMode =
            mode == CoverMode.马赛克 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        using var wrap = new ImageAttributes();
        wrap.SetWrapMode(WrapMode.TileFlipXY);
        graphics.DrawImage(reduced, new Rectangle(-crop.X, -crop.Y, reduced.Width * step, reduced.Height * step),
                           0, 0, reduced.Width, reduced.Height, GraphicsUnit.Pixel, wrap);
        graphics.Restore(state);
    }
}

public enum Backdrop
{
    纯净透明,
    霞光,
    极光,
    暮蓝,
    松墨,
    暖砂
}

public sealed class WindowStyle
{
    [DisplayName("默认开启")]
    public bool Enabled { get; set; }
    [DisplayName("背景")]
    public Backdrop Background { get; set; } = Backdrop.暮蓝;
    [DisplayName("标题栏")]
    public bool Header { get; set; } = true;
    [DisplayName("深色标题栏")]
    public bool DarkHeader { get; set; }
    [DisplayName("投影")]
    public bool Shadow { get; set; } = true;
    [DisplayName("圆角（pt）")]
    public int Radius { get; set; } = 12;
    [DisplayName("留白（pt）")]
    public int Padding { get; set; } = 32;
    internal WindowStyle Copy() => (WindowStyle)MemberwiseClone();
    internal Rectangle Outer(Rectangle image, float scale)
    {
        if (!Enabled)
            return image;
        int margin = (int)Math.Round(Padding * scale), header = Header ? (int)Math.Round(28 * scale) : 0;
        image.Inflate(margin, margin);
        image.Y -= header;
        image.Height += header;
        return image;
    }
    internal static GraphicsPath Rounded(RectangleF box, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        var path = new GraphicsPath();
        if (d < 1)
        {
            path.AddRectangle(box);
            return path;
        }
        path.AddArc(box.X, box.Y, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Y, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
    internal void Paint(Graphics g, Rectangle image, float scale, Action content)
    {
        if (!Enabled)
        {
            content();
            return;
        }
        var state = g.Save();
        var outer = Outer(image, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Background != Backdrop.纯净透明)
        {
            string[] colors = Background switch
            {
                Backdrop.霞光 => ["#FF6B6B", "#FF9F43", "#5F27CD"],
                Backdrop.极光 => ["#4FACFE", "#00F2FE", "#43E97B"],
                Backdrop.松墨 => ["#232526", "#414345"],
                Backdrop.暖砂 => ["#F6D365", "#FDA085"],
                _ => ["#1E3C72", "#2A5298", "#6B73FF"]
            };
            using var gradient = new LinearGradientBrush(outer, Color.Black, Color.White, 45f);
            gradient.InterpolationColors =
                new ColorBlend
                {
                    Colors = colors.Select(ColorTranslator.FromHtml).ToArray(),
                    Positions = colors.Length == 2 ? [0, 1] : [0, .5f, 1]
                };
            g.FillRectangle(gradient, outer);
        }
        var card = image;
        int header = Header ? (int)Math.Round(28 * scale) : 0;
        card.Y -= header;
        card.Height += header;
        float radius = Radius * scale;
        if (Shadow)
        {
            for (int i = 8; i >= 1; i--)
            {
                var layer = card;
                layer.Offset(0, (int)(4 * scale));
                layer.Inflate((int)(i * scale), (int)(i * scale));
                using var curve = Rounded(layer, radius + i * scale);
                using var shadow = new SolidBrush(Color.FromArgb(9, Color.Black));
                g.FillPath(shadow, curve);
            }
        }
        using var outline = Rounded(card, radius);
        g.SetClip(outline, CombineMode.Intersect);
        if (Header)
        {
            using var title =
                new SolidBrush(DarkHeader ? Color.FromArgb(44, 44, 46) : Color.FromArgb(241, 241, 243));
            g.FillRectangle(title, card.X, card.Y, card.Width, header);
            int i = 0;
            foreach (var color in new[] { Color.Salmon, Color.FromArgb(255, 190, 54),
                                          Color.FromArgb(40, 201, 64) })
            {
                using var dot = new SolidBrush(color);
                g.FillEllipse(dot, card.X + (10 + i++ * 16) * scale, card.Y + 9 * scale, 10 * scale, 10 * scale);
            }
        }
        content();
        g.Restore(state);
    }
    internal Bitmap Compose(Bitmap image, float scale)
    {
        var rect = new Rectangle(Point.Empty, image.Size);
        var outer = Outer(rect, scale);
        var result = new Bitmap(outer.Width, outer.Height, PixelFormat.Format32bppArgb);
        rect.Offset(-outer.X, -outer.Y);
        using var g = Graphics.FromImage(result);
        Paint(g, rect, scale, () => g.DrawImageUnscaled(image, rect.Location));
        result.SetResolution(96 * scale, 96 * scale);
        return result;
    }
}
