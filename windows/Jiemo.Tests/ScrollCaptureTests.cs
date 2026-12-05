using Xunit;

namespace Jiemo.Tests;

public class ScrollCaptureTests
{
    private const int Width = 156, Height = 108;
    private static int Pixel(int x, int y) => unchecked((x * 7919 ^ y * 104729 ^ x * y) | (int)0xff000000);

    private static int[] Page(int position, bool horizontal = false)
    {
        var frame = new int[Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int at = horizontal ? x : y, size = horizontal ? Width : Height;
                int row = at < 10 ? at - 3000 : at >= size - 8 ? at + 3000 : position + at;
                frame[y * Width + x] = Pixel(horizontal ? y : x, row);
            }
        return frame;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothEndsGrowWithoutDuplicatingFixedBars(bool horizontal)
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        foreach (int pos in new[] { 40, 58, 80, 95, 70, 48, 29, 5, 0 })
            stitch.Push(Page(pos, horizontal));
        Assert.Equal(horizontal, stitch.Horizontal);
        using var image = stitch.Render();
        Assert.Equal(horizontal ? Width + 95 : Width, image.Width);
        Assert.Equal(horizontal ? Height : Height + 95, image.Height);
        int extent = horizontal ? Width : Height;
        for (int i = 0; i < extent + 95; i++)
        {
            int row = i < 10 ? i - 3000 : i >= extent + 95 - 8 ? i - 95 + 3000 : i;
            Assert.Equal(Pixel(30, row), image.GetPixel(horizontal ? i : 30, horizontal ? 30 : i).ToArgb());
        }
    }

    [Fact]
    public void LostFramesCannotChangeOutputAndCanRelockInsideHistory()
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        for (int y = 0; y <= 240; y += 20) stitch.Push(Page(y));
        Assert.Equal(ScrollChange.Lost, stitch.Push(Page(800)));
        Assert.Equal(Height + 240, stitch.Length);
        Assert.Equal(ScrollChange.Moved, stitch.Push(Page(30)));
        Assert.Equal(Height + 240, stitch.Length);
    }

    [Fact]
    public void AnimatedButtonInAStickyHeaderDoesNotRepeatWhenPrepending()
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        foreach (int pos in new[] { 60, 40, 20, 0 })
        {
            var frame = Page(pos);
            for (int y = 2; y < 8; y++)
                for (int x = 105; x < 128; x++) frame[y * Width + x] = Pixel(x, pos + 700);
            stitch.Push(frame);
        }
        using var image = stitch.Render();
        for (int y = 10; y < Height + 60 - 8; y++)
            Assert.Equal(Pixel(31, y), image.GetPixel(31, y).ToArgb());
    }

    [Fact]
    public void ReturningToTheLastAcceptedFrameClearsLostState()
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        stitch.Push(Page(0));
        stitch.Push(Page(20));
        Assert.Equal(ScrollChange.Lost, stitch.Push(Page(900)));
        Assert.Equal(ScrollChange.Moved, stitch.Push(Page(20)));
        Assert.Equal(20, stitch.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReboundTrimsOnlyBlankRowsOutsideFinalViewport(bool upwards)
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        foreach (int offset in new[] { 0, 12, 24, 36, 24 })
        {
            int pos = upwards ? -offset : offset;
            var frame = Page(pos);
            for (int y = 10; y < Height - 8; y++)
            {
                int world = pos + y;
                if (upwards ? world < 10 - 24 : world >= Height - 8 + 24)
                    Array.Clear(frame, y * Width, Width);
            }
            stitch.Push(frame);
        }
        using var image = stitch.Render();
        Assert.Equal(Height + 24, image.Height);
    }

    [Fact]
    public void DynamicContentAndAnOverlayScrollbarLeaveTheBodyAligned()
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        for (int pos = 0; pos <= 80; pos += 8)
        {
            var frame = Page(pos);
            for (int y = 10; y < Height - 8; y++)
            {
                // 右侧一块视频每帧换色；新增行经过浮动滑块后会再次露出。
                for (int x = 100; x < 125; x++) frame[y * Width + x] = Pixel(x, pos);
                if (y >= Height - 16 && pos > 0)
                    for (int x = Width - 6; x < Width; x++) frame[y * Width + x] = 0;
            }
            stitch.Push(frame);
        }
        using var image = stitch.Render();
        Assert.Equal(Height + 80, image.Height);
        Assert.Equal(Pixel(50, 120), image.GetPixel(50, 120).ToArgb());
    }

    [Fact]
    public void RepeatedObservationsRemoveTheScrollbarFromEarlierRows()
    {
        var stitch = new ScrollStitcher(Width, Height, 1);
        for (int pos = 0; pos <= 80; pos += 8)
        {
            var frame = Page(pos);
            if (pos != 0)
                for (int y = Height - 16; y < Height - 8; y++)
                    for (int x = Width - 6; x < Width; x++) frame[y * Width + x] = 0;
            stitch.Push(frame);
        }
        using var image = stitch.Render();
        Assert.Equal(Pixel(Width - 2, 119), image.GetPixel(Width - 2, 119).ToArgb());
    }

    [Theory]
    [InlineData(0, Keys.Control | Keys.Shift | Keys.F5)]
    [InlineData(1, Keys.Alt | Keys.L)]
    [InlineData(2, Keys.Control | Keys.Alt | Keys.L)]
    public void ScrollShortcutMatchesThePresetOnInstallAndUpgrade(int preset, Keys expected)
    {
        var shortcuts = Preferences.Preset(preset);
        var previous = shortcuts.Take(4).ToArray();
        Assert.Equal((int)expected, shortcuts[4]);
        Assert.Equal(previous.Append((int)expected), Preferences.RestoreShortcuts(previous));
    }

    [Fact]
    public void ACustomShortcutSurvivesUpgradeEvenIfItUsesTheNewDefault()
    {
        var keys = Preferences.Preset(0).Take(4).ToArray();
        keys[1] = Preferences.Preset(0)[4];
        Assert.Equal(keys.Concat(new[] { 0 }), Preferences.RestoreShortcuts(keys));
    }

    [Fact]
    public void CappedOutputKeepsOneFooter()
    {
        var stitch = new ScrollStitcher(Width, Height, 1, Height + 27);
        stitch.Push(Page(0));
        stitch.Push(Page(15));
        Assert.Equal(ScrollChange.Limit, stitch.Push(Page(40)));
        using var image = stitch.Render();
        Assert.Equal(Height + 27, image.Height);
        Assert.Equal(Pixel(32, Height - 1 + 3000), image.GetPixel(32, image.Height - 1).ToArgb());
    }
}
