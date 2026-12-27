using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

public enum OverlayMode { Text, Bars, Dashboard }
public enum OverlayTextAlignment { Left, Center, Right }

internal sealed class OverlayRow
{
    internal string Label, Value;
    internal double? Proportion;
    internal bool Graphable;
    internal bool Numeric;
    internal double? Raw;
    internal ItemAppearance? Appearance;
    internal int? ItemColor;
    internal bool Alert;
    internal MetricHistory History;

    internal string Text { get { return (Alert ? "▲ " : "") + (Label.Length == 0 ? Value : Label + ": " + Value); } }
    internal string Fingerprint { get { return Text + "\t" + Proportion + "\t" + Alert + "\t" + History?.Revision; } }
}

internal sealed class LiveMetrics
{
    internal string CapturedApplication;
    internal string CaptureTarget;
    internal string CaptureWindowTitle;
    internal double? Cpu, Fps, Low, Ram, Gpu;
    internal ulong? RamUsed, RamTotal, Dedicated, Shared;
}

internal sealed class DisplayTemplate
{
    internal const int MaxTemplateLength = 1200;
    internal const int MaxRows = 12;
    static readonly Regex Tokens = new Regex(@"\{\{|\}\}|\{([a-zA-Z][a-zA-Z0-9_]*)\}", RegexOptions.Compiled);
    internal sealed class Placeholder
    {
        internal readonly string Key;
        readonly string description;
        internal string Token { get { return "{" + Key + "}"; } }
        internal Placeholder(string key, string description) { Key = key; this.description = description; }
        public override string ToString() { return Token + "  " + description; }
    }
    internal static readonly Placeholder[] Placeholders = {
        new Placeholder("fps", UiLanguage.Text("实时帧率（带 FPS 单位）")),
        new Placeholder("fps_number", UiLanguage.Text("实时帧率（仅数字）")),
        new Placeholder("fps_percent", UiLanguage.Text("实时帧率占目标帧率的比例")),
        new Placeholder("fps_target", UiLanguage.Text("设定的目标帧率")),
        new Placeholder("low", UiLanguage.Text("最慢 1% 帧换算的帧率")),
        new Placeholder("cpu", UiLanguage.Text("系统 CPU 使用率")),
        new Placeholder("gpu", UiLanguage.Text("GPU 使用率")),
        new Placeholder("ram", UiLanguage.Text("系统内存使用率")),
        new Placeholder("ram_used", UiLanguage.Text("已用系统内存")),
        new Placeholder("ram_total", UiLanguage.Text("物理内存总量")),
        new Placeholder("ram_capacity", UiLanguage.Text("已用系统内存 / 总量")),
        new Placeholder("vram", UiLanguage.Text("已用专用显存")),
        new Placeholder("shared_vram", UiLanguage.Text("已用共享显存")),
        new Placeholder("game", UiLanguage.Text("当前采集目标（窗口名或进程名）")),
        new Placeholder("target", UiLanguage.Text("当前捕获的程序名")),
        new Placeholder("targetTitle", UiLanguage.Text("当前捕获的窗口标题"))
    };
    static readonly string[] MacMetrics = { "battery", "disk", "down", "up" };
    internal const string DefaultText = "Target: {target}\r\nCPU: {cpu} GPU: {gpu}\r\nFPS: {fps_number} 1% Low: {low}\r\nRAM: {ram} DRAM: {vram}";

    readonly Options options;
    readonly string[] lines;
    readonly List<DisplayItem> items;
    readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    internal DisplayTemplate(Options options)
    {
        this.options = options;
        items = options.HasIndependentItems ? DisplayProfile.CopyItems(options.Items) : null;
        string input = options.DisplayText ?? "";
        if (input.Length > MaxTemplateLength) input = input.Substring(0, MaxTemplateLength);
        lines = NormalizeLineEndings(input).Split('\n').Take(MaxRows).ToArray();
        foreach (string line in items == null ? (IEnumerable<string>)lines : items.Select(item => item.Template)) {
            foreach (Match token in Tokens.Matches(line)) {
                if (token.Groups[1].Success) used.Add(token.Groups[1].Value);
            }
        }
    }

    internal bool Uses(params string[] keys) { return keys.Any(used.Contains); }

