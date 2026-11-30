using System.Drawing.Imaging;
using Xunit;

namespace Jiemo.Tests;

public class EditorTests
{
    [Fact]
    public void ReframingKeepsTheMarkOnItsOriginalScreenPixel()
    {
        var doc = new CaptureDrawing();
        doc.Reframe(new Rectangle(40, 30, 100, 80));
        doc.Add(new Stroke(InkTool.Number, new Point(35, 25), 1, Color.Red));
        doc.Reframe(new Rectangle(50, 40, 85, 60));
        Assert.Equal(new Point(25, 15), doc[0].Start);
        doc.Remember();
        doc.Style.Enabled = true;
        doc.Undo();
        Assert.False(doc.Style.Enabled);
        Assert.Equal(new Rectangle(50, 40, 85, 60), doc.Crop);
        doc.Redo();
        Assert.True(doc.Style.Enabled);
        var reopened = doc.Copy();
        reopened.Remove(0);
        Assert.Equal(1, doc.Count);
        Assert.Equal(0, reopened.Count);
    }

    [Fact]
    public void RedactionSurvivesOverlappingBlurButAllowsAnotherMarkAboveIt()
    {
        using var image = new Bitmap(64, 64, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.Lime);
        var doc = new CaptureDrawing();
        var crop = new Rectangle(0, 0, 64, 64);
        var mask = new Stroke(InkTool.Cover, new Point(5, 5), 1, Color.Black);
        mask.Move(new Point(24, 24));
        doc.Add(mask);
        var blur = new Stroke(InkTool.Cover, Point.Empty, 1, Color.Red) { Mode = CoverMode.模糊 };
        blur.Move(new Point(60, 60));
        doc.Add(blur);
        doc.Add(new Stroke(InkTool.Pen, new Point(16, 16), 1, Color.Red) { Width = 6 });
        using var result = doc.Export(image, crop);
        Assert.Equal(Color.Black.ToArgb(), result.GetPixel(7, 7).ToArgb());
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(16, 16).ToArgb());
        Assert.Equal(Color.Lime.ToArgb(), result.GetPixel(50, 50).ToArgb());
    }

    [Fact]
    public void MosaicGridStaysFixedWhenTheBoxMovesAndSpotlightsShareOneShade()
    {
        using var source = new Bitmap(80, 60);
        for (int x = 0; x < 80; x++)
            for (int y = 0; y < 60; y++)
                source.SetPixel(x, y, Color.FromArgb(x * 3, y * 4, 70));
        var box = new Stroke(InkTool.Cover, new Point(10, 10), 1, Color.Black) { Mode = CoverMode.马赛克 };
        box.Move(new Point(50, 50));
        var doc = new CaptureDrawing();
        doc.Add(box);
        var crop = new Rectangle(0, 0, 80, 60);
        using var before = doc.Export(source, crop);
        var moved = box.Copy();
        var bounds = box.Bounds;
        bounds.Offset(5, 0);
        moved.Transform(box.Bounds, bounds);
        doc.Replace(0, moved);
        using var after = doc.Export(source, crop);
        Assert.Equal(before.GetPixel(30, 30), after.GetPixel(30, 30));
        Assert.NotEqual(source.GetPixel(30, 30), after.GetPixel(30, 30));
        doc.Remove(0);
        foreach (int x in new[] { 12, 42 })
        {
            var spot = new Stroke(InkTool.Spotlight, new Point(x, 10), 1, Color.Red);
            spot.Move(new Point(x + 12, 26));
            doc.Add(spot);
        }
        using var lit = doc.Export(source, crop);
        Assert.Equal(source.GetPixel(15, 18), lit.GetPixel(15, 18));
        Assert.Equal(source.GetPixel(46, 16), lit.GetPixel(46, 16));
        Assert.True(lit.GetPixel(60, 45).G < source.GetPixel(60, 45).G);
    }

    [Fact]
    public void ForegroundInkStaysVisibleAndSelectableAboveLaterHighlightsAndCovers()
    {
        using var image = new Bitmap(60, 40);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.White);
        var doc = new CaptureDrawing();
        var center = new Point(30, 20);
        doc.Add(new Stroke(InkTool.Pen, center, 1, Color.Red) { Width = 8 });
        var marker = new Stroke(InkTool.Highlighter, new Point(5, 20), 1, Color.Yellow);
        marker.Move(new Point(50, 20));
        doc.Add(marker);
        var cover = new Stroke(InkTool.Cover, new Point(8, 6), 1, Color.Black);
        cover.Move(new Point(52, 34));
        doc.Add(cover);
        using var result = doc.Export(image, new Rectangle(Point.Empty, image.Size));
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(center.X, center.Y).ToArgb());
        Assert.Equal(0, doc.Hit(center, 1));
        Assert.Equal(1, doc.Hit(new Point(16, 20), 1));
    }

    [Fact]
    public void TransparentFrameKeepsContentSizeAndDpi()
    {
        using var input = new Bitmap(40, 20);
        using (var g = Graphics.FromImage(input)) g.Clear(Color.Blue);
        var style = new WindowStyle
        {
            Enabled = true,
            Background = Backdrop.纯净透明,
            Header = true,
            Shadow = false,
            Padding = 16,
            Radius = 0
        };
        using var image = style.Compose(input, 2);
        Assert.Equal(new Size(104, 140), image.Size);
        Assert.Equal(192f, image.HorizontalResolution);
        Assert.Equal(0, image.GetPixel(0, 0).A);
        Assert.Equal(Color.Blue.ToArgb(), image.GetPixel(40, 95).ToArgb());
    }

    [Fact]
    public void OutputNameCannotEscapeSaveDirectoryOrOverwriteAnEarlierShot()
    {
        var date = new DateTime(2026, 11, 30, 9, 8, 7);
        var size = new Size(640, 360);
        Assert.Equal("20261130_090807_640x360.png",
                     Screenshot.FileName("{date}_{time}_{width}x{height}", size, date));
        Assert.Equal("_CON.png", Screenshot.FileName("CON", size, date));
        Assert.DoesNotContain("\\", Screenshot.FileName(@"..\name.png", size, date));
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var prefs = new Preferences { Folder = folder, Template = "截墨" };
            var first = Screenshot.SaveUnique([1], prefs, size);
            var second = Screenshot.SaveUnique([2], prefs, size);
            Assert.NotEqual(first, second);
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(first));
            Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(second));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
