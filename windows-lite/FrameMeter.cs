using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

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
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}

sealed class FrameCapture : IDisposable
{
    static readonly Regex Csv = new Regex("(?:^|,)(?:\"((?:[^\"]|\"\")*)\"|([^,]*))", RegexOptions.Compiled);
    readonly Func<long> now;
    readonly Func<string, bool> targetExists;
    readonly StartCapture launch;
    sealed class FrameStream
    {
        internal uint Pid;
        internal long LastFrame;
        internal readonly Queue<Tuple<long, double>> Frames = new Queue<Tuple<long, double>>();
    }
    readonly Dictionary<string, FrameStream> streams = new Dictionary<string, FrameStream>();
    HashSet<uint> watchedProcesses;
    HashSet<uint> watchedCurrent, watchedCandidate;
    bool watchingAllProcesses;
    const int MaxStreams = 64, MaxFramesPerStream = 12000;
    Dictionary<string, int> columns;
    ICaptureChild process;
    string target = "", failure = "";
    string childError;
    long nextProbe, nextAttempt, started, lastFrame = -1, generation, nextPrune;
    int delay = 1000;
    bool present, outputClosed, stopping, disposed;
    internal int Revision { get; private set; }
    internal bool IsRunning { get { return process != null && !stopping && !process.HasExited; } }
    internal string ActiveExecutable { get { return IsRunning ? target : null; } }
    public string Status { get; private set; } = UiLanguage.Text("请填写游戏进程名");

    internal FrameCapture(EmbeddedRuntime runtime) : this(CreateClock(), CaptureChild.TargetExists,
        (target, line, error) => CaptureChild.Start(runtime.PresentMonPath(), target, line, error)) { }

    static Func<long> CreateClock()
    {
        Stopwatch clock = Stopwatch.StartNew();
        return () => clock.ElapsedMilliseconds;
    }

    internal FrameCapture(Func<long> now, Func<string, bool> targetExists, StartCapture launch)
    {
        this.now = now;
        this.targetExists = targetExists;
        this.launch = launch;
    }

    public void Start(string target) { StartSource((target ?? "").Trim()); }
    internal void StartWindowCapture() { StartSource(null); }

    void StartSource(string target)
    {
        if (disposed || string.Equals(this.target, target, StringComparison.OrdinalIgnoreCase)) return;
        Stop();
        this.target = target;
        lock (streams) {
            watchingAllProcesses = target == null;
            watchedProcesses = watchedCurrent = watchedCandidate = null;
        }
        failure = "";
        present = false;
        delay = 1000;
        nextProbe = nextAttempt = now();
        Tick();
    }

    internal void Watch(HashSet<uint> current, HashSet<uint> candidate)
    {
        if (ReferenceEquals(watchedCurrent, current) && ReferenceEquals(watchedCandidate, candidate)) return;
        watchedCurrent = current;
        watchedCandidate = candidate;
        // Copy only when two windows need to be watched at the same time.
        var scope = current ?? candidate;
        if (current != null && candidate != null && !ReferenceEquals(current, candidate)) {
            scope = new HashSet<uint>(current);
            scope.UnionWith(candidate);
        }
        lock (streams) {
            watchedProcesses = scope;
            foreach (string key in streams.Keys.ToArray()) {
                if (scope?.Contains(streams[key].Pid) != true) streams.Remove(key);
            }
        }
    }

