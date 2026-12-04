using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Jiemo;

// 提示条与目标程序是不同的窗口；点击页面输入文字后，普通按键仍送到目标程序。
internal sealed class ScrollSession : Form
{
    private readonly Rectangle area;
    private readonly float scale;
    private readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button play = new() { Text = "自动滚动", AutoSize = true, TabStop = false, Enabled = false };
    private readonly Button done = new() { Text = "完成", AutoSize = true, TabStop = false, Enabled = false };
    private readonly System.Windows.Forms.Timer tick = new() { Interval = 40 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly object gate = new();
    private readonly PreviewPane preview = new();
    private readonly Form border = new PreviewPane();
    private Task<Bitmap?>? worker;
    private volatile int ending;
    private bool closing, auto, paused, ready, horizontal, lost, limit, advanced, atEnd;
    private int length, position, attempts, lastPosition;
    private long lastMotion, lastWheel, lastSend, nextRecovery;
    private Bitmap? thumbnail;
    private string? notice;
    internal Bitmap? Result { get; private set; }
    internal string? Failure { get; private set; }
    private const int EscapeId = 13579;

    [DllImport("user32")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint code);
    [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [DllImport("user32")] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32")] private static extern unsafe uint GetRawInputData(IntPtr handle, uint command, byte* data, ref uint size, uint header);

    private sealed class PreviewPane : Form
    {
        internal PreviewPane()
        {
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
            Opacity = .99; BackColor = Color.FromArgb(43, 49, 52); BackgroundImageLayout = ImageLayout.Zoom;
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x080800a0; return p; }
        }
    }

    internal ScrollSession(Rectangle area, float scale)
    {
        this.area = area; this.scale = scale;
        Text = "截墨 · 滚动长截图"; FormBorderStyle = FormBorderStyle.None;
        TopMost = true; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None; KeyPreview = true;
        Font = new Font(SystemFonts.MessageBoxFont.FontFamily, Math.Max(12, 13 * scale), GraphicsUnit.Pixel);
        status.Text = "在选区内滚动"; status.ForeColor = Color.White;
        var strip = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false,
            Padding = new Padding((int)(5 * scale)), BackColor = Color.FromArgb(40, 45, 49) };
        var cancel = new Button { Text = "取消", AutoSize = true, TabStop = false };
        strip.Controls.AddRange([play, done, cancel, status]); Controls.Add(strip);
        ClientSize = new Size((int)(446 * scale), Math.Max((int)(40 * scale), play.PreferredSize.Height + (int)(15 * scale)));
        PlaceChrome(this, false);
        play.Click += (_, _) => ToggleAuto(); done.Click += (_, _) => Finish(); cancel.Click += (_, _) => Cancel();
        tick.Tick += (_, _) => UpdateSession();
    }

    private void PlaceChrome(Form window, bool picture)
    {
        var screen = Screen.FromRectangle(area).Bounds;
        int gap = Math.Max(3, (int)(6 * scale));
        if (picture) window.Size = horizontal ? new Size((int)(205 * scale), (int)(72 * scale)) :
                                                new Size((int)(104 * scale), (int)(183 * scale));
        var candidates = picture && !horizontal ? new[] {
            new Point(area.Right + gap, area.Top), new Point(area.Left - gap - window.Width, area.Top),
            new Point(area.Left, area.Top - gap - window.Height), new Point(area.Right - window.Width, area.Bottom + gap) } :
            new[] { new Point(area.Left, area.Top - gap - window.Height), new Point(area.Left, area.Bottom + gap),
                    new Point(area.Right + gap, area.Top), new Point(area.Left - gap - window.Width, area.Top) };
        foreach (var p in candidates)
        {
            var box = new Rectangle(p, window.Size);
            if (screen.Contains(box) && (!picture || !box.IntersectsWith(Bounds))) { window.Location = p; return; }
        }
        window.Location = new Point(Math.Max(screen.Left, Math.Min(area.Right - window.Width, screen.Right - window.Width)),
            Math.Max(screen.Top, Math.Min(picture ? area.Top + gap : area.Bottom - window.Height, screen.Bottom - window.Height)));
    }

