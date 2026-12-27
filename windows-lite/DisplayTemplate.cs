using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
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
    internal List<NumericField> Fields;

    internal string Text { get { return (Alert ? "▲ " : "") + (Label.Length == 0 ? Value : Label + ": " + Value); } }
    internal string Fingerprint { get { return Text + "\t" + Proportion + "\t" + Alert + "\t" + History?.Revision; } }
}

internal struct NumericField
{
    internal readonly int Start, Length, Digits;
    internal NumericField(int start, int length, int digits) { Start = start; Length = length; Digits = digits; }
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
    static readonly Regex Tokens = new Regex(@"\{\{|\}\}|\{([a-zA-Z][a-zA-Z0-9_]*)(?::([0-8]))?\}", RegexOptions.Compiled);
    internal const string WidthHint = "数字占位符可用 {fps_number:3} 设置整数位宽，支持 0–8，0 为自然宽度。";
    static int DefaultDigits(string key)
    {
        return key.StartsWith("fps", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("cpu", StringComparison.OrdinalIgnoreCase) || key.Equals("gpu", StringComparison.OrdinalIgnoreCase) ? 3 : 2;
    }

    static string TokenWithWidth(string key)
    {
        switch (key) {
        case "game":
        case "target":
        case "targetTitle":
            return "{" + key + "}";
        default:
            return "{" + key + ":" + DefaultDigits(key) + "}";
        }
    }
    internal sealed class Placeholder
    {
        internal readonly string Key;
        readonly string description;
        internal string Token { get { return TokenWithWidth(Key); } }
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
    const string LegacyDefaultText = "Target: {target}\r\nCPU: {cpu} GPU: {gpu}\r\nFPS: {fps_number} 1% Low: {low}\r\nRAM: {ram} DRAM: {vram}";
    internal static readonly string DefaultText = Tokens.Replace(LegacyDefaultText, token => TokenWithWidth(token.Groups[1].Value));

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
        string windowsText = NormalizeLineEndings(text).Replace("\n", "\r\n");
        return windowsText == LegacyDefaultText ? DefaultText : windowsText;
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
                OverlayRow row = Expand(item.Template, values, (token, reading) => {
                    if (keyMetric == null && reading.Numeric) { keyMetric = reading; key = token; }
                });
                MetricHistory series = null;
                if (history != null && key != null && item.Appearance == ItemAppearance.Trend) {
                    if (!history.TryGetValue(key, out series)) history[key] = series = new MetricHistory();
                    if (sampleHistory && sampledKeys.Add(key)) series.Add(keyMetric.Raw);
                }
                row.Alert = item.IsAlert(keyMetric?.Raw);
                row.Appearance = item.Appearance;
                row.Graphable = keyMetric?.Graphable ?? false;
                row.Proportion = keyMetric?.Proportion;
                row.ItemColor = row.Alert ? item.AlertColor ?? Color.FromArgb(255, 117, 98).ToArgb() : item.Color;
                row.History = series;
                result.Add(row);
            }
            AddTarget(result, values["target"]);
            return result;
        }
        if (!string.IsNullOrWhiteSpace(options.DisplayText)) {
            foreach (string line in lines) {
                OverlayRow meter = null;
                OverlayRow row = Expand(line, values, (_, reading) => {
                    if (meter == null && reading.Graphable) meter = reading;
                });
                row.Graphable = meter != null;
                row.Proportion = meter?.Proportion;
                result.Add(row);
            }
            AddTarget(result, values["target"]);
            return result;
        }

        foreach (var item in AutomaticItems(options)) {
            OverlayRow row = values[item.Key];
            if (row.Numeric) row.Fields = new List<NumericField> { new NumericField(0, row.Value.Length, DefaultDigits(item.Key)) };
            result.Add(row);
        }
        foreach (string key in options.ForeignMetrics ?? new string[0])
            result.Add(Plain(key, "—"));
        return result;
    }

    static OverlayRow Expand(string template, Dictionary<string, OverlayRow> values, Action<string, OverlayRow> observe)
    {
        var row = new OverlayRow { Label = "" };
        var text = new StringBuilder();
        int end = 0;
        foreach (Match token in Tokens.Matches(template)) {
            text.Append(template, end, token.Index - end);
            end = token.Index + token.Length;
            string key = token.Groups[1].Value;
            var width = token.Groups[2];
            if (key.Length == 0) text.Append(token.Value[0]);
            else if (values.TryGetValue(key, out var reading) && (!width.Success || reading.Numeric)) {
                observe(key, reading);
                int digits = width.Success ? width.Value[0] - '0' : DefaultDigits(key);
                if (reading.Numeric && digits > 0) {
                    if (row.Fields == null) row.Fields = new List<NumericField>();
                    row.Fields.Add(new NumericField(text.Length, reading.Value.Length, digits));
                }
                text.Append(reading.Value);
            } else text.Append(token.Value);
        }
        text.Append(template, end, template.Length - end);
        row.Value = text.ToString();
        return row;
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
            return (label.Length == 0 ? "" : label + ": ") + TokenWithWidth(item.Key);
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