    internal static bool ValidTarget(string target)
    {
        return target.Length > 4 && target.IndexOfAny("<>:\"/\\|?*".ToCharArray()) < 0 &&
            !target.Any(char.IsControl) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    internal void Tick()
    {
        if (disposed) return;
        long current = now();
        if (stopping && current >= nextAttempt) {
            Stop();
            nextAttempt = current + 1000;
        }
        if (stopping) { Status = UiLanguage.Text("正在关闭上一轮采集器"); return; }
        if (target == "") { Status = UiLanguage.Text("请填写游戏进程名"); return; }
        if (target != null && !ValidTarget(target)) { Status = UiLanguage.Text("请输入游戏的 .exe 文件名"); return; }

        if (current >= nextProbe) {
            present = target == null || targetExists(target);
            nextProbe = current + 1000;
        }
        if (!present) {
            Stop();
            failure = "";
            delay = 1000;
            nextAttempt = current;
            Status = UiLanguage.Text("目标进程未运行或已退出");
            return;
        }

        bool closed;
        string error;
        long frame;
        lock (streams) { closed = outputClosed; error = childError; frame = lastFrame; }
        if (process != null && (closed || process.HasExited)) {
            bool starting = frame < 0 && current - started < 5000;
            string message = starting ? UiLanguage.Text("启动失败，采集器提前退出") : UiLanguage.Text("采集器已退出");
            Retry(current, error == null ? message : message + "：" + error);
        }
        if (process == null && current >= nextAttempt) Begin(current);
        if (process == null || stopping) {
            Status = failure.Length == 0 ? UiLanguage.Text("等待采集器启动") : failure + " · " + UiLanguage.Text("将自动重试");
        } else if (frame >= 0 && current - frame <= 1500) {
            delay = 1000;
            Status = UiLanguage.Text("正在采集帧率");
        } else {
            Status = current - started < 5000 ? UiLanguage.Text("等待游戏画面") : UiLanguage.Text("采集器运行中，暂未收到新帧");
        }
    }

    void Begin(long current)
    {
        started = current;
        long attempt;
        lock (streams) { attempt = ++generation; }
        try {
            process = launch(target, line => Receive(attempt, line), error => {
                string detail = error?.Trim();
                if (string.IsNullOrEmpty(detail)) return;
                lock (streams) {
                    if (attempt == generation) childError = detail.Substring(0, Math.Min(120, detail.Length));
                }
            });
        } catch (Exception ex) when (CaptureChild.ProcessError(ex)) {
            Retry(current, UiLanguage.Text("启动失败：") + ex.Message);
        }
    }

    void Retry(long current, string message)
    {
        Stop();
        failure = message;
        nextAttempt = current + delay;
        delay = Math.Min(30000, delay * 2);
    }

    void Receive(long attempt, string line)
    {
        lock (streams) {
            if (attempt != generation) return;
            if (line == null) outputClosed = true;
            else if (!outputClosed) Ingest(line);
        }
    }

    void Ingest(string line)
    {
        if (watchingAllProcesses && columns != null && columns.TryGetValue("ProcessID", out int column) &&
            column == 1 && !line.StartsWith("\"", StringComparison.Ordinal) &&
            !line.StartsWith("Application", StringComparison.Ordinal) && !line.StartsWith("\uFEFFApplication", StringComparison.Ordinal)) {
            if (watchedProcesses == null) return;
            Match field = Csv.Match(line).NextMatch();
            if (!uint.TryParse(field.Groups[1].Success ? field.Groups[1].Value : field.Groups[2].Value, out var candidate) ||
                !watchedProcesses.Contains(candidate)) return;
        }
        var values = Csv.Matches(line).Cast<Match>().Select(match => match.Groups[1].Success
            ? match.Groups[1].Value.Replace("\"\"", "\"") : match.Groups[2].Value).ToArray();
        if (values.Length == 0) return;
        if (values[0].TrimStart('\uFEFF') == "Application") {
            columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < values.Length; index++) columns[values[index]] = index;
            return;
        }
        string time = Field(values, "msBetweenDisplayChange");
        double duration;
        if (!double.TryParse(time, NumberStyles.Float, CultureInfo.InvariantCulture, out duration) ||
            double.IsInfinity(duration) || !(duration > 0) || Field(values, "Dropped") == "1") return;
        string chain = Field(values, "SwapChainAddress");
        if (!uint.TryParse(Field(values, "ProcessID"), out uint pid) || chain.Length == 0 ||
            (watchingAllProcesses && watchedProcesses?.Contains(pid) != true)) return;
        long received = now();
        if (lastFrame >= 0 && received - lastFrame > 1500) streams.Clear();
        if (received >= nextPrune) Prune(received);
        string key = pid + ":" + chain;
        if (!streams.TryGetValue(key, out var stream)) {
            if (streams.Count >= MaxStreams) return;
            streams[key] = stream = new FrameStream { Pid = pid };
        }
        if (received - stream.LastFrame > 1500) stream.Frames.Clear();
        stream.LastFrame = received;
        lastFrame = received;
        if (stream.Frames.Count == MaxFramesPerStream) stream.Frames.Dequeue();
        stream.Frames.Enqueue(Tuple.Create(received, duration));
    }

