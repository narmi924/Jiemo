using System.Drawing.Drawing2D;

namespace Jiemo;

internal sealed partial class CaptureOverlay
{
    private static readonly (InkTool Tool, string Label, Keys Key)[] Tools = [
        (InkTool.Rectangle, "矩形", Keys.R), (InkTool.Ellipse, "椭圆", Keys.O), (InkTool.Arrow, "箭头", Keys.A),
        (InkTool.Pen, "画笔", Keys.P), (InkTool.Highlighter, "高亮", Keys.H), (InkTool.Text, "文字", Keys.T),
        (InkTool.Cover, "打码", Keys.M), (InkTool.Number, "序号", Keys.N), (InkTool.Spotlight, "聚光灯", Keys.S)
    ];
    private readonly Dictionary<InkTool, ToolStripButton> buttons = [];
    private ToolStripButton undo = null!, redo = null!;
    private ToolStripDropDownButton styles = null!, frame = null!;
    private InkTool Effective => selected >= 0 ? drawing[selected].Tool : tool;
    private ToolStripButton Button(string title, string shortcut, Action action)
    {
        var item = new ToolStripButton(title)
        {
            ToolTipText = title + " (" + shortcut + ")",
            DisplayStyle = ToolStripItemDisplayStyle.Text
        };
        item.Click += (_, _) => action();
        toolbar.Items.Add(item);
        return item;
    }
    private void BuildToolbar()
    {
        toolbar = new ToolStrip { Dock = DockStyle.None, GripStyle = ToolStripGripStyle.Hidden, AutoSize = false };
        styles = new ToolStripDropDownButton("样式");
        frame = new ToolStripDropDownButton("窗口外观");
        Controls.Add(toolbar);
        buttons[InkTool.Select] = Button("选择", "V", () => Choose(InkTool.Select));
        foreach (var t in Tools)
            buttons[t.Tool] =
                Button(t.Label, t.Key.ToString(), () => Choose(tool == t.Tool ? InkTool.Select : t.Tool));
        toolbar.Items.Add(styles);
        styles.DropDownItems.Add("样式");
        styles.DropDownOpening += (_, _) => StyleMenu();
        if (!Document) toolbar.Items.Add(frame);
        frame.DropDownItems.Add("窗口外观");
        frame.DropDownOpening += (_, _) => FrameMenu();
        undo = Button("撤销", "Ctrl+Z", () => History(false));
        redo = Button("重做", "Ctrl+Y", () => History(true));
        if (allowScroll) Button("长截图", "Ctrl+L", StartScroll);
        Button("贴图", "Ctrl+P", () => Finish(FinishAction.Pin));
        Button("保存", "Ctrl+S", () => Finish(FinishAction.Save));
        Button(options.Output.ToString(), "Enter", () => Finish(FinishAction.Default));
        Button("取消", "Esc", Close);
        options.ApplyTheme(toolbar);
    }
    private void Choose(InkTool next)
    {
        CommitText();
        selected = -1;
        tool = next;
        adjustment = "";
        RefreshBar();
        Invalidate();
    }
    private void RefreshBar()
    {
        foreach (var pair in buttons)
            pair.Value.Checked = pair.Key == tool;
        styles.Enabled = Effective is not (InkTool.Select or InkTool.Spotlight);
        undo.Enabled = drawing.CanUndo;
        redo.Enabled = drawing.CanRedo;
        PositionBar();
    }
    private void PositionBar()
    {
        if (!editing)
            return;
        if (Document) { LayoutDocument(); return; }
        var size = toolbar.GetPreferredSize(Size.Empty);
        toolbar.Size = new Size(Math.Min(monitor.Width, size.Width), size.Height);
        toolbar.Location =
            CaptureDrawing.PlaceToolbar(style.Outer(selection, ScaleFactor), monitor, toolbar.Size, Px(5));
    }
    private static void Option(ToolStripItemCollection list, string title, bool check, Action action)
    {
        var item = new ToolStripMenuItem(title) { Checked = check };
        item.Click += (_, _) => action();
        list.Add(item);
    }
    private void ChangeStyle(Action change, bool grouped = false)
    {
        change();
        if (input != null && draft != null)
        {
            draft.Color = ink;
            draft.FontSize = fontSize;
            draft.Label = label;
            var oldFont = inputFont;
            inputFont =
                new Font(SystemFonts.MessageBoxFont.FontFamily, fontSize * draft.Scale, GraphicsUnit.Pixel);
            input.Font = inputFont;
            oldFont?.Dispose();
            input.ForeColor = ink;
            input.BackColor = ink.GetBrightness() > .82f ? Color.DimGray : Color.White;
            input.Focus();
            Invalidate(selection);
            return;
        }
        if (selected >= 0)
        {
            var s = drawing[selected].Copy();
            s.Width = width;
            s.FontSize = fontSize;
            s.Strength = strength;
            s.Filled = filled;
            s.Label = label;
            s.Mode = mode;
            s.Color = s.Tool == InkTool.Highlighter ? highlight : ink;
            drawing.Replace(selected, s, !grouped);
        }
        RefreshBar();
        Invalidate();
    }
    private void StyleMenu()
    {
        var menu = styles.DropDownItems;
        menu.Clear();
        var kind = Effective;
        if (kind != InkTool.Cover)
        {
            var colors = new ToolStripMenuItem("颜色");
            menu.Add(colors);
            foreach (var (name, color)
                         in new[] { ("红", Color.FromArgb(255, 59, 48)), ("橙", Color.FromArgb(255, 149, 0)), ("黄", Color.FromArgb(255, 204, 0)),
                                    ("绿", Color.FromArgb(52, 199, 89)), ("蓝", Color.FromArgb(0, 122, 255)), ("紫", Color.FromArgb(175, 82, 222)),
                                    ("白", Color.White), ("黑", Color.FromArgb(28, 28, 30)) })
                Option(colors.DropDownItems, name, (kind == InkTool.Highlighter ? highlight : ink) == color,
                       () => ChangeStyle(() =>
                                         {
                                             if (kind == InkTool.Highlighter)
                                                 highlight = color;
                                             else
                                                 ink = color;
                                         }));
            Option(colors.DropDownItems, "自定义…", false,
                   () =>
                   {
                       using var dialog = new ColorDialog
                       {
                           Color = kind == InkTool.Highlighter ? highlight : ink,
                           FullOpen = true
                       };
                       if (dialog.ShowDialog(this) == DialogResult.OK)
                           ChangeStyle(() =>
                                       {
                                           if (kind == InkTool.Highlighter)
                                               highlight = dialog.Color;
                                           else
                                               ink = dialog.Color;
                                       });
                   });
        }
        if (kind == InkTool.Text)
        {
            foreach (LabelStyle value in Enum.GetValues(typeof(LabelStyle)))
                Option(menu, value.ToString(), label == value, () => ChangeStyle(() => label = value));
            foreach (int pt in new[] { 14, 18, 24, 32 })
                Option(menu, pt + " pt", fontSize == pt, () => ChangeStyle(() => fontSize = pt));
        }
        else if (kind == InkTool.Cover)
        {
            foreach (CoverMode value in Enum.GetValues(typeof(CoverMode)))
                Option(menu, value.ToString(), mode == value, () => ChangeStyle(() => mode = value));
            foreach (int n in new[] { 1, 2, 3, 4, 5 })
                Option(menu, "强度 " + n, strength == n, () => ChangeStyle(() => strength = n));
        }
        else
        {
            if (kind is InkTool.Rectangle or InkTool.Ellipse)
                Option(menu, "填充", filled, () => ChangeStyle(() => filled = !filled));
            foreach (float pt in new[] { 2f, 3.5f, 6f, 9f })
                Option(menu, pt + " pt", width == pt, () => ChangeStyle(() => width = pt));
        }
    }
    private void FrameMenu()
    {
        var menu = frame.DropDownItems;
        menu.Clear();
        void Update(Action action)
        {
            drawing.Remember();
            action();
            RefreshBar();
            Invalidate();
        }
        Option(menu, "启用窗口外观", style.Enabled, () => Update(() => style.Enabled = !style.Enabled));
        var bg = new ToolStripMenuItem("背景");
        menu.Add(bg);
        foreach (Backdrop value in Enum.GetValues(typeof(Backdrop)))
            Option(bg.DropDownItems, value.ToString(), style.Background == value,
                   () => Update(() =>
                                {
                                    style.Enabled = true;
                                    style.Background = value;
                                }));
        Option(menu, "显示标题栏", style.Header,
               () => Update(() =>
                            {
                                style.Enabled = true;
                                style.Header = !style.Header;
                            }));
        Option(menu, "深色标题栏", style.DarkHeader,
               () => Update(() =>
                            {
                                style.Enabled = true;
                                style.DarkHeader = !style.DarkHeader;
                            }));
        Option(menu, "投影", style.Shadow,
               () => Update(() =>
                            {
                                style.Enabled = true;
                                style.Shadow = !style.Shadow;
                            }));
        var radius = new ToolStripMenuItem("圆角");
        menu.Add(radius);
        foreach (int n in new[] { 0, 12, 20 })
            Option(radius.DropDownItems, n + " pt", style.Radius == n,
                   () => Update(() =>
                                {
                                    style.Enabled = true;
                                    style.Radius = n;
                                }));
        var pad = new ToolStripMenuItem("留白");
        menu.Add(pad);
        foreach (int n in new[] { 0, 16, 32, 52 })
            Option(pad.DropDownItems, n + " pt", style.Padding == n,
                   () => Update(() =>
                                {
                                    style.Enabled = true;
                                    style.Padding = n;
                                }));
        Option(menu, "设为默认", false,
               () =>
               {
                   options.Frame = style.Copy();
                   options.Save();
               });
    }
    private void History(bool forward)
    {
        CommitText();
        if (forward)
            drawing.Redo();
        else
            drawing.Undo();
        if (!Document) selection = drawing.Crop;
        selected = -1;
        adjustment = "";
        RefreshBar();
        Invalidate();
    }
    private bool Group(string key)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        bool grouped = adjustment == key && now - lastAdjustment < System.Diagnostics.Stopwatch.Frequency * .45;
        lastAdjustment = now;
        adjustment = key;
        return grouped;
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Document && (ModifierKeys & Keys.Alt) == 0) { PanDocument(-Math.Sign(e.Delta) * Px(56), (ModifierKeys & Keys.Shift) != 0); return; }
        if (!editing || Effective is InkTool.Select or InkTool.Spotlight)
            return;
        int step = Math.Sign(e.Delta);
        ChangeStyle(
            () =>
            {
                if (Effective == InkTool.Text)
                    fontSize = Math.Max(11, Math.Min(64, fontSize + 2 * step));
                else if (Effective == InkTool.Cover)
                    strength = Math.Max(1, Math.Min(5, strength + .5f * step));
                else
                    width = Math.Max(1.5f, Math.Min(16, width + .5f * step));
            },
            Group("滚轮" + selected));
        string value = Effective == InkTool.Text ? $"字号 {fontSize} pt"
                       : Effective == InkTool.Cover ? $"强度 {strength}"
                                                    : $"粗细 {width} pt";
        (tip ??= new ToolTip()).Show(value, this, e.X + Px(12), e.Y + Px(15), 650);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (input != null)
        {
            if (input.Composing)
                return base.ProcessCmdKey(ref msg, keys);
            if (keys == (Keys.Shift | Keys.Enter))
            {
                input.SelectedText = Environment.NewLine;
                return true;
            }
            if (keys == Keys.Enter)
            {
                CommitText();
                return true;
            }
            if (keys == Keys.Escape)
            {
                EndText(false);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }
        if (keys is Keys.Escape or (Keys.Control | Keys.OemPeriod))
        {
            Escape();
            return true;
        }
        if (keys == (Keys.Control | Keys.L) && editing && allowScroll) { StartScroll(); return true; }
        if (keys == Keys.L && !Document)
        {
            magnifier = !magnifier;
            Invalidate();
            return true;
        }
        if (!editing && (keys == Keys.C || keys == (Keys.Shift | Keys.C)))
        {
            var p = Clipped(cursor, ImageBounds);
            var c = frozen.GetPixel(p.X, p.Y);
            Clipboard.SetText(keys == Keys.C ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"rgb({c.R}, {c.G}, {c.B})");
            Close();
            return true;
        }
        if (!Document && keys == (Keys.Control | Keys.A) && drag == Drag.None)
        {
            selection = monitor;
            OpenEditor();
            return true;
        }
        if (!editing || drag != Drag.None)
            return base.ProcessCmdKey(ref msg, keys);
        var code = keys & Keys.KeyCode;
        if (code is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            int step = Px((keys & Keys.Shift) != 0 ? 10 : 1);
            int dx = code == Keys.Left ? -step
                     : code == Keys.Right ? step
                                          : 0,
                dy = code == Keys.Up ? -step
                     : code == Keys.Down ? step
                                         : 0;
            if (selected >= 0)
            {
                var s = drawing[selected].Copy();
                var box = s.Bounds;
                s.Transform(box, MoveBox(box, dx, dy, new Rectangle(Point.Empty, selection.Size)));
                drawing.Replace(selected, s, !Group("微调" + selected));
                RefreshBar();
            }
            else if (Document) { PanDocument((dx == 0 ? dy : dx) * 12, dx != 0); return true; }
            else if ((keys & Keys.Alt) != 0)
                selection = ResizeBox(selection, 4, dx, dy, monitor, false);
            else
                selection = MoveBox(selection, dx, dy, monitor);
            if (!Document) drawing.Reframe(selection);
            PositionBar();
            Invalidate();
            return true;
        }
        switch (keys)
        {
            case Keys.Enter:
                Finish(FinishAction.Default);
                break;
            case Keys.Control | Keys.C:
                Finish(FinishAction.Copy);
                break;
            case Keys.Control | Keys.S:
                Finish(FinishAction.Save);
                break;
            case Keys.Control | Keys.P:
                Finish(FinishAction.Pin);
                break;
            case Keys.Control | Keys.Z:
                History(false);
                break;
            case Keys.Control | Keys.Y:
            case Keys.Control | Keys.Shift | Keys.Z:
                History(true);
                break;
            case Keys.Delete:
            case Keys.Back:
                if (selected >= 0)
                {
                    drawing.Remove(selected);
                    selected = -1;
                    RefreshBar();
                    Invalidate();
                }
                break;
            case Keys.Control | Keys.D:
                if (selected >= 0)
                {
                    var s = drawing[selected].Copy();
                    var b = s.Bounds;
                    s.Transform(b, MoveBox(b, Px(8), Px(8), new Rectangle(Point.Empty, selection.Size)));
                    drawing.Add(s);
                    selected = drawing.Count - 1;
                    RefreshBar();
                    Invalidate();
                }
                break;
            case Keys.Tab:
            case Keys.Shift | Keys.Tab:
                if (drawing.Count > 0)
                {
                    selected = selected < 0 ? (keys == Keys.Tab ? 0 : drawing.Count - 1)
                                            : (selected + (keys == Keys.Tab ? 1 : -1) + drawing.Count) % drawing.Count;
                    tool = InkTool.Select;
                    LoadStroke(drawing[selected]);
                    RefreshBar();
                    Invalidate();
                }
                break;
            case Keys.V:
                Choose(InkTool.Select);
                break;
            case Keys.B:
                if (Document) break;
                drawing.Remember();
                style.Enabled = !style.Enabled;
                RefreshBar();
                Invalidate();
                break;
            default:
                int index = Array.FindIndex(Tools, t => t.Key == keys);
                if (keys >= Keys.D1 && keys <= Keys.D9)
                    index = (int)keys - (int)Keys.D1;
                if (index < 0)
                    return base.ProcessCmdKey(ref msg, keys);
                Choose(Tools[index].Tool);
                break;
        }
        return true;
    }
    private void DrawHandles(Graphics g, Rectangle box, Color color)
    {
        using var brush = new SolidBrush(color);
        int r = Px(3);
        foreach (var p in Handles(box))
        {
            g.FillRectangle(brush, p.X - r, p.Y - r, 2 * r, 2 * r);
            g.DrawRectangle(Pens.DimGray, p.X - r, p.Y - r, 2 * r, 2 * r);
        }
    }
    private Rectangle SizeBadge(Rectangle area)
    {
        int h = Font.Height + 4;
        return new Rectangle(CaptureDrawing.Limit(area.Left, monitor.Left, monitor.Right - Px(120)),
                             area.Top - h >= monitor.Top ? area.Top - h : area.Top + Px(5), Px(120), h);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
    } // 冻结屏幕完整覆盖所有脏区域。
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Document) { PaintDocument(e.Graphics, e.ClipRectangle); base.OnPaint(e); return; }
        if (paintBands is { Length: > 1 and < 32 })
        {
            foreach (var band in paintBands)
            {
                var part = Rectangle.Intersect(e.ClipRectangle, Rectangle.Ceiling(band));
                var state = e.Graphics.Save();
                e.Graphics.SetClip(part, CombineMode.Intersect);
                PaintArea(e.Graphics, part);
                e.Graphics.Restore(state);
            }
        }
        else
            PaintArea(e.Graphics, e.ClipRectangle);
        base.OnPaint(e);
    }
    private void PaintArea(Graphics g, Rectangle dirty)
    {
        var clip = Rectangle.Intersect(ImageBounds, dirty);
        if (clip.Width <= 0 || clip.Height <= 0)
            return;
        source.DrawBackdrop(g, clip);
        if (!selection.IsEmpty)
        {
            using var shade = new SolidBrush(Color.FromArgb(105, Color.Black));
            void Dim(Rectangle rect)
            {
                var part = Rectangle.Intersect(clip, rect);
                if (part.Width > 0 && part.Height > 0)
                    g.FillRectangle(shade, part);
            }
            if (editing && style.Enabled)
                Dim(clip);
            else
            {
                Dim(Rectangle.FromLTRB(0, 0, Width, selection.Top));
                Dim(Rectangle.FromLTRB(0, selection.Bottom, Width, Height));
                Dim(Rectangle.FromLTRB(0, selection.Top, selection.Left, selection.Bottom));
                Dim(Rectangle.FromLTRB(selection.Right, selection.Top, Width, selection.Bottom));
            }
            void Content()
            {
                var part = Rectangle.Intersect(selection, clip);
                if (style.Enabled && part.Width > 0 && part.Height > 0)
                    g.DrawImage(frozen, part, part, GraphicsUnit.Pixel);
                drawing.Paint(g, selection, draft, frozen, selection, drag == Drag.Mark ? selected : -1);
            }
            if (editing)
                style.Paint(g, selection, ScaleFactor, Content);
            else
                Content();
            g.DrawRectangle(Pens.White, selection.X, selection.Y, selection.Width - 1, selection.Height - 1);
            if (editing)
            {
                DrawHandles(g, selection, Color.White);
                if (selected >= 0)
                {
                    var b = (draft ?? drawing[selected]).Bounds;
                    b.Offset(selection.Location);
                    using var pen = new Pen(Color.DeepSkyBlue) { DashStyle = DashStyle.Dash };
                    g.DrawRectangle(pen, b);
                    DrawHandles(g, b, Color.DeepSkyBlue);
                }
            }
            var labelText = $"{selection.Width} × {selection.Height}";
            var pos = SizeBadge(selection).Location;
            TextRenderer.DrawText(g, labelText, Font, pos, Color.White, Color.FromArgb(50, 50, 50));
        }
        else if (!editing)
        {
            var snap = Snapped(cursor);
            if (!snap.IsEmpty)
            {
                using var pen = new Pen(Color.DeepSkyBlue, Px(1));
                g.DrawRectangle(pen, snap.X + 1, snap.Y + 1, Math.Max(0, snap.Width - 3),
                                Math.Max(0, snap.Height - 3));
            }
            if (options.Crosshair)
            {
                using var line = new Pen(Color.Gray) { DashStyle = DashStyle.Dot };
                g.DrawLine(line, monitor.Left, cursor.Y, monitor.Right, cursor.Y);
                g.DrawLine(line, cursor.X, monitor.Top, cursor.X, monitor.Bottom);
            }
        }
        if (startScrolling && selection.IsEmpty && drag == Drag.None)
            TextRenderer.DrawText(g, "长截图 · 框选要滚动的区域，松手开始", Font,
                new Rectangle(monitor.Left, monitor.Top + Px(12), monitor.Width, Px(28)), Color.White,
                Color.FromArgb(50, 50, 50), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (magnifier && (!editing || drag == Drag.Region))
            PaintMagnifier(g);
    }
    private void PaintMagnifier(Graphics g)
    {
        Point p = Clipped(cursor, ImageBounds);
        int cell = Px(7), side = cell * 11;
        int x = CaptureDrawing.Limit(p.X + Px(16), monitor.Left, monitor.Right - side - 2);
        int y = p.Y + Px(20);
        if (y + side + Font.Height * 2 > monitor.Bottom)
            y = p.Y - side - Font.Height * 2 - Px(14);
        var box = new Rectangle(x, y, side, side);
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.FillRectangle(Brushes.Black, box);
        g.DrawImage(frozen, box, new Rectangle(p.X - 5, p.Y - 5, 11, 11), GraphicsUnit.Pixel);
        for (int i = 0; i <= 11; i++)
        {
            g.DrawLine(Pens.Gray, x + i * cell, y, x + i * cell, y + side);
            g.DrawLine(Pens.Gray, x, y + i * cell, x + side, y + i * cell);
        }
        g.DrawRectangle(Pens.Red, x + 5 * cell, y + 5 * cell, cell, cell);
        var c = frozen.GetPixel(p.X, p.Y);
        string value = $"{p.X + source.Desktop.X}, {p.Y + source.Desktop.Y}\n#{c.R:X2}{c.G:X2}{c.B:X2}";
        TextRenderer.DrawText(g, value, Font, new Point(x, y + side), Color.White, Color.Black);
        g.Restore(state);
    }
}
