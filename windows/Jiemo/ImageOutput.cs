using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Jiemo;

internal static class ImageOutput
{
    [DllImport("gdi32", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDC(string driver, string device, IntPtr output, IntPtr init);
    [DllImport("gdi32", CharSet = CharSet.Unicode)]
    private static extern bool GetICMProfile(IntPtr dc, ref uint length, StringBuilder name);
    [DllImport("gdi32")]
    private static extern bool DeleteDC(IntPtr dc);
    private static string? MonitorProfile(Screenshot shot)
    {
        string device = Screen.FromRectangle(shot.Global).DeviceName;
        var dc = CreateDC("DISPLAY", device, IntPtr.Zero, IntPtr.Zero);
        if (dc == IntPtr.Zero)
            return null;
        try
        {
            uint n = 1024;
            var path = new StringBuilder((int)n);
            return GetICMProfile(dc, ref n, path) && File.Exists(path.ToString()) ? path.ToString() : null;
        }
        finally
        {
            DeleteDC(dc);
        }
    }
    private static BitmapSource Source(Bitmap image)
    {
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly,
                                  PixelFormat.Format32bppArgb);
        try
        {
            return BitmapSource.Create(image.Width, image.Height, image.HorizontalResolution,
                                       image.VerticalResolution, PixelFormats.Bgra32, null, data.Scan0,
                                       data.Stride * image.Height, data.Stride);
        }
        finally
        {
            image.UnlockBits(data);
        }
    }
    internal static Bitmap ForOutput(Bitmap rendered, Screenshot shot, ColorProfile profile)
    {
        var path = MonitorProfile(shot);
        if (profile == ColorProfile.显示器原生 || path == null ||
            Path.GetFileName(path).IndexOf("srgb", StringComparison.OrdinalIgnoreCase) >= 0)
            return rendered;
        var original = new ColorContext(new Uri(path));
        var corrected = new ColorConvertedBitmap(Source(rendered), original, new ColorContext(PixelFormats.Bgra32),
                                                 PixelFormats.Bgra32);
        var result = new Bitmap(rendered.Width, rendered.Height, PixelFormat.Format32bppArgb);
        result.SetResolution(rendered.HorizontalResolution, rendered.VerticalResolution);
        var data = result.LockBits(new Rectangle(Point.Empty, result.Size), ImageLockMode.WriteOnly,
                                   PixelFormat.Format32bppArgb);
        try
        {
            corrected.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * result.Height,
                                 data.Stride);
        }
        finally
        {
            result.UnlockBits(data);
        }
        return result;
    }
    internal static byte[] Png(Bitmap image, Screenshot shot, ColorProfile profile)
    {
        string? path = profile == ColorProfile.显示器原生 ? MonitorProfile(shot) : null;
        var context = path == null ? new ColorContext(PixelFormats.Bgra32) : new ColorContext(new Uri(path));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Source(image), null, null,
                                              new ReadOnlyCollection<ColorContext>(new[] { context })));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