    void Prune(long current)
    {
        foreach (string key in streams.Keys.ToArray()) {
            var queue = streams[key].Frames;
            while (queue.Count > 0 && queue.Peek().Item1 < current - 5000) queue.Dequeue();
            if (queue.Count == 0) streams.Remove(key);
        }
        nextPrune = current + 1000;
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

    internal bool HasFrames(HashSet<uint> processes)
    {
        if (processes == null) return false;
        lock (streams) {
            if (process == null || outputClosed || stopping || process.HasExited) return false;
            long cutoff = now() - 1500;
            return streams.Values.Any(stream => stream.LastFrame >= cutoff && processes.Contains(stream.Pid));
        }
    }

    public double? Read(bool includeLow, out double? low, HashSet<uint> processes = null)
    {
        low = null;
        lock (streams) {
            if (process == null || outputClosed || stopping || process.HasExited) return null;
            long now = this.now();
            Prune(now);
            Queue<Tuple<long, double>> best = null;
            int mostRecent = 0;
            double recentSum = 0;
            foreach (var stream in streams.Values) {
                if (processes != null && !processes.Contains(stream.Pid)) continue;
                var queue = stream.Frames;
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
            if (best == null) return null;
            if (includeLow && best.Count >= 100) {
                double averageSlowest = best.Select(frame => frame.Item2).OrderByDescending(duration => duration)
                    .Take((best.Count + 99) / 100).Average();
                low = 1000 / averageSlowest;
            }
            return 1000 * mostRecent / recentSum;
        }
    }

    void Stop()
    {
        lock (streams) {
            if (process == null && !outputClosed && childError == null) return;
            generation++;
            Revision++;
            lastFrame = -1;
            outputClosed = false;
            childError = null;
            columns = null;
            streams.Clear();
        }
        stopping = process != null && !process.Stop();
        if (!stopping) process = null;
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
    }
}

static class FrameMeterStartup
{
    [STAThread]
    static void Main(string[] args)
    {
        bool elevationRestart = args.Contains(StartupElevation.RestartArgument, StringComparer.Ordinal);
        bool loginStart = args.Contains(LoginStartup.Argument, StringComparer.Ordinal);
        bool restarting = elevationRestart || args.Contains(DpiCompatibility.RestartArgument, StringComparer.Ordinal);
        using (var mutex = new System.Threading.Mutex(false, @"Local\FrameMeterLite")) {
            if (!CaptureInstance.TryAcquire(mutex, restarting ? 10000 : 0)) return;
            try {
                string executable = Assembly.GetExecutingAssembly().Location;
                if (!restarting && !loginStart && DpiCompatibility.ApplyOnFirstRun(executable) &&
                    DpiCompatibility.TryRestart(executable)) return;

                using (var runtime = new EmbeddedRuntime()) {
                    try {
                        // Set the embedded WinForms configuration before initializing the UI or settings store.
                        AppDomain.CurrentDomain.SetData("APP_CONFIG_FILE", runtime.ConfigurationPath());
                    } catch (Exception error) when (CaptureChild.ProcessError(error)) {
                        MessageBox.Show(UiLanguage.Text("无法初始化内置运行文件。") + "\n" + error.Message,
                            "Frame Meter Lite", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    FrameMeter.Run(runtime, executable, loginStart, elevationRestart);
                }
            } finally {
                mutex.ReleaseMutex();
            }
        }
    }
}

sealed class FrameMeter : ApplicationContext
{
    readonly Overlay overlay = new Overlay();
    readonly FrameCapture capture;
    readonly WindowProcessMap windowProcesses = new WindowProcessMap();
    CaptureSelection selection;
    HashSet<uint> activeProcesses;
    string captureExecutable;
    readonly GpuTelemetry gpu = new GpuTelemetry();
    readonly Timer timer = new Timer { Interval = 350 };
    readonly Dictionary<string, MetricHistory> history = new Dictionary<string, MetricHistory>(StringComparer.OrdinalIgnoreCase);
    readonly NotifyIcon tray;
    readonly Icon appIcon;
    static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameMeterLite", "settings.xml");
    static readonly SettingsStore Store = new SettingsStore(ConfigPath);
    Options options;
    string settingsWarning;
    DisplayTemplate display;
    PreviewSurface settingsPreview;
    long lastIdle, lastTotal;
    int captureRevision;
    bool picking;

    internal static void Run(EmbeddedRuntime runtime, string executable, bool loginStart, bool elevationRestart)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Options initial = Store.Load(out var warning);
        UiLanguage.Apply(initial.Language);
        if (!loginStart && StartupElevation.ShouldOffer(StartupElevation.IsAdministrator(), elevationRestart) &&
            MessageBox.Show(UiLanguage.Text("当前以普通权限运行，游戏帧率采集可能受限。是否以管理员身份重新启动？") + "\n\n" +
                UiLanguage.Text("选「否」可以继续使用。"), "Frame Meter Lite", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes) {
            if (StartupElevation.TryRestart(executable, out var error)) return;
            if (error != null) MessageBox.Show(UiLanguage.Text("管理员启动失败，将以普通权限继续运行。") + "\n" + error,
                "Frame Meter Lite", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Application.Run(new FrameMeter(initial, warning, runtime));
    }

    FrameMeter(Options initial, string warning, EmbeddedRuntime runtime)
    {
        capture = new FrameCapture(runtime);
        options = initial;
        settingsWarning = warning;
        var area = Screen.PrimaryScreen.WorkingArea;
        var position = new Point(options.X, options.Y);
        overlay.ContentLocation = Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(position))
            ? position : new Point(area.Right - 190, area.Top + 24);
        ApplyStyle();
        appIcon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location) ?? (Icon)SystemIcons.Application.Clone();
        var menu = new ContextMenuStrip();
        menu.Items.Add(UiLanguage.Text("设置"), null, (sender, e) => Settings());
        menu.Items.Add(UiLanguage.Text("关于 Frame Meter Lite"), null, (sender, e) => Settings(true));
        menu.Items.Add(UiLanguage.Text("退出"), null, (sender, e) => ExitThread());
        tray = new NotifyIcon { Icon = appIcon, Text = "Frame Meter Lite", ContextMenuStrip = menu, Visible = true };
        StartCapture(options);
        timer.Tick += (sender, e) => Refresh(true);
        Refresh();
        timer.Start();
    }

    void ApplyStyle()
    {
        display = new DisplayTemplate(options);
        overlay.Style(options);
        timer.Interval = OverlayStyle.Clamp(options.RefreshInterval, 150, 3000);
    }

    void Refresh(bool sampleHistory = false)
    {
        capture.Tick();
        bool targetChanged = UpdateCaptureTarget();
        if (capture.Revision != captureRevision || targetChanged) {
            ClearFrameHistory();
            captureRevision = capture.Revision;
        }
        var metrics = new LiveMetrics();
        long idle, kernel, user;
        if (Native.GetSystemTimes(out idle, out kernel, out user)) {
            long total = kernel + user;
            metrics.Cpu = lastTotal > 0 && total > lastTotal
                ? (double?)Math.Max(0, Math.Min(100, 100 - 100d * (idle - lastIdle) / (total - lastTotal))) : null;
            lastIdle = idle;
            lastTotal = total;
        }
        bool readLow = options.LowFps || display.Uses("low");
        if (selection.Mode != CaptureMode.Manual && display.Uses("game")) {
            metrics.CapturedApplication = selection.Current.IsEmpty ? "" : WindowProcessMap.Title(selection.Current);
        }
        if (options.ShowCaptureTarget || display.Uses("target"))
            metrics.CaptureTarget = selection.Mode == CaptureMode.Manual ? capture.ActiveExecutable : captureExecutable;
        if (display.Uses("targetTitle"))
            metrics.CaptureWindowTitle = WindowProcessMap.ReadTitle(selection.Current);
        if ((selection.Mode == CaptureMode.Manual || activeProcesses != null) &&
            (options.Fps || readLow || display.Uses("fps", "fps_number", "fps_percent"))) {
            metrics.Fps = capture.Read(readLow, out metrics.Low, activeProcesses);
        }
        if (options.Ram || options.RamCapacity || display.Uses("ram", "ram_capacity", "ram_total", "ram_used")) {
            var info = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(Native.MemoryStatus)) };
            if (Native.GlobalMemoryStatusEx(ref info)) {
                metrics.Ram = info.Load;
                metrics.RamTotal = info.Total;
                metrics.RamUsed = info.Total - Math.Min(info.Total, info.Available);
            }
        }
        if (options.Gpu || options.DedicatedGpuMemory || options.SharedGpuMemory || display.Uses("gpu", "vram", "shared_vram")) {
            var sample = gpu.Read();
            metrics.Gpu = sample.Load;
            metrics.Dedicated = sample.Dedicated;
            metrics.Shared = sample.Shared;
        }
        var rows = display.Render(metrics, history, sampleHistory);
        if (!picking) overlay.Display(rows);
        if (settingsPreview != null) settingsPreview.UpdateView(options, rows);
    }

    void ClearFrameHistory()
    {
        foreach (string key in new[] { "fps", "fps_number", "fps_percent", "low" }) history.Remove(key);
    }

    void StartCapture(Options settings)
    {
        selection = new CaptureSelection(settings.CaptureMode);
        activeProcesses = null;
        captureExecutable = null;
        ClearFrameHistory();
        if (selection.Mode == CaptureMode.Manual) capture.Start(settings.ProcessName);
        else capture.StartWindowCapture();
    }

    bool UpdateCaptureTarget()
    {
        if (selection.Mode == CaptureMode.Manual || picking) return false;
        WindowTarget previous = selection.Current;
        bool exists = WindowProcessMap.Exists(previous);
        var foreground = previous.IsEmpty && selection.Mode == CaptureMode.Persistent ? WindowProcessMap.Foreground() : default(WindowTarget);
        var pointer = selection.Mode == CaptureMode.Pointer || !exists
            ? WindowProcessMap.UnderPointer(Cursor.Position) : default(WindowTarget);
        var candidate = selection.Probe(foreground, pointer, exists);
        var candidateProcesses = windowProcesses.Scope(candidate);
        selection.Observe(candidate, capture.HasFrames(candidateProcesses));
        activeProcesses = windowProcesses.Scope(selection.Current);
        capture.Watch(activeProcesses, candidateProcesses);
        bool changed = !previous.Equals(selection.Current);
        if (changed) captureExecutable = WindowProcessMap.ExecutableName(selection.Current.Pid);
        return changed;
    }

    string CaptureStatus()
    {
        if (selection.Mode == CaptureMode.Manual || !capture.IsRunning) return capture.Status;
        if (selection.Current.IsEmpty) return UiLanguage.Text("等待可捕获类窗口出帧");
        return WindowProcessMap.Title(selection.Current) + " · " +
            UiLanguage.Text(capture.HasFrames(activeProcesses) ? "正在采集帧率" : "当前目标暂无新帧");
    }

    protected override void ExitThreadCore()
    {
        timer.Stop();
        capture.Dispose();
        if (settings != null) settings.Close();
        timer.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip.Dispose();
        tray.Dispose();
        overlay.Dispose();
        appIcon.Dispose();
        base.ExitThreadCore();
    }

    SettingsShell settings;

    void Settings(bool about = false)
    {
        if (settings != null) {
            if (about) settings.ShowAbout();
            settings.Activate();
            return;
        }
        var saved = options;
        string executable = Assembly.GetExecutingAssembly().Location;
        string previousStartup = null, startupError = null;
        try { previousStartup = LoginStartup.Read(); }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException) {
            startupError = error.Message;
        }
        bool startupEnabled = LoginStartup.Matches(previousStartup, executable);
        var position = overlay.ContentLocation;
        var window = new SettingsShell(appIcon);
        settings = window;
        settingsPreview = window.Preview;

        var textOnly = new CheckBox { Checked = saved.TextOnly, Text = UiLanguage.Text("透明背景"), AutoSize = true };
        var cpu = new CheckBox { Checked = saved.Cpu, Text = "CPU", AutoSize = true };
        var ram = new CheckBox { Checked = saved.Ram, Text = UiLanguage.Text("内存"), AutoSize = true };
        var fps = new CheckBox { Checked = saved.Fps, Text = "FPS", AutoSize = true };
        var lowFps = new CheckBox { Checked = saved.LowFps, Text = "1% Low", AutoSize = true };
        var gpuLoad = new CheckBox { Checked = saved.Gpu, Text = UiLanguage.Text("GPU 占用"), AutoSize = true };
        var dedicated = new CheckBox { Checked = saved.DedicatedGpuMemory, Text = UiLanguage.Text("专用显存"), AutoSize = true };
        var shared = new CheckBox { Checked = saved.SharedGpuMemory, Text = UiLanguage.Text("共享显存"), AutoSize = true };
        var ramCapacity = new CheckBox { Checked = saved.RamCapacity, Text = UiLanguage.Text("已用 / 总容量"), AutoSize = true };
        var showCaptureTarget = new CheckBox { Checked = saved.ShowCaptureTarget, Text = "Target", AutoSize = true };
        var indicators = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        indicators.Controls.AddRange(new Control[] { cpu, ram, fps, lowFps });
        var gpuIndicators = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        gpuIndicators.Controls.AddRange(new Control[] { gpuLoad, dedicated, shared });
        var font = CreateFontPicker(saved.FontName);
        var size = new NumericUpDown { Minimum = 10, Maximum = 48, Value = Math.Min(48, Math.Max(10, saved.FontSize)) };
        int color = saved.Text;
        var selectColor = new Button { Text = UiLanguage.Text("选择文字颜色"), AutoSize = true };
        var outline = new CheckBox { Checked = saved.TextOutline, Text = UiLanguage.Text("启用描边"), AutoSize = true };
        var outlineSize = new NumericUpDown {
            Minimum = 1, Maximum = 6, Value = Math.Min(6, Math.Max(1, saved.OutlineWidth))
        };
        int outlineColor = saved.OutlineColor;
        var selectOutline = new Button { Text = UiLanguage.Text("选择描边颜色"), AutoSize = true, Enabled = outline.Checked };
        outlineSize.Enabled = outline.Checked;
        var names = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var labels = new[] { saved.CpuLabel, saved.FpsLabel, saved.RamLabel }
            .Select(name => new TextBox { Text = name, Width = 68, MaxLength = 24 }).ToArray();
        foreach (var item in labels) names.Controls.Add(item);
        var process = new ComboBox { Text = saved.ProcessName, MaxLength = 160, DropDownStyle = ComboBoxStyle.DropDown };
        var reloadProcesses = new Button { Text = UiLanguage.Text("刷新列表"), AutoSize = true };
        var picker = new Button { Text = UiLanguage.Text("拖到窗口"), AutoSize = true, AccessibleName = UiLanguage.Text("按住并拖到游戏窗口以识别进程") };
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
        var percent = new CheckBox { Checked = saved.FpsPercent, Text = UiLanguage.Text("显示为目标百分比"), AutoSize = true };
        var status = new Label { AutoEllipsis = true, Dock = DockStyle.Fill };
        var pickStatus = new Label { AutoSize = true, Text = UiLanguage.Text("可直接输入 .exe，或按住「拖到窗口」拖到游戏上松手。") };
        var save = new Button { Text = UiLanguage.Text("保存并锁定"), AutoSize = true };
        var cancel = new Button { Text = UiLanguage.Text("取消"), AutoSize = true };
        foreach (var button in new[] { selectColor, selectOutline, reloadProcesses, picker, cancel, save })
            SettingsShell.StyleButton(button, button == save);
        window.Footer.Controls.Add(save);
        window.Footer.Controls.Add(cancel);

        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.AddRange(new object[] { UiLanguage.Text("纯文字"), UiLanguage.Text("条形面板"), UiLanguage.Text("仪表盘") });
        mode.SelectedIndex = OverlayStyle.Clamp((int)saved.DisplayMode, 0, mode.Items.Count - 1);
        var alignment = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        alignment.Items.AddRange(new object[] { UiLanguage.Text("左对齐"), UiLanguage.Text("居中"), UiLanguage.Text("右对齐") });
        alignment.SelectedIndex = OverlayStyle.Clamp((int)saved.TextAlignment, 0, alignment.Items.Count - 1);
        var width = NumberBox(DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth, saved.PanelWidth);
        var fixedWidth = new CheckBox { Checked = saved.FixedPanelWidth, Text = UiLanguage.Text("使用固定宽度"), AutoSize = true };
        var height = NumberBox(0, DisplayProfile.MaxPanelHeight, saved.PanelHeight);
        var columns = NumberBox(1, 4, saved.Columns);
        var spacing = NumberBox(0, 24, saved.Spacing);
        var padding = NumberBox(4, 32, saved.Padding);
        var opacity = NumberBox(20, 100, saved.BackgroundOpacity);
        var decimals = NumberBox(0, 2, saved.Decimals);
        var interval = NumberBox(150, 3000, saved.RefreshInterval, 50);
        int accentColor = saved.Accent, backgroundColor = saved.Background;
        var chooseAccent = new Button { Text = UiLanguage.Text("选择强调色"), AutoSize = true };
        var chooseBackground = new Button { Text = UiLanguage.Text("选择底色"), AutoSize = true };
        SettingsShell.StyleButton(chooseAccent, false);
        SettingsShell.StyleButton(chooseBackground, false);
        const int templateHeight = 140;
        var templateBox = new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            Height = templateHeight, MaxLength = DisplayTemplate.MaxTemplateLength };
        window.GrowEditorWithWindow(templateBox, templateHeight);
        bool automaticTemplate = string.IsNullOrWhiteSpace(saved.DisplayText);
        bool updatingTemplate = false;
        templateBox.Text = DisplayTemplate.EditorText(automaticTemplate ? DisplayTemplate.AutomaticText(saved) : saved.DisplayText);
        var token = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 206, DropDownWidth = 330 };
        token.Items.AddRange(DisplayTemplate.Placeholders);
        token.SelectedIndex = 0;
        var insertToken = new Button { Text = UiLanguage.Text("插入占位符"), AutoSize = true };
        var example = new Button { Text = UiLanguage.Text("默认模板"), AutoSize = true };
        var resetTemplate = new Button { Text = UiLanguage.Text("恢复自动"), AutoSize = true };
        var templateActions = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        foreach (var button in new[] { insertToken, example, resetTemplate }) SettingsShell.StyleButton(button, false);
        templateActions.Controls.AddRange(new Control[] { token, insertToken, example, resetTemplate });
        var templateStatus = new Label { AutoSize = true };
        insertToken.Click += (sender, e) => {
            string selected = ((DisplayTemplate.Placeholder)token.SelectedItem).Token;
            if (templateBox.TextLength - templateBox.SelectionLength + selected.Length > DisplayTemplate.MaxTemplateLength) return;
            templateBox.SelectedText = selected;
            templateBox.Focus();
        };