    internal string[] UnknownTokens() {
        return used.Except(Placeholders.Select(item => item.Key), StringComparer.OrdinalIgnoreCase).OrderBy(key => key).ToArray();
    }

    internal bool TooManyLines {
        get { return items == null && NormalizeLineEndings(options.DisplayText)
                .Count(character => character == '\n') >= MaxRows; }
    }

    internal static string NormalizeLineEndings(string text)
    {
        return (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
    }

    internal static string EditorText(string text)
    {
        // WinForms EDIT needs CRLF even when XML or a portable preset supplies LF.
        return NormalizeLineEndings(text).Replace("\n", "\r\n");
    }

    internal IList<OverlayRow> Render(LiveMetrics data, IDictionary<string, MetricHistory> history = null,
        bool sampleHistory = false)
    {
        var result = new List<OverlayRow>();
        double target = Math.Max(1, options.Target);
        var values = new Dictionary<string, OverlayRow>(StringComparer.OrdinalIgnoreCase) {
            { "cpu", Numeric(options.CpuLabel, data.Cpu, "%", 100) },
            { "fps", Numeric(options.FpsLabel, data.Fps, " FPS", target) },
            { "fps_number", Numeric(options.FpsLabel, data.Fps, "", target) },
            { "fps_percent", Numeric(options.FpsLabel, data.Fps * 100 / target, "%", 100) },
            { "fps_target", new OverlayRow { Label = UiLanguage.Text("目标帧率"), Value = Number(target, " FPS"), Numeric = true, Raw = target } },
            { "low", Numeric("1% Low", data.Low, " FPS", target) },
            { "ram", Numeric(options.RamLabel, data.Ram, "%", 100) },
            { "ram_used", Capacity(UiLanguage.Text("内存已用"), data.RamUsed, data.RamTotal) },
            { "ram_total", Capacity(UiLanguage.Text("内存总量"), data.RamTotal) },
            { "ram_capacity", Capacity(UiLanguage.Text("内存容量"), data.RamUsed, data.RamTotal, data.RamUsed.HasValue && data.RamTotal.HasValue
                ? Memory(data.RamUsed) + " / " + Memory(data.RamTotal) : "—") },
            { "gpu", Numeric("GPU", data.Gpu, "%", 100) },
            { "vram", Capacity(UiLanguage.Text("显存"), data.Dedicated) },
            { "shared_vram", Capacity(UiLanguage.Text("共享显存"), data.Shared) },
            { "target", Plain("Target", string.IsNullOrEmpty(data.CaptureTarget) ? "—" : data.CaptureTarget) },
            { "targetTitle", Plain(UiLanguage.Text("当前捕获的窗口标题"), string.IsNullOrWhiteSpace(data.CaptureWindowTitle)
                ? "—" : data.CaptureWindowTitle) },
            { "game", Plain(UiLanguage.Text("游戏"), string.IsNullOrEmpty(data.CapturedApplication ?? options.ProcessName)
                ? "—" : data.CapturedApplication ?? options.ProcessName) }
        };
        foreach (string key in MacMetrics) values.Add(key, new OverlayRow { Label = key, Value = "—", Numeric = true });
        if (items != null) {
            var sampledKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DisplayItem item in items) {
                OverlayRow keyMetric = null;
                string key = null;
                string value = Tokens.Replace(item.Template, match => {
                    if (!match.Groups[1].Success) return match.Value.Substring(0, 1);
                    OverlayRow reading;
                    string token = match.Groups[1].Value;
                    if (!values.TryGetValue(token, out reading)) return match.Value;
                    if (keyMetric == null && reading.Numeric) { keyMetric = reading; key = token; }
                    return reading.Value;
                });
                MetricHistory series = null;
                if (history != null && key != null && item.Appearance == ItemAppearance.Trend) {
                    if (!history.TryGetValue(key, out series)) history[key] = series = new MetricHistory();
                    if (sampleHistory && sampledKeys.Add(key)) series.Add(keyMetric.Raw);
                }
                bool alert = item.IsAlert(keyMetric?.Raw);
                result.Add(new OverlayRow { Label = "", Value = value, Appearance = item.Appearance,
                    Graphable = keyMetric?.Graphable ?? false, Proportion = keyMetric?.Proportion,
                    ItemColor = alert ? item.AlertColor ?? Color.FromArgb(255, 117, 98).ToArgb() : item.Color,
                    Alert = alert, History = series });
            }
            AddTarget(result, values["target"]);
            return result;
        }
        if (!string.IsNullOrWhiteSpace(options.DisplayText)) {
            foreach (string line in lines) {
                OverlayRow meter = null;
                string value = Tokens.Replace(line, match => {
                    if (!match.Groups[1].Success) return match.Value.Substring(0, 1);
                    OverlayRow reading;
                    if (!values.TryGetValue(match.Groups[1].Value, out reading)) return match.Value;
                    if (meter == null && reading.Graphable) meter = reading;
                    return reading.Value;
                });
                result.Add(new OverlayRow { Label = "", Value = value,
                    Graphable = meter != null, Proportion = meter == null ? null : meter.Proportion });
            }
            AddTarget(result, values["target"]);
            return result;
        }

        foreach (var item in AutomaticItems(options)) result.Add(values[item.Key]);
        foreach (string key in options.ForeignMetrics ?? new string[0])
            result.Add(Plain(key, "—"));
        return result;
    }

