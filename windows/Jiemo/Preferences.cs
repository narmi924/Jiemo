using System.ComponentModel;
using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Jiemo;

public enum OutputAction
{
    仅复制,
    仅保存,
    复制并保存
}
public enum Corner
{
    右下角,
    左下角,
    右上角,
    左上角
}
public enum AppTheme
{
    跟随系统,
    浅色,
    深色
}
public enum ColorProfile
{
    sRGB,
    显示器原生
}

public sealed class Preferences
{
    [Category("截图"), DisplayName("松手后原地标注")]
    public bool Annotate { get; set; }
    [Category("截图"), DisplayName("显示十字参考线")]
    public bool Crosshair { get; set; } = true;
    [Category("截图"), DisplayName("显示像素放大镜")]
    public bool Magnifier { get; set; }
    [Category("输出"), DisplayName("完成动作")]
    public OutputAction Output { get; set; }
    [Category("输出"), DisplayName("保存目录")]
    public string Folder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    [Category("输出"), DisplayName("文件名模板"), Description("{date}、{time}、{datetime}、{width}、{height}")]
    public string Template { get; set; } = "截墨_{datetime}";
    [Category("输出"), DisplayName("色彩空间")]
    public ColorProfile Profile { get; set; }
    [Category("外观"), DisplayName("主题")]
    public AppTheme Theme { get; set; }
    [Category("外观"), DisplayName("预览卡片")]
    public bool Preview { get; set; } = true;
    [Category("外观"), DisplayName("预览位置")]
    public Corner Corner { get; set; }
    [Category("外观"), DisplayName("完成提示")]
    public bool Feedback { get; set; } = true;
    [Category("外观"), DisplayName("完成提示音")]
    public bool Sound { get; set; }
    [Category("标注"), DisplayName("默认颜色")]
    public Color Ink { get; set; } = Color.FromArgb(255, 59, 48);
    [Category("标注"), DisplayName("默认线宽")]
    public float Width { get; set; } = 3.5f;
    [Category("标注"), DisplayName("默认字号")]
    public float FontSize { get; set; } = 18;
    [Category("标注"), DisplayName("默认打码强度")]
    public float Strength { get; set; } = 3;
    [Browsable(false)]
    public WindowStyle Frame { get; set; } = new();
    [Browsable(false)]
    public int[] Shortcuts { get; set; } = Preset(0);
    [Browsable(false)]
    public Rectangle LastRegion { get; set; }
    [Browsable(false)]
    public string LastDisplay { get; set; } = "";
    internal static int[] Preset(int preset)
    {
        Keys mods = preset == 1 ? Keys.Alt : preset == 2 ? Keys.Control | Keys.Alt : Keys.Control | Keys.Shift;
        Keys[] codes = preset == 0 ? [Keys.F1, Keys.F2, Keys.F3, Keys.F4, Keys.F5] : [Keys.A, Keys.E, Keys.F, Keys.R, Keys.L];
        return codes.Select(k => (int)(mods | k)).ToArray();
    }
    internal static int[] RestoreShortcuts(int[] keys)
    {
        if (keys.Length == 5) return keys;
        if (keys.Length != 4) return Preset(0);
        int preset = Enumerable.Range(0, 3).FirstOrDefault(i => Preset(i).Take(4).SequenceEqual(keys));
        int extra = Preset(preset)[4];
        return keys.Concat(new[] { keys.Contains(extra) ? 0 : extra }).ToArray();
    }