        var fields = window.Page(UiLanguage.Text("浮窗外观"));
        Action<string, Control> row = (name, control) => SettingsShell.Row(fields, name, control);
        if (settingsWarning != null) row(UiLanguage.Text("设置文件"), new Label {
            Text = UiLanguage.Text("已用默认设置启动。保存前请检查原设置文件。"), AutoSize = true
        });
        row(UiLanguage.Text("显示样式"), mode);
        row(UiLanguage.Text("背景"), textOnly);
        row(UiLanguage.Text("字体"), font);
        row(UiLanguage.Text("字号"), size);
        row(UiLanguage.Text("文字颜色"), selectColor);
        row(UiLanguage.Text("文字描边"), outline);
        row(UiLanguage.Text("描边粗细"), outlineSize);
        row(UiLanguage.Text("描边颜色"), selectOutline);
        row(UiLanguage.Text("强调色"), chooseAccent);
        row(UiLanguage.Text("面板底色"), chooseBackground);
        row(UiLanguage.Text("底色不透明度 %"), opacity);

        fields = window.Page(UiLanguage.Text("显示编辑器"));
        row("", new Label { Text = UiLanguage.Text("每行定义一个显示项。自动模板随「监控指标」更新，编辑后变为自定义。"), AutoSize = true });
        row("", templateBox);
        row("", templateActions);
        row("", new Label { Text = UiLanguage.Text(DisplayTemplate.WidthHint), AutoSize = true, MaximumSize = new Size(385, 0) });
        row("", templateStatus);
        row(UiLanguage.Text("文字对齐"), alignment);
        row(UiLanguage.Text("宽度（像素）"), width);
        row("", fixedWidth);
        row(UiLanguage.Text("高度（0 为自动）"), height);
        row(UiLanguage.Text("仪表盘列数"), columns);
        row(UiLanguage.Text("间距（像素）"), spacing);
        row(UiLanguage.Text("内边距（像素）"), padding);

