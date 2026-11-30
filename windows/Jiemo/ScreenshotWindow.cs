using System.Drawing.Drawing2D;

namespace Jiemo;

internal sealed class ScreenshotWindow : Form
{
    internal Screenshot Shot { get; }
    internal bool Pinned { get; }
    private readonly Bitmap image;
    private readonly Preferences preferences;
    private readonly Action<string, Screenshot> action;
    private readonly FlowLayoutPanel actions =
        new() { AutoSize = true, WrapContents = false, Dock = DockStyle.Bottom, Visible = false };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 4500 };
    private Point? down;
    private Point location;
    private float zoom = 1;
    private int swipe;
    private readonly Rectangle start, target;
    private readonly System.Windows.Forms.Timer fly = new() { Interval = 16 };
    private readonly System.Diagnostics.Stopwatch clock = new();
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x80;
            return p;
        }
    }
    internal ScreenshotWindow(Screenshot shot, Bitmap result, bool pinned, Preferences prefs,
                              Action<string, Screenshot> action)
    {
        Shot = shot;
        Pinned = pinned;
        this.action = action;
        preferences = prefs;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        Text = pinned ? "截墨 · 贴图" : "截墨 · 预览";
        var screen = Screen.FromRectangle(shot.Global).WorkingArea;
        float dpi = shot.Scale;
        if (pinned)
        {
            image = (Bitmap)result.Clone();
            Bounds = shot.Style.Outer(shot.Global, shot.Scale);
            target = start = Bounds;
        }
        else
        {
            float factor = Math.Min(230 * dpi / result.Width, 145 * dpi / result.Height);
            var size =
                new Size(Math.Max(1, (int)(result.Width * factor)), Math.Max(1, (int)(result.Height * factor)));
            image = new Bitmap(result, size);
            int gap = (int)(16 * dpi);
            int w = Math.Max((int)(159 * dpi), size.Width), h = Math.Max((int)(75 * dpi), size.Height);
            bool right = prefs.Corner is Corner.右上角 or Corner.右下角,
                 bottom = prefs.Corner is Corner.右下角 or Corner.左下角;
            target = new Rectangle(right ? screen.Right - w - gap : screen.Left + gap,
                                   bottom ? screen.Bottom - h - gap : screen.Top + gap, w, h);
            start = new Rectangle(shot.Global.X + (shot.Global.Width - w) / 2,
                                  shot.Global.Y + (shot.Global.Height - h) / 2, w, h);
            Bounds = start;
            fly.Tick += (_, _) =>
            {
                double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / 190);
                t = 1 - Math.Pow(1 - t, 3);
                Location = new Point((int)(start.X + (target.X - start.X) * t),
                                     (int)(start.Y + (target.Y - start.Y) * t));
                if (t >= 1)
                    fly.Stop();
            };
            Shown += (_, _) =>
            {
                clock.Start();
                fly.Start();
                timer.Start();
            };
            timer.Tick += (_, _) =>
            {
                if (!Bounds.Contains(Cursor.Position))
                    Close();
            };
        }
        var menu = new ContextMenuStrip();
        ContextMenuStrip = menu;
        void Menu(string label, Action run)
        {
            menu.Items.Add(label, null, (_, _) => run());
        }
        Menu("继续标注", () => action("edit", Shot));
        Menu("复制", () => action("copy", Shot));
        Menu("保存", () => action("save", Shot));
        if (pinned)
        {
            Menu("还原 100% 缩放", () => SetZoom(1));
            Menu("还原不透明", () => Opacity = 1);
            Menu("关闭全部贴图", () => action("closePins", Shot));
        }
        else
            Menu("贴图", () => action("pin", Shot));
        Menu("关闭", Close);
        var commands = pinned ? new[] { ("标注", "edit"), ("复制", "copy"), ("保存", "save") }
                              : new[] { ("标注", "edit"), ("贴图", "pin"), ("保存", "save") };
        foreach (var (label, key) in commands)
        {
            var b = new Button
            {
                Text = label,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                TabStop = false,
                Margin = new Padding(1)
            };
            b.Click += (_, _) => action(key, Shot);
            actions.Controls.Add(b);
        }
        Controls.Add(actions);
        prefs.ApplyTheme(this);
        BackColor = Color.FromArgb(36, 36, 38);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float factor = Math.Min((float)ClientSize.Width / image.Width, (float)ClientSize.Height / image.Height);
        int w = (int)(factor * image.Width), h = (int)(factor * image.Height);
        if (w == image.Width && h == image.Height)
            e.Graphics.DrawImageUnscaled(image, (Width - w) / 2, (Height - h) / 2);
        else
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            e.Graphics.DrawImage(image, new Rectangle((Width - w) / 2, (Height - h) / 2, w, h));
        }
        e.Graphics.DrawRectangle(Pens.DimGray, 0, 0, Width - 1, Height - 1);
    }
    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        actions.Visible = true;
        if (!Pinned)
            timer.Stop();
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!Bounds.Contains(Cursor.Position))
            actions.Visible = false;
        if (!Pinned)
        {
            timer.Interval = 2000;
            timer.Start();
        }
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            down = PointToScreen(e.Location);
            location = Location;
            Capture = true;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (down is not Point from)
            return;
        var current = PointToScreen(e.Location);
        int dx = current.X - from.X, dy = current.Y - from.Y;
        if (Pinned)
        {
            Location = new Point(location.X + dx, location.Y + dy);
            return;
        }
        if (Math.Abs(dx) + Math.Abs(dy) < SystemInformation.DragSize.Width)
            return;
        down = null;
        Capture = false;
        timer.Stop();
        try
        {
            string directory = Path.Combine(Path.GetTempPath(), "Jiemo", "Drag");
            Directory.CreateDirectory(directory);
            foreach (var old in Directory.EnumerateDirectories(directory, "drag-*"))
            {
                var folder = new DirectoryInfo(old);
                if (!Guid.TryParseExact(folder.Name.Substring(5), "N", out _) ||
                    folder.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-10) ||
                    (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                var files = folder.GetFiles();
                if (files.Length != 1 || !files[0].Extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    files[0].Delete();
                    folder.Delete();
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            var drop = Directory.CreateDirectory(Path.Combine(directory, "drag-" + Guid.NewGuid().ToString("N")));
            using var full = Shot.Render();
            var path =
                Path.Combine(drop.FullName, Screenshot.FileName(preferences.Template, full.Size, DateTime.Now));
            var converted = ImageOutput.ForOutput(full, Shot, exportProfile);
            try
            {
                File.WriteAllBytes(path, ImageOutput.Png(converted, Shot, exportProfile));
            }
            finally
            {
                if (!ReferenceEquals(full, converted))
                    converted.Dispose();
            }
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, new[] { path });
            DoDragDrop(data, DragDropEffects.Copy);
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, ex.Message, "无法拖出截图");
        }
        finally
        {
            if (!IsDisposed)
                timer.Start();
        }
    }
    internal ColorProfile exportProfile;
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        bool click = down != null;
        down = null;
        Capture = false;
        if (!Pinned && click && e.Button == MouseButtons.Left)
            action("edit", Shot);
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (Pinned)
            Close();
    }
    private void SetZoom(float value)
    {
        zoom = Math.Max(.5f, Math.Min(3, value));
        var center = new Point(Left + Width / 2, Top + Height / 2);
        int w = Math.Max(1, (int)(image.Width * zoom)), h = Math.Max(1, (int)(image.Height * zoom));
        Bounds = new Rectangle(center.X - w / 2, center.Y - h / 2, w, h);
        Invalidate();
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!Pinned)
            return;
        if ((ModifierKeys & Keys.Alt) != 0)
            Opacity = Math.Min(1, Math.Max(.15, Opacity + .05 * Math.Sign(e.Delta)));
        else
            SetZoom(zoom + .1f * Math.Sign(e.Delta));
    }
    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        switch (key)
        {
            case Keys.Escape:
            case Keys.Control | Keys.W:
                Close();
                return true;
            case Keys.Control | Keys.S:
                action("save", Shot);
                return true;
            case Keys.Control | Keys.C:
                action("copy", Shot);
                return true;
            case Keys.Control | Keys.D0:
                SetZoom(1);
                return true;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Add:
                SetZoom(zoom + .1f);
                return true;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Subtract:
                SetZoom(zoom - .1f);
                return true;
        }
        return base.ProcessCmdKey(ref m, key);
    }
    protected override void WndProc(ref Message m)
    {
        if (!Pinned && m.Msg == 0x020E)
        {
            swipe += (short)(m.WParam.ToInt64() >> 16);
            if (Math.Abs(swipe) >= 120)
                Close();
            return;
        }
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            fly.Dispose();
            timer.Dispose();
            image?.Dispose();
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }
}
