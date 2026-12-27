using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

public enum ItemAppearance { Text, Bars, Gauge, Trend }
public enum ThresholdRule { None, AtLeast, AtMost }

public sealed class DisplayItem
{
    public string Template = "CPU {cpu}";
    public ItemAppearance Appearance;
    public int? Color, AlertColor;
    public ThresholdRule ThresholdRule;
    public decimal Threshold;

    internal DisplayItem Copy()
    {
        var copy = (DisplayItem)MemberwiseClone();
        copy.Template = (copy.Template ?? "").Replace('\r', ' ').Replace('\n', ' ');
        var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(copy.Template);
        if (boundaries.Length > 200) copy.Template = copy.Template.Substring(0, boundaries[200]);
        if (!Enum.IsDefined(typeof(ItemAppearance), copy.Appearance)) copy.Appearance = ItemAppearance.Text;
        if (!Enum.IsDefined(typeof(ThresholdRule), copy.ThresholdRule)) copy.ThresholdRule = ThresholdRule.None;
        copy.Threshold = Math.Max(0, Math.Min(PortablePreset.MaximumThreshold, copy.Threshold));
        return copy;
    }

    internal bool IsAlert(double? value)
    {
        if (!value.HasValue) return false;
        return ThresholdRule == ThresholdRule.AtLeast ? value.Value >= (double)Threshold :
            ThresholdRule == ThresholdRule.AtMost && value.Value <= (double)Threshold;
    }

    public override string ToString() { return string.IsNullOrWhiteSpace(Template) ? "空白显示项" : Template; }
}

public class DisplayProfile
{
    internal const int MinPanelWidth = 156, MaxPanelWidth = 1920, MaxPanelHeight = 1920;

    public bool TextOnly = true, Cpu = true, Ram = true, Fps = true, FpsPercent;
    public bool LowFps, Gpu, DedicatedGpuMemory, SharedGpuMemory, RamCapacity, ShowCaptureTarget;
    public string FontName = "Segoe UI";
    public string CpuLabel = "CPU", RamLabel = "内存", FpsLabel = "FPS";
    public int FontSize = 18, Text = Color.White.ToArgb();
    public bool TextOutline = true;
    public int OutlineColor = Color.Black.ToArgb(), OutlineWidth = 2;
    public OverlayMode DisplayMode = OverlayMode.Text;
    public OverlayTextAlignment TextAlignment = OverlayTextAlignment.Left;
    public string DisplayText = "";
    public int PanelWidth = 400, Columns = 2, Spacing = 4, Padding = 7, Decimals = 0;
    public bool FixedPanelWidth;
    public int PanelHeight;
    public int Accent = Color.FromArgb(185, 246, 110).ToArgb();
    public int Background = Color.FromArgb(27, 31, 38).ToArgb(), BackgroundOpacity = 92;
    public bool UseItems;
    public int? ItemColumns;
    public List<DisplayItem> Items = new List<DisplayItem>();
    internal bool HasIndependentItems { get { return UseItems && Items != null && Items.Exists(item => item != null); } }
    public string[] ForeignMetrics = new string[0];
    public bool? PortableHistory;
    public int? PortableHistoryLength;

    internal static List<DisplayItem> CopyItems(IEnumerable<DisplayItem> items)
    {
        return (items ?? Enumerable.Empty<DisplayItem>()).Where(item => item != null)
            .Take(DisplayTemplate.MaxRows).Select(item => item.Copy()).ToList();
    }

    internal DisplayProfile Snapshot()
    {
        var target = new DisplayProfile();
        CopyInto(target);
        return target;
    }