        fields = window.Page(UiLanguage.Text("监控指标"));
        row(UiLanguage.Text("显示指标"), indicators);
        row(UiLanguage.Text("当前捕获的程序名"), showCaptureTarget);
        row(UiLanguage.Text("系统内存"), ramCapacity);
        row(UiLanguage.Text("显卡与显存"), gpuIndicators);
        row(UiLanguage.Text("指标名称"), names);
        row(UiLanguage.Text("帧率单位"), percent);
        row("目标 FPS", target);
        row(UiLanguage.Text("小数位"), decimals);
        row(UiLanguage.Text("刷新间隔（ms）"), interval);

        fields = window.Page(UiLanguage.Text("帧率采集"));
        var captureMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        captureMode.Items.AddRange(new object[] { UiLanguage.Text("手动指定进程"),
            UiLanguage.Text("持久性探测"), UiLanguage.Text("跟随指针") });
        captureMode.SelectedIndex = (int)saved.CaptureMode;
        row(UiLanguage.Text("采集模式"), captureMode);
        var captureModeHint = new Label { AutoSize = true, MaximumSize = new Size(385, 0) };
        row("", captureModeHint);
        Action updateCaptureMode = () => {
            bool manual = captureMode.SelectedIndex == (int)CaptureMode.Manual;
            processes.Enabled = manual;
            pickStatus.Visible = manual;
            captureModeHint.Text = UiLanguage.Text(captureMode.SelectedIndex == (int)CaptureMode.Persistent
                ? "锁定首次出帧的前台可捕获类窗口。切到后台仍保留目标，关闭后再查找指针下的可捕获类窗口。"
                : manual ? "采集输入的进程，也可拖动拾取器选择窗口。"
                : "指针移动到有有效帧的窗口后切换。经过非捕获类窗口时保留原目标。");
        };
        captureMode.SelectedIndexChanged += (sender, e) => updateCaptureMode();
        updateCaptureMode();
        row(UiLanguage.Text("游戏进程名"), processes);
        row("", pickStatus);
        row(UiLanguage.Text("采集状态"), status);
        var itemsPage = window.Page(UiLanguage.Text("独立显示项"));
        var itemColumns = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        itemColumns.Items.AddRange(new object[] { UiLanguage.Text("沿用原有布局"), UiLanguage.Text("一列"), UiLanguage.Text("两列"), UiLanguage.Text("三列"), UiLanguage.Text("四列") });
        itemColumns.SelectedIndex = OverlayStyle.Clamp(saved.ItemColumns ?? 0, 0, 4);
        SettingsShell.Row(itemsPage, UiLanguage.Text("独立项列数"), itemColumns);
        var itemSettings = new ItemSettings(itemsPage, saved);
        var presetSettings = new PresetSettings(window.Page(UiLanguage.Text("显示预设")), saved);
        var general = window.Page(UiLanguage.Text("常规"));
        var languages = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        languages.Items.AddRange(new object[] { UiLanguage.Text("跟随系统"), "简体中文", "English" });
        string[] languageCodes = { "", "zh", "en" };
        languages.SelectedIndex = Math.Max(0, Array.IndexOf(languageCodes, UiLanguage.CodeOrSystem(saved.Language)));
        var startup = new CheckBox { Text = UiLanguage.Text("登录后自动启动"), Checked = startupEnabled, Enabled = startupError == null, AutoSize = true };
        SettingsShell.Row(general, UiLanguage.Text("界面语言"), languages);
        SettingsShell.Row(general, "", startup);
        var startupHint = new Label { AutoSize = true };
        startupHint.Text = startupError ?? UiLanguage.Text("以普通权限启动。游戏帧率采集权限取决于 Windows 帐户。");
        SettingsShell.Row(general, "", startupHint);
        window.About(appIcon);
        window.Shown += (sender, e) => {
            if (about) window.ShowAbout();
            else window.SelectPage(0);
        };

