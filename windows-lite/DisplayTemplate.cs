using System;
using System.Collections.Generic;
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

    internal string Text { get { return Label.Length == 0 ? Value : Label + ": " + Value; } }
}

internal sealed class LiveMetrics
{
    internal double? Cpu, Fps, Low, Ram, Gpu;
    internal ulong? RamUsed, RamTotal, Dedicated, Shared;
}

internal sealed class DisplayTemplate
{
    internal const int MaxTemplateLength = 1200;
    internal const int MaxRows = 12;
    static readonly Regex Tokens = new Regex(@"\{\{|\}\}|\{([a-zA-Z][a-zA-Z0-9_]*)\}", RegexOptions.Compiled);
    internal static readonly string[] Placeholders = {
        "fps", "fps_percent", "fps_target", "low", "cpu", "gpu", "ram", "ram_used", "ram_total",
        "ram_capacity", "vram", "shared_vram", "game"
    };
    internal const string Example = "FPS {fps} · 1% Low {low}\nGPU {gpu} · CPU {cpu}\n显存 {vram} · 内存 {ram}";

    readonly Options options;
    readonly string[] lines;
    readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    internal DisplayTemplate(Options options)
    {
        this.options = options;
        string input = options.DisplayText ?? "";
        if (input.Length > MaxTemplateLength) input = input.Substring(0, MaxTemplateLength);
        lines = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Take(MaxRows).ToArray();
        foreach (string line in lines) {
            foreach (Match token in Tokens.Matches(line)) {
                if (token.Groups[1].Success) used.Add(token.Groups[1].Value);
            }
        }
    }

    internal bool Uses(params string[] keys) { return keys.Any(used.Contains); }

    internal string[] UnknownTokens() {
        return used.Except(Placeholders, StringComparer.OrdinalIgnoreCase).OrderBy(key => key).ToArray();
    }

    internal bool TooManyLines {
        get { return (options.DisplayText ?? "").Replace("\r\n", "\n").Count(character => character == '\n' || character == '\r') >= MaxRows; }
    }

    internal IList<OverlayRow> Render(LiveMetrics data)
    {
        var result = new List<OverlayRow>();
        double target = Math.Max(1, options.Target);
        var values = new Dictionary<string, OverlayRow>(StringComparer.OrdinalIgnoreCase) {
            { "cpu", Numeric(options.CpuLabel, data.Cpu, "%", 100) },
            { "fps", Numeric(options.FpsLabel, data.Fps, " FPS", target) },
            { "fps_percent", Numeric(options.FpsLabel, data.Fps * 100 / target, "%", 100) },
            { "fps_target", Plain("目标帧率", Number(target, " FPS")) },
            { "low", Numeric("1% Low", data.Low, " FPS", target) },
            { "ram", Numeric(options.RamLabel, data.Ram, "%", 100) },
            { "ram_used", Plain("内存已用", Memory(data.RamUsed)) },
            { "ram_total", Plain("内存总量", Memory(data.RamTotal)) },
            { "ram_capacity", Plain("内存容量", data.RamUsed.HasValue && data.RamTotal.HasValue
                ? Memory(data.RamUsed) + " / " + Memory(data.RamTotal) : "—") },
            { "gpu", Numeric("GPU", data.Gpu, "%", 100) },
            { "vram", Plain("显存", Memory(data.Dedicated)) },
            { "shared_vram", Plain("共享显存", Memory(data.Shared)) },
            { "game", Plain("游戏", string.IsNullOrEmpty(options.ProcessName) ? "—" : options.ProcessName) }
        };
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
            return result;
        }

        if (options.Cpu) result.Add(values["cpu"]);
        if (options.Fps) {
            var fps = values[options.FpsPercent ? "fps_percent" : "fps"];
            if (!options.FpsPercent && fps.Proportion.HasValue) fps.Value = Number(data.Fps, "");
            result.Add(fps);
        }
        if (options.LowFps) result.Add(values["low"]);
        if (options.Ram) result.Add(values["ram"]);
        if (options.RamCapacity) result.Add(values["ram_capacity"]);
        if (options.Gpu) result.Add(values["gpu"]);
        if (options.DedicatedGpuMemory) result.Add(values["vram"]);
        if (options.SharedGpuMemory) result.Add(values["shared_vram"]);
        return result;
    }

    OverlayRow Numeric(string label, double? value, string unit, double maximum)
    {
        return new OverlayRow {
            Label = label ?? "", Value = Number(value, unit), Graphable = true,
            Proportion = value.HasValue ? (double?)Math.Min(1, Math.Max(0, value.Value / maximum)) : null
        };
    }

    static OverlayRow Plain(string label, string value) { return new OverlayRow { Label = label, Value = value }; }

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
