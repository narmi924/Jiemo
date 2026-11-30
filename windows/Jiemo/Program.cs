using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Jiemo;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var instance = new Mutex(false, @"Local\Jiemo.Windows.Tray", out bool first);
        if (!first)
        {
            MessageBox.Show("截墨已在运行，请从系统托盘打开。", "截墨");
            return;
        }
        using var tray = new TrayContext();
        Application.Run(tray);
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private readonly ContextMenuStrip menu = new();
    private readonly HotkeyWindow hotkeys;
    private readonly Icon icon;
    private readonly NotifyIcon tray;
    private CaptureOverlay? overlay;
    // 给系统托盘菜单留出关闭时间，避免菜单出现在冻结画面中。
    private readonly System.Windows.Forms.Timer menuDelay = new() { Interval = 200 };
    private bool annotateFromMenu;

    internal TrayContext()
    {
        using var stream = typeof(TrayContext).Assembly.GetManifestResourceStream("Jiemo.Jiemo.ico")!;
        using var source = new Icon(stream, SystemInformation.SmallIconSize);
        icon = (Icon)source.Clone();
        hotkeys = new HotkeyWindow(StartCapture);
        AddCaptureItem("区域截图", false, "Ctrl+Shift+F1", hotkeys.QuickRegistered);
        AddCaptureItem("区域截图并标注", true, "Ctrl+Shift+F2", hotkeys.EditRegistered);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出截墨", null, (_, _) => ExitThread());
        menuDelay.Tick += (_, _) =>
        {
            menuDelay.Stop();
            StartCapture(annotateFromMenu);
        };
        tray = new NotifyIcon { Icon = icon, Text = "截墨 · 双击截图，右键打开菜单", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => QueueCapture(false);
        string message = hotkeys.QuickRegistered && hotkeys.EditRegistered
            ? "按 Ctrl+Shift+F1 框选复制，或按 Ctrl+Shift+F2 原地标注。"
            : "部分快捷键注册失败，右键托盘图标仍可截图。";
        tray.ShowBalloonTip(3000, "截墨已就绪", message, ToolTipIcon.Info);
    }

    private void AddCaptureItem(string text, bool annotate, string shortcut, bool registered)
    {
        var item = new ToolStripMenuItem(text, null, (_, _) => QueueCapture(annotate))
        {
            ShortcutKeyDisplayString = registered ? shortcut : $"{shortcut}（不可用）"
        };
        menu.Items.Add(item);
    }

    private void QueueCapture(bool annotate)
    {
        annotateFromMenu = annotate;
        menuDelay.Start();
    }

    private void StartCapture(bool annotate)
    {
        menuDelay.Stop();
        if (overlay != null) return;
        Rectangle desktop = SystemInformation.VirtualScreen;
        try
        {
            // 覆盖层出现之前一次性冻结虚拟桌面，所有坐标均为设备像素。
            using var frozen = new Bitmap(desktop.Width, desktop.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(frozen))
                graphics.CopyFromScreen(desktop.Location, Point.Empty, desktop.Size, CopyPixelOperation.SourceCopy);
            using var session = new CaptureOverlay(frozen, desktop, annotate);
            overlay = session;
            session.ShowDialog();
        }
        catch (Exception error) when (error is Win32Exception or ExternalException or ArgumentException or OutOfMemoryException)
        {
            tray.ShowBalloonTip(4000, "截墨未能截图", error.Message, ToolTipIcon.Warning);
        }
        finally
        {
            overlay = null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            overlay?.Close();
            menuDelay.Dispose();
            tray.Visible = false;
            tray.Dispose();
            menu.Dispose();
            icon.Dispose();
            hotkeys.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    private const uint ControlShiftNoRepeat = 0x0002 | 0x0004 | 0x4000;
    private readonly Action<bool> start;
    internal bool QuickRegistered { get; }
    internal bool EditRegistered { get; }

    internal HotkeyWindow(Action<bool> start)
    {
        this.start = start;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
        QuickRegistered = RegisterHotKey(Handle, 1, ControlShiftNoRepeat, (uint)Keys.F1);
        EditRegistered = RegisterHotKey(Handle, 2, ControlShiftNoRepeat, (uint)Keys.F2);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0312) // WM_HOTKEY
            start(message.WParam == 2);
        else
            base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (QuickRegistered) UnregisterHotKey(Handle, 1);
        if (EditRegistered) UnregisterHotKey(Handle, 2);
        DestroyHandle();
    }
}