    static KeyValuePair<string, string> Item(string key, string label)
    {
        return new KeyValuePair<string, string>(key, label ?? "");
    }

    void AddTarget(List<OverlayRow> rows, OverlayRow row)
    {
        if (options.ShowCaptureTarget && !Uses("target")) rows.Add(row);
    }

    static IEnumerable<KeyValuePair<string, string>> AutomaticItems(DisplayProfile options)
    {
        if (options.Cpu) yield return Item("cpu", options.CpuLabel);
        if (options.Fps) yield return Item(options.FpsPercent ? "fps_percent" : "fps_number", options.FpsLabel);
        if (options.LowFps) yield return Item("low", "1% Low");
        if (options.Ram) yield return Item("ram", options.RamLabel);
        if (options.RamCapacity) yield return Item("ram_capacity", UiLanguage.Text("内存容量"));
        if (options.Gpu) yield return Item("gpu", "GPU");
        if (options.DedicatedGpuMemory) yield return Item("vram", UiLanguage.Text("显存"));
        if (options.SharedGpuMemory) yield return Item("shared_vram", UiLanguage.Text("共享显存"));
        if (options.ShowCaptureTarget) yield return Item("target", "Target");
    }

    internal static string AutomaticText(DisplayProfile options)
    {
        var lines = AutomaticItems(options).Select(item => {
            string label = item.Value.Replace("{", "{{").Replace("}", "}}");
            return (label.Length == 0 ? "" : label + ": ") + "{" + item.Key + "}";
        });
        return string.Join(Environment.NewLine, lines.Concat((options.ForeignMetrics ?? new string[0])
            .Select(key => key + ": —")).Take(MaxRows));
    }

    OverlayRow Numeric(string label, double? value, string unit, double maximum)
    {
        return new OverlayRow {
            Label = label ?? "", Value = Number(value, unit), Graphable = true, Numeric = true, Raw = value,
            Proportion = value.HasValue ? (double?)Math.Min(1, Math.Max(0, value.Value / maximum)) : null
        };
    }

    static OverlayRow Plain(string label, string value) { return new OverlayRow { Label = label, Value = value }; }

    OverlayRow Capacity(string label, ulong? bytes, ulong? total = null, string text = null)
    {
        bool ranged = items != null && total > 0;
        return new OverlayRow {
            Label = label, Value = text ?? Memory(bytes), Numeric = true, Raw = bytes / 1073741824d,
            Graphable = ranged, Proportion = ranged && bytes.HasValue ? (double?)Math.Min(1, (double)bytes.Value / total.Value) : null
        };
    }

    string Number(double? value, string unit)
    {
        int digits = Math.Min(2, Math.Max(0, options.Decimals));
        return value.HasValue ? value.Value.ToString("F" + digits, CultureInfo.CurrentCulture) + unit : "—";
    }

    static string Memory(ulong? bytes)
    {
        return bytes.HasValue ? (bytes.Value / 1073741824d).ToString("0.00") + " GiB" : "—";
    }
}
