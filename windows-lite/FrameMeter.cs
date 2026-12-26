using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml.Serialization;

public sealed class Options
{
    public bool TextOnly = true, Cpu = true, Ram = true, Fps = true, FpsPercent;
    public string ProcessName = "", FontName = "Segoe UI";
    public string CpuLabel = "CPU", RamLabel = "内存", FpsLabel = "FPS";
    public int Target = 144, FontSize = 18, Text = Color.White.ToArgb();
    public int X = int.MinValue, Y = int.MinValue;
}

static class Native
{
    [DllImport("kernel32.dll")] internal static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, ExtendedAvailable;
    }
    [DllImport("kernel32.dll")] internal static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("user32.dll")] internal static extern bool ReleaseCapture();
    [DllImport("user32.dll")] internal static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam);
}

sealed class Overlay : Form
{
    readonly Label label = new Label { AutoSize = true, Padding = new Padding(8) };
    bool editing;
    Color transparent = Color.FromArgb(255, 0, 255);

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        TransparencyKey = transparent;
        Controls.Add(label);
        label.MouseDown += (sender, e) => {
            if (!editing || e.Button != MouseButtons.Left) return;
            Native.ReleaseCapture();
            Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        };
    }

    protected override bool ShowWithoutActivation { get { return !editing; } }

    protected override CreateParams CreateParams
    {
        get {
            CreateParams parameters = base.CreateParams;
            if (!editing) parameters.ExStyle |= 0x08000020; // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
            return parameters;
        }
    }

    public void Edit(bool enabled)
    {
        if (editing == enabled) return;
        editing = enabled;
        RecreateHandle();
    }

    public void Style(Options options)
    {
        Font oldFont = label.Font;
        label.Font = new Font(options.FontName, options.FontSize, FontStyle.Bold);
        if (oldFont != DefaultFont) oldFont.Dispose();
        label.ForeColor = Color.FromArgb(options.Text);
        transparent = options.Text == Color.Magenta.ToArgb() ? Color.Lime : Color.Magenta;
        TransparencyKey = transparent;
        BackColor = label.BackColor = options.TextOnly && !editing ? transparent : Color.FromArgb(27, 31, 38);
    }

    public void Display(string value)
    {
        label.Text = editing ? "拖动浮窗\n" + value : value;
        Visible = editing || value.Length > 0;
    }
}

sealed class FrameCapture : IDisposable
{
    static readonly Regex Csv = new Regex("(?:^|,)(?:\"((?:[^\"]|\"\")*)\"|([^,]*))", RegexOptions.Compiled);
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Dictionary<string, Queue<Tuple<long, double>>> streams = new Dictionary<string, Queue<Tuple<long, double>>>();
    Dictionary<string, int> columns;
    Process process;
    string session;
    readonly string binary = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PresentMon.exe");
    volatile string status = "";
    public string Status { get { return status; } }

    ProcessStartInfo Command(string args, bool pipe)
    {
        return new ProcessStartInfo(binary, args) {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = pipe, RedirectStandardError = pipe
        };
    }

