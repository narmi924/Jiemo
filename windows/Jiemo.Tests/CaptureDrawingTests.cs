using System.Drawing.Imaging;
using Xunit;

namespace Jiemo.Tests;

public class CaptureDrawingTests
{
    [Fact]
    public void ReverseDragCropsOriginalPixelsAtTheirNativeSize()
    {
        using var frozen = new Bitmap(80, 60, PixelFormat.Format24bppRgb);
        frozen.SetPixel(20, 10, Color.Blue);
        frozen.SetPixel(49, 29, Color.Orange);
        Rectangle selection = CaptureDrawing.DraggedPixels(new Point(49, 29), new Point(20, 10));
        using var result = new CaptureDrawing().Export(frozen, selection);
        Assert.Equal(new Size(30, 20), result.Size);
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(0, 0).ToArgb());
        Assert.Equal(Color.Orange.ToArgb(), result.GetPixel(29, 19).ToArgb());
    }

    [Fact]
    public void ClickDoesNotCopyAndOnePixelWideDragCanReachTheScreenEdge()
    {
        Assert.Equal(Rectangle.Empty, CaptureDrawing.DraggedPixels(new Point(79, 59), new Point(79, 59)));
        Assert.Equal(new Rectangle(79, 40, 1, 20),
            CaptureDrawing.DraggedPixels(new Point(79, 40), new Point(79, 59)));
    }

    [Fact]
    public void CoverUsesSelectionCoordinatesAndIncludesTheLastRowAndColumn()
    {
        using var frozen = new Bitmap(100, 100, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(frozen)) g.Clear(Color.White);
        var selection = new Rectangle(50, 40, 24, 20);
        var drawing = new CaptureDrawing();
        var cover = new Stroke(InkTool.Cover, new Point(23, 19), 1, Color.Red);
        cover.Move(new Point(8, 10));
        drawing.Add(cover);
        using var result = drawing.Export(frozen, selection);
        using var preview = (Bitmap)frozen.Clone();
        using (var g = Graphics.FromImage(preview)) drawing.Paint(g, selection);
        for (int y = 0; y < selection.Height; y++)
        for (int x = 0; x < selection.Width; x++)
        {
            int expected = x >= 8 && y >= 10 ? Color.Black.ToArgb() : Color.White.ToArgb();
            Assert.Equal(expected, result.GetPixel(x, y).ToArgb());
            Assert.Equal(expected, preview.GetPixel(selection.X + x, selection.Y + y).ToArgb());
        }
        Assert.Equal(Color.White.ToArgb(), frozen.GetPixel(73, 59).ToArgb());
    }

    [Fact]
    public void UndoRedoAndNewMarksChangeTheExport()
    {
        var selection = new Rectangle(0, 0, 40, 40);
        using var frozen = new Bitmap(40, 40, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(frozen)) g.Clear(Color.White);
        var drawing = new CaptureDrawing();
        var cover = new Stroke(InkTool.Cover, Point.Empty, 1, Color.Red);
        cover.Move(new Point(30, 30));
        drawing.Add(cover);
        drawing.Undo();
        using var undone = drawing.Export(frozen, selection);
        Assert.Equal(Color.White.ToArgb(), undone.GetPixel(10, 10).ToArgb());
        drawing.Add(new Stroke(InkTool.Text, Point.Empty, 1, Color.Red));
        Assert.True(drawing.CanRedo);
        drawing.Redo();
        using var redone = drawing.Export(frozen, selection);
        Assert.Equal(Color.Black.ToArgb(), redone.GetPixel(10, 10).ToArgb());
        drawing.Undo();
        drawing.Add(new Stroke(InkTool.Pen, new Point(10, 10), 1, Color.Blue));
        Assert.False(drawing.CanRedo);
        using var next = drawing.Export(frozen, selection);
        Assert.Equal(Color.Blue.ToArgb(), next.GetPixel(10, 10).ToArgb());
    }

    [Theory]
    [InlineData(150, 230)] // 下方有空间
    [InlineData(690, 645)] // 屏幕底边附近，移到选区上方
    [InlineData(0, 723)]   // 选区占满屏幕，移入选区
    public void ToolbarStaysOnTheChosenMonitor(int top, int expectedY)
    {
        var screen = new Rectangle(-1280, 0, 1280, 768);
        int height = top == 0 ? 768 : 75;
        var selection = new Rectangle(-30, top, 30, height);
        var size = new Size(600, 40);
        var location = CaptureDrawing.PlaceToolbar(selection, screen, size, 5);
        Assert.True(screen.Contains(new Rectangle(location, size)));
        Assert.Equal(-600, location.X);
        Assert.Equal(expectedY, location.Y);
    }
}
