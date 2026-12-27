using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

internal static class PortablePreset
{
    const string Schema = "frame-meter-display";
    const int MaxBytes = 32768;
    internal const int MaximumThreshold = 1000000000;
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static readonly string[] Modes = { "text", "bars", "dashboard" };
    static readonly string[] Styles = { "text", "bars", "gauge", "trend" };
    static readonly string[] Rules = { "none", "atLeast", "atMost" };
    static readonly string[] MetricNames = { "cpu", "ram", "ram_capacity", "fps", "fps_percent", "low", "gpu", "vram", "shared_vram", "target" };
    static readonly Regex MetricName = new Regex(@"\A[a-z][a-z0-9_]{0,39}\z");
    static readonly Regex ColorCode = new Regex(@"\A#[0-9a-fA-F]{6}\z");

    internal static DisplayProfile Read(string path, DisplayProfile basis, out string name, out string[] unavailable)
    {
        using (var stream = File.OpenRead(path)) {
            if (stream.Length > MaxBytes) throw Invalid();
            using (var reader = new BinaryReader(stream))
                return Decode(reader.ReadBytes(MaxBytes + 1), basis, out name, out unavailable);
        }
    }

    internal static DisplayProfile Decode(byte[] data, DisplayProfile basis, out string name, out string[] unavailable)
    {
        if (data.Length > MaxBytes) throw Invalid();
        var document = new XmlDocument { XmlResolver = null };
        try {
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(data, new XmlDictionaryReaderQuotas {
                MaxDepth = 8, MaxStringContentLength = MaxBytes, MaxArrayLength = MaxBytes,
                MaxBytesPerRead = 4096, MaxNameTableCharCount = 4096
            })) document.Load(reader);
        } catch (XmlException error) { throw new InvalidDataException(UiLanguage.Text("预设 JSON 无效。"), error); }
        var root = Fields(document.DocumentElement, "schema version name display");
        if (String(root, "schema") != Schema || ReadInt(root, "version", 1, int.MaxValue) != 1)
            throw new InvalidDataException(UiLanguage.Text("不支持该显示预设格式或版本。"));
        name = String(root, "name");
        ValidateName(name);
        var fields = Fields(Get(root, "display"), "mode metrics template fontFamily textColor accentColor backgroundColor " +
            "fontSize opacity width columns spacing transparent showHistory historyLength useDisplayItems itemColumns displayItems");
        DisplayProfile result = basis.Snapshot();
        result.DisplayMode = (OverlayMode)ParseChoice(String(fields, "mode"), Modes);
        string[] metrics = ArrayItems(Get(fields, "metrics"), 20).Select(item => ReadValue(item, "string")).ToArray();
        if (metrics.Any(metric => !MetricName.IsMatch(metric))) throw Invalid();
        var selected = new HashSet<string>(metrics, StringComparer.Ordinal);
        result.Cpu = selected.Contains("cpu"); result.Ram = selected.Contains("ram");
        result.RamCapacity = selected.Contains("ram_capacity"); result.FpsPercent = selected.Contains("fps_percent");
        result.Fps = result.FpsPercent || selected.Contains("fps"); result.LowFps = selected.Contains("low");
        result.Gpu = selected.Contains("gpu"); result.DedicatedGpuMemory = selected.Contains("vram");
        result.SharedGpuMemory = selected.Contains("shared_vram");
        result.ShowCaptureTarget = selected.Contains("target");
        unavailable = metrics.Except(MetricNames).ToArray();
        result.ForeignMetrics = unavailable;
        result.DisplayText = String(fields, "template");
        ValidateTemplate(result.DisplayText, 900, 10);
        result.FontName = String(fields, "fontFamily");
        if (Length(result.FontName) > 100) throw Invalid();
        result.Text = ReadColor(String(fields, "textColor"));
        result.Accent = ReadColor(String(fields, "accentColor"));
        result.Background = ReadColor(String(fields, "backgroundColor"));
        result.FontSize = ReadInt(fields, "fontSize", 10, 48);
        result.BackgroundOpacity = ReadInt(fields, "opacity", 20, 100);
        result.PanelWidth = ReadInt(fields, "width", DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth);
        result.Columns = ReadInt(fields, "columns", 1, 4);
        result.Spacing = ReadInt(fields, "spacing", 0, 24);
        result.TextOnly = Bool(fields, "transparent");
        result.PortableHistory = Optional(fields, "showHistory") != null ? (bool?)Bool(fields, "showHistory") : null;
        result.PortableHistoryLength = Optional(fields, "historyLength") != null ? (int?)ReadInt(fields, "historyLength", 10, 120) : null;
        result.UseItems = Optional(fields, "useDisplayItems") != null && Bool(fields, "useDisplayItems");
        result.ItemColumns = Optional(fields, "itemColumns") != null ? (int?)ReadInt(fields, "itemColumns", 1, 4) : null;
        result.Items = Optional(fields, "displayItems") != null ?
            ArrayItems(Get(fields, "displayItems"), 10).Select(ReadItem).ToList() : new List<DisplayItem>();
        if (result.UseItems && result.Items.Count == 0) throw Invalid();
        return result;
    }

    static DisplayItem ReadItem(XmlElement item)
    {
        var fields = Fields(item, "template style color alertColor rule threshold");
        string template = String(fields, "template");
        ValidateTemplate(template, 200, 1);
        return new DisplayItem {
            Template = template, Appearance = (ItemAppearance)ParseChoice(String(fields, "style"), Styles),
            ThresholdRule = (ThresholdRule)ParseChoice(String(fields, "rule"), Rules),
            Threshold = Number(fields, "threshold", 0, MaximumThreshold),
            Color = Optional(fields, "color") != null ? (int?)ReadColor(String(fields, "color")) : null,
            AlertColor = Optional(fields, "alertColor") != null ? (int?)ReadColor(String(fields, "alertColor")) : null
        };
    }

    internal static byte[] Encode(DisplayProfile profile, string name)
    {
        using (var stream = new MemoryStream()) {
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  ")) {
                Start(writer, "root", "object");
                Text(writer, "schema", Schema); Integer(writer, "version", 1); Text(writer, "name", name);
                Start(writer, "display", "object");
                Text(writer, "mode", Modes[(int)profile.DisplayMode]);
                Start(writer, "metrics", "array");
                var enabled = new[] { profile.Cpu, profile.Ram, profile.RamCapacity, profile.Fps && !profile.FpsPercent,
                    profile.Fps && profile.FpsPercent, profile.LowFps, profile.Gpu, profile.DedicatedGpuMemory,
                    profile.SharedGpuMemory, profile.ShowCaptureTarget };
                foreach (string metric in MetricNames.Where((_, index) => enabled[index])
                    .Concat(profile.ForeignMetrics ?? new string[0]).Distinct()) Text(writer, "item", metric);
                writer.WriteEndElement();
                Text(writer, "template", DisplayTemplate.NormalizeLineEndings(profile.DisplayText));
                Text(writer, "fontFamily", profile.FontName ?? "");
                Text(writer, "textColor", Hex(profile.Text)); Text(writer, "accentColor", Hex(profile.Accent));
                Text(writer, "backgroundColor", Hex(profile.Background));
                Integer(writer, "fontSize", profile.FontSize); Integer(writer, "opacity", profile.BackgroundOpacity);
                Integer(writer, "width", profile.PanelWidth); Integer(writer, "columns", profile.Columns);
                Integer(writer, "spacing", profile.Spacing); Boolean(writer, "transparent", profile.TextOnly);
                if (profile.PortableHistory.HasValue) Boolean(writer, "showHistory", profile.PortableHistory.Value);
                if (profile.PortableHistoryLength.HasValue) Integer(writer, "historyLength", profile.PortableHistoryLength.Value);
                Boolean(writer, "useDisplayItems", profile.UseItems);
                if (profile.ItemColumns.HasValue) Integer(writer, "itemColumns", profile.ItemColumns.Value);
                Start(writer, "displayItems", "array");
                foreach (DisplayItem item in profile.Items) {
                    Start(writer, "item", "object");
                    Text(writer, "template", item.Template); Text(writer, "style", Styles[(int)item.Appearance]);
                    Text(writer, "rule", Rules[(int)item.ThresholdRule]);
                    Value(writer, "threshold", "number", item.Threshold.ToString(Invariant));
                    if (item.Color.HasValue) Text(writer, "color", Hex(item.Color.Value));
                    if (item.AlertColor.HasValue) Text(writer, "alertColor", Hex(item.AlertColor.Value));
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            byte[] result = stream.ToArray();
            Decode(result, profile, out _, out _);
            return result;
        }
    }

    static void Start(XmlWriter writer, string key, string type)
    {
        writer.WriteStartElement(key);
        writer.WriteAttributeString("type", type);
    }
    static void Value(XmlWriter writer, string key, string type, string value)
    {
        Start(writer, key, type);
        writer.WriteString(value);
        writer.WriteEndElement();
    }
    static void Text(XmlWriter writer, string key, string value) { Value(writer, key, "string", value); }
    static void Integer(XmlWriter writer, string key, int value) { Value(writer, key, "number", value.ToString(Invariant)); }
    static void Boolean(XmlWriter writer, string key, bool value) { Value(writer, key, "boolean", value ? "true" : "false"); }

    static Dictionary<string, XmlElement> Fields(XmlElement element, string allowed)
    {
        if (element == null || element.GetAttribute("type") != "object") throw Invalid();
        var keys = new HashSet<string>(allowed.Split(' '), StringComparer.Ordinal);
        var fields = new Dictionary<string, XmlElement>(StringComparer.Ordinal);
        foreach (XmlElement child in element.ChildNodes.OfType<XmlElement>()) {
            if (!keys.Contains(child.Name) || fields.ContainsKey(child.Name)) throw Invalid();
            fields.Add(child.Name, child);
        }
        return fields;
    }
    static XmlElement[] ArrayItems(XmlElement element, int maximum)
    {
        if (element.GetAttribute("type") != "array") throw Invalid();
        var items = element.ChildNodes.OfType<XmlElement>().ToArray();
        if (items.Length > maximum || items.Any(item => item.Name != "item")) throw Invalid();
        return items;
    }
    static XmlElement Get(Dictionary<string, XmlElement> fields, string key)
    {
        if (!fields.TryGetValue(key, out var value)) throw Invalid();
        return value;
    }
    static XmlElement Optional(Dictionary<string, XmlElement> fields, string key)
    {
        return fields.TryGetValue(key, out var value) && value.GetAttribute("type") != "null" ? value : null;
    }
    static string ReadValue(XmlElement value, string type)
    {
        if (value.GetAttribute("type") != type) throw Invalid();
        return value.InnerText;
    }
    static string String(Dictionary<string, XmlElement> fields, string key) { return ReadValue(Get(fields, key), "string"); }
    static bool Bool(Dictionary<string, XmlElement> fields, string key) { return ReadValue(Get(fields, key), "boolean") == "true"; }
    static int ReadInt(Dictionary<string, XmlElement> fields, string key, int min, int max)
    {
        decimal value = Number(fields, key, min, max);
        if (value != decimal.Truncate(value)) throw Invalid();
        return (int)value;
    }
    static decimal Number(Dictionary<string, XmlElement> fields, string key, int min, int max)
    {
        if (!decimal.TryParse(ReadValue(Get(fields, key), "number"), NumberStyles.Float, Invariant, out var value) ||
            value < min || value > max) throw Invalid();
        return value;
    }
    static void ValidateTemplate(string value, int characters, int rows)
    {
        if (Length(value) > characters || value.Contains('\r') || value.Count(character => character == '\n') >= rows)
            throw Invalid();
    }
    static int Length(string value) { return StringInfo.ParseCombiningCharacters(value).Length; }
    static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Length(name) > 30 || name.Any(char.IsControl)) throw Invalid();
    }
    static int ParseChoice(string value, string[] choices)
    {
        int index = Array.IndexOf(choices, value);
        if (index < 0) throw Invalid();
        return index;
    }
    static int ReadColor(string value)
    {
        if (!ColorCode.IsMatch(value)) throw Invalid();
        return unchecked((int)0xFF000000) | int.Parse(value.Substring(1), NumberStyles.HexNumber, Invariant);
    }
    static string Hex(int color) { return "#" + (color & 0xFFFFFF).ToString("X6", Invariant); }
    static InvalidDataException Invalid() { return new InvalidDataException(UiLanguage.Text("显示预设字段无效或超过大小、行数及字段范围。")); }
}