    private static readonly string DirectoryPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jiemo");
    private static readonly string SettingsFile = Path.Combine(DirectoryPath, "settings.xml");
    internal static Preferences Load()
    {
        var p = new Preferences();
        if (!File.Exists(SettingsFile))
            return p;
        try
        {
            var x = XElement.Load(SettingsFile);
            p.Annotate = (bool?)x.Element("Annotate") ?? p.Annotate;
            p.Crosshair = (bool?)x.Element("Crosshair") ?? p.Crosshair;
            p.Magnifier = (bool?)x.Element("Magnifier") ?? p.Magnifier;
            p.Output = Choice(x, "Output", p.Output);
            p.Profile = Choice(x, "Profile", p.Profile);
            p.Theme = Choice(x, "Theme", p.Theme);
            p.Corner = Choice(x, "Corner", p.Corner);
            p.Preview = (bool?)x.Element("Preview") ?? p.Preview; p.Sound = (bool?)x.Element("Sound") ?? p.Sound;
            p.Feedback = (bool?)x.Element("Feedback") ?? p.Feedback; p.Folder = (string?)x.Element("Folder") ?? p.Folder;
            p.Template = (string?)x.Element("Template") ?? p.Template; p.Ink = Color.FromArgb((int?)x.Element("InkArgb") ?? p.Ink.ToArgb());
            p.Width = (float?)x.Element("Width") ?? p.Width; p.FontSize = (float?)x.Element("FontSize") ?? p.FontSize; p.Strength = (float?)x.Element("Strength") ?? p.Strength;
            var frame = x.Element("Frame");
            if (frame != null)
            {
                var f = p.Frame; f.Enabled = (bool?)frame.Element("Enabled") ?? f.Enabled;
                f.Background = Choice(frame, "Background", f.Background);
                f.Header = (bool?)frame.Element("Header") ?? f.Header; f.DarkHeader = (bool?)frame.Element("DarkHeader") ?? f.DarkHeader;
                f.Shadow = (bool?)frame.Element("Shadow") ?? f.Shadow; f.Padding = (int?)frame.Element("Padding") ?? f.Padding; f.Radius = (int?)frame.Element("Radius") ?? f.Radius;
            }
            var keys = x.Element("Shortcuts")?.Elements("int").Select(n => (int)n).ToArray();
            if (keys != null) p.Shortcuts = RestoreShortcuts(keys);
            var r = x.Element("LastRegion");
            if (r != null) p.LastRegion = new Rectangle((int?)r.Element("X") ?? 0, (int?)r.Element("Y") ?? 0, (int?)r.Element("Width") ?? 0, (int?)r.Element("Height") ?? 0);
            p.LastDisplay = (string?)x.Element("LastDisplay") ?? "";
            return p;
        }
        catch (Exception error) when (error is IOException or System.Xml.XmlException or FormatException or
                                          OverflowException or UnauthorizedAccessException)
        {
            return new();
        }
    }
    private static T Choice<T>(XElement x, string name, T fallback)
        where T : struct => Enum.TryParse((string?)x.Element(name),
                  out T value) && Enum.IsDefined(typeof(T), value) ? value : fallback; internal void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        string temporary = SettingsFile + ".tmp";
        var f = Frame;
        var r = LastRegion;
        new XElement(
            "Preferences", new XElement("Annotate", Annotate), new XElement("Crosshair", Crosshair),
            new XElement("Magnifier", Magnifier), new XElement("Output", Output), new XElement("Folder", Folder),
            new XElement("Template", Template), new XElement("Profile", Profile), new XElement("Theme", Theme),
            new XElement("Preview", Preview), new XElement("Corner", Corner), new XElement("Feedback", Feedback),
            new XElement("Sound", Sound), new XElement("InkArgb", Ink.ToArgb()), new XElement("Width", Width),
            new XElement("FontSize", FontSize), new XElement("Strength", Strength),
            new XElement("Frame", new XElement("Enabled", f.Enabled), new XElement("Background", f.Background),
                         new XElement("Header", f.Header), new XElement("DarkHeader", f.DarkHeader),
                         new XElement("Shadow", f.Shadow), new XElement("Radius", f.Radius),
                         new XElement("Padding", f.Padding)),
            new XElement("Shortcuts", Shortcuts.Select(k => new XElement("int", k))),
            new XElement("LastRegion", new XElement("X", r.X), new XElement("Y", r.Y),
                         new XElement("Width", r.Width), new XElement("Height", r.Height)),
            new XElement("LastDisplay", LastDisplay))
            .Save(temporary);
        if (File.Exists(SettingsFile))
            File.Replace(temporary, SettingsFile, null);
        else
            File.Move(temporary, SettingsFile);
    }
    internal Preferences Copy()
    {
        var result = (Preferences)MemberwiseClone();
        result.Frame = Frame.Copy();
        result.Shortcuts = (int[])Shortcuts.Clone();
        return result;
    }
    internal bool IsDark =>
        Theme == AppTheme.深色 ||
        (Theme == AppTheme.跟随系统 &&
         Equals(
             Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                               "AppsUseLightTheme", 1),
             0));
    internal void ApplyTheme(Control control)
    {
        Color background = IsDark ? Color.FromArgb(45, 45, 48) : SystemColors.Control;
        Color foreground = IsDark ? Color.WhiteSmoke : SystemColors.ControlText;
        control.BackColor = background;
        control.ForeColor = foreground;
        if (control is ToolStrip strip)
        {
            strip.RenderMode = ToolStripRenderMode.System;
            foreach (ToolStripItem item in strip.Items)
            {
                item.BackColor = background;
                item.ForeColor = foreground;
            }
        }
        if (control is PropertyGrid grid)
        {
            grid.ViewBackColor = grid.HelpBackColor = background;
            grid.ViewForeColor = grid.HelpForeColor = foreground;
        }
        foreach (Control child in control.Controls)
            ApplyTheme(child);
    }
}