    private void ExcludeChrome(Form window)
    {
        bool excluded = Environment.OSVersion.Version.Build >= 19041 && SetWindowDisplayAffinity(window.Handle, 0x11);
        // 1903 不能排除悬浮窗；实在没有外侧空间时收起重叠控件，可用全局快捷键完成。
        if (!excluded)
            window.Opacity = window.Bounds.IntersectsWith(area) ? 0 : window == preview ? .99 : 1;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var edge = area; edge.Inflate(2, 2); border.Bounds = edge;
        var ring = new Region(new Rectangle(Point.Empty, edge.Size));
        ring.Exclude(new Rectangle(new Point(2, 2), area.Size)); border.Region = ring;
        border.BackColor = Color.White; border.Show();
        PlaceChrome(preview, true); preview.Show(); ExcludeChrome(preview); ExcludeChrome(this);
        RegisterHotKey(Handle, EscapeId, 0x4000, (int)Keys.Escape);
        RegisterMouse(0x100, Handle);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        Native.DwmFlush();
        worker = Task.Run(Acquire); tick.Start();
    }

    private void RegisterMouse(uint flags, IntPtr target) => RegisterRawInputDevices(
        [new RawDevice { Page = 1, Usage = 2, Flags = flags, Target = target }], 1, (uint)Marshal.SizeOf(typeof(RawDevice)));

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && IsHandleCreated) BeginInvoke((Action)Cancel);
    }

    private Bitmap? Acquire()
    {
        using var source = new DesktopFrames(area);
        var stitch = new ScrollStitcher(area.Width, area.Height, scale);
        long nextThumb = 0; bool captured = false, dirty = false;
        while (ending == 0)
        {
            bool fresh = source.Read(32);
            var change = fresh ? stitch.Push(source.Pixels) : ScrollChange.Still;
            long now = clock.ElapsedMilliseconds;
            if (!captured && !fresh && now > 3500) throw new InvalidOperationException("未能读取显示器的第一帧。");
            captured |= fresh;
            dirty |= change is ScrollChange.First or ScrollChange.Grew or ScrollChange.Limit;
            Bitmap? small = null;
            if (dirty && now >= nextThumb)
            {
                small = stitch.Render(stitch.Horizontal ? 400 : 200, stitch.Horizontal ? 150 : 360);
                nextThumb = now + 65; dirty = false;
            }
            lock (gate)
            {
                if (small != null) { thumbnail?.Dispose(); thumbnail = small; }
                ready = captured; length = stitch.Length; horizontal = stitch.Horizontal; atEnd = stitch.AtEnd;
                if (fresh)
                {
                    if (change == ScrollChange.Lost) lost = true;
                    if (change is ScrollChange.Grew or ScrollChange.Moved or ScrollChange.Limit)
                    {
                        lost = false; position = stitch.Position; lastMotion = now;
                    }
                    if (change == ScrollChange.Grew) advanced = true;
                    if (change == ScrollChange.Limit) limit = true;
                }
            }
            if (change == ScrollChange.Limit)
                while (ending == 0) Thread.Sleep(24);
        }
        return ending == 1 && captured ? stitch.Render() : null;
    }

    internal void Finish() { lock (gate) if (ready && ending == 0) ending = 1; }
    private void Cancel() => ending = 2;

    private void ToggleAuto()
    {
        lock (gate)
        {
            if (!ready || limit) return;
            auto = !auto; paused = false; attempts = 0; nextRecovery = 0;
            lastMotion = clock.ElapsedMilliseconds; lastPosition = position; notice = null;
        }
    }

    private bool Wheel(bool backward)
    {
        Point p = new(area.Left + area.Width / 2, area.Top + area.Height / 2);
        var target = WindowFromPoint(p);
        if (target == IntPtr.Zero) return false;
        int delta = (horizontal ? 120 : -120) * (backward ? -1 : 1);
        return PostMessage(target, horizontal ? 0x020eu : 0x020au, new IntPtr(delta << 16),
            new IntPtr((p.Y << 16) | (p.X & 65535)));
    }

    private void UpdateAuto(long now)
    {
        if (!auto) return;
        if (limit) { Finish(); return; }
        if (!area.Contains(Cursor.Position) && !Bounds.Contains(Cursor.Position))
        { paused = true; lastMotion = now; return; }
        if (paused) { paused = false; lastMotion = now; }
        if (lost)
        {
            if (now < nextRecovery) return;
            if (attempts >= 3) { auto = false; notice = "往回滚一点以接上"; return; }
            Wheel(true); attempts++; nextRecovery = now + 330; lastSend = now;
            return;
        }
        if (position != lastPosition) { attempts = 0; lastPosition = position; }
        if (now - lastMotion >= 1500)
        {
            if (advanced && atEnd) Finish();
            else { auto = false; notice = "这里无法自动滚动"; }
            return;
        }
        int interval = Math.Max(72, Math.Min(210, 88000 / Math.Max(1, horizontal ? area.Width : area.Height)));
        if (now - lastSend >= interval)
        {
            if (!Wheel(false)) { auto = false; notice = "目标窗口未接受自动滚动"; }
            lastSend = now;
        }
    }

    private void UpdateSession()
    {
        if (worker?.IsCompleted == true)
        {
            try { Result = worker.GetAwaiter().GetResult(); }
            catch (Exception ex) { Failure = ex.Message; }
            closing = true; tick.Stop(); Close(); return;
        }
        lock (gate)
        {
            long now = clock.ElapsedMilliseconds;
            if (ending == 0) UpdateAuto(now);
            if (thumbnail != null)
            {
                var old = preview.BackgroundImage; preview.BackgroundImage = thumbnail;
                thumbnail = null; old?.Dispose();
                PlaceChrome(preview, true); ExcludeChrome(preview);
            }
            done.Enabled = ready; play.Enabled = ready && !limit;
            play.Text = auto ? "暂停" : "自动滚动";
            string message = notice ?? (limit ? "已达长度上限" : lost ? "滚动太快，往回滚一点" :
                paused ? "移回选区继续" : advanced && atEnd && lastWheel > lastMotion && now - lastWheel < 1300 &&
                now - lastMotion > 380 ? (horizontal ? "似乎已经到头" : "似乎已经到底") :
                horizontal ? "横向" : "在选区内滚动");
            status.Text = ready ? message + " · " + length + " px" : "正在读取屏幕…";
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Enter) { Finish(); return true; }
        if (key == Keys.Escape) { Cancel(); return true; }
        if (key == Keys.Space) { ToggleAuto(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    protected override unsafe void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam.ToInt32() == EscapeId) { Cancel(); return; }
        if (m.Msg == 0x00ff && area.Contains(Cursor.Position))
        {
            uint header = (uint)(8 + 2 * IntPtr.Size), bytes = 80;
            byte* data = stackalloc byte[80];
            uint count = GetRawInputData(m.LParam, 0x10000003, data, ref bytes, header);
            if (count >= header + 8 && count <= 80 &&
                *(uint*)data == 0 && (*(ushort*)(data + header + 4) & 0xc00) != 0)
            { lock (gate) { auto = false; paused = false; notice = null; lastWheel = clock.ElapsedMilliseconds; } }
        }
        if (m.Msg == 0x007e || (m.Msg == 0x0218 && m.WParam.ToInt32() == 4)) Cancel();
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!closing && worker != null && !worker.IsCompleted) { Cancel(); e.Cancel = true; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cancel();
            tick.Dispose();
            if (worker != null && !worker.IsCompleted)
            {
                try { worker.GetAwaiter().GetResult()?.Dispose(); }
                catch (Exception) when (worker.IsFaulted) { }
            }
            if (IsHandleCreated) { UnregisterHotKey(Handle, EscapeId); RegisterMouse(1, IntPtr.Zero); }
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            lock (gate) { thumbnail?.Dispose(); }
            preview.BackgroundImage?.Dispose(); preview.Dispose(); border.Dispose(); Font.Dispose();
        }
        base.Dispose(disposing);
    }
}