// DIB 当场交给系统，退出程序仍可粘贴。支持透明图的接收端按需索取带色彩配置的 PNG。
internal sealed class ClipboardWindow : NativeWindow, IDisposable
{
    [DllImport("user32", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32")]
    private static extern bool CloseClipboard();
    [DllImport("user32")]
    private static extern bool EmptyClipboard();
    [DllImport("user32")]
    private static extern IntPtr GetClipboardOwner();
    [DllImport("user32", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32")]
    private static extern IntPtr GlobalLock(IntPtr block);
    [DllImport("kernel32")]
    private static extern bool GlobalUnlock(IntPtr block);
    [DllImport("kernel32")]
    private static extern IntPtr GlobalFree(IntPtr block);
    [DllImport("kernel32", EntryPoint = "RtlMoveMemory")]
    private static extern void CopyMemory(IntPtr to, IntPtr from, UIntPtr size);
    private readonly uint png = RegisterClipboardFormat("PNG");
    private Func<byte[]>? pending;
    private bool writing;
    internal ClipboardWindow()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = "Jiemo.Clipboard" });
    }
    private static IntPtr Allocate(int size, Action<IntPtr> write)
    {
        IntPtr block = GlobalAlloc(2, (UIntPtr)(uint)size);
        if (block == IntPtr.Zero)
            throw new OutOfMemoryException();
        try
        {
            var memory = GlobalLock(block);
            if (memory == IntPtr.Zero)
                throw new Win32Exception();
            try
            {
                write(memory);
            }
            finally
            {
                GlobalUnlock(block);
            }
            return block;
        }
        catch
        {
            GlobalFree(block);
            throw;
        }
    }
    internal void Copy(Bitmap image, Func<byte[]> encode)
    {
        // 先准备数据再打开剪贴板，锁内不调用可能泵送 STA 消息的 GDI+。
        int stride = (checked(image.Width * 3) + 3) & ~3, bytes = checked(stride * image.Height);
        var block = Allocate(checked(40 + bytes),
                             memory =>
                             {
                                 int[] header = [
                                     40, image.Width, image.Height, 1 | (24 << 16), 0, bytes,
                                     (int)(image.HorizontalResolution / .0254),
                                     (int)(image.VerticalResolution / .0254), 0, 0
                                 ];
                                 Marshal.Copy(header, 0, memory, 10);
                                 var bits = image.LockBits(new Rectangle(Point.Empty, image.Size),
                                                           ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                                 try
                                 {
                                     for (int y = 0; y < image.Height; y++)
                                         CopyMemory(memory + 40 + (image.Height - y - 1) * stride,
                                                    bits.Scan0 + y * bits.Stride, (UIntPtr)(uint)stride);
                                 }
                                 finally
                                 {
                                     image.UnlockBits(bits);
                                 }
                             });
        bool opened = false;
        try
        {
            writing = true;
            opened = OpenClipboard(Handle);
            if (!opened)
                throw new System.Runtime.InteropServices.ExternalException("剪贴板正被其他程序占用。");
            if (!EmptyClipboard())
                throw new Win32Exception();
            if (SetClipboardData(8, block) == IntPtr.Zero)
                throw new Win32Exception();
            block = IntPtr.Zero;
            pending = encode;
            SetClipboardData(png, IntPtr.Zero);
        }
        finally
        {
            if (opened)
                CloseClipboard();
            writing = false;
            if (block != IntPtr.Zero)
                GlobalFree(block);
        }
    }
    private void Deliver()
    {
        if (pending == null)
            return;
        byte[] bytes;
        try
        {
            bytes = pending();
        }
        catch (Exception e)
            when (e is IOException or ExternalException or ArgumentException or NotSupportedException)
        {
            // 接收方仍可读取已经交给系统的 DIB（例如编码期间显示器配置文件被移除）。
            System.Diagnostics.Trace.TraceWarning("剪贴板 PNG 编码失败 {0}", e.Message);
            pending = null;
            return;
        }
        var block = Allocate(bytes.Length, p => Marshal.Copy(bytes, 0, p, bytes.Length));
        if (SetClipboardData(png, block) == IntPtr.Zero)
        {
            GlobalFree(block);
            return;
        }
        pending = null;
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0305 && (uint)m.WParam.ToInt64() == png)
        {
            Deliver();
            return;
        }
        if (m.Msg == 0x0306)
        {
            Flush();
            return;
        } // WM_RENDERALLFORMATS
        if (m.Msg == 0x0307)
        {
            pending = null;
            return;
        } // WM_DESTROYCLIPBOARD
        base.WndProc(ref m);
    }
    private void Flush()
    {
        if (writing || pending == null || !OpenClipboard(Handle))
            return;
        try
        {
            if (GetClipboardOwner() == Handle)
                Deliver();
        }
        finally
        {
            CloseClipboard();
        }
    }
    public void Dispose()
    {
        Flush();
        DestroyHandle();
    }
}