        bool applyingPreset = false;
        DisplayProfile portableFields = saved;
        Action preview = () => {
            if (applyingPreset) return;
            options = new Options {
                Language = languageCodes[languages.SelectedIndex],
                CaptureMode = (CaptureMode)captureMode.SelectedIndex,
                TextOnly = textOnly.Checked, Cpu = cpu.Checked, Ram = ram.Checked, Fps = fps.Checked,
                LowFps = lowFps.Checked, Gpu = gpuLoad.Checked, DedicatedGpuMemory = dedicated.Checked,
                SharedGpuMemory = shared.Checked, RamCapacity = ramCapacity.Checked, ShowCaptureTarget = showCaptureTarget.Checked,
                FpsPercent = percent.Checked, ProcessName = process.Text.Trim(),
                FontName = font.SelectedIndex == 0 ? "" : (string)font.SelectedItem,
                CpuLabel = LabelText(labels[0].Text, "CPU"), FpsLabel = LabelText(labels[1].Text, "FPS"),
                RamLabel = LabelText(labels[2].Text, UiLanguage.Text("内存")), Target = (int)target.Value,
                FontSize = (int)size.Value, Text = color,
                TextOutline = outline.Checked, OutlineWidth = (int)outlineSize.Value, OutlineColor = outlineColor,
                DisplayMode = (OverlayMode)mode.SelectedIndex, TextAlignment = (OverlayTextAlignment)alignment.SelectedIndex,
                DisplayText = automaticTemplate ? "" : templateBox.Text, PanelWidth = (int)width.Value, Columns = (int)columns.Value,
                FixedPanelWidth = fixedWidth.Checked, PanelHeight = (int)height.Value,
                Spacing = (int)spacing.Value, Padding = (int)padding.Value, Decimals = (int)decimals.Value,
                RefreshInterval = (int)interval.Value, Accent = accentColor, Background = backgroundColor,
                BackgroundOpacity = (int)opacity.Value, X = overlay.ContentLocation.X, Y = overlay.ContentLocation.Y,
                UseItems = itemSettings.Enabled, Items = itemSettings.Snapshot(), Presets = presetSettings.Snapshot(),
                ItemColumns = itemColumns.SelectedIndex > 0 ? (int?)itemColumns.SelectedIndex : null,
                ForeignMetrics = portableFields.ForeignMetrics, PortableHistory = portableFields.PortableHistory,
                PortableHistoryLength = portableFields.PortableHistoryLength
            };
            if (automaticTemplate) {
                string text = DisplayTemplate.EditorText(DisplayTemplate.AutomaticText(options));
                if (templateBox.Text != text) {
                    updatingTemplate = true;
                    try { templateBox.Text = text; }
                    finally { updatingTemplate = false; }
                }
            }
            ApplyStyle();
            string[] unknown = display.UnknownTokens();
            templateStatus.Text = display.TooManyLines ? UiLanguage.Text("模板最多 12 行。") : unknown.Length > 0
                ? UiLanguage.Text("本机不可用的占位符") + " " + string.Join(", ", unknown.Take(3))
                : automaticTemplate ? UiLanguage.Text("当前为自动模板。")
                : UiLanguage.Text("当前为自定义模板。可用双大括号输入原样花括号，例如 {{FPS}}。");
            columns.Enabled = !options.UseItems && options.DisplayMode == OverlayMode.Dashboard;
            itemColumns.Enabled = options.UseItems;
            chooseAccent.Enabled = options.UseItems || options.DisplayMode != OverlayMode.Text;
            chooseBackground.Enabled = opacity.Enabled = !options.TextOnly || options.UseItems || options.DisplayMode != OverlayMode.Text;
            Refresh();
        };
        Action<int?, int?> resizeOverlay = (newWidth, newHeight) => {
            applyingPreset = true;
            try {
                if (newWidth.HasValue) {
                    fixedWidth.Checked = true;
                    width.Value = newWidth.Value;
                }
                if (newHeight.HasValue) height.Value = newHeight.Value;
            } finally { applyingPreset = false; }
            preview();
        };
        overlay.FrameResized += resizeOverlay;
        resetTemplate.Click += (sender, e) => { automaticTemplate = true; preview(); };
        example.Click += (sender, e) => {
            applyingPreset = true;
            try {
                automaticTemplate = false;
                itemSettings.Enabled = false;
                templateBox.Text = DisplayTemplate.DefaultText;
            } finally { applyingPreset = false; }
            preview();
        };
        itemSettings.Changed += preview;
        presetSettings.Capture = () => {
            preview();
            return options.Snapshot();
        };
        presetSettings.Apply += profile => {
            applyingPreset = true;
            portableFields = profile;
            try {
                itemSettings.Restore(profile);
                textOnly.Checked = profile.TextOnly;
                cpu.Checked = profile.Cpu; ram.Checked = profile.Ram; fps.Checked = profile.Fps;
                lowFps.Checked = profile.LowFps; gpuLoad.Checked = profile.Gpu;
                dedicated.Checked = profile.DedicatedGpuMemory; shared.Checked = profile.SharedGpuMemory;
                ramCapacity.Checked = profile.RamCapacity; percent.Checked = profile.FpsPercent;
                showCaptureTarget.Checked = profile.ShowCaptureTarget;
                labels[0].Text = profile.CpuLabel ?? "";
                labels[1].Text = profile.FpsLabel ?? "";
                labels[2].Text = profile.RamLabel ?? "";
                if (string.IsNullOrWhiteSpace(profile.FontName)) font.SelectedIndex = 0;
                else {
                    int fontIndex = font.FindStringExact(profile.FontName);
                    font.SelectedIndex = fontIndex >= 0 ? fontIndex : font.Items.Add(profile.FontName);
                }
                size.Value = OverlayStyle.Clamp(profile.FontSize, 10, 48);
                color = profile.Text;
                outline.Checked = profile.TextOutline;
                outlineColor = profile.OutlineColor;
                outlineSize.Value = OverlayStyle.Clamp(profile.OutlineWidth, 1, 6);
                automaticTemplate = string.IsNullOrWhiteSpace(profile.DisplayText);
                templateBox.Text = DisplayTemplate.EditorText(automaticTemplate ? DisplayTemplate.AutomaticText(profile) : profile.DisplayText);
                mode.SelectedIndex = OverlayStyle.Clamp((int)profile.DisplayMode, 0, 2);
                alignment.SelectedIndex = OverlayStyle.Clamp((int)profile.TextAlignment, 0, 2);
                width.Value = OverlayStyle.Clamp(profile.PanelWidth, DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth);
                fixedWidth.Checked = profile.FixedPanelWidth;
                height.Value = OverlayStyle.Clamp(profile.PanelHeight, 0, DisplayProfile.MaxPanelHeight);
                columns.Value = OverlayStyle.Clamp(profile.Columns, 1, 4);
                itemColumns.SelectedIndex = OverlayStyle.Clamp(profile.ItemColumns ?? 0, 0, 4);
                spacing.Value = OverlayStyle.Clamp(profile.Spacing, 0, 24);
                padding.Value = OverlayStyle.Clamp(profile.Padding, 4, 32);
                decimals.Value = OverlayStyle.Clamp(profile.Decimals, 0, 2);
                accentColor = profile.Accent; backgroundColor = profile.Background;
                opacity.Value = OverlayStyle.Clamp(profile.BackgroundOpacity, 20, 100);
            } finally { applyingPreset = false; }
            preview();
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
            pickStatus.Text = UiLanguage.Text("在游戏窗口上松开鼠标。");
        };
        picker.MouseUp += (sender, e) => {
            if (!picking || e.Button != MouseButtons.Left) return;
            string target = ProcessAt(Cursor.Position);
            if (target != null) process.Text = target;
            pickStatus.Text = target == null ? UiLanguage.Text("未选到游戏窗口，请拖到游戏画面再松手。")
                : UiLanguage.Format("已识别 {0}，保存后开始采集。", target);
            endPicking();
        };
        picker.MouseCaptureChanged += (sender, e) => {
            // WinForms can release capture before raising MouseUp.
            if (picking && !picker.Capture && !window.IsDisposed)
                window.BeginInvoke((Action)(() => { if (picking && !picker.Capture) endPicking(); }));
        };
        foreach (var checkbox in new[] { textOnly, cpu, ram, fps, lowFps, gpuLoad, dedicated, shared, ramCapacity, percent, showCaptureTarget })
            checkbox.CheckedChanged += (sender, e) => preview();
        foreach (var input in labels) input.TextChanged += (sender, e) => preview();
        mode.SelectedIndexChanged += (sender, e) => preview();
        itemColumns.SelectedIndexChanged += (sender, e) => preview();
        alignment.SelectedIndexChanged += (sender, e) => preview();
        templateBox.TextChanged += (sender, e) => {
            if (updatingTemplate || applyingPreset) return;
            automaticTemplate = false;
            preview();
        };
        fixedWidth.CheckedChanged += (sender, e) => preview();
        foreach (var number in new[] { width, height, columns, spacing, padding, opacity, decimals, interval })
            number.ValueChanged += (sender, e) => preview();
        chooseAccent.Click += (sender, e) => {
            using (var dialog = new ColorDialog { Color = Color.FromArgb(accentColor) }) {
                if (dialog.ShowDialog(window) != DialogResult.OK) return;
                accentColor = dialog.Color.ToArgb();
                preview();
            }
        };
        chooseBackground.Click += (sender, e) => {
            using (var dialog = new ColorDialog { Color = Color.FromArgb(backgroundColor) }) {
                if (dialog.ShowDialog(window) != DialogResult.OK) return;
                backgroundColor = dialog.Color.ToArgb();
                preview();
            }
        };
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
        statusTimer.Tick += (sender, e) => status.Text = CaptureStatus();
        statusTimer.Start();
        bool committed = false;
        save.Click += (sender, e) => {
            string target = process.Text.Trim();
            if (captureMode.SelectedIndex == (int)CaptureMode.Manual && target.Length > 0 && !FrameCapture.ValidTarget(target)) {
                MessageBox.Show(window, UiLanguage.Text("请输入任务管理器里显示的 .exe 文件名。"), UiLanguage.Text("游戏进程"));
                return;
            }
            preview();
            if (display.TooManyLines) {
                window.SelectPage(1);
                templateBox.Focus();
                return;
            }
            try {
                bool changedStartup = startup.Enabled && startup.Checked != startupEnabled;
                if (changedStartup) LoginStartup.Write(startup.Checked ? LoginStartup.Command(executable) : null);
                try { Store.Save(options); }
                catch {
                    if (changedStartup) LoginStartup.Write(previousStartup);
                    throw;
                }
            } catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException ||
                                         ex is InvalidOperationException || ex is System.Security.SecurityException) {
                MessageBox.Show(window, ex.Message, UiLanguage.Text("保存失败"));
                return;
            }
            settingsWarning = null;
            UiLanguage.Apply(options.Language);
            tray.ContextMenuStrip.Items[0].Text = UiLanguage.Text("设置");
            tray.ContextMenuStrip.Items[1].Text = UiLanguage.Text("关于 Frame Meter Lite");
            tray.ContextMenuStrip.Items[2].Text = UiLanguage.Text("退出");
            committed = true;
            if (saved.CaptureMode != options.CaptureMode ||
                (options.CaptureMode == CaptureMode.Manual &&
                    !string.Equals(saved.ProcessName, options.ProcessName, StringComparison.OrdinalIgnoreCase))) StartCapture(options);
            window.Close();
        };
        cancel.Click += (sender, e) => window.Close();
        window.CancelButton = cancel;
        window.FormClosed += (sender, e) => {
            overlay.FrameResized -= resizeOverlay;
            statusTimer.Dispose();
            settings = null;
            settingsPreview = null;
            picking = false;
            if (!committed) { options = saved; overlay.ContentLocation = position; }
            overlay.Edit(false);
            ApplyStyle();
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
        string selected = savedName?.Trim();
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(selected)) names.Add(selected);
        using (var installed = new System.Drawing.Text.InstalledFontCollection()) {
            foreach (FontFamily family in installed.Families) {
                using (family) names.Add(family.Name);
            }
        }

        var picker = new ComboBox {
            AccessibleName = UiLanguage.Text("浮窗字体"),
            DropDownStyle = ComboBoxStyle.DropDownList,
            MaxDropDownItems = 12, DrawMode = DrawMode.OwnerDrawFixed
        };
        picker.ItemHeight = picker.Font.Height + 6;
        picker.DrawItem += (sender, e) => {
            e.DrawBackground();
            if (e.Index < 0) return;
            string name = (string)picker.Items[e.Index];
            using (var face = new Font(e.Index == 0 ? picker.Font.FontFamily.Name : name, picker.Font.Size)) {
                string sample = e.Index == 0 ? name : name + "  Aa 123";
                TextRenderer.DrawText(e.Graphics, sample, face, e.Bounds, e.ForeColor,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            e.DrawFocusRectangle();
        };
        picker.Items.Add(UiLanguage.Text("系统字体"));
        picker.Items.AddRange(names.ToArray());
        if (string.IsNullOrEmpty(selected)) picker.SelectedIndex = 0;
        else picker.SelectedItem = selected;
        return picker;
    }

    static NumericUpDown NumberBox(int minimum, int maximum, int value, int increment = 1)
    {
        return new NumericUpDown {
            Minimum = minimum, Maximum = maximum, Increment = increment,
            Value = OverlayStyle.Clamp(value, minimum, maximum)
        };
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
        return WindowProcessMap.ExecutableName(id);
    }
}
