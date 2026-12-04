using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Media;

namespace Jiemo;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var instance = new Mutex(false, @"Local\Jiemo.Windows.Tray", out bool first);
        if (!first)
        {
            HotkeyWindow.ReopenSettings();
            return;
        }
        using var tray = new TrayContext();
        Application.Run(tray);
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private Preferences options = Preferences.Load();
    private readonly ContextMenuStrip menu = new();
    private readonly NotifyIcon tray;
    private readonly Icon icon;
    private readonly HotkeyWindow hotkeys;
    private readonly ClipboardWindow clipboard = new();
    private readonly List<ScreenshotWindow> surfaces = [];
    private readonly HashSet<FrozenDesktop> sources = [];
    private readonly System.Windows.Forms.Timer delay = new() { Interval = 190 },
                                                cool = new() { Interval = 30000 };
    private int command;
    private Screenshot? last, next;
    private Bitmap? nextImage;
    private FinishAction lastAction;
    private bool busy;
    private ScrollSession? scrolling;
    private const int SettingsCommand = 7;
    internal TrayContext()
    {
        using var stream = typeof(TrayContext).Assembly.GetManifestResourceStream("Jiemo.Jiemo.ico")!;
        using var sourceIcon = new Icon(stream, SystemInformation.SmallIconSize);
        icon = (Icon)sourceIcon.Clone();
        hotkeys = new HotkeyWindow(id =>
                                   {
                                       if (id == SettingsCommand)
                                           Settings();
                                       else
                                           Capture(id);
                                   });
        var errors = hotkeys.Register(options.Shortcuts);
        menu.Opening += (_, _) => BuildMenu();
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            if (command == SettingsCommand)
                Settings();
            else
                Capture(command);
        };
        cool.Tick += (_, _) =>
        {
            if (!busy)
            {
                cool.Stop();
                foreach (var source in sources)
                    source.Compress();
            }
        };
        tray = new NotifyIcon
        {
            Icon = icon,
            Text = "截墨 · 双击截图，右键打开菜单",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => Queue(1);
        if (errors != null)
            Message("部分快捷键不可用", errors);
    }
    private void Message(string title, string message) => tray.ShowBalloonTip(2500, title, message,
                                                                              ToolTipIcon.Info);
    private void Queue(int id)
    {
        command = id;
        delay.Stop();
        delay.Start();
    }
    private void BuildMenu()
    {
        while (menu.Items.Count > 0)
            menu.Items[0].Dispose();
        for (int i = 0; i < options.Shortcuts.Length; i++)
        {
            int id = i + 1;
            var item = new ToolStripMenuItem(id == 5 && scrolling != null ? "完成长截图" : SettingsForm.Actions[i], null, (_, _) => Queue(id));
            item.ShortcutKeyDisplayString = SettingsForm.Shortcut(options.Shortcuts[i]);
            item.Enabled = id != 4 || !options.LastRegion.IsEmpty;
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("标注上次截图", null, (_, _) => Queue(6)).Enabled = last != null;
        menu.Items
            .Add("贴图上次截图", null,
                 (_, _) =>
                 {
                     if (last != null)
                         SurfaceAction("pin", last);
                 })
            .Enabled = last != null;
        menu.Items.Add("关闭全部贴图", null, (_, _) => ClosePins()).Enabled = surfaces.Any(s => s.Pinned);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置…", null, (_, _) => Queue(SettingsCommand));
        menu.Items.Add("检查更新…", null,
                       (_, _) => Process.Start(new ProcessStartInfo(
                           "https://github.com/r0eXpeR/Jiemo/releases")
                       { UseShellExecute = true }));
        menu.Items.Add("反馈问题…", null,
                       (_, _) => Process.Start(new ProcessStartInfo(
                           "https://github.com/r0eXpeR/Jiemo/issues")
                       { UseShellExecute = true }));
        menu.Items.Add("退出截墨", null, (_, _) => ExitThread());
        options.ApplyTheme(menu);
    }
    private void Settings()
    {
        if (busy)
            return;
        busy = true;
        bool saved = false;
        // 录制原有组合键时，让键盘事件到达设置窗口。
        hotkeys.Unregister();
        try
        {
            using var dialog = new SettingsForm(options, hotkeys.Change);
            if (dialog.ShowDialog() == DialogResult.OK)
            {
                options = dialog.Values;
                saved = true;
            }
        }
        finally
        {
            if (!saved)
            {
                var error = hotkeys.Change(options.Shortcuts);
                if (error != null) Message("部分快捷键不可用", error);
            }
            busy = false;
        }
    }
    private void Capture(int id, Screenshot? reopen = null)
    {
        if (scrolling != null && id == 5) { scrolling.Finish(); return; }
        if (busy) return;
        if (id == 6)
        {
            reopen ??= last;
            if (reopen == null)
                return;
        }
        busy = true;
        cool.Stop();
        next = null;
        var focus = Native.GetForegroundWindow();
        var hidden = surfaces.Where(s => s.Visible).ToArray();
        try
        {
            foreach (var s in hidden)
                s.Hide();
            if (hidden.Length > 0)
                Native.DwmFlush();
            FrozenDesktop source;
            if (reopen != null)
                source = reopen.Source;
            else
            {
                source = FrozenDesktop.Capture();
                sources.Add(source);
            }
            if (id is 3 or 4)
            {
                var screen = Screen.FromPoint(Cursor.Position);
                var area = screen.Bounds;
                if (id == 4)
                {
                    var original = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == options.LastDisplay);
                    if (original == null || options.LastRegion.IsEmpty)
                    {
                        Message("重截上次区域", "上次截图所在的屏幕或选区不可用。");
                        return;
                    }
                    area = options.LastRegion;
                    area.Offset(original.Bounds.Location);
                    area = Rectangle.Intersect(area, original.Bounds);
                    if (area.IsEmpty)
                        return;
                }
                float scale = Native.ScaleAt(area.Location);
                area.Offset(-source.Desktop.X, -source.Desktop.Y);
                Complete(new Screenshot(source, area, new CaptureDrawing(), options.Frame, scale),
                         FinishAction.Default);
            }
            else
            {
                using var editor =
                    new CaptureOverlay(source, options, id == 2 || reopen != null, Complete, reopen, id == 5);
                editor.ShowDialog();
                if (editor.ScrollRegion is Rectangle region)
                {
                    Native.DwmFlush();
                    using var session = new ScrollSession(region, Native.ScaleAt(region.Location));
                    scrolling = session;
                    try { session.ShowDialog(); }
                    finally { scrolling = null; }
                    if (session.Failure != null) Message("长截图已停止", session.Failure);
                    if (session.Result is Bitmap image)
                    {
                        var pixels = new FrozenDesktop(image, new Rectangle(region.Location, image.Size), []);
                        sources.Add(pixels);
                        var whole = new Rectangle(Point.Empty, image.Size);
                        Complete(new Screenshot(pixels, whole, new CaptureDrawing(), editor.ScrollStyle,
                            Native.ScaleAt(region.Location), region), FinishAction.Default);
                    }
                }
            }
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or IOException or
                                      UnauthorizedAccessException or OutOfMemoryException or Win32Exception)
        {
            Trace.TraceWarning("截图失败 {0}", e);
            Message("截墨未能完成截图", e.Message);
        }
        finally
        {
            foreach (var s in hidden)
                if (!s.IsDisposed && (s.Pinned || next == null))
                    s.Show();
            if (focus != IntPtr.Zero)
                Native.SetForegroundWindow(focus);
            busy = false;
            if (next != null)
            {
                foreach (var s in surfaces.Where(s => !s.Pinned).ToArray())
                    s.Close();
                last = next;
                if (lastAction == FinishAction.Pin)
                    ShowSurface(next, true, nextImage);
                else if (options.Preview)
                    ShowSurface(next, false, nextImage);
                if (options.Sound)
                    SystemSounds.Asterisk.Play();
                if (options.Feedback && !options.Preview && lastAction != FinishAction.Pin)
                    Message("截墨", "截图已完成。");
                options.Save();
            }
            nextImage?.Dispose();
            nextImage = null;
            next = null;
            CollectSources();
            cool.Start();
        }
    }
    private void Complete(Screenshot shot, FinishAction action)
    {
        bool copy = action == FinishAction.Copy ||
                    (action == FinishAction.Default && options.Output != OutputAction.仅保存);
        bool save = action == FinishAction.Save ||
                    (action == FinishAction.Default && options.Output != OutputAction.仅复制);
        nextImage?.Dispose();
        nextImage = shot.Render();
        if (copy || save)
            Output(shot, copy, save, nextImage);
        if (shot.ScrollArea == null)
        {
            var owner = Screen.FromRectangle(shot.Global);
            var area = shot.Global;
            area.Offset(-owner.Bounds.X, -owner.Bounds.Y);
            options.LastRegion = area;
            options.LastDisplay = owner.DeviceName;
        }
        next = shot;
        lastAction = action;
    }
    private void Output(Screenshot shot, bool copy, bool save, Bitmap? ready = null)
    {
        using var rendered = ready == null ? shot.Render() : null;
        var image = ready ?? rendered!;
        var profile = options.Profile;
        var converted = ImageOutput.ForOutput(image, shot, profile);
        try
        {
            if (copy)
            {
                var owned = (Bitmap)converted.Clone();
                var encoded = Task.Run(() =>
                                       { using (owned) return ImageOutput.Png(owned, shot, profile); });
                clipboard.Copy(converted, () => encoded.GetAwaiter().GetResult());
                if (save)
                    Screenshot.SaveUnique(encoded.GetAwaiter().GetResult(), options, converted.Size);
            }
            else if (save)
                Screenshot.SaveUnique(ImageOutput.Png(converted, shot, profile), options, converted.Size);
        }
        finally
        {
            if (!ReferenceEquals(image, converted))
                converted.Dispose();
        }
    }
    private void SurfaceAction(string key, Screenshot shot)
    {
        try
        {
            switch (key)
            {
                case "edit":
                    Capture(6, shot);
                    break;
                case "pin":
                    ShowSurface(shot, true);
                    break;
                case "closePins":
                    ClosePins();
                    break;
                case "save":
                    Output(shot, false, true);
                    break;
                case "copy":
                    Output(shot, true, false);
                    break;
            }
        }
        catch (Exception e)
            when (e is ExternalException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Message("截墨", e.Message);
        }
    }
    private void ClosePins()
    {
        foreach (var s in surfaces.Where(s => s.Pinned).ToArray())
            s.Close();
    }
    private void ShowSurface(Screenshot shot, bool pinned, Bitmap? ready = null)
    {
        using var rendered = ready == null ? shot.Render() : null;
        var image = ready ?? rendered!;
        var window =
            new ScreenshotWindow(shot, image, pinned, options, SurfaceAction) { exportProfile = options.Profile };
        surfaces.Add(window);
        window.FormClosed += (_, _) =>
        {
            surfaces.Remove(window);
            if (!busy)
                CollectSources();
        };
        window.Show();
    }
    private void CollectSources()
    {
        foreach (var s in sources
                     .Where(s => s != last?.Source && s != next?.Source && !surfaces.Any(w => w.Shot.Source == s))
                     .ToArray())
        {
            sources.Remove(s);
            s.Dispose();
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            delay.Dispose();
            cool.Dispose();
            busy = true;
            foreach (var window in surfaces.ToArray())
                window.Close();
            foreach (var source in sources)
                source.Dispose();
            tray.Visible = false;
            tray.Dispose();
            icon.Dispose();
            menu.Dispose();
            hotkeys.Dispose();
            clipboard.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string name);
    [DllImport("user32")]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);
    private const string Title = "Jiemo.Windows.Hotkeys";
    private readonly Action<int> trigger;
    private int[] current = new int[SettingsForm.Actions.Length];
    internal HotkeyWindow(Action<int> trigger)
    {
        this.trigger = trigger;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3), Caption = Title });
    }
    internal static void ReopenSettings()
    {
        var hwnd = FindWindowEx(new IntPtr(-3), IntPtr.Zero, null, Title);
        if (hwnd != IntPtr.Zero)
            PostMessage(hwnd, 0x8001, IntPtr.Zero, IntPtr.Zero);
    }
    internal string? Register(int[] keys)
    {
        var failed = new List<string>();
        for (int i = 0; i < keys.Length; i++)
        {
            int k = keys[i];
            if (k == 0)
                continue;
            var flags = (Keys)k;
            uint mods = 0x4000;
            if ((flags & Keys.Control) != 0)
                mods |= 2;
            if ((flags & Keys.Alt) != 0)
                mods |= 1;
            if ((flags & Keys.Shift) != 0)
                mods |= 4;
            if (RegisterHotKey(Handle, i + 1, mods, (uint)(flags & Keys.KeyCode)))
                current[i] = k;
            else
                failed.Add(SettingsForm.Actions[i] + " " + SettingsForm.Shortcut(k));
        }
        return failed.Count == 0 ? null : "快捷键已被占用：" + string.Join("，", failed);
    }
    internal void Unregister()
    {
        for (int i = 0; i < current.Length; i++)
            if (current[i] != 0)
                UnregisterHotKey(Handle, i + 1);
        current = new int[SettingsForm.Actions.Length];
    }
    internal string? Change(int[] keys)
    {
        var previous = current;
        Unregister();
        var error = Register(keys);
        if (error != null)
        {
            Unregister();
            Register(previous);
        }
        return error;
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312)
            trigger(m.WParam.ToInt32());
        else if (m.Msg == 0x8001)
            trigger(7);
        else
            base.WndProc(ref m);
    }
    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}