internal sealed class SettingsForm : Form
{
    internal Preferences Values { get; }
    private readonly TextBox[] keys = new TextBox[5];
    internal static readonly string[] Actions = ["区域截图", "区域截图并标注", "全屏截图", "重截上次区域", "长截图"];
    internal static string Shortcut(int value) => value == 0 ? "未设置"
                                                             : new KeysConverter().ConvertToString((Keys)value)!;
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // 由隐藏窗口方式启动的托盘程序也要显示用户主动打开的设置。
        if (!Native.IsWindowVisible(Handle))
            Native.ShowWindow(Handle, 5);
        Activate();
    }

    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal SettingsForm(Preferences prefs, Func<int[], string?> register)
    {
        SuspendLayout();
        Values = prefs.Copy();
        Text = "截墨设置";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 475);
        MinimumSize = new Size(380, 400);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var general = new TabPage("常规");
        var hotkeys = new TabPage("快捷键") { AutoScroll = true };
        var about = new TabPage("关于");
        var appearance = new TabPage("窗口外观");
        tabs.TabPages.AddRange([general, hotkeys, appearance, about]);
        Controls.Add(tabs);
        var grid = new PropertyGrid { Dock = DockStyle.Fill, SelectedObject = Values, ToolbarVisible = false };
        general.Controls.Add(grid);
        var example = new Label { Dock = DockStyle.Bottom, AutoSize = true };
        void FileExample() => example.Text =
            "文件名预览  " + Screenshot.FileName(Values.Template, new Size(1280, 720), DateTime.Now);
        grid.PropertyValueChanged += (_, _) => FileExample();
        FileExample();
        general.Controls.Add(example);
        var frameGrid =
            new PropertyGrid { Dock = DockStyle.Fill, SelectedObject = Values.Frame, ToolbarVisible = false };
        var preview = new Panel { Dock = DockStyle.Bottom, Height = 128 };
        preview.Paint += (_, e) =>
        {
            var box = new Rectangle(preview.Width / 2 - 72, 52, 144, 54);
            Values.Frame.Paint(e.Graphics, box, 0.75f,
                               () =>
                               {
                                   e.Graphics.FillRectangle(Brushes.WhiteSmoke, box);
                                   TextRenderer.DrawText(e.Graphics, "截墨 Jiemo", Font, box, Color.Black,
                                                         TextFormatFlags.HorizontalCenter |
                                                             TextFormatFlags.VerticalCenter);
                               });
        };
        frameGrid.PropertyValueChanged += (_, _) =>
        {
            Values.Frame.Radius = CaptureDrawing.Limit(Values.Frame.Radius, 0, 20);
            Values.Frame.Padding = CaptureDrawing.Limit(Values.Frame.Padding, 0, 52);
            frameGrid.Refresh();
            preview.Invalidate();
        };
        appearance.Controls.Add(frameGrid);
        appearance.Controls.Add(preview);
        var folder = new Button { Text = "选择保存文件夹…", Dock = DockStyle.Bottom, AutoSize = true };
        folder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = Values.Folder };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                Values.Folder = dialog.SelectedPath;
                grid.Refresh();
            }
        };
        general.Controls.Add(folder);
        var launch = new CheckBox { Text = "登录 Windows 时启动截墨", Dock = DockStyle.Bottom, AutoSize = true };
        using (var key = Registry.CurrentUser.OpenSubKey(RunPath)) launch.Checked =
            key?.GetValue("Jiemo") is string;
        bool oldLaunch = launch.Checked;
        general.Controls.Add(launch);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10),
            ColumnCount = 2
        };
        hotkeys.Controls.Add(layout);
        var presets = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        presets.Items.AddRange(["默认", "轻快", "经典"]);
        layout.Controls.Add(new Label { Text = "快捷键方案", AutoSize = true }, 0, 0);
        layout.Controls.Add(presets, 1, 0);
        for (int i = 0; i < keys.Length; i++)
        {
            int index = i;
            layout.Controls.Add(new Label { Text = Actions[i], AutoSize = true }, 0, i + 1);
            keys[i] = new TextBox { ReadOnly = true, Width = 175, Text = Shortcut(Values.Shortcuts[i]) };
            layout.Controls.Add(keys[i], 1, i + 1);
            keys[i].KeyDown += (_, e) =>
            {
                e.SuppressKeyPress = true;
                int key = (int)e.KeyData;
                if (e.KeyCode is Keys.Delete or Keys.Back)
                    key = 0;
                else if (e.Modifiers == Keys.None || e.KeyCode is Keys.ControlKey or Keys.Menu or Keys.ShiftKey)
                    return;
                Values.Shortcuts[index] = key;
                keys[index].Text = Shortcut(key);
            };
        }
        presets.SelectedIndexChanged += (_, _) =>
        {
            Values.Shortcuts = Preferences.Preset(presets.SelectedIndex);
            for (int i = 0; i < keys.Length; i++)
                keys[i].Text = Shortcut(Values.Shortcuts[i]);
        };
        layout.Controls.Add(new Label { AutoSize = true, Text = "点输入框后按组合键，Delete 清除。" }, 0, 6);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 6), 2);
        (string Keys, string Action)[] reference =
        [
            ("L / C / Shift+C", "放大镜 / 复制 HEX / 复制 RGB"),
            ("Shift / Alt / 空格 + 拖动", "正方形 / 中心拉框 / 平移选区"),
            ("方向键 / Alt + 方向键", "移动 / 调整选区大小，按 Shift 加快"),
            ("Ctrl+A / Ctrl+D / Tab / Ctrl+Z", "选择整屏 / 复制标注 / 选择标注 / 撤销"),
            ("R O A P H T M N S 或 1–9", "切换工具，滚轮调整当前工具参数"),
            ("B / Ctrl+P / Ctrl+S / Enter", "窗口外观 / 贴图 / 保存 / 完成")
        ];
        for (int i = 0; i < reference.Length; i++)
        {
            layout.Controls.Add(new Label { AutoSize = true, Text = reference[i].Keys }, 0, i + 7);
            layout.Controls.Add(new Label { AutoSize = true, Text = reference[i].Action }, 1, i + 7);
        }

        var links = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(15),
            FlowDirection = FlowDirection.TopDown
        };
        about.Controls.Add(links);
        links.Controls.Add(new Label
        {
            AutoSize = true,
            Text = "截墨 Jiemo · Windows " +
                                                               Application.ProductVersion +
                                                               "\n本地截图与标注 · MIT 许可证"
        });
        foreach (var (label, url) in new[] { ("发布与更新", "https://github.com/r0eXpeR/Jiemo/releases"),
                                             ("反馈问题", "https://github.com/r0eXpeR/Jiemo/issues"),
                                             ("隐私说明", "https://github.com/r0eXpeR/Jiemo/blob/main/PRIVACY.md"),
                                             ("MIT 许可证", "https://github.com/r0eXpeR/Jiemo/blob/main/LICENSE"),
                                             ("项目主页", "https://github.com/r0eXpeR/Jiemo") })
        {
            var link = new LinkLabel { Text = label, AutoSize = true };
            link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            links.Controls.Add(link);
        }
        var notices = new LinkLabel { Text = "第三方声明", AutoSize = true };
        notices.LinkClicked += (_, _) =>
        {
            using var stream = typeof(SettingsForm).Assembly.GetManifestResourceStream("Jiemo.Notices")!;
            using var reader = new StreamReader(stream);
            using var window = new Form
            {
                Text = "第三方声明",
                Size = new Size(650, 480),
                StartPosition = FormStartPosition.CenterParent
            };
            window.Controls.Add(new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", Environment.NewLine)
            });
            window.ShowDialog(this);
        };
        links.Controls.Add(notices);
        string diagnostics =
            $"Jiemo {Application.ProductVersion} · Windows {Environment.OSVersion.Version}\n{(Environment.Is64BitProcess ? "64" : "32")} 位 · {Screen.AllScreens.Length} 台显示器";
        links.Controls.Add(new Label { AutoSize = true, Text = diagnostics });
        var copyDiagnostics = new Button { Text = "复制诊断信息", AutoSize = true };
        copyDiagnostics.Click += (_, _) => Clipboard.SetText(diagnostics);
        links.Controls.Add(copyDiagnostics);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft
        };
        var ok = new Button { Text = "保存", AutoSize = true };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        Controls.Add(buttons);
        CancelButton = cancel;
        ok.Click += (_, _) =>
        {
            if (!Directory.Exists(Values.Folder))
            {
                MessageBox.Show(this, "请选择已有的保存目录。");
                return;
            }
            var error = register(Values.Shortcuts);
            if (error != null)
            {
                MessageBox.Show(this, error);
                return;
            }
            Values.Width = Math.Max(1.5f, Math.Min(16, Values.Width));
            Values.FontSize = Math.Max(11, Math.Min(64, Values.FontSize));
            Values.Strength = Math.Max(1, Math.Min(5, Values.Strength));
            if (launch.Checked != oldLaunch)
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunPath);
                if (launch.Checked)
                    key.SetValue("Jiemo", "\"" + Application.ExecutablePath + "\"");
                else
                    key.DeleteValue("Jiemo", false);
            }
            Values.Save();
            DialogResult = DialogResult.OK;
        };
        prefs.ApplyTheme(this);
        ResumeLayout(true);
    }
}