    public void Start(string target)
    {
        Dispose();
        if (string.IsNullOrWhiteSpace(target)) { status = "请填写游戏进程名"; return; }
        if (target.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
            status = "请输入游戏的 .exe 文件名";
            return;
        }
        session = "FrameMeterLite-" + Process.GetCurrentProcess().Id + "-" + DateTime.UtcNow.Ticks;
        status = "等待游戏画面";
        var next = new Process {
            StartInfo = Command("--session_name " + session + " --process_name \"" + target +
                "\" --output_stdout --no_console_stats --no_track_input --no_track_gpu --exclude_dropped --v1_metrics", true),
            EnableRaisingEvents = true
        };
        next.OutputDataReceived += (sender, e) => {
            lock (streams) {
                if (process == next && e.Data != null) Ingest(e.Data);
            }
        };
        next.ErrorDataReceived += (sender, e) => {
            if (e.Data != null && process == next) status = e.Data;
        };
        next.Exited += (sender, e) => {
            if (process == next && status == "等待游戏画面") status = "采集器已退出，请检查采集权限";
        };
        process = next;
        try {
            next.Start();
            next.BeginOutputReadLine();
            next.BeginErrorReadLine();
        } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
            Dispose();
            status = ex.Message;
        }
    }

    void Ingest(string line)
    {
        var values = Csv.Matches(line).Cast<Match>().Select(match => match.Groups[1].Success
            ? match.Groups[1].Value.Replace("\"\"", "\"") : match.Groups[2].Value).ToArray();
        if (values.Length == 0) return;
        if (values[0].TrimStart('\uFEFF') == "Application") {
            columns = values.Select((name, index) => new { name, index }).ToDictionary(item => item.name, item => item.index);
            return;
        }
        string time = Field(values, "MsBetweenDisplayChange");
        double duration;
        if (!double.TryParse(time, NumberStyles.Float, CultureInfo.InvariantCulture, out duration) ||
            double.IsInfinity(duration) || !(duration > 0) || Field(values, "Dropped") == "1") return;
        string key = Field(values, "ProcessID") + ":" + Field(values, "SwapChainAddress");
        Queue<Tuple<long, double>> frames;
        if (!streams.TryGetValue(key, out frames)) streams[key] = frames = new Queue<Tuple<long, double>>();
        frames.Enqueue(Tuple.Create(clock.ElapsedMilliseconds, duration));
    }

    string Field(string[] fields, string key)
    {
        int index;
        return columns != null && columns.TryGetValue(key, out index) && index < fields.Length ? fields[index] : "";
    }

    public double? Read()
    {
        lock (streams) {
            long cutoff = clock.ElapsedMilliseconds - 1500;
            Queue<Tuple<long, double>> best = null;
            foreach (string key in streams.Keys.ToArray()) {
                var queue = streams[key];
                while (queue.Count != 0 && queue.Peek().Item1 < cutoff) queue.Dequeue();
                if (queue.Count == 0) streams.Remove(key);
                else if (best == null || queue.Count > best.Count) best = queue;
            }
            return best == null ? (double?)null : 1000 * best.Count / best.Sum(frame => frame.Item2);
        }
    }

    public void Dispose()
    {
        Process previous;
        lock (streams) {
            previous = process;
            process = null;
            columns = null;
            streams.Clear();
        }
        if (previous == null) return;
        try {
            if (!previous.HasExited) {
                using (Process stop = Process.Start(Command("--session_name " + session + " --terminate_existing_session", false))) {
                    if (!stop.WaitForExit(750)) stop.Kill();
                }
            }
        } catch (System.ComponentModel.Win32Exception) {
        } catch (InvalidOperationException) {
        } finally {
            try { if (!previous.HasExited) previous.Kill(); }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            previous.Dispose();
        }
    }
}

