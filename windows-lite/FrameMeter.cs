using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Serialization;

public sealed class Options
{
    public bool TextOnly = true, Cpu = true, Ram = true, Fps = true, FpsPercent;
    public bool LowFps, Gpu, DedicatedGpuMemory, SharedGpuMemory, RamCapacity;
    public string ProcessName = "", FontName = "Segoe UI";
    public string CpuLabel = "CPU", RamLabel = "内存", FpsLabel = "FPS";
    public int Target = 144, FontSize = 18, Text = Color.White.ToArgb();
    public bool TextOutline = true;
    public int OutlineColor = Color.Black.ToArgb(), OutlineWidth = 2;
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
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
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
        next.ErrorDataReceived += (sender, e) => {
            if (e.Data != null && process == next) status = e.Data;
        };
        next.Exited += (sender, e) => {
            if (process == next && status == "等待游戏画面") status = "采集器已退出，请检查采集权限";
        };
        process = next;
        try {
            next.Start();
            Stream output = next.StandardOutput.BaseStream;
            Task.Run(() => ReadOutput(next, output));
            next.BeginErrorReadLine();
        } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException) {
            Dispose();
            status = ex.Message;
        }
    }

    void ReadOutput(Process source, Stream stream)
    {
        using (var output = new StreamReader(stream, Encoding.UTF8, true)) {
            try {
                string line;
                while ((line = output.ReadLine()) != null) {
                    lock (streams) {
                        if (process != source) break;
                        Ingest(line);
                    }
                }
            } catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    void Ingest(string line)
    {
        var values = Csv.Matches(line).Cast<Match>().Select(match => match.Groups[1].Success
            ? match.Groups[1].Value.Replace("\"\"", "\"") : match.Groups[2].Value).ToArray();
        if (values.Length == 0) return;
        if (values[0].TrimStart('\uFEFF') == "Application") {
            columns = values.Select((name, index) => new { name, index })
                .ToDictionary(item => item.name, item => item.index, StringComparer.OrdinalIgnoreCase);
            return;
        }
        string time = Field(values, "msBetweenDisplayChange");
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
        double? unused;
        return Read(false, out unused);
    }

    public double? Read(bool includeLow, out double? low)
    {
        low = null;
        lock (streams) {
            long now = clock.ElapsedMilliseconds;
            long cutoff = now - 5000;
            Queue<Tuple<long, double>> best = null;
            int mostRecent = 0;
            double recentSum = 0;
            foreach (string key in streams.Keys.ToArray()) {
                var queue = streams[key];
                while (queue.Count != 0 && queue.Peek().Item1 < cutoff) queue.Dequeue();
                if (queue.Count == 0) streams.Remove(key);
                else {
                    int recent = 0;
                    double duration = 0;
                    foreach (var frame in queue) {
                        if (now - frame.Item1 > 1500) continue;
                        recent++;
                        duration += frame.Item2;
                    }
                    if (recent > mostRecent) {
                        best = queue;
                        mostRecent = recent;
                        recentSum = duration;
                    }
                }
            }
            if (best == null) return null;
            if (includeLow && best.Count >= 100) {
                double averageSlowest = best.Select(frame => frame.Item2).OrderByDescending(duration => duration)
                    .Take((best.Count + 99) / 100).Average();
                low = 1000 / averageSlowest;
            }
            return 1000 * mostRecent / recentSum;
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
    readonly GpuTelemetry gpu = new GpuTelemetry();
    readonly Timer timer = new Timer { Interval = 350 };
    readonly NotifyIcon tray;
    static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameMeterLite", "settings.xml");
    static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Options));
    Options options = Load();
    long lastIdle, lastTotal;
    bool picking;

    [STAThread]
    static void Main(string[] args)
    {
        bool restarting = args.Contains(DpiCompatibility.RestartArgument, StringComparer.Ordinal);
        using (var mutex = new System.Threading.Mutex(false, @"Local\FrameMeterLite")) {
            try {
                if (!mutex.WaitOne(restarting ? 10000 : 0)) return;
            } catch (System.Threading.AbandonedMutexException) {
                // The previous process exited without releasing the mutex. This thread now owns it.
            }
            try {
                string executable = Assembly.GetExecutingAssembly().Location;
                if (!restarting && DpiCompatibility.ApplyOnFirstRun(executable) &&
                    DpiCompatibility.TryRestart(executable)) return;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new FrameMeter());
            } finally {
                mutex.ReleaseMutex();
            }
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

    static string MemoryAmount(ulong? bytes)
    {
        return bytes.HasValue ? (bytes.Value / 1073741824d).ToString("0.00") + " GiB" : "—";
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
        if (options.Fps || options.LowFps) {
            double? low;
            double? fps = capture.Read(options.LowFps, out low);
            if (options.Fps) lines.Add(options.FpsLabel + ": " +
                (options.FpsPercent ? Reading(fps * 100 / options.Target, "%") : Reading(fps, "")));
            if (options.LowFps) lines.Add("1% Low: " + Reading(low, " FPS"));
        }
        if (options.Ram || options.RamCapacity) {
            var info = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(Native.MemoryStatus)) };
            bool available = Native.GlobalMemoryStatusEx(ref info);
            if (options.Ram) lines.Add(options.RamLabel + ": " + (available ? info.Load + "%" : "—"));
            if (options.RamCapacity) lines.Add("内存容量: " + (available
                ? MemoryAmount(info.Total - Math.Min(info.Total, info.Available)) + " / " + MemoryAmount(info.Total)
                : "—"));
        }
        if (options.Gpu || options.DedicatedGpuMemory || options.SharedGpuMemory) {
            var sample = gpu.Read();
            if (options.Gpu) lines.Add("GPU: " + Reading(sample.Load, "%"));
            if (options.DedicatedGpuMemory) lines.Add("显存: " + MemoryAmount(sample.Dedicated));
            if (options.SharedGpuMemory) lines.Add("共享显存: " + MemoryAmount(sample.Shared));
        }
        if (!picking) overlay.Display(string.Join("\n", lines));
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
        var ink = Color.FromArgb(28, 41, 58);
        var accent = Color.FromArgb(26, 86, 174);
        var window = new Form {
            Text = "Frame Meter Lite 设置", ClientSize = new Size(720, 500), MinimumSize = new Size(650, 455),
            StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), BackColor = Color.White, ForeColor = ink,
            Font = new Font("Segoe UI", 9.5f)
        };
        Font titleFont = new Font(window.Font.FontFamily, 16, FontStyle.Bold);
        Font mainFont = window.Font;
        window.Disposed += (sender, e) => { titleFont.Dispose(); mainFont.Dispose(); };
        settings = window;
        var body = new Panel { Dock = DockStyle.Fill };
        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 18, 24, 10), AutoScroll = true };
        var sidebar = new FlowLayoutPanel {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Left, Width = 148,
            Padding = new Padding(12, 20, 12, 0), BackColor = Color.FromArgb(239, 244, 251)
        };
        var footer = new FlowLayoutPanel {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.FromArgb(244, 247, 251), Height = 58, Padding = new Padding(12, 10, 12, 0)
        };
        body.Controls.Add(content);
        body.Controls.Add(sidebar);
        window.Controls.Add(body);
        window.Controls.Add(footer);
        sidebar.Controls.Add(new Label { Text = "Frame Meter Lite", AutoSize = true, Margin = new Padding(4, 1, 0, 14) });
        var pages = new List<TableLayoutPanel>();
        var navigation = new List<Button>();
        Func<string, TableLayoutPanel> page = (name) => {
            var table = new TableLayoutPanel {
                Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var title = new Label { Text = name, Font = titleFont, AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
            table.Controls.Add(title, 0, 0);
            table.SetColumnSpan(title, 2);
            table.RowCount = 1;
            content.Controls.Add(table);
            pages.Add(table);

            var button = new Button { Text = name, TextAlign = ContentAlignment.MiddleLeft, Width = 124, Height = 36 };
            StyleButton(button, false);
            button.FlatAppearance.BorderSize = 0;
            sidebar.Controls.Add(button);
            navigation.Add(button);
            button.Click += (sender, e) => {
                for (int i = 0; i < pages.Count; i++) {
                    bool current = pages[i] == table;
                    pages[i].Visible = current;
                    navigation[i].BackColor = current ? Color.FromArgb(216, 232, 253) : sidebar.BackColor;
                    navigation[i].ForeColor = current ? accent : ink;
                }
                content.ScrollControlIntoView(table);
            };
            return table;
        };

        var textOnly = new CheckBox { Checked = saved.TextOnly, Text = "透明纯文字" };
        var cpu = new CheckBox { Checked = saved.Cpu, Text = "CPU", AutoSize = true };
        var ram = new CheckBox { Checked = saved.Ram, Text = "内存", AutoSize = true };
        var fps = new CheckBox { Checked = saved.Fps, Text = "FPS", AutoSize = true };
        var lowFps = new CheckBox { Checked = saved.LowFps, Text = "1% Low", AutoSize = true };
        var gpuLoad = new CheckBox { Checked = saved.Gpu, Text = "GPU 占用", AutoSize = true };
        var dedicated = new CheckBox { Checked = saved.DedicatedGpuMemory, Text = "专用显存", AutoSize = true };
        var shared = new CheckBox { Checked = saved.SharedGpuMemory, Text = "共享显存", AutoSize = true };
        var ramCapacity = new CheckBox { Checked = saved.RamCapacity, Text = "已用 / 总容量", AutoSize = true };
        var indicators = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        indicators.Controls.AddRange(new Control[] { cpu, ram, fps, lowFps });
        var gpuIndicators = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        gpuIndicators.Controls.AddRange(new Control[] { gpuLoad, dedicated, shared });
        var font = CreateFontPicker(saved.FontName);
        var size = new NumericUpDown { Minimum = 10, Maximum = 48, Value = Math.Min(48, Math.Max(10, saved.FontSize)) };
        int color = saved.Text;
        var selectColor = new Button { Text = "选择文字颜色", AutoSize = true };
        var outline = new CheckBox { Checked = saved.TextOutline, Text = "启用描边", AutoSize = true };
        var outlineSize = new NumericUpDown {
            Minimum = 1, Maximum = 6, Value = Math.Min(6, Math.Max(1, saved.OutlineWidth))
        };
        int outlineColor = saved.OutlineColor;
        var selectOutline = new Button { Text = "选择描边颜色", AutoSize = true, Enabled = outline.Checked };
        outlineSize.Enabled = outline.Checked;
        var names = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var labels = new[] { saved.CpuLabel, saved.FpsLabel, saved.RamLabel }
            .Select(name => new TextBox { Text = name, Width = 68, MaxLength = 24 }).ToArray();
        foreach (var item in labels) names.Controls.Add(item);
        var process = new ComboBox { Text = saved.ProcessName, MaxLength = 160, DropDownStyle = ComboBoxStyle.DropDown };
        var reloadProcesses = new Button { Text = "刷新列表", AutoSize = true };
        var picker = new Button { Text = "拖到窗口", AutoSize = true, AccessibleName = "按住并拖到游戏窗口以识别进程" };
        var processes = new TableLayoutPanel { ColumnCount = 3, AutoSize = true };
        processes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        processes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        processes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        process.Dock = DockStyle.Fill;
        processes.Controls.Add(process, 0, 0);
        processes.Controls.Add(reloadProcesses, 1, 0);
        processes.Controls.Add(picker, 2, 0);
        PopulateProcesses(process);
        reloadProcesses.Click += (sender, e) => PopulateProcesses(process);
        var target = new NumericUpDown { Minimum = 1, Maximum = 9999, Value = Math.Min(9999, Math.Max(1, saved.Target)) };
        var percent = new CheckBox { Checked = saved.FpsPercent, Text = "显示为目标百分比", AutoSize = true };
        var status = new Label { AutoEllipsis = true, Dock = DockStyle.Fill };
        var pickStatus = new Label { AutoSize = true, Text = "可直接输入 .exe，或按住「拖到窗口」拖到游戏上松手。" };
        var save = new Button { Text = "保存并锁定", AutoSize = true };
        var cancel = new Button { Text = "取消", AutoSize = true };
        foreach (var button in new[] { selectColor, selectOutline, reloadProcesses, picker, cancel, save })
            StyleButton(button, button == save);
        footer.Controls.Add(save);
        footer.Controls.Add(cancel);

        var fields = page("浮窗外观");
        Action<string, Control> row = (name, control) => {
            int index = fields.RowCount++;
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(new Label { Text = name, Anchor = AnchorStyles.Left, AutoSize = true }, 0, index);
            control.Margin = new Padding(2, 5, 2, 5);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            fields.Controls.Add(control, 1, index);
        };
        row("显示模式", textOnly);
        row("字体", font);
        row("字号", size);
        row("文字颜色", selectColor);
        row("文字描边", outline);
        row("描边粗细（像素）", outlineSize);
        row("描边颜色", selectOutline);
        fields = page("监控指标");
        row("显示指标", indicators);
        row("系统内存", ramCapacity);
        row("显卡与显存", gpuIndicators);
        row("指标名称", names);
        row("帧率单位", percent);
        row("目标 FPS", target);
        fields = page("游戏采集");
        row("游戏进程名", processes);
        row("", pickStatus);
        row("采集状态", status);
        window.Shown += (sender, e) => navigation[0].PerformClick();

        Action preview = () => {
            options = new Options {
                TextOnly = textOnly.Checked, Cpu = cpu.Checked, Ram = ram.Checked, Fps = fps.Checked,
                LowFps = lowFps.Checked, Gpu = gpuLoad.Checked, DedicatedGpuMemory = dedicated.Checked,
                SharedGpuMemory = shared.Checked, RamCapacity = ramCapacity.Checked,
                FpsPercent = percent.Checked, ProcessName = process.Text.Trim(),
                FontName = (string)font.SelectedItem,
                CpuLabel = LabelText(labels[0].Text, "CPU"), FpsLabel = LabelText(labels[1].Text, "FPS"),
                RamLabel = LabelText(labels[2].Text, "内存"), Target = (int)target.Value,
                FontSize = (int)size.Value, Text = color,
                TextOutline = outline.Checked, OutlineWidth = (int)outlineSize.Value, OutlineColor = outlineColor,
                X = overlay.Left, Y = overlay.Top
            };
            overlay.Style(options);
            Refresh();
        };
        Action endPicking = () => {
            picking = false;
            picker.Cursor = Cursors.Default;
            Cursor.Current = Cursors.Default;
            Refresh();
        };
        picker.MouseDown += (sender, e) => {
            if (e.Button != MouseButtons.Left) return;
            picking = true;
            picker.Capture = true;
            picker.Cursor = Cursors.Cross;
            Cursor.Current = Cursors.Cross;
            overlay.Hide();
            pickStatus.Text = "在游戏窗口上松开鼠标。";
        };
        picker.MouseUp += (sender, e) => {
            if (!picking || e.Button != MouseButtons.Left) return;
            string target = ProcessAt(Cursor.Position);
            if (target != null) process.Text = target;
            pickStatus.Text = target == null ? "未选到游戏窗口，请拖到游戏画面再松手。" : "已识别 " + target + "，保存后开始采集。";
            endPicking();
        };
        picker.MouseCaptureChanged += (sender, e) => {
            // WinForms can release capture before raising MouseUp.
            if (picking && !picker.Capture && !window.IsDisposed)
                window.BeginInvoke((Action)(() => { if (picking && !picker.Capture) endPicking(); }));
        };
        foreach (var checkbox in new[] { textOnly, cpu, ram, fps, lowFps, gpuLoad, dedicated, shared, ramCapacity, percent })
            checkbox.CheckedChanged += (sender, e) => preview();
        foreach (var input in labels) input.TextChanged += (sender, e) => preview();
        font.SelectedIndexChanged += (sender, e) => preview();
        size.ValueChanged += (sender, e) => preview();
        target.ValueChanged += (sender, e) => preview();
        outline.CheckedChanged += (sender, e) => {
            outlineSize.Enabled = selectOutline.Enabled = outline.Checked;
            preview();
        };
        outlineSize.ValueChanged += (sender, e) => preview();
        selectOutline.Click += (sender, e) => {
            using (var dialog = new ColorDialog { Color = Color.FromArgb(outlineColor) }) {
                if (dialog.ShowDialog(window) != DialogResult.OK) return;
                outlineColor = dialog.Color.ToArgb();
                preview();
            }
        };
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
            string target = process.Text.Trim();
            if (target.Length > 0 && (target.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) {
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
            picking = false;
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

    static ComboBox CreateFontPicker(string savedName)
    {
        string selected = string.IsNullOrWhiteSpace(savedName) ? "Segoe UI" : savedName.Trim();
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { selected };
        using (var installed = new System.Drawing.Text.InstalledFontCollection()) {
            foreach (FontFamily family in installed.Families) {
                using (family) names.Add(family.Name);
            }
        }

        var picker = new ComboBox {
            AccessibleName = "浮窗字体",
            DropDownStyle = ComboBoxStyle.DropDownList,
            MaxDropDownItems = 12
        };
        picker.Items.AddRange(names.ToArray());
        picker.SelectedItem = selected;
        return picker;
    }

    static void StyleButton(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Color.FromArgb(26, 86, 174) : Color.FromArgb(245, 248, 252);
        button.ForeColor = primary ? Color.White : Color.FromArgb(28, 41, 58);
        button.FlatAppearance.BorderColor = primary ? button.BackColor : Color.FromArgb(204, 216, 231);
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(20, 72, 153) : Color.FromArgb(228, 238, 252);
        button.Padding = new Padding(6, 2, 6, 2);
        button.MinimumSize = new Size(0, 31);
    }

    static void PopulateProcesses(ComboBox field)
    {
        string selected = field.Text;
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (Process process in Process.GetProcesses()) {
            using (process) {
                try {
                    if (process.MainWindowHandle != IntPtr.Zero)
                        names.Add(process.ProcessName + ".exe");
                } catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        field.Items.Clear();
        field.Items.AddRange(names.ToArray());
        field.Text = selected;
    }

    static string ProcessAt(Point point)
    {
        IntPtr target = Native.WindowFromPoint(point);
        uint id;
        if (target == IntPtr.Zero || Native.GetWindowThreadProcessId(target, out id) == 0 || id == 0)
            return null;
        try {
            using (var process = Process.GetProcessById((int)id)) {
                if (process.Id == Process.GetCurrentProcess().Id) return null;
                return process.ProcessName + ".exe";
            }
        } catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
