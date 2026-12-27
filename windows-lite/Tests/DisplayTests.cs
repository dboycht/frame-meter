using System;
using System.Drawing;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Serialization;

static class DisplayTests
{
    static int checks;

    static void Check(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
        checks++;
    }

    static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--exchange") {
            var exchange = PortablePreset.Read(args[1], new Options(), out var name, out _);
            File.WriteAllBytes(args[2], PortablePreset.Encode(exchange, name));
            return;
        }
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        var serializer = new XmlSerializer(typeof(Options));
        var before = (Options)serializer.Deserialize(new StringReader(
            "<Options><FontSize>22</FontSize><X>312</X><Y>87</Y><ProcessName>javaw.exe</ProcessName><CpuLabel>Processor</CpuLabel></Options>"));
        Check(before.X == 312 && before.FontSize == 22 && !before.UseItems, "1.0.2 settings migration");
        var data = new LiveMetrics { Cpu = 85, Fps = 48, Low = 31, Ram = 52, Gpu = 83,
            RamUsed = 8UL << 30, RamTotal = 16UL << 30, Dedicated = 4UL << 30 };
        var originalRows = new DisplayTemplate(before).Render(data);
        Check(originalRows[0].Text == "Processor: 85%" && originalRows[1].Text == "FPS: 48", "Existing metrics display");
        var preset = DisplayPreset.BuiltIn()[1];
        preset.Profile.CopyInto(before);
        Check(before.ProcessName == "javaw.exe" && before.X == 312 && before.Y == 87, "Preset changes only presentation");
        before.Items = new List<DisplayItem> {
            new DisplayItem { Template = "温度字面 {{fps}} · GPU {gpu} · CPU {cpu}", Appearance = ItemAppearance.Bars,
                Color = unchecked((int)0xffddeeff), AlertColor = unchecked((int)0xffdd5522),
                ThresholdRule = ThresholdRule.AtLeast, Threshold = 80 },
            new DisplayItem { Template = "帧数 {fps} · 低帧 {low}", Appearance = ItemAppearance.Trend,
                ThresholdRule = ThresholdRule.AtMost, Threshold = 50 },
            new DisplayItem { Template = "{fps}", Appearance = ItemAppearance.Trend },
            new DisplayItem { Template = "显存 {vram} {other}", Appearance = ItemAppearance.Gauge }
        };
        var template = new DisplayTemplate(before);
        var trends = new Dictionary<string, MetricHistory>();
        var rows = template.Render(data, trends, true);
        Check(template.Uses("low", "gpu") && template.UnknownTokens().Length == 1, "Template dependencies and unknown token");
        Check(rows[0].Text == "▲ 温度字面 {fps} · GPU 83% · CPU 85%" && rows[0].Appearance == ItemAppearance.Bars,
            "Independent style, order and escaping");
        Check(rows[0].ItemColor == before.Items[0].AlertColor && rows[0].Proportion == .83d, "Alarm color and scaled metric");
        Check(rows[1].Alert && rows[1].History == rows[2].History && trends["fps"].Count == 1, "Low threshold and one sample per tick");
        Check(rows[3].Value == "显存 4.00 GiB {other}" && !rows[3].Graphable, "No invented VRAM limit");
        data.Gpu = null;
        rows = template.Render(data, trends);
        Check(!rows[0].Alert && rows[0].ItemColor == before.Items[0].Color && trends["fps"].Count == 1, "Missing readings do not alarm or create preview samples");
        for (var tick = 0; tick < 47; tick++) {
            data.Fps = tick;
            template.Render(data, trends, true);
        }
        Check(trends["fps"].Count == 40 && trends["fps"][0] == 7 && trends["fps"][39] == 46, "Bounded history in time order");
        before.Presets.Add(new DisplayPreset { Name = "Custom", Profile = before.Snapshot() });
        before.Items[0].Template = "edited draft";
        Check(before.Presets[0].Profile.Items[0].Template != before.Items[0].Template, "Preset snapshots do not share state");
        using (var writer = new StringWriter()) {
            serializer.Serialize(writer, before);
            var decoded = (Options)serializer.Deserialize(new StringReader(writer.ToString()));
            Check(decoded.Items[1].Appearance == ItemAppearance.Trend && decoded.Items[1].Threshold == 50 &&
                decoded.Presets[0].Name == "Custom", "Per-item styles and named presets persist");
        }
        CheckPortablePreset();
        CheckItemGrid();
        CheckOverlayFrame();
        CheckAutomaticTemplateAndElevation();
        CheckCaptureLifecycle();
        CheckWindowCapture();
        CheckTargetMetric();
        CheckTargetTitle();
        CheckNumericWidths();
        CheckSettingsRecovery();
        CheckGeneralSettings();
        CheckEmbeddedRuntime();
        Console.WriteLine(checks + " cross-platform Windows Lite display checks passed.");
    }

    static void CheckEmbeddedRuntime()
    {
        string root = Path.Combine(".tmp", "windows-lite-build", Guid.NewGuid().ToString("N"));
        string runtimeDirectory;
        using (var runtime = new EmbeddedRuntime(root)) {
            string configuration = runtime.ConfigurationPath();
            runtimeDirectory = Path.GetDirectoryName(configuration);
            Check(File.ReadAllText(configuration).Contains("PerMonitorV2") && !File.Exists(Path.Combine(runtimeDirectory, "PresentMon.exe")),
                "Embedded DPI configuration is available before starting capture");
            string executable = runtime.PresentMonPath();
            byte[] actual = File.ReadAllBytes(executable);
            using (var embedded = typeof(EmbeddedRuntime).Assembly.GetManifestResourceStream("FrameMeter.Runtime.PresentMon.exe"))
            using (var expected = new MemoryStream()) {
                embedded.CopyTo(expected);
                Check(actual[0] == 'M' && actual[1] == 'Z' && actual.SequenceEqual(expected.ToArray()) && runtime.PresentMonPath() == executable,
                    "The embedded PresentMon is extracted byte for byte and reused by this instance");
            }
            Check(new FileInfo(Path.Combine(runtimeDirectory, "PresentMon-LICENSE.txt")).Length > 0,
                "The extracted PresentMon is accompanied by its license");
        }
        Check(!Directory.Exists(runtimeDirectory), "Closing the runtime removes the extracted files");
        Directory.Delete(root);
    }

    static void CheckTargetMetric()
    {
        var options = new Options { ShowCaptureTarget = true, DisplayText = "FPS: {fps_number}", ProcessName = "old.exe" };
        var sample = new LiveMetrics { CaptureTarget = "javaw.exe", CapturedApplication = "Minecraft", Fps = 90 };
        var rows = new DisplayTemplate(options).Render(sample);
        Check(rows.Last().Text == "Target: javaw.exe" && rows.Count == 2, "Target adds the live executable to an existing template");
        Check(new DisplayTemplate(options).Render(new LiveMetrics()).Last().Text == "Target: —",
            "Target has no name before a source is selected");
        options.DisplayText = "Target: {target} · {game}";
        Check(new DisplayTemplate(options).Render(sample).Single().Text == "Target: javaw.exe · Minecraft",
            "Explicit Target token uses the executable and is not repeated");
        options.UseItems = true;
        options.Items.Add(new DisplayItem { Template = "{target} {fps_number}", ThresholdRule = ThresholdRule.AtLeast, Threshold = 90 });
        Check(new DisplayTemplate(options).Render(sample).Single().Alert, "Target is not used as a numeric threshold");
        string portable = Encoding.UTF8.GetString(PortablePreset.Encode(options, "Target"));
        Check(!portable.Contains("old.exe") && !portable.Contains("javaw.exe") &&
            PortablePreset.Decode(Encoding.UTF8.GetBytes(portable), options, out _, out _).ShowCaptureTarget,
            "Portable presets retain the Target toggle without including local process names");
    }

    static void CheckTargetTitle()
    {
        var options = new Options { DisplayText = "{target} | {targetTitle}", ProcessName = "old.exe" };
        var sample = new LiveMetrics { CaptureTarget = "javaw.exe", CaptureWindowTitle = "Minecraft {fps}" };
        var template = new DisplayTemplate(options);
        Check(template.UnknownTokens().Length == 0 && template.Uses("targetTitle") &&
            template.Render(sample).Single().Text == "javaw.exe | Minecraft {fps}",
            "Window titles work beside executables and are rendered as literal text");
        sample.CaptureWindowTitle = " ";
        Check(template.Render(sample).Single().Text == "javaw.exe | —",
            "A missing window title does not resolve to an executable");
        options.UseItems = true;
        options.Items.Add(new DisplayItem { Template = "{targetTitle}" });
        sample.CaptureWindowTitle = "Updated window title";
        Check(new DisplayTemplate(options).Render(sample).Single().Text == "Updated window title",
            "Independent items display the current window title");
    }

    static void CheckNumericWidths()
    {
        var options = new Options { DisplayText = "FPS: {fps_number} CPU: {CPU} Low: {low:4} {gpu} {gpu:0} {{fps:3}}" };
        var template = new DisplayTemplate(options);
        Check(template.Uses("fps_number") && template.Uses("cpu") && template.Uses("low") && template.Uses("gpu") &&
            template.UnknownTokens().Length == 0, "Digit-width suffixes preserve metric dependencies");
        foreach (double fps in new[] { 7d, 54d, 108d, 1234d }) {
            var row = template.Render(new LiveMetrics { Fps = fps, Cpu = 8, Low = 26, Gpu = 4 }).Single();
            Check(row.Fields.Select(field => field.Digits).SequenceEqual(new[] { 3, 3, 4, 3 }) &&
                row.Fields.Select(field => row.Value.Substring(field.Start, field.Length))
                    .SequenceEqual(new[] { fps.ToString("F0"), "8%", "26 FPS", "4%" }) && row.Text.EndsWith("4% 4% {fps:3}"),
                "Minimum width leaves full readings and literal text intact");
        }
        var automatic = new DisplayTemplate(new Options()).Render(new LiveMetrics()).ToArray();
        Check(automatic.Select(row => row.Fields.Single().Digits).SequenceEqual(new[] { 3, 3, 2 }),
            "Automatic metrics reserve digit width even before samples arrive");
        options.UseItems = true;
        options.Items.Add(new DisplayItem { Template = "{fps_number:4}", ThresholdRule = ThresholdRule.AtLeast, Threshold = 8 });
        var item = new DisplayTemplate(options).Render(new LiveMetrics { Fps = 8 }).Single();
        Check(item.Alert && item.Fields.Single().Digits == 4 && item.Text.EndsWith("8"),
            "Independent item widths preserve thresholds and the unpadded numeric value");
    }

    static void CheckWindowCapture()
    {
        var first = new WindowTarget(new IntPtr(10), 100);
        var second = new WindowTarget(new IntPtr(20), 200);
        var none = default(WindowTarget);
        var focused = new CaptureSelection(CaptureMode.Persistent);
        Check(focused.Probe(first, second, false).Equals(first), "Persistent starts with the foreground window");
        focused.Observe(first, false);
        Check(focused.Current.IsEmpty, "A window without frames is not captured");
        focused.Observe(first, true);
        Check(focused.Probe(second, second, true).IsEmpty && focused.Current.Equals(first),
            "Persistent keeps its window when another window opens or focus changes");
        focused.Observe(none, false);
        Check(focused.Current.Equals(first), "Temporary inactivity does not release the persistent target");
        Check(focused.Probe(none, second, false).Equals(second) && focused.Current.IsEmpty,
            "Closing a persistent target probes the pointer window");
        Check(focused.Probe(first, second, false).Equals(second), "Replacement keeps waiting under the pointer");
        focused.Observe(second, true);
        Check(focused.Current.Equals(second), "Persistent switches after the old window closes");

        var follow = new CaptureSelection(CaptureMode.Pointer);
        follow.Observe(follow.Probe(second, first, false), true);
        follow.Observe(follow.Probe(second, second, true), false);
        Check(follow.Current.Equals(first), "Pointer preserves the target over a window with no usable frames");
        follow.Observe(follow.Probe(first, second, true), true);
        Check(follow.Current.Equals(second), "Pointer switches to a window with usable frames");
        follow.Observe(follow.Probe(first, none, true), false);
        Check(follow.Current.Equals(second), "Pointer over the desktop does not switch the target");

        var processes = new Dictionary<uint, List<uint>> { { 100, new List<uint> { 101, 102 } },
            { 101, new List<uint> { 103 } }, { 103, new List<uint> { 101 } } };
        var firstScope = WindowProcessMap.Descendants(100, processes);
        var secondScope = new HashSet<uint> { 200 };
        Check(firstScope.SetEquals(new uint[] { 100, 101, 102, 103 }), "A browser's renderer descendants are eligible");
        long time = 1000;
        int launches = 0;
        Action<string> emit = null;
        using (var capture = new FrameCapture(() => time, _ => false, (target, output, error) => {
            Check(target == null, "Automatic capture uses an unfiltered single collector");
            launches++;
            emit = output;
            return new TestChild();
        })) {
            capture.StartWindowCapture();
            capture.Watch(firstScope, secondScope);
            emit("Application,ProcessID,SwapChainAddress,msBetweenDisplayChange,Dropped");
            emit("browser.exe,103,0x1,10,0");
            emit("game.exe,200,0x1,20,0");
            emit("background.exe,999,0x1,5,0");
            Check(capture.HasFrames(firstScope) && !capture.HasFrames(new HashSet<uint> { 999 }),
                "Only watched processes with valid frame events qualify");
            Check(capture.Read(false, out _, firstScope) == 100 && capture.Read(false, out _, secondScope) == 50,
                "Read selects only frames from the current window process group");
            capture.Watch(secondScope, null);
            capture.StartWindowCapture();
            Check(launches == 1 && !capture.HasFrames(firstScope), "Switching targets reuses the collector and discards unwatched frames");
            time = 2501;
            Check(!capture.HasFrames(secondScope) && capture.Read(true, out var low, secondScope) == null && low == null,
                "A paused window has no fresh FPS or 1% low");
        }
    }

    static void CheckGeneralSettings()
    {
        Check(!UiLanguage.UsesEnglish("", "zh") && UiLanguage.UsesEnglish("", "en") &&
            !UiLanguage.UsesEnglish("zh", "en") && UiLanguage.UsesEnglish("en", "zh"),
            "UI follows the system unless the user selects a language");
        UiLanguage.Apply("en");
        Check(UiLanguage.Text("设置") == "Settings" && UiLanguage.Format("已识别 {0}，保存后开始采集。", "game.exe") ==
            "Detected game.exe. Save to start capture.", "English catalog is embedded and formats dynamic messages");
        UiLanguage.Apply("zh");
        Check(UiLanguage.Text("设置") == "设置", "Chinese remains available after switching");
        const string executable = @"C:\Tools\Frame Meter Lite\FrameMeterLite.exe";
        string command = LoginStartup.Command(executable);
        Check(command == "\"" + executable + "\" --login-start" && LoginStartup.Matches(command, executable)
            && !LoginStartup.Matches(command, @"C:\Other\FrameMeterLite.exe"), "Login command quotes the portable path and identifies the matching build");
    }

    static void CheckAutomaticTemplateAndElevation()
    {
        var defaults = new Options();
        string expected = string.Join(Environment.NewLine, new[] { "CPU: {cpu:3}", "FPS: {fps_number:3}", "内存: {ram:2}" });
        Check(DisplayTemplate.AutomaticText(defaults) == expected && defaults.DisplayText == "",
            "Opening the editor shows the automatic template without saving it as custom");
        defaults.LowFps = defaults.RamCapacity = defaults.Gpu = defaults.DedicatedGpuMemory = true;
        defaults.CpuLabel = "CPU {all}";
        var live = new LiveMetrics { Cpu = 52, Ram = 60, Fps = 90, Low = 30, Gpu = 12, Dedicated = 2UL << 30 };
        var automatic = new DisplayTemplate(defaults).Render(live);
        defaults.DisplayText = DisplayTemplate.AutomaticText(defaults);
        var expanded = new DisplayTemplate(defaults).Render(live);
        Check(automatic.Select(row => row.Text).SequenceEqual(expanded.Select(row => row.Text)),
            "Generated template reproduces automatic labels, units, order and missing values");
        defaults.FpsPercent = true;
        defaults.Cpu = false;
        Check(DisplayTemplate.AutomaticText(defaults).StartsWith("FPS: {fps_percent:3}"),
            "Automatic template follows indicator and FPS format changes");
        Check(DisplayTemplate.Placeholders.All(item => item.ToString().Length > item.Token.Length),
            "Every placeholder has a description distinct from the inserted token");
        Check(StartupElevation.ShouldOffer(false, false) && !StartupElevation.ShouldOffer(true, false) &&
            !StartupElevation.ShouldOffer(false, true), "Offer elevation only on an ordinary non-administrator start");
        var command = StartupElevation.RestartCommand(Path.Combine(Path.GetTempPath(), "Frame Meter Lite.exe"));
        Check(command.UseShellExecute && command.Verb == "runas" &&
            command.Arguments == StartupElevation.RestartArgument &&
            command.FileName.EndsWith("Frame Meter Lite.exe"), "Elevation uses the Windows prompt and the current executable");
    }

    static void CheckItemGrid()
    {
        float[] heights = { 20, 60, 25, 30, 28 };
        var legacy = new ItemGrid(200, 10, 1, 0, heights);
        Check(legacy.Cells[2].Top == 100 && legacy.Cells[2].Width == 200, "Legacy independent items remain stacked");
        var grid = new ItemGrid(200, 10, 3, 0, heights);
        Check(grid.Cells[0].Top == grid.Cells[2].Top && grid.Cells[2].Right == 200 &&
            grid.Cells[3].Top == 70 && grid.Height == 100, "Mixed grid sizes rows by the tallest item");
        var editing = new ItemGrid(200, 10, 3, 20, heights);
        Check(editing.Cells[3].Top == 100 && editing.Cells[3].Left == grid.Cells[3].Left,
            "Drag header spans the grid without moving items to different columns");
        var narrow = new ItemGrid(156, 24, 4, 0, heights);
        Check(narrow.Cells[3].Right == 156 && narrow.Cells[4].Left == 0 && narrow.Cells.All(cell => cell.Width > 0),
            "Four columns fit a narrow panel and wrap the fifth item");
    }

    static void CheckOverlayFrame()
    {
        var screen = new Rectangle(-1600, -120, 1600, 1000);
        var upper = new Rectangle(-1450, 20, 450, 120);
        var lower = new Rectangle(-1450, 620, 450, 120);
        var below = new OverlayFrame(upper, screen, 1.5f);
        var above = new OverlayFrame(lower, screen, 1.5f);
        var upperContent = below.Content;
        upperContent.Offset(below.Window.Location);
        var lowerContent = above.Content;
        lowerContent.Offset(above.Window.Location);
        Check(upperContent == upper && lowerContent == lower && below.Handle.Top > below.Content.Bottom &&
            above.Handle.Bottom < above.Content.Top, "The handle flips without changing content position on a secondary monitor");
        Check(below.EdgeAt(below.Content.Location) == (ResizeEdge.Top | ResizeEdge.Left) &&
            below.EdgeAt(new Point(below.Content.Right, below.Content.Bottom)) == (ResizeEdge.Right | ResizeEdge.Bottom) &&
            below.EdgeAt(below.Handle.Location) == ResizeEdge.None, "Edges and corners resize while the detached handle moves the overlay");
        Point moved = OverlayFrame.Resize(upper, new Point(-150, -60), ResizeEdge.Left | ResizeEdge.Top, 90, 1.5f,
            out var width, out var height);
        Check(width == 400 && height == 120 && moved.X + 600 == upper.Right && moved.Y + 180 == upper.Bottom,
            "Dragging the top-left corner at 150% keeps the opposite corner fixed");
        moved = OverlayFrame.Resize(upper, new Point(0, 100), ResizeEdge.Top, 90, 1.5f, out width, out height);
        Check(!width.HasValue && height.HasValue && moved.X == upper.Left && moved.Y + 90 == upper.Bottom,
            "Dragging the top edge preserves width and stops at content height");
        moved = OverlayFrame.Resize(upper, new Point(4000, 30), ResizeEdge.Right | ResizeEdge.Bottom, 90, 1.5f,
            out width, out height);
        Check(width == 1920 && height == 100 && moved == upper.Location, "Bottom-right resizing preserves the content origin and width limit");
    }

    static void CheckSettingsRecovery()
    {
        string directory = Path.Combine(".tmp", "windows-lite-build", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "settings.xml");
        var store = new SettingsStore(path);
        try {
            var initial = store.Load(out var warning);
            Check(initial.Cpu && warning == null && !Directory.Exists(directory), "Missing settings use defaults without writing");
            Check(initial.CaptureMode == CaptureMode.Pointer, "First-run capture follows the pointer");
            Check(initial.DisplayText == "Target: {target}\r\nCPU: {cpu:3} GPU: {gpu:3}\r\nFPS: {fps_number:3} 1% Low: {low:2}\r\nRAM: {ram:2} DRAM: {vram:2}",
                "First-run settings show the four-line template with explicit digit widths");
            string formerDefault = "Target: {target}\nCPU: {cpu} GPU: {gpu}\nFPS: {fps_number} 1% Low: {low}\nRAM: {ram} DRAM: {vram}";
            Check(DisplayTemplate.EditorText(formerDefault) == initial.DisplayText &&
                DisplayTemplate.EditorText(formerDefault.Replace("{gpu}", "{gpu:2}")).Contains("CPU: {cpu} GPU: {gpu:2}"),
                "The editor shows widths on the old factory template and preserves a customized template");
            var readings = new LiveMetrics {
                CaptureTarget = "javaw.exe", CaptureWindowTitle = "Minecraft",
                Cpu = 10, Gpu = 20, Fps = 90, Low = 30, Ram = 52, Dedicated = 4UL << 30
            };
            Check(new DisplayTemplate(initial).Render(readings).Select(row => row.Text).SequenceEqual(new[] {
                "Target: javaw.exe", "CPU: 10% GPU: 20%", "FPS: 90 1% Low: 30 FPS", "RAM: 52% DRAM: 4.00 GiB"
            }), "Default template renders the executable on its own first row");
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, "<Options><CpuLabel>Legacy</CpuLabel></Options>");
            var legacy = store.Load(out warning);
            Check(warning == null && legacy.DisplayText == "" && legacy.CpuLabel == "Legacy" && legacy.CaptureMode == CaptureMode.Manual,
                "Existing options with an automatic template retain the previous behavior");
            File.WriteAllText(path, "<Options><DisplayText>CPU: {cpu}\nFPS: {fps_number}\nRAM: {ram}</DisplayText></Options>");
            var reopened = store.Load(out warning);
            string editorText = DisplayTemplate.EditorText(reopened.DisplayText);
            Check(reopened.DisplayText == "CPU: {cpu}\nFPS: {fps_number}\nRAM: {ram}" &&
                editorText == "CPU: {cpu}\r\nFPS: {fps_number}\r\nRAM: {ram}",
                "Reopened XML with LF displays explicit Windows line breaks");
            reopened.DisplayText = editorText;
            Check(new DisplayTemplate(reopened).Render(new LiveMetrics()).Count == 3 &&
                DisplayTemplate.EditorText("one\r\ntwo\rthree\nfour\n") == "one\r\ntwo\r\nthree\r\nfour\r\n",
                "Formatting for the editor leaves rendered rows and trailing line breaks intact");
            var settings = new Options { FontSize = 24, X = 40, UseItems = true, ItemColumns = 4 };
            var fallback = new DisplayTemplate(settings).Render(new LiveMetrics { Cpu = 45 });
            Check(fallback.Any(row => row.Text == "CPU: 45%") && !settings.Snapshot().UseItems,
                "An empty independent layout falls back to the standard rows");
            settings.Items.Add(new DisplayItem { Template = "{cpu}", Appearance = ItemAppearance.Bars });
            store.Save(settings);
            settings.FontSize = 30;
            settings.Language = "en";
            settings.CaptureMode = CaptureMode.Pointer;
            settings.FixedPanelWidth = true;
            settings.PanelWidth = 800;
            settings.PanelHeight = 200;
            store.Save(settings);
            Options restored = store.Load(out warning);
            Check(warning == null && restored.FontSize == 30 && restored.X == 40 && restored.ItemColumns == 4 && restored.Language == "en" &&
                restored.CaptureMode == CaptureMode.Pointer && restored.FixedPanelWidth && restored.PanelWidth == 800 && restored.PanelHeight == 200 &&
                restored.Items[0].Appearance == ItemAppearance.Bars, "Atomic replacement retains valid settings and display items");
            byte[] good = File.ReadAllBytes(path);
            try {
                SettingsStore.WriteAtomically(path, stream => {
                    stream.WriteByte(42);
                    throw new IOException("synthetic write failure");
                });
                Check(false, "Interrupted write must fail");
            } catch (IOException) {
                Check(File.ReadAllBytes(path).SequenceEqual(good) && !Directory.EnumerateFiles(directory, "*.tmp").Any(),
                    "Interrupted writes preserve previous bytes and remove temporary files");
            }
            foreach (string content in new[] {
                "<Options><FontSize>42",
                "<Options><DisplayMode>FutureLayout</DisplayMode></Options>",
                "<Options/> trailing",
                "<!DOCTYPE Options [<!ENTITY extra 'value'>]><Options><CpuLabel>&extra;</CpuLabel></Options>"
            }) {
                byte[] original = Encoding.UTF8.GetBytes(content);
                File.WriteAllBytes(path, original);
                Check(store.Load(out warning).FontSize == 18 && warning != null, "Malformed XML produces a visible warning and defaults");
                try {
                    store.Save(settings);
                    Check(false, "Saving must reject unreadable settings");
                } catch (InvalidDataException) {
                    Check(File.ReadAllBytes(path).SequenceEqual(original), "Unreadable settings are preserved byte-for-byte");
                }
            }
        } finally {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    sealed class TestChild : ICaptureChild
    {
        internal Action<string> Output;
        internal Action<string> Error;
        internal int Stops;
        internal bool CanStop = true;
        internal bool Exited;
        public bool HasExited { get { return Exited; } }
        public bool Stop() { Stops++; return CanStop; }

        internal void Feed(int count)
        {
            Output("\uFEFFApplication,ProcessID,SwapChainAddress,msBetweenDisplayChange,Dropped");
            for (int frame = 0; frame < count; frame++) Output("game.exe,42,0xA,10,0");
        }
    }

    static void CheckCaptureLifecycle()
    {
        long clock = 0;
        bool running = false, failLaunch = false;
        int launches = 0;
        var children = new List<TestChild>();
        using (var capture = new FrameCapture(() => clock, _ => running, (target, output, error) => {
            launches++;
            if (failLaunch) throw new IOException("Missing PresentMon");
            var child = new TestChild { Output = output, Error = error };
            children.Add(child);
            return child;
        })) {
            capture.Start("bad/path.exe");
            Check(launches == 0 && !FrameCapture.ValidTarget("bad\".exe"), "Reject command delimiters in target names");
            capture.Start("game.exe");
            Check(launches == 0 && capture.Status.Contains("目标进程"), "Wait for the target before launching");
            running = true; clock = 1000; capture.Tick();
            var first = children[0];
            capture.Start("GAME.EXE");
            Check(launches == 1 && first.Stops == 0, "Re-selecting same target does not restart capture");
            first.Feed(110);
            capture.Tick();
            Check(capture.Read(true, out var low) == 100 && low == 100, "Read FPS and 1% low from current child");
            clock = 5000; capture.Tick();
            Check(capture.Read(true, out low) == null && low == null && first.Stops == 0, "Idle expires FPS without forcing a restart");
            first.Feed(1);
            Check(capture.Read(true, out low) == 100 && low == null, "Resumed capture starts a fresh 1% low window");
            first.Output("game.exe,42,0xA,1000,0");
            first.Feed(12000);
            Check(capture.Read(true, out low) == 100 && low == 100, "Frame buffer bounds apply even without periodic reads");
            first.Exited = true; capture.Tick();
            Check(first.Stops == 1 && capture.Read() == null && capture.Status.Contains("已退出"), "Unexpected child exit detaches all frames and cleans its own child");
            first.Feed(100);
            clock = 5999; capture.Tick();
            Check(launches == 1, "Unexpected exit honors retry deadline");
            clock = 6000; failLaunch = true; capture.Tick();
            Check(launches == 2 && capture.Status.Contains("启动失败"), "Startup error is visible");
            clock = 6999; capture.Tick();
            Check(launches == 2, "Consecutive startup failures back off");
            failLaunch = false; clock = 8000; capture.Tick();
            var second = children[1];
            first.Feed(100);
            Check(launches == 3 && capture.Read() == null, "Callbacks from retired child are ignored");
            second.CanStop = false;
            capture.Start("other.exe");
            Check(launches == 3 && second.Stops > 0, "No replacement starts until predecessor is stopped");
            second.CanStop = true;
            clock = 10000; capture.Tick();
            clock = 11000; capture.Tick();
            var third = children[2];
            third.Feed(1);
            running = false; clock = 12000; capture.Tick();
            Check(capture.Read() == null && third.Stops == 1 && capture.Status.Contains("目标进程"), "Exiting target stops owned capture and clears samples");
            running = true; clock = 13000; capture.Tick();
            var fourth = children[3];
            fourth.Output(null);
            capture.Tick();
            Check(fourth.Stops == 1 && capture.Read() == null, "Unexpected stdout closure retires the capture");
            clock = 16000; capture.Tick();
            var finalChild = children[4];
            int beforeExit = launches;
            capture.Dispose();
            clock = 20000; capture.Tick();
            Check(finalChild.Stops == 1 && launches == beforeExit && capture.Read() == null, "Exit stops capture and disables retries");
        }
        using (var mutex = new Mutex()) {
            Check(CaptureInstance.TryAcquire(mutex, 0), "First instance owns acquisition lock");
            bool acquired = true;
            var duplicate = new Thread(() => {
                acquired = CaptureInstance.TryAcquire(mutex, 0);
                if (acquired) mutex.ReleaseMutex();
            });
            duplicate.Start(); duplicate.Join();
            Check(!acquired, "A different instance cannot take an owned lock");
            mutex.ReleaseMutex();
            duplicate = new Thread(() => { acquired = CaptureInstance.TryAcquire(mutex, 0); });
            duplicate.Start(); duplicate.Join();
            Check(acquired && CaptureInstance.TryAcquire(mutex, 0), "A later instance recovers an abandoned lock");
            mutex.ReleaseMutex();
        }
    }

    static void CheckPortablePreset()
    {
        var saved = new Options { ProcessName = "local-only.exe", X = 110, RefreshInterval = 850, TextOutline = false };
        var staged = PortablePreset.Read("test/fixtures/frame-meter-display.json", saved, out var name, out var unavailable);
        Check(name == "Shared metrics" && unavailable.SequenceEqual(new[] { "down" }), "Read shared format and retain unavailable metrics");
        Check(staged.TextOutline == saved.TextOutline && staged.Items.Count == 4 && !saved.UseItems, "Import stages a separate draft");
        Check(staged.ItemColumns == 3 && staged.Snapshot().ItemColumns == 3 && saved.ItemColumns == null,
            "Imported item columns stay in the staged preset");
        Check(DisplayTemplate.EditorText(staged.DisplayText) == "CPU {cpu}\r\nRAM {ram}",
            "Imported JSON line endings are displayed as separate lines in the editor");
        var preview = new Options { ProcessName = saved.ProcessName, X = saved.X, RefreshInterval = saved.RefreshInterval };
        staged.CopyInto(preview);
        var rows = new DisplayTemplate(preview).Render(new LiveMetrics { Cpu = 85, Fps = 120 });
        Check(rows[0].Alert && rows[0].Proportion == .85 && rows[0].ItemColor == unchecked((int)0xfffe7562), "Shared threshold, fraction and alert color");
        Check(!rows[2].Alert && rows[2].Value.StartsWith("Network —"), "Unavailable rate cannot alarm on the following FPS value");
        Check(preview.ProcessName == saved.ProcessName && preview.X == saved.X && preview.RefreshInterval == saved.RefreshInterval, "Keep local machine settings");
        preview.PanelWidth = 1920;
        string json = Encoding.UTF8.GetString(PortablePreset.Encode(preview, name));
        Check(PortablePreset.Decode(Encoding.UTF8.GetBytes(json), saved, out _, out _).PanelWidth == 1920,
            "Wide overlays retain the full configured width through a portable preset round trip");
        var legacyJson = json.Replace("\"itemColumns\": 3,", "");
        Check(PortablePreset.Decode(Encoding.UTF8.GetBytes(legacyJson), saved, out _, out _).ItemColumns == null,
            "Existing portable profiles retain default column behavior");
        Check(!json.Contains("local-only.exe") && !json.Contains("processName"), "Export excludes local capture data");
        foreach (string invalid in new[] {
            json.Replace("\"version\": 1", "\"version\": 9"),
            json.Replace("\"version\": 1", "\"version\": 1, \"version\": 1"),
            json.Replace("\"version\": 1", "\"version\": 1, \"processName\": \"private\""),
            json.Replace("#FE7562", "#XYZ123"),
            json.Replace("\"itemColumns\": 3", "\"itemColumns\": 5"),
            json.Replace("\"width\": 1920", "\"width\": 1921"),
            json.Replace("\"threshold\": 80", "\"threshold\": -80"),
            new string(' ', 32769)
        }) {
            try {
                PortablePreset.Decode(Encoding.UTF8.GetBytes(invalid), saved, out _, out _);
                Check(false, "An invalid preset was accepted");
            } catch (InvalidDataException) { checks++; }
        }
    }
}
