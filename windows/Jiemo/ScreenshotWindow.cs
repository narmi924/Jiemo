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
    private float zoom = 1, fitZoom = 1;
    private int panX, panY;
    private readonly bool longImage;
    private readonly Size fullSize;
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
        longImage = shot.ScrollArea.HasValue; fullSize = result.Size;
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
            if (longImage)
            {
                int w = Math.Min(image.Width, Math.Min(screen.Width, Math.Max((int)(250 * dpi), shot.Global.Width)));
                int h = Math.Min(image.Height, Math.Min((int)(screen.Height * .8), Math.Max((int)(180 * dpi), shot.Global.Height)));
                Bounds = new Rectangle(CaptureDrawing.Limit(shot.Global.X, screen.Left, screen.Right - w),
                    CaptureDrawing.Limit(shot.Global.Y, screen.Top, screen.Bottom - h), w, h);
                fitZoom = zoom = image.Height >= image.Width ? (float)w / image.Width : (float)h / image.Height;
            }
            target = start = Bounds;
        }
        else
        {
            float factor = Math.Min(230 * dpi / result.Width, 145 * dpi / result.Height);
            var size =
                new Size(Math.Max(1, (int)(result.Width * factor)), Math.Max(1, (int)(result.Height * factor)));
            if (longImage)
            {
                var cut = new Rectangle(0, 0, Math.Min(result.Width, (int)(result.Height * 1.65)),
                    Math.Min(result.Height, (int)(result.Width * .9)));
                cut.Width = Math.Max(1, cut.Width); cut.Height = Math.Max(1, cut.Height);
                factor = Math.Min(230 * dpi / cut.Width, 145 * dpi / cut.Height);
                size = new Size(Math.Max(1, (int)(cut.Width * factor)), Math.Max(1, (int)(cut.Height * factor)));
                image = new Bitmap(size.Width, size.Height);
                using var view = Graphics.FromImage(image);
                view.InterpolationMode = InterpolationMode.HighQualityBilinear;
                view.DrawImage(result, new Rectangle(Point.Empty, size), cut, GraphicsUnit.Pixel);
            }
            else image = new Bitmap(result, size);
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
        if (Pinned && longImage) { DrawLongPin(e.Graphics); return; }
        float factor = Math.Min((float)ClientSize.Width / image.Width, (float)ClientSize.Height / image.Height);
        int w = (int)(factor * image.Width), h = (int)(factor * image.Height);
        if (w == image.Width && h == image.Height)
            e.Graphics.DrawImageUnscaled(image, (Width - w) / 2, (Height - h) / 2);
        else
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            e.Graphics.DrawImage(image, new Rectangle((Width - w) / 2, (Height - h) / 2, w, h));
        }
        if (longImage)
            TextRenderer.DrawText(e.Graphics, $"{fullSize.Width} × {fullSize.Height}", Font,
                new Point(4, Height - Font.Height - 4), Color.White, Color.FromArgb(35, 35, 38));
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
    private void DrawLongPin(Graphics g)
    {
        var src = new RectangleF(panX / zoom, panY / zoom, Math.Min(image.Width, Width / zoom),
            Math.Min(image.Height, Height / zoom));
        var dest = new RectangleF(0, 0, src.Width * zoom, src.Height * zoom);
        g.DrawImage(image, dest, src, GraphicsUnit.Pixel);
    }
    private void Pan(int dx, int dy)
    {
        panX = CaptureDrawing.Limit(panX + dx, 0, Math.Max(0, (int)(image.Width * zoom) - Width));
        panY = CaptureDrawing.Limit(panY + dy, 0, Math.Max(0, (int)(image.Height * zoom) - Height));
        Invalidate();
    }
    private void SetZoom(float value)
    {
        if (longImage)
        {
            zoom = Math.Max(fitZoom * .5f, Math.Min(Math.Max(3, fitZoom), value));
            Pan(0, 0); return;
        }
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
        else if (longImage && (ModifierKeys & Keys.Control) == 0)
        {
            int step = -(int)(54 * Shot.Scale) * Math.Sign(e.Delta);
            if ((ModifierKeys & Keys.Shift) != 0 || image.Width > image.Height) Pan(step, 0); else Pan(0, step);
        }
        else SetZoom(zoom + .1f * Math.Sign(e.Delta));
    }
    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        if (Pinned && longImage)
        {
            bool wide = image.Width > image.Height;
            int step = (int)(42 * Shot.Scale);
            switch (key)
            {
                case Keys.Home: panX = panY = 0; Invalidate(); return true;
                case Keys.End: Pan(image.Width * 4, image.Height * 4); return true;
                case Keys.Left: Pan(-step, 0); return true;
                case Keys.Right: Pan(step, 0); return true;
                case Keys.Up: Pan(0, -step); return true;
                case Keys.Down: Pan(0, step); return true;
                case Keys.PageUp: case Keys.PageDown: case Keys.Space:
                    int sign = key == Keys.PageUp ? -1 : 1;
                    Pan(wide ? sign * Width * 4 / 5 : 0, wide ? 0 : sign * Height * 4 / 5); return true;
            }
        }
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