sealed class FrameMeter : ApplicationContext
{
    readonly Overlay overlay = new Overlay();
    readonly FrameCapture capture = new FrameCapture();
    readonly Timer timer = new Timer { Interval = 350 };
    readonly NotifyIcon tray;
    static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameMeterLite", "settings.xml");
    static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Options));
    Options options = Load();
    long lastIdle, lastTotal;

    [STAThread]
    static void Main()
    {
        bool primary;
        using (var mutex = new System.Threading.Mutex(true, @"Local\FrameMeterLite", out primary)) {
            if (!primary) return;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new FrameMeter());
        }
    }

    static Options Load()
    {
        try {
            using (var input = File.OpenRead(ConfigPath)) return (Options)Serializer.Deserialize(input);
        } catch (IOException) { return new Options(); }
        catch (InvalidOperationException) { return new Options(); }
        catch (UnauthorizedAccessException) { return new Options(); }
    }

    public FrameMeter()
    {
        var area = Screen.PrimaryScreen.WorkingArea;
        var position = new Point(options.X, options.Y);
        overlay.Location = Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(position))
            ? position : new Point(area.Right - 190, area.Top + 24);
        overlay.Style(options);
        var menu = new ContextMenuStrip();
        menu.Items.Add("设置", null, (sender, e) => Settings());
        menu.Items.Add("退出", null, (sender, e) => ExitThread());
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Frame Meter Lite", ContextMenuStrip = menu, Visible = true };
        capture.Start(options.ProcessName);
        timer.Tick += (sender, e) => Refresh();
        Refresh();
        timer.Start();
    }

    static string Reading(double? value, string unit)
    {
        return value.HasValue ? value.Value.ToString("0") + unit : "—";
    }

    void Refresh()
    {
        var lines = new List<string>();
        long idle, kernel, user;
        if (Native.GetSystemTimes(out idle, out kernel, out user)) {
            long total = kernel + user;
            double? cpu = lastTotal > 0 && total > lastTotal
                ? (double?)Math.Max(0, Math.Min(100, 100 - 100d * (idle - lastIdle) / (total - lastTotal))) : null;
            if (options.Cpu) lines.Add(options.CpuLabel + ": " + Reading(cpu, "%"));
            lastIdle = idle;
            lastTotal = total;
        }
        if (options.Fps) {
            double? fps = capture.Read();
            lines.Add(options.FpsLabel + ": " + (options.FpsPercent ? Reading(fps * 100 / options.Target, "%") : Reading(fps, "")));
        }
        if (options.Ram) {
            var info = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(Native.MemoryStatus)) };
            if (Native.GlobalMemoryStatusEx(ref info)) lines.Add(options.RamLabel + ": " + info.Load + "%");
        }
        overlay.Display(string.Join("\n", lines));
    }

    protected override void ExitThreadCore()
    {
        if (settings != null) settings.Close();
        timer.Dispose();
        capture.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip.Dispose();
        tray.Dispose();
        overlay.Dispose();
        base.ExitThreadCore();
    }

    Form settings;

    void Settings()
    {
        if (settings != null) { settings.Activate(); return; }
        var saved = options;
        var position = overlay.Location;
        var window = new Form {
            Text = "Frame Meter Lite 设置", ClientSize = new Size(430, 390),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi
        };
        settings = window;
        var fields = new TableLayoutPanel {
            Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, AutoScroll = true
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 152));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        window.Controls.Add(fields);

        var textOnly = new CheckBox { Checked = saved.TextOnly, Text = "透明纯文字" };
        var cpu = new CheckBox { Checked = saved.Cpu, Text = "CPU", AutoSize = true };
        var ram = new CheckBox { Checked = saved.Ram, Text = "内存", AutoSize = true };
        var fps = new CheckBox { Checked = saved.Fps, Text = "FPS", AutoSize = true };
        var indicators = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        indicators.Controls.AddRange(new Control[] { cpu, ram, fps });
        var font = new TextBox { Text = saved.FontName, MaxLength = 80 };
        var size = new NumericUpDown { Minimum = 10, Maximum = 48, Value = Math.Min(48, Math.Max(10, saved.FontSize)) };
        int color = saved.Text;
        var selectColor = new Button { Text = "选择文字颜色", AutoSize = true };
        var names = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var labels = new[] { saved.CpuLabel, saved.FpsLabel, saved.RamLabel }
            .Select(name => new TextBox { Text = name, Width = 68, MaxLength = 24 }).ToArray();
        foreach (var item in labels) names.Controls.Add(item);
        var process = new TextBox { Text = saved.ProcessName, MaxLength = 160 };
        var target = new NumericUpDown { Minimum = 1, Maximum = 9999, Value = Math.Min(9999, Math.Max(1, saved.Target)) };
        var percent = new CheckBox { Checked = saved.FpsPercent, Text = "显示为目标百分比", AutoSize = true };
        var status = new Label { AutoEllipsis = true, Dock = DockStyle.Fill };
        var commands = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var save = new Button { Text = "保存并锁定", AutoSize = true };
        var cancel = new Button { Text = "取消" };
        commands.Controls.AddRange(new Control[] { save, cancel });

        Action<string, Control> row = (name, control) => {
            int index = fields.RowCount++;
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(new Label { Text = name, Anchor = AnchorStyles.Left, AutoSize = true }, 0, index);
            control.Margin = new Padding(2, 5, 2, 5);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            fields.Controls.Add(control, 1, index);
        };
        row("显示模式", textOnly);
        row("监控指标", indicators);
        row("指标名称", names);
        row("字体", font);
        row("字号", size);
        row("文字颜色", selectColor);
        row("游戏进程名", process);
        row("帧率单位", percent);
        row("目标 FPS", target);
        row("采集状态", status);
        row("", commands);

        Action preview = () => {
            options = new Options {
                TextOnly = textOnly.Checked, Cpu = cpu.Checked, Ram = ram.Checked, Fps = fps.Checked,
                FpsPercent = percent.Checked, ProcessName = process.Text.Trim(),
                FontName = string.IsNullOrWhiteSpace(font.Text) ? "Segoe UI" : font.Text.Trim(),
                CpuLabel = LabelText(labels[0].Text, "CPU"), FpsLabel = LabelText(labels[1].Text, "FPS"),
                RamLabel = LabelText(labels[2].Text, "内存"), Target = (int)target.Value,
                FontSize = (int)size.Value, Text = color, X = overlay.Left, Y = overlay.Top
            };
            overlay.Style(options);
            Refresh();
        };
        foreach (var checkbox in new[] { textOnly, cpu, ram, fps, percent }) checkbox.CheckedChanged += (sender, e) => preview();
        foreach (var input in labels) input.TextChanged += (sender, e) => preview();
        font.Validated += (sender, e) => preview();
        size.ValueChanged += (sender, e) => preview();
        target.ValueChanged += (sender, e) => preview();
        selectColor.Click += (sender, e) => {
            using (var dialog = new ColorDialog { Color = Color.FromArgb(color) }) {
                if (dialog.ShowDialog(window) != DialogResult.OK) return;
                color = dialog.Color.ToArgb();
                preview();
            }
        };

        var statusTimer = new Timer { Interval = 500 };
        statusTimer.Tick += (sender, e) => status.Text = capture.Read().HasValue ? "正在采集帧率" : capture.Status;
        statusTimer.Start();
        bool committed = false;
        save.Click += (sender, e) => {
            if (process.TextLength > 0 && (process.Text.Trim().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !process.Text.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) {
                MessageBox.Show(window, "请输入任务管理器里显示的 .exe 文件名。", "游戏进程");
                return;
            }
            preview();
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
                string pending = ConfigPath + ".tmp";
                using (var output = File.Create(pending)) Serializer.Serialize(output, options);
                if (File.Exists(ConfigPath)) File.Replace(pending, ConfigPath, null);
                else File.Move(pending, ConfigPath);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                MessageBox.Show(window, ex.Message, "保存失败");
                return;
            }
            committed = true;
            if (!string.Equals(saved.ProcessName, options.ProcessName, StringComparison.OrdinalIgnoreCase))
                capture.Start(options.ProcessName);
            window.Close();
        };
        cancel.Click += (sender, e) => window.Close();
        window.CancelButton = cancel;
        window.FormClosed += (sender, e) => {
            statusTimer.Dispose();
            settings = null;
            if (!committed) { options = saved; overlay.Location = position; }
            overlay.Edit(false);
            overlay.Style(options);
            Refresh();
        };
        overlay.Edit(true);
        preview();
        window.Show();
    }

    static string LabelText(string value, string fallback)
    {
        value = value.Trim().TrimEnd(':', '：');
        return value.Length == 0 ? fallback : value;
    }
}