    internal void CopyInto(DisplayProfile target)
    {
        target.TextOnly = TextOnly;
        target.Cpu = Cpu; target.Ram = Ram; target.Fps = Fps; target.FpsPercent = FpsPercent;
        target.LowFps = LowFps; target.Gpu = Gpu; target.DedicatedGpuMemory = DedicatedGpuMemory;
        target.SharedGpuMemory = SharedGpuMemory; target.RamCapacity = RamCapacity;
        target.ShowCaptureTarget = ShowCaptureTarget;
        target.FontName = FontName;
        target.CpuLabel = CpuLabel; target.RamLabel = RamLabel; target.FpsLabel = FpsLabel;
        target.FontSize = FontSize; target.Text = Text;
        target.TextOutline = TextOutline; target.OutlineColor = OutlineColor; target.OutlineWidth = OutlineWidth;
        target.DisplayMode = DisplayMode; target.TextAlignment = TextAlignment; target.DisplayText = DisplayText;
        target.PanelWidth = PanelWidth; target.Columns = Columns; target.Spacing = Spacing; target.Padding = Padding;
        target.FixedPanelWidth = FixedPanelWidth; target.PanelHeight = PanelHeight;
        target.Decimals = Decimals; target.Accent = Accent; target.Background = Background; target.BackgroundOpacity = BackgroundOpacity;
        target.UseItems = HasIndependentItems; target.Items = CopyItems(Items);
        target.ItemColumns = ItemColumns;
        target.ForeignMetrics = (string[])(ForeignMetrics ?? new string[0]).Clone();
        target.PortableHistory = PortableHistory;
        target.PortableHistoryLength = PortableHistoryLength;
    }
}

public sealed class Options : DisplayProfile
{
    public CaptureMode CaptureMode;
    public string Language = "";
    public string ProcessName = "";
    public int Target = 144, RefreshInterval = 350;
    public int X = int.MinValue, Y = int.MinValue;
    public List<DisplayPreset> Presets = new List<DisplayPreset>();
}

public sealed class DisplayPreset
{
    public string Name;
    public DisplayProfile Profile;

    internal static DisplayPreset[] BuiltIn()
    {
        return new[] {
            Make("精简", true, Item("FPS {fps}"), Item("CPU {cpu} · 内存 {ram}")),
            Make("游戏", false, Item("FPS {fps} · 1% Low {low}", ItemAppearance.Trend),
                Item("GPU {gpu}", ItemAppearance.Bars), Item("CPU {cpu}", ItemAppearance.Bars), Item("显存 {vram}")),
            Make("仪表盘", false, Item("FPS {fps}", ItemAppearance.Gauge),
                Item("GPU {gpu}", ItemAppearance.Gauge), Item("内存 {ram}", ItemAppearance.Bars))
        };
    }

    internal static List<DisplayPreset> CopySaved(IEnumerable<DisplayPreset> presets)
    {
        var known = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase) { "精简", "游戏", "仪表盘" };
        var copy = new List<DisplayPreset>();
        foreach (var preset in presets ?? Enumerable.Empty<DisplayPreset>()) {
            string name = preset?.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 30 || preset.Profile == null || !known.Add(name)) continue;
            copy.Add(new DisplayPreset { Name = name, Profile = preset.Profile.Snapshot() });
            if (copy.Count == 30) break;
        }
        return copy;
    }

    static DisplayItem Item(string template, ItemAppearance style = ItemAppearance.Text)
    {
        return new DisplayItem { Template = template, Appearance = style };
    }

    static DisplayPreset Make(string name, bool transparent, params DisplayItem[] items)
    {
        return new DisplayPreset { Name = name, Profile = new DisplayProfile {
            TextOnly = transparent, UseItems = true, Items = items.ToList()
        } };
    }
}

internal sealed class MetricHistory
{
    const int Capacity = 40;
    readonly double?[] values = new double?[Capacity];
    int next;
    internal int Count { get; private set; }
    internal long Revision { get; private set; }

    internal void Add(double? value)
    {
        values[next] = value;
        next = (next + 1) % Capacity;
        Count = Math.Min(Capacity, Count + 1);
        Revision++;
    }

    internal double? this[int index] { get { return values[(next + Capacity - Count + index) % Capacity]; } }
}
