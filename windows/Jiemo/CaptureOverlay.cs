using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Jiemo;

internal sealed class CaptureOverlay : Form
{
    private readonly Bitmap frozen;
    private readonly bool startInEditor;
    private readonly Rectangle hintScreen;
    private readonly CaptureDrawing drawing = new();
    private readonly ToolStrip toolbar = new() { Dock = DockStyle.None, GripStyle = ToolStripGripStyle.Hidden, Visible = false };
    private readonly Dictionary<InkTool, ToolStripButton> toolButtons = [];
    private readonly ToolStripButton undo;
    private readonly ToolStripButton redo;
    private readonly ToolStripDropDownButton palette = new("颜色");
    private Color ink = Color.Firebrick;
    private InkTool tool = InkTool.Arrow;
    private Point? selectionStart;
    private Rectangle selection;
    private bool editing;
    private Stroke? draft;
    private InlineTextBox? textBox;
    private Font? editFont;

    internal CaptureOverlay(Bitmap frozen, Rectangle desktop, bool startInEditor)
    {
        this.frozen = frozen;
        this.startInEditor = startInEditor;
        hintScreen = Screen.FromPoint(Cursor.Position).Bounds;
        hintScreen.Offset(-desktop.X, -desktop.Y);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Bounds = desktop;
        Cursor = Cursors.Cross;
        Text = "截墨 · 区域截图";
        AddTool(InkTool.Rectangle, "矩形", "R");
        AddTool(InkTool.Ellipse, "椭圆", "O");
        AddTool(InkTool.Arrow, "箭头", "A");
        AddTool(InkTool.Pen, "画笔", "P");
        AddTool(InkTool.Highlighter, "高亮", "H");
        AddTool(InkTool.Text, "文字", "T");
        AddTool(InkTool.Number, "序号", "N");
        AddTool(InkTool.Cover, "遮挡", "M");
        foreach (var (name, color) in new[] { ("红色", Color.Firebrick), ("蓝色", Color.RoyalBlue),
                     ("绿色", Color.ForestGreen), ("黑色", Color.Black), ("白色", Color.White) })
        {
            palette.DropDownItems.Add(name, null, (_, _) =>
            {
                ink = color;
                palette.ForeColor = color == Color.White ? Color.DimGray : color;
                palette.Text = name;
            });
        }
        toolbar.Items.Add(palette);
        toolbar.Items.Add(new ToolStripSeparator());
        undo = AddCommand("撤销", "Ctrl+Z", () => EditHistory(false));
        redo = AddCommand("重做", "Ctrl+Y", () => EditHistory(true));
        toolbar.Items.Add(new ToolStripSeparator());
        AddCommand("复制", "Enter", () => Finish(false));
        AddCommand("保存", "Ctrl+S", () => Finish(true));
        AddCommand("取消", "Esc", Close);
        Controls.Add(toolbar);
        SelectTool(tool);
        UpdateHistoryButtons();
    }

    private void AddTool(InkTool kind, string label, string shortcut)
    {
        toolButtons[kind] = AddCommand(label, shortcut, () => SelectTool(kind));
    }

