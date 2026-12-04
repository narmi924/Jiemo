using System.Drawing.Drawing2D;
using Microsoft.Win32;

namespace Jiemo;

internal enum FinishAction
{
    Default,
    Copy,
    Save,
    Pin
}
internal sealed partial class CaptureOverlay : Form
{
    private readonly FrozenDesktop source;
    private readonly Bitmap frozen;
    private readonly Preferences options;
    private readonly bool forceEdit, startScrolling, allowScroll;
    private readonly Rectangle? documentArea;
    private bool exported;
    private HScrollBar? scrollX;
    private VScrollBar? scrollY;
    internal Rectangle? ScrollRegion { get; private set; }
    internal WindowStyle ScrollStyle => style.Copy();
    private bool Document => documentArea.HasValue;
    private readonly CaptureDrawing drawing;
    private readonly Action<Screenshot, FinishAction> finish;
    private WindowStyle style => drawing.Style;
    private ToolStrip toolbar = null!;
    private Rectangle selection, monitor, before;
    private Point cursor, origin, previous;
    private InkTool tool;
    private int selected = -1, handle = -1;
    private enum Drag
    {
        None,
        Create,
        Region,
        Mark,
        Draw
    }
    private Drag drag;
    private Stroke? draft;
    private bool editing, magnifier;
    private InlineTextBox? input;
    private Font? inputFont;
    private Color ink, highlight = Color.FromArgb(255, 204, 0);
    private float width, fontSize, strength;
    private bool filled;
    private CoverMode mode = CoverMode.马赛克;
    private LabelStyle label;
    private long lastAdjustment;
    private string adjustment = "";
    private RectangleF[]? paintBands;
    private ToolTip? tip;
    private float ScaleFactor { get; set; } = 1;
    private int Px(float value) => Math.Max(1, (int)Math.Round(value * ScaleFactor));
    private Rectangle ImageBounds => new(Point.Empty, frozen.Size);
    private Point Local(Point p) => new(p.X - selection.X, p.Y - selection.Y);
    private static Point Clipped(Point p,
                                 Rectangle box) => new(CaptureDrawing.Limit(p.X, box.Left, box.Right - 1),
                                                       CaptureDrawing.Limit(p.Y, box.Top, box.Bottom - 1));
    private Rectangle ScreenBox(Point p)
    {
        if (monitor.Contains(p))
            return monitor;
        var point = PointToScreen(p);
        ScaleFactor = Native.ScaleAt(point);
        var area = Screen.FromPoint(point).Bounds;
        area.Offset(-source.Desktop.X, -source.Desktop.Y);
        return Rectangle.Intersect(area, ImageBounds);
    }
    internal CaptureOverlay(FrozenDesktop source, Preferences options, bool forceEdit,
                            Action<Screenshot, FinishAction> finish, Screenshot? reopen = null, bool startScrolling = false)
    {
        this.source = source;
        frozen = source.Pixels;
        this.options = options;
        this.forceEdit = forceEdit;
        this.startScrolling = startScrolling;
        allowScroll = reopen == null;
        documentArea = reopen?.ScrollArea;
        this.finish = finish;
        drawing = reopen?.Drawing.Copy() ?? new CaptureDrawing();
        drawing.Style = reopen?.Style.Copy() ?? options.Frame.Copy();
        ink = options.Ink;
        width = options.Width;
        fontSize = options.FontSize;
        strength = options.Strength;
        magnifier = options.Magnifier;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Bounds = source.Desktop;
        Cursor = Cursors.Cross;
        Text = "截墨 · 区域截图";
        cursor = PointToClient(System.Windows.Forms.Cursor.Position);
        monitor = ScreenBox(cursor);
        if (Document)
        {
            ScaleFactor = reopen!.Scale;
            ConfigureDocument();
            return;
        }
        if (reopen != null)
        {
            selection = reopen.Selection;
            editing = true;
            monitor = ScreenBox(selection.Location);
        }
    }
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SystemEvents.SessionSwitch += SessionSwitch;
        Activate();
        if (editing)
            OpenEditor();
    }
    private void SessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (!Document && e.Reason == SessionSwitchReason.SessionLock && IsHandleCreated)
            BeginInvoke((Action)Close);
    }
    protected override void WndProc(ref Message m)
    {
        if (!Document && Visible && (m.Msg == 0x007E || (m.Msg == 0x0218 && m.WParam.ToInt32() == 4)))
            BeginInvoke((Action)Close);
        if (m.Msg == 0x000F && drag == Drag.Create && !magnifier)
        {
            // WinForms 的 ClipRectangle 是多块脏区的包围盒；大选区的中间仍是同一张冻结图。
            IntPtr region = Native.CreateRectRgn(0, 0, 0, 0);
            try
            {
                if (Native.GetUpdateRgn(Handle, region, false) == 3)
                {
                    using var shape = Region.FromHrgn(region);
                    using var matrix = new Matrix();
                    paintBands = shape.GetRegionScans(matrix);
                }
                base.WndProc(ref m);
            }
            finally
            {
                paintBands = null;
                Native.DeleteObject(region);
            }
            return;
        }
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionSwitch -= SessionSwitch;
            tip?.Dispose();
            inputFont?.Dispose();
        }
        base.Dispose(disposing);
    }
    private void OpenEditor()
    {
        if (buttons.Count == 0)
            BuildToolbar();
        if (Document)
        {
            drawing.Reframe(ImageBounds); editing = true; toolbar.Visible = true; RefreshBar(); Invalidate(); return;
        }
        drawing.Reframe(selection);
        editing = true;
        monitor = ScreenBox(selection.Location);
        toolbar.Visible = true;
        RefreshBar();
        Invalidate();
    }
    private static Point[] Handles(
        Rectangle box) => [box.Location, new(box.Left + box.Width / 2, box.Top), new(box.Right, box.Top),
                           new(box.Right, box.Top + box.Height / 2), new(box.Right, box.Bottom),
                           new(box.Left + box.Width / 2, box.Bottom), new(box.Left, box.Bottom),
                           new(box.Left, box.Top + box.Height / 2)];
    private int FindHandle(Rectangle box, Point p) => Array.FindIndex(Handles(box),
                                                                      q => Math.Abs(q.X - p.X) <= Px(4) &&
                                                                           Math.Abs(q.Y - p.Y) <= Px(4));
    internal static Rectangle MoveBox(Rectangle from, int dx, int dy, Rectangle limit) =>
        new(CaptureDrawing.Limit(from.X + dx, limit.Left, limit.Right - from.Width),
            CaptureDrawing.Limit(from.Y + dy, limit.Top, limit.Bottom - from.Height), from.Width, from.Height);
    internal static Rectangle ResizeBox(Rectangle box, int grip, int dx, int dy, Rectangle limit, bool square)
    {
        int l = box.Left, t = box.Top, r = box.Right, b = box.Bottom;
        bool left = grip is 0 or 6 or 7, right = grip is 2 or 3 or 4, top = grip is 0 or 1 or 2,
             bottom = grip is 4 or 5 or 6;
        if (left)
            l = CaptureDrawing.Limit(l + dx, limit.Left, r - 1);
        if (right)
            r = CaptureDrawing.Limit(r + dx, l + 1, limit.Right);
        if (top)
            t = CaptureDrawing.Limit(t + dy, limit.Top, b - 1);
        if (bottom)
            b = CaptureDrawing.Limit(b + dy, t + 1, limit.Bottom);
        if (square && (left || right) && (top || bottom))
        {
            int size = Math.Min(Math.Max(r - l, b - t), Math.Min(left ? r - limit.Left : limit.Right - l,
                                                                 top ? b - limit.Top : limit.Bottom - t));
            if (left)
                l = r - size;
            else
                r = l + size;
            if (top)
                t = b - size;
            else
                b = t + size;
        }
        return Rectangle.FromLTRB(l, t, r, b);
    }
    private Rectangle Snapped(Point p) =>
        (ModifierKeys & Keys.Control) != 0
            ? Rectangle.Empty
            : Rectangle.Intersect(monitor, source.Windows.FirstOrDefault(w => w.Contains(p)));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        adjustment = "";
        if (e.Button == MouseButtons.Right)
        {
            Escape();
            return;
        }
        if (e.Button != MouseButtons.Left)
            return;
        CommitText();
        Focus();
        cursor = origin = previous = e.Location;
        handle = -1;
        if (!editing)
        {
            monitor = ScreenBox(origin);
            drag = Drag.Create;
            Capture = true;
            Invalidate();
            return;
        }
        var local = Local(origin);
        int hit = drawing.Hit(local, Px(4));
        if (e.Clicks >= 2 && selection.Contains(origin))
        {
            if (hit >= 0 && drawing[hit].Tool == InkTool.Text)
            {
                selected = hit;
                draft = drawing[hit].Copy();
                BeginText();
            }
            else if (tool == InkTool.Select)
                Finish(FinishAction.Default);
            return;
        }
        if (selected >= 0 && (handle = FindHandle(drawing[selected].Bounds, local)) >= 0)
            drag = Drag.Mark;
        else if (!Document && (handle = FindHandle(selection, origin)) >= 0)
            drag = Drag.Region;
        else if (selection.Contains(origin))
        {
            if (tool == InkTool.Select || (selected >= 0 && hit == selected))
            {
                selected = hit;
                if (Document && hit < 0) { RefreshBar(); Invalidate(); return; }
                drag = hit >= 0 ? Drag.Mark : Drag.Region;
                if (hit >= 0)
                    LoadStroke(drawing[hit]);
            }
            else
            {
                selected = -1;
                draft = NewStroke(local);
                if (tool == InkTool.Text)
                {
                    BeginText();
                    return;
                }
                drag = Drag.Draw;
            }
        }
        else if (!Document && drawing.Count == 0 && tool == InkTool.Select)
        {
            editing = false;
            toolbar.Visible = false;
            selection = Rectangle.Empty;
            monitor = ScreenBox(origin);
            drag = Drag.Create;
            Capture = true;
            Invalidate();
            return;
        }
        else
        {
            selected = -1;
            RefreshBar();
            Invalidate();
            return;
        }
        before = drag == Drag.Mark ? drawing[selected].Bounds : selection;
        Capture = true;
        RefreshBar();
        Invalidate();
    }
    private Stroke NewStroke(Point p) => new(tool, p, ScaleFactor, tool == InkTool.Highlighter ? highlight : ink)
    {
        Width = width,
        FontSize = fontSize,
        Strength = strength,
        Filled = filled,
        Label = label,
        Mode = mode
    };
    private void LoadStroke(Stroke s)
    {
        if (s.Tool == InkTool.Highlighter)
            highlight = s.Color;
        else if (s.Tool != InkTool.Cover)
            ink = s.Color;
        width = s.Width;
        fontSize = s.FontSize;
        strength = s.Strength;
        filled = s.Filled;
        label = s.Label;
        mode = s.Mode;
    }
    private void UpdateDrag(Point p)
    {
        int dx = p.X - origin.X, dy = p.Y - origin.Y;
        bool shift = (ModifierKeys & Keys.Shift) != 0;
        switch (drag)
        {
            case Drag.Create:
                if ((Native.GetKeyState((int)Keys.Space) & 0x8000) != 0 && !selection.IsEmpty)
                {
                    var shifted = MoveBox(selection, p.X - previous.X, p.Y - previous.Y, monitor);
                    origin.Offset(shifted.X - selection.X, shifted.Y - selection.Y);
                    selection = shifted;
                    previous = p;
                    return;
                }
                var end = Clipped(p, monitor);
                int x = end.X - origin.X, y = end.Y - origin.Y;
                if (shift)
                {
                    int side = Math.Max(Math.Abs(x), Math.Abs(y));
                    x = (x < 0 ? -1 : 1) * side;
                    y = (y < 0 ? -1 : 1) * side;
                }
                bool center = (ModifierKeys & Keys.Alt) != 0;
                var a = center ? Clipped(new Point(origin.X - x, origin.Y - y), monitor) : origin;
                selection = CaptureDrawing.DraggedPixels(a, Clipped(new Point(origin.X + x, origin.Y + y), monitor));
                break;
            case Drag.Region:
                selection =
                    handle < 0 ? MoveBox(before, dx, dy, monitor) : ResizeBox(before, handle, dx, dy, monitor, shift);
                drawing.Reframe(selection);
                PositionBar();
                break;
            case Drag.Mark:
                if (dx == 0 && dy == 0 && draft == null)
                    break;
                var bounds = new Rectangle(Point.Empty, selection.Size);
                var next =
                    handle < 0 ? MoveBox(before, dx, dy, bounds) : ResizeBox(before, handle, dx, dy, bounds, shift);
                draft = drawing[selected].Copy();
                draft.Transform(before, next);
                break;
            case Drag.Draw:
                var point = Local(Clipped(p, selection));
                if (shift && draft?.Tool is InkTool.Rectangle or InkTool.Ellipse)
                {
                    int n = Math.Min(Math.Abs(point.X - draft.Start.X), Math.Abs(point.Y - draft.Start.Y));
                    point = new Point(draft.Start.X + Math.Sign(point.X - draft.Start.X) * n,
                                      draft.Start.Y + Math.Sign(point.Y - draft.Start.Y) * n);
                }
                draft?.Move(point);
                break;
        }
        previous = p;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var old = cursor;
        var oldMonitor = monitor;
        var oldEnd = draft?.End;
        cursor = e.Location;
        if (drag == Drag.None && !editing)
            monitor = ScreenBox(cursor);
        var oldRegion = selection;
        UpdateDrag(cursor);
        if (editing && drag == Drag.None)
            return;
        if (oldMonitor != monitor)
        {
            Invalidate();
            return;
        }
        if (drag == Drag.Draw && draft?.Tool is InkTool.Pen or InkTool.Highlighter && oldEnd.HasValue)
        {
            var dirty = CaptureDrawing.Between(oldEnd.Value, draft.End);
            dirty.Offset(selection.Location);
            int padding = Px(width * 2.5f + 3);
            dirty.Inflate(padding, padding);
            Invalidate(dirty);
        }
        else if (editing && drag is Drag.Draw or Drag.Mark)
        {
            var dirty = selection;
            dirty.Inflate(Px(6), Px(6));
            Invalidate(dirty);
        }
        else if (drag == Drag.Create && !oldRegion.IsEmpty && !selection.IsEmpty && !magnifier)
        {
            using var dirty = new Region(oldRegion);
            dirty.Xor(selection);
            // 两条边交换明暗时，另一端未移动的边不用重画。
            void ChangedEdge(Rectangle a, Rectangle b)
            {
                if (a == b)
                    return;
                dirty.Union(a);
                dirty.Union(b);
            }
            ChangedEdge(new(oldRegion.Left, oldRegion.Top, 1, oldRegion.Height),
                        new(selection.Left, selection.Top, 1, selection.Height));
            ChangedEdge(new(oldRegion.Right - 1, oldRegion.Top, 1, oldRegion.Height),
                        new(selection.Right - 1, selection.Top, 1, selection.Height));
            ChangedEdge(new(oldRegion.Left, oldRegion.Bottom - 1, oldRegion.Width, 1),
                        new(selection.Left, selection.Bottom - 1, selection.Width, 1));
            ChangedEdge(new(oldRegion.Left, oldRegion.Top, oldRegion.Width, 1),
                        new(selection.Left, selection.Top, selection.Width, 1));
            dirty.Union(SizeBadge(oldRegion));
            dirty.Union(SizeBadge(selection));
            Invalidate(dirty);
        }
        else if (!editing && drag == Drag.None && !magnifier)
        {
            InvalidateGuides(old);
            InvalidateGuides(cursor);
            if (Snapped(old) != Snapped(cursor))
            {
                Invalidate(Snapped(old));
                Invalidate(Snapped(cursor));
            }
        }
        else
            Invalidate();
    }
    private void InvalidateGuides(Point p)
    {
        Invalidate(new Rectangle(0, p.Y - 1, Width, 3));
        Invalidate(new Rectangle(p.X - 1, 0, 3, Height));
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || drag == Drag.None)
            return;
        var completed = drag;
        UpdateDrag(e.Location);
        drag = Drag.None;
        Capture = false;
        if (completed == Drag.Create)
        {
            if (Math.Abs(e.X - origin.X) < Px(3) && Math.Abs(e.Y - origin.Y) < Px(3))
                selection = Snapped(origin);
            if (selection.IsEmpty)
            {
                Invalidate();
                return;
            }
            if (startScrolling) { StartScroll(); return; }
            if (forceEdit || options.Annotate ? (ModifierKeys & Keys.Control) == 0
                                              : (ModifierKeys & Keys.Alt) != 0)
                OpenEditor();
            else
                Finish(FinishAction.Default);
            return;
        }
        if (draft is { HasContent: true })
        {
            if (completed == Drag.Mark)
                drawing.Replace(selected, draft);
            else if (completed == Drag.Draw)
                drawing.Add(draft);
        }
        draft = null;
        RefreshBar();
        Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && drag != Drag.None)
            CancelDrag();
    }
    private void CancelDrag()
    {
        if (drag == Drag.Region)
        {
            selection = before;
            drawing.Reframe(selection);
        }
        if (drag == Drag.Create)
            selection = Rectangle.Empty;
        drag = Drag.None;
        draft = null;
        Capture = false;
        PositionBar();
        Invalidate();
    }
    private void Escape()
    {
        if (input != null)
            EndText(false);
        else if (drag != Drag.None)
            CancelDrag();
        else if (editing && (selected >= 0 || tool != InkTool.Select))
            Choose(InkTool.Select);
        else
            Close();
    }
    private void BeginText()
    {
        var s = draft!;
        inputFont = new Font(SystemFonts.MessageBoxFont.FontFamily, s.FontSize * s.Scale, FontStyle.Regular,
                             GraphicsUnit.Pixel);
        input = new InlineTextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            Font = inputFont,
            Text = s.Text,
            ForeColor = s.Color,
            BackColor = s.Color.GetBrightness() > .82f ? Color.DimGray : Color.White,
            Bounds = new Rectangle(
                                        selection.X + s.Start.X, selection.Y + s.Start.Y,
                                        Math.Min(Px(300), Math.Max(Px(30), selection.Width - s.Start.X)),
                                        Math.Max(Px(54), s.Bounds.Height + Px(8)))
        };
        Controls.Add(input);
        input.BringToFront();
        input.Focus();
        input.SelectAll();
    }
    private void CommitText()
    {
        if (input != null)
            EndText(true);
    }
    private void EndText(bool commit)
    {
        var box = input!;
        input = null;
        if (commit && draft != null)
        {
            draft.Text = box.Text;
            if (selected >= 0 && draft.HasContent)
                drawing.Replace(selected, draft);
            else if (selected < 0)
                drawing.Add(draft);
        }
        draft = null;
        box.Dispose();
        inputFont?.Dispose();
        inputFont = null;
        Focus();
        RefreshBar();
        Invalidate();
    }
    private void StartScroll()
    {
        if (!allowScroll || selection.Width < 32 || selection.Height < 32)
        {
            if (allowScroll) MessageBox.Show(this, "请框选至少 32 × 32 像素的滚动区域。");
            return;
        }
        var global = selection;
        global.Offset(source.Desktop.Location);
        ScrollRegion = global;
        Close();
    }

    private void Finish(FinishAction action)
    {
        CommitText();
        try
        {
            if (startScrolling && action == FinishAction.Default) { StartScroll(); return; }
            finish(new Screenshot(source, Document ? ImageBounds : selection, drawing, style, ScaleFactor, documentArea), action);
            exported = true;
            Close();
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices
                      .ExternalException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            OpenEditor();
            MessageBox.Show(this, e.Message, "无法输出截图");
        }
    }
}

internal sealed class InlineTextBox : TextBox
{
    internal bool Composing { get; private set; }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x010D)
            Composing = true;
        if (m.Msg == 0x010E)
            Composing = false;
        base.WndProc(ref m);
    }
}
