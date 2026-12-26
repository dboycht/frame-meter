using System;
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
        Console.WriteLine(checks + " cross-platform Windows Lite display checks passed.");
    }

    static void CheckPortablePreset()
    {
        var saved = new Options { ProcessName = "local-only.exe", X = 110, RefreshInterval = 850, TextOutline = false };
        var staged = PortablePreset.Read("test/fixtures/frame-meter-display.json", saved, out var name, out var unavailable);
        Check(name == "Shared metrics" && unavailable.SequenceEqual(new[] { "down" }), "Read shared format and retain unavailable metrics");
        Check(staged.TextOutline == saved.TextOutline && staged.Items.Count == 4 && !saved.UseItems, "Import stages a separate draft");
        var preview = new Options { ProcessName = saved.ProcessName, X = saved.X, RefreshInterval = saved.RefreshInterval };
        staged.CopyInto(preview);
        var rows = new DisplayTemplate(preview).Render(new LiveMetrics { Cpu = 85, Fps = 120 });
        Check(rows[0].Alert && rows[0].Proportion == .85 && rows[0].ItemColor == unchecked((int)0xfffe7562), "Shared threshold, fraction and alert color");
        Check(!rows[2].Alert && rows[2].Value.StartsWith("Network —"), "Unavailable rate cannot alarm on the following FPS value");
        Check(preview.ProcessName == saved.ProcessName && preview.X == saved.X && preview.RefreshInterval == saved.RefreshInterval, "Keep local machine settings");
        string json = Encoding.UTF8.GetString(PortablePreset.Encode(preview, name));
        Check(!json.Contains("local-only.exe") && !json.Contains("processName"), "Export excludes local capture data");
        foreach (string invalid in new[] {
            json.Replace("\"version\": 1", "\"version\": 9"),
            json.Replace("\"version\": 1", "\"version\": 1, \"version\": 1"),
            json.Replace("\"version\": 1", "\"version\": 1, \"processName\": \"private\""),
            json.Replace("#FE7562", "#XYZ123"),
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