    private ToolStripButton AddCommand(string label, string shortcut, Action action)
    {
        var button = new ToolStripButton(label) { ToolTipText = $"{label} ({shortcut})", DisplayStyle = ToolStripItemDisplayStyle.Text };
        button.Click += (_, _) => action();
        toolbar.Items.Add(button);
        return button;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SystemEvents.SessionSwitch += OnSessionSwitch;
        Activate();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && IsHandleCreated)
            BeginInvoke(Close);
    }

    protected override void WndProc(ref Message m)
    {
        // 分辨率变化或系统休眠后不再显示旧桌面。
        if (Visible && (m.Msg == 0x007E || (m.Msg == 0x0218 && m.WParam == 4)))
            BeginInvoke(Close);
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            editFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    private Point InSelection(Point point) => new(
        Math.Clamp(point.X - selection.X, 0, selection.Width - 1),
        Math.Clamp(point.Y - selection.Y, 0, selection.Height - 1));

    private Point OnDesktop(Point point) => new(
        Math.Clamp(point.X, 0, frozen.Width - 1), Math.Clamp(point.Y, 0, frozen.Height - 1));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right) { Close(); return; }
        if (e.Button != MouseButtons.Left) return;
        CommitText();
        Focus();
        if (!editing)
        {
            selectionStart = OnDesktop(e.Location);
            Capture = true;
            Invalidate();
            return;
        }
        if (!selection.Contains(e.Location)) return;
        draft = new Stroke(tool, InSelection(e.Location), DeviceDpi / 96f, ink);
        if (tool == InkTool.Text)
            BeginText(e.Location);
        else
        {
            Capture = true;
            InvalidateStroke(e.Location, e.Location);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (selectionStart is Point anchor)
        {
            UpdateSelection(anchor, e.Location);
        }
        else if (draft != null && textBox == null)
        {
            Point previous = draft.End;
            draft.Move(InSelection(e.Location));
            Point start = draft.Tool is InkTool.Pen or InkTool.Highlighter ? previous : draft.Start;
            var dirty = Rectangle.Union(CaptureDrawing.Between(start, previous), CaptureDrawing.Between(start, draft.End));
            dirty.Offset(selection.Location);
            InvalidateStroke(dirty.Location, new Point(dirty.Right, dirty.Bottom));
        }
    }

    private void InvalidateStroke(Point a, Point b)
    {
        var dirty = CaptureDrawing.Between(a, b);
        int padding = LogicalToDeviceUnits(22);
        dirty.Inflate(padding, padding);
        Invalidate(dirty);
    }

    private void UpdateSelection(Point anchor, Point point)
    {
        Rectangle previous = selection;
        selection = CaptureDrawing.DraggedPixels(anchor, OnDesktop(point));
        if (previous.Width > 0 && previous.Height > 0 && selection.Width > 0 && selection.Height > 0)
        {
            var dirty = Rectangle.Union(previous, selection);
            dirty.Inflate(2, 2);
            Invalidate(dirty);
        }
        else Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (selectionStart is Point anchor)
        {
            UpdateSelection(anchor, e.Location);
            selectionStart = null;
            Capture = false;
            if (selection.Width == 0 || selection.Height == 0)
            {
                selection = Rectangle.Empty;
                Invalidate();
                return;
            }
            if (startInEditor || ModifierKeys.HasFlag(Keys.Alt))
                OpenEditor(e.Location);
            else
                Finish(false);
        }
        else if (draft != null && textBox == null)
        {
            draft.Move(InSelection(e.Location));
            drawing.Add(draft);
            draft = null;
            Capture = false;
            UpdateHistoryButtons();
            Invalidate(selection);
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        if (selectionStart != null) { selectionStart = null; selection = Rectangle.Empty; }
        if (textBox == null) draft = null;
        Invalidate();
    }

    private void OpenEditor(Point near)
    {
        editing = true;
        var screen = RectangleToClient(Screen.FromPoint(PointToScreen(near)).Bounds);
        var size = toolbar.GetPreferredSize(Size.Empty);
        toolbar.AutoSize = false;
        toolbar.Size = new Size(Math.Min(screen.Width, size.Width), size.Height);
        toolbar.Location = CaptureDrawing.PlaceToolbar(selection, screen, toolbar.Size, LogicalToDeviceUnits(6));
        toolbar.Visible = true;
        Invalidate();
    }

    private void SelectTool(InkTool next)
    {
        CommitText();
        tool = next;
        foreach (var (kind, button) in toolButtons) button.Checked = kind == next;
        palette.Enabled = next is not (InkTool.Highlighter or InkTool.Cover);
    }

    private void BeginText(Point point)
    {
        editFont ??= new Font(SystemFonts.MessageBoxFont!.FontFamily, 18 * DeviceDpi / 96f, FontStyle.Regular, GraphicsUnit.Pixel);
        textBox = new InlineTextBox
        {
            Font = editFont, ForeColor = ink,
            BackColor = ink == Color.White ? Color.DimGray : Color.White, BorderStyle = BorderStyle.FixedSingle,
            Location = point, Width = Math.Min(LogicalToDeviceUnits(280), selection.Right - point.X)
        };
        Controls.Add(textBox);
        textBox.BringToFront();
        textBox.Focus();
    }

    private void CommitText()
    {
        if (textBox == null || draft == null) return;
        draft.Text = textBox.Text;
        drawing.Add(draft);
        draft = null;
        textBox.Dispose();
        textBox = null;
        Focus();
        UpdateHistoryButtons();
        Invalidate(selection);
    }

    private void UpdateHistoryButtons()
    {
        undo.Enabled = drawing.CanUndo;
        redo.Enabled = drawing.CanRedo;
    }

    private void EditHistory(bool forward)
    {
        CommitText();
        if (forward) drawing.Redo(); else drawing.Undo();
        UpdateHistoryButtons();
        Invalidate(selection);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (textBox != null)
        {
            if (textBox.Composing) return base.ProcessCmdKey(ref msg, keys);
            if (keys == Keys.Enter) { CommitText(); return true; }
            if (keys == Keys.Escape) { textBox.Clear(); CommitText(); return true; }
            return base.ProcessCmdKey(ref msg, keys);
        }
        if (keys == Keys.Escape) { Close(); return true; }
        if (selectionStart == null && !editing && keys == (Keys.Control | Keys.A))
        {
            var point = PointToClient(Cursor.Position);
            selection = RectangleToClient(Screen.FromPoint(Cursor.Position).Bounds);
            OpenEditor(point);
            return true;
        }
        if (!editing || draft != null) return base.ProcessCmdKey(ref msg, keys);
        switch (keys)
        {
            case Keys.Enter: case Keys.Control | Keys.C: Finish(false); break;
            case Keys.Control | Keys.S: Finish(true); break;
            case Keys.Control | Keys.Z: EditHistory(false); break;
            case Keys.Control | Keys.Y: case Keys.Control | Keys.Shift | Keys.Z: EditHistory(true); break;
            case Keys.R: SelectTool(InkTool.Rectangle); break;
            case Keys.O: SelectTool(InkTool.Ellipse); break;
            case Keys.A: SelectTool(InkTool.Arrow); break;
            case Keys.P: SelectTool(InkTool.Pen); break;
            case Keys.H: SelectTool(InkTool.Highlighter); break;
            case Keys.T: SelectTool(InkTool.Text); break;
            case Keys.N: SelectTool(InkTool.Number); break;
            case Keys.M: SelectTool(InkTool.Cover); break;
            default: return base.ProcessCmdKey(ref msg, keys);
        }
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = Rectangle.Intersect(e.ClipRectangle, new Rectangle(Point.Empty, frozen.Size));
        if (!clip.IsEmpty) g.DrawImage(frozen, clip, clip, GraphicsUnit.Pixel);
        if (selection.Width > 0 && selection.Height > 0)
        {
            using var shade = new SolidBrush(Color.FromArgb(105, Color.Black));
            using var outside = new Region(clip);
            outside.Exclude(selection);
            g.FillRegion(shade, outside);
            drawing.Paint(g, selection, draft);
            g.DrawRectangle(Pens.White, selection.X, selection.Y, selection.Width - 1, selection.Height - 1);
        }
        else if (selectionStart == null)
        {
            string hint = startInEditor ? "拖动框选后标注   ·   Esc 取消" : "拖动框选后复制   ·   按住 Alt 松手可标注   ·   Esc 取消";
            Size size = TextRenderer.MeasureText(g, hint, Font);
            var badge = new Rectangle(hintScreen.Left + (hintScreen.Width - size.Width) / 2 - 10,
                hintScreen.Top + LogicalToDeviceUnits(20), size.Width + 20, size.Height + 10);
            g.FillRectangle(Brushes.Black, badge);
            TextRenderer.DrawText(g, hint, Font, badge, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        base.OnPaint(e);
    }

    private void Finish(bool save)
    {
        CommitText();
        using var dialog = save ? new SaveFileDialog
        {
            Filter = "PNG 图像 (*.png)|*.png", DefaultExt = "png", FileName = $"截墨-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        } : null;
        if (dialog != null && dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var result = drawing.Export(frozen, selection);
            if (dialog == null) Clipboard.SetImage(result);
            else result.Save(dialog.FileName, ImageFormat.Png);
            Close();
        }
        catch (Exception error) when (error is ExternalException or IOException or UnauthorizedAccessException)
        {
            if (!editing) OpenEditor(selection.Location);
            MessageBox.Show(this, error.Message, save ? "无法保存截图" : "无法复制截图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}

// 候选词窗口先处理回车和 Esc，随后才轮到覆盖层提交或取消文字。
internal sealed class InlineTextBox : TextBox
{
    internal bool Composing { get; private set; }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x010D) Composing = true;  // WM_IME_STARTCOMPOSITION
        if (m.Msg == 0x010E) Composing = false; // WM_IME_ENDCOMPOSITION
        base.WndProc(ref m);
    }
}
