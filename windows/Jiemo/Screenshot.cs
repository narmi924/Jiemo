using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Jiemo;

internal sealed class FrozenDesktop : IDisposable
{
    private Bitmap? pixels;
    private ScreenSurface? surface;
    private Task<byte[]>? packed;
    internal readonly Rectangle Desktop;
    internal readonly List<Rectangle> Windows;
    internal FrozenDesktop(Bitmap image, Rectangle desktop, List<Rectangle> windows)
    {
        pixels = image;
        Desktop = desktop;
        Windows = windows;
    }
    internal Bitmap Pixels
    {
        get
        {
            if (pixels != null)
                return pixels;
            using var stream = new MemoryStream(packed!.GetAwaiter().GetResult());
            using var decoded = new Bitmap(stream);
            return pixels = decoded.Clone(new Rectangle(Point.Empty, decoded.Size), PixelFormat.Format24bppRgb);
        }
    }
    internal void Compress()
    {
        if (pixels == null)
            return;
        var image = pixels;
        pixels = null;
        var backing = surface;
        surface = null;
        if (packed != null)
        {
            image.Dispose();
            return;
        }
        packed = Task.Run(() =>
                          {
                              using (backing) using (image) using (var stream = new MemoryStream())
                              {
                                  image.Save(stream, ImageFormat.Png);
                                  return stream.ToArray();
                              }
                          });
    }
    internal static FrozenDesktop Capture()
    {
        var desktop = SystemInformation.VirtualScreen;
        var backing = new ScreenSurface(desktop);
        var image = backing.Image;
        try
        {
            var windows = new List<Rectangle>();
            Native.EnumWindows(
                (handle, _) =>
                {
                    if (!Native.IsWindowVisible(handle) || Native.IsIconic(handle) ||
                        handle == Native.GetShellWindow())
                        return true;
                    if (Native.DwmGetWindowAttribute(handle, 14, out int cloaked, 4) == 0 && cloaked != 0)
                        return true;
                    if (Native.DwmGetWindowAttribute(handle, 9, out Native.Rect r, 16) != 0 &&
                        !Native.GetWindowRect(handle, out r))
                        return true;
                    var box = Rectangle.Intersect(desktop, Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                    if (box.Width > 8 && box.Height > 8)
                    {
                        box.Offset(-desktop.X, -desktop.Y);
                        windows.Add(box);
                    }
                    return true;
                },
                IntPtr.Zero);
            return new FrozenDesktop(image, desktop, windows) { surface = backing };
        }
        catch
        {
            image.Dispose();
            backing.Dispose();
            throw;
        }
    }
    internal void DrawBackdrop(Graphics g, Rectangle clip)
    {
        if (surface == null)
        {
            g.DrawImage(Pixels, clip, clip, GraphicsUnit.Pixel);
            return;
        }
        var target = g.GetHdc();
        try
        {
            surface.Draw(target, clip);
        }
        finally
        {
            g.ReleaseHdc(target);
        }
    }
    public void Dispose()
    {
        pixels?.Dispose();
        surface?.Dispose();
        surface = null;
        pixels = null;
        packed = null;
    }
}

// 屏幕直接复制进顶向下的 DIB。取色、标注和导出读同一块像素，背景重绘只复制脏矩形。
internal sealed class ScreenSurface : IDisposable
{
    private IntPtr dc, bitmap, previous;
    internal readonly Bitmap Image;
    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, Used, Important;
    }
    [DllImport("user32")]
    private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")]
    private static extern int ReleaseDC(IntPtr window, IntPtr device);
    [DllImport("gdi32", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr device);
    [DllImport("gdi32", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr device, ref Header info, int usage, out IntPtr pixels,
                                                  IntPtr section, int offset);
    [DllImport("gdi32")]
    private static extern IntPtr SelectObject(IntPtr device, IntPtr obj);
    [DllImport("gdi32", SetLastError = true)]
    private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int op);
    [DllImport("gdi32")]
    private static extern bool DeleteDC(IntPtr device);
    [DllImport("gdi32")]
    private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")]
    private static extern bool GdiFlush();
    internal ScreenSurface(Rectangle desktop)
    {
        var screen = GetDC(IntPtr.Zero);
        try
        {
            var header =
                new Header { Size = 40, Width = desktop.Width, Height = -desktop.Height, Planes = 1, Bits = 32 };
            dc = CreateCompatibleDC(screen);
            bitmap = CreateDIBSection(screen, ref header, 0, out var pixels, IntPtr.Zero, 0);
            if (dc == IntPtr.Zero || bitmap == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception();
            previous = SelectObject(dc, bitmap);
            if (!BitBlt(dc, 0, 0, desktop.Width, desktop.Height, screen, desktop.X, desktop.Y, 0x40CC0020))
                throw new System.ComponentModel.Win32Exception();
            GdiFlush();
            Image =
                new Bitmap(desktop.Width, desktop.Height, desktop.Width * 4, PixelFormat.Format32bppRgb, pixels);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
        }
    }
    internal void Draw(IntPtr target, Rectangle area) => BitBlt(target, area.X, area.Y, area.Width, area.Height,
                                                                dc, area.X, area.Y, 0xCC0020);
    public void Dispose()
    {
        if (previous != IntPtr.Zero)
        {
            SelectObject(dc, previous);
            previous = IntPtr.Zero;
        }
        if (bitmap != IntPtr.Zero)
        {
            DeleteObject(bitmap);
            bitmap = IntPtr.Zero;
        }
        if (dc != IntPtr.Zero)
        {
            DeleteDC(dc);
            dc = IntPtr.Zero;
        }
    }
}

internal sealed class Screenshot(FrozenDesktop source, Rectangle selection, CaptureDrawing drawing,
                                 WindowStyle style, float scale, Rectangle? scrollArea = null)
{
    internal readonly FrozenDesktop Source = source;
    internal readonly Rectangle Selection = selection;
    internal readonly CaptureDrawing Drawing = drawing.Copy();
    internal readonly WindowStyle Style = style.Copy();
    internal readonly float Scale = scale;
    internal readonly Rectangle? ScrollArea = scrollArea;
    internal Bitmap Render()
    {
        var content = Drawing.Export(Source.Pixels, Selection);
        content.SetResolution(Scale * 96, Scale * 96);
        if (!Style.Enabled)
            return content;
        using (content) return Style.Compose(content, Scale);
    }
    internal Rectangle Global => ScrollArea ??
        new Rectangle(Source.Desktop.X + Selection.X, Source.Desktop.Y + Selection.Y, Selection.Width, Selection.Height);

    internal static string FileName(string template, Size size, DateTime now)
    {
        string date = now.ToString("yyyyMMdd"), time = now.ToString("HHmmss");
        var name = template.Trim()
                       .Replace("{datetime}", date + "_" + time)
                       .Replace("{date}", date)
                       .Replace("{time}", time)
                       .Replace("{width}", size.Width.ToString())
                       .Replace("{height}", size.Height.ToString());
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim(' ', '.');
        if (name.Length == 0)
            name = "截墨_" + date + "_" + time;
        string stem = name.Split('.')[0].ToUpperInvariant();
        if (new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem) ||
            System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(COM|LPT)[1-9]$"))
            name = "_" + name;
        return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name : name + ".png";
    }
    internal static string SaveUnique(byte[] png, Preferences options, Size size)
    {
        string stem = Path.GetFileNameWithoutExtension(FileName(options.Template, size, DateTime.Now));
        for (int suffix = 0; ; suffix++)
        {
            string path = Path.Combine(options.Folder, stem + (suffix == 0 ? "" : "_" + suffix) + ".png");
            FileStream output;
            try
            {
                output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 65535) is 80 or 183)
            {
                continue;
            }
            try
            {
                using (output) output.Write(png, 0, png.Length);
                return path;
            }
            catch
            {
                File.Delete(path);
                throw;
            }
        }
    }
}

internal static class Native
{
    [DllImport("gdi32")]
    internal static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("user32")]
    internal static extern int GetUpdateRgn(IntPtr hwnd, IntPtr region, bool erase);
    [DllImport("gdi32")]
    internal static extern bool DeleteObject(IntPtr obj);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }
    internal delegate bool EnumCallback(IntPtr hwnd, IntPtr arg);
    [DllImport("user32")]
    internal static extern bool EnumWindows(EnumCallback callback, IntPtr arg);
    [DllImport("user32")]
    internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32")]
    internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")]
    internal static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32")]
    internal static extern IntPtr GetShellWindow();
    [DllImport("user32")]
    internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")]
    internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32")]
    internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32")]
    internal static extern short GetKeyState(int key);
    [DllImport("dwmapi")]
    internal static extern int DwmFlush();
    [DllImport("dwmapi")]
    internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Rect r, int length);
    [DllImport("dwmapi")]
    internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int length);
    [DllImport("user32")]
    private static extern IntPtr MonitorFromPoint(Point point, int defaultTo);
    [DllImport("shcore")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    internal static float ScaleAt(Point screenPoint) => GetDpiForMonitor(MonitorFromPoint(screenPoint, 2), 0,
                                                                         out uint dpi, out _) == 0
                                                            ? dpi / 96f
                                                            : 1f;
}
