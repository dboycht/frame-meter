using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

internal static class OverlayStyle
{
    static readonly FontStyle[] PreferredStyles = {
        FontStyle.Bold, FontStyle.Regular, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic
    };

    internal static Bitmap Render(Options options, IList<OverlayRow> rows, float scale, out int minimumHeight)
    {
        minimumHeight = 0;
        scale = Math.Max(1, scale);
        float em = Clamp(options.FontSize, 10, 48) * scale * 96f / 72f;
        float padding = Clamp(options.Padding, 4, 32) * scale;
        float gap = Clamp(options.Spacing, 0, 24) * scale;
        float stroke = options.TextOutline ? Clamp(options.OutlineWidth, 1, 6) * scale : 0;
        Color ink = Color.FromArgb(options.Text);
        Color accent = Color.FromArgb(options.Accent);
        Color panel = Color.FromArgb(Clamp(options.BackgroundOpacity, 20, 100) * 255 / 100,
            Color.FromArgb(options.Background));
        var mode = Enum.IsDefined(typeof(OverlayMode), options.DisplayMode) ? options.DisplayMode : OverlayMode.Text;
        var entries = rows;
        if (entries.Count == 0) return null;
        int fixedWidth = options.FixedPanelWidth
            ? OverlayFrame.Pixels(Clamp(options.PanelWidth, DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth), scale) : 0;
        int requestedHeight = OverlayFrame.Pixels(Clamp(options.PanelHeight, 0, DisplayProfile.MaxPanelHeight), scale);

        FontStyle face;
        using (var family = ResolveFont(options.FontName, out face))
        using (var layout = new TextLayout(family, face, em))
        using (var edge = stroke > 0 ? new Pen(Color.FromArgb(options.OutlineColor), stroke * 2) { LineJoin = LineJoin.Round } : null) {
            var paths = new TextShape[entries.Count];
            try {
                for (int i = 0; i < entries.Count; i++) paths[i] = layout.Create(entries[i]);
                float inset = padding + stroke;
                float columnWidth = fixedWidth > 0 ? Math.Max(1, fixedWidth - 2 * inset) :
                    Math.Max(Clamp(options.PanelWidth, DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth) * scale, em * 7);
                float maxText = paths.Max(path => path.Bounds.Width);
                float maxTextHeight = paths.Max(path => path.Bounds.Height);
                float lineHeight = Math.Max(maxTextHeight, em * 1.16f);
                if (options.HasIndependentItems)
                    return RenderItems(options, entries, paths, edge, scale, padding, gap, stroke, columnWidth,
                        maxText, lineHeight, em, ink, accent, panel, fixedWidth, requestedHeight, out minimumHeight);
                int columns = mode == OverlayMode.Dashboard ? Math.Min(entries.Count, Clamp(options.Columns, 1, 4)) : 1;
                int rowCount = (entries.Count + columns - 1) / columns;
                if (fixedWidth > 0 && columns > 1) gap = Math.Min(gap, Math.Max(0, (columnWidth - columns) / (columns - 1)));
                float cellWidth = fixedWidth > 0 ? (columnWidth - gap * (columns - 1)) / columns :
                    mode == OverlayMode.Text ? Math.Min(columnWidth, Math.Max(1, maxText)) :
                    mode == OverlayMode.Dashboard ? columnWidth / columns : columnWidth;
                float graphHeight = mode == OverlayMode.Dashboard ? em * 1.6f :
                    mode == OverlayMode.Bars ? em * .35f : 0;
                float cellHeight = lineHeight + graphHeight + (mode == OverlayMode.Text ? 0 : padding);
                int width = fixedWidth > 0 ? fixedWidth : (int)Math.Ceiling(inset * 2 + cellWidth * columns + gap * (columns - 1));
                minimumHeight = (int)Math.Ceiling(inset * 2 + cellHeight * rowCount + gap * (rowCount - 1));
                int height = Math.Max(minimumHeight, requestedHeight);
                var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                try {
                    using (var graphics = Graphics.FromImage(image)) {
                        graphics.Clear(Color.Transparent);
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        if (!options.TextOnly)
                            FillRound(graphics, new RectangleF(0, 0, width, height), 12 * scale, panel);
                        for (int i = 0; i < entries.Count; i++) {
                            float x = inset + (i % columns) * (cellWidth + gap);
                            float y = inset + (i / columns) * (cellHeight + gap);
                            var tile = new RectangleF(x, y, cellWidth, cellHeight);
                            if (mode != OverlayMode.Text) {
                                Color tileTint = Color.FromArgb(options.TextOnly ? panel.A : Math.Min(panel.A, (byte)185),
                                    Color.FromArgb(options.Background));
                                FillRound(graphics, tile, 8 * scale, tileTint);
                                if (entries[i].Graphable)
                                    DrawMeter(graphics, mode, tile, entries[i].Proportion, accent, scale);
                            }
                            float textInset = mode == OverlayMode.Text ? 0 : padding / 2;
                            float room = Math.Max(1, cellWidth - textInset * 2);
                            DrawText(graphics, paths[i], ink, edge, options.TextAlignment,
                                x + textInset, y + (mode == OverlayMode.Dashboard ? graphHeight : 0), room, lineHeight);
                        }
                    }
                    return image;
                } catch {
                    image.Dispose();
                    throw;
                }
            } finally {
                foreach (var path in paths) path?.Path.Dispose();
            }
        }
    }

    static Bitmap RenderItems(Options options, IList<OverlayRow> rows, TextShape[] paths, Pen edge,
        float scale, float padding, float gap, float stroke, float available, float maxText, float lineHeight,
        float em, Color ink, Color accent, Color panel, int fixedWidth, int requestedHeight, out int minimumHeight)
    {
        bool hasGraphics = rows.Any(row => row.Appearance.HasValue && row.Appearance != ItemAppearance.Text);
        int columns = Math.Min(rows.Count, Clamp(options.ItemColumns ?? 1, 1, 4));
        float contentWidth = fixedWidth > 0 || hasGraphics || columns > 1 ? available : Math.Min(available, Math.Max(1, maxText));
        float inset = padding + stroke;
        var heights = rows.Select(row => lineHeight + ExtraHeight(row.Appearance, em)).ToArray();
        var grid = new ItemGrid(contentWidth, gap, columns, 0, heights);
        int width = fixedWidth > 0 ? fixedWidth : (int)Math.Ceiling(inset * 2 + contentWidth);
        minimumHeight = (int)Math.Ceiling(inset * 2 + grid.Height);
        int height = Math.Max(minimumHeight, requestedHeight);
        var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try {
            using (var graphics = Graphics.FromImage(image)) {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (!options.TextOnly)
                    FillRound(graphics, new RectangleF(0, 0, width, height), 12 * scale, panel);
                for (int i = 0; i < rows.Count; i++) {
                    OverlayRow row = rows[i];
                    var appearance = row.Appearance ?? ItemAppearance.Text;
                    Color lineInk = row.ItemColor.HasValue ? Color.FromArgb(row.ItemColor.Value) : ink;
                    Color meterInk = row.ItemColor.HasValue ? lineInk : accent;
                    var tile = grid.Cells[i];
                    tile.Offset(inset, inset);
                    float textY = tile.Top;
                    float shrink = 0;
                    float extra = tile.Height - lineHeight;
                    if (appearance != ItemAppearance.Text) {
                        Color tilePanel = Color.FromArgb(panel.A, ControlTint(panel));
                        FillRound(graphics, tile, 8 * scale, tilePanel);
                        shrink = Math.Min(Math.Max(padding, 8 * scale), Math.Max(0, (tile.Width - 1) / 2));
                        textY += appearance == ItemAppearance.Gauge ? Math.Max(0, extra - padding / 2) : padding / 2;
                        if (row.Graphable && (appearance == ItemAppearance.Bars || appearance == ItemAppearance.Gauge))
                            DrawMeter(graphics, appearance == ItemAppearance.Bars ? OverlayMode.Bars : OverlayMode.Dashboard,
                                tile, row.Proportion, meterInk, scale);
                        if (appearance == ItemAppearance.Trend && row.History != null)
                            DrawTrend(graphics, row.History, new RectangleF(tile.Left + shrink, tile.Bottom - extra + 3 * scale,
                                Math.Max(1, tile.Width - shrink * 2), Math.Max(1, extra - 8 * scale)), meterInk, scale);
                    }
                    DrawText(graphics, paths[i], lineInk, edge, options.TextAlignment, tile.Left + shrink, textY,
                        Math.Max(1, tile.Width - shrink * 2), lineHeight);
                }
            }
            return image;
        } catch {
            image.Dispose();
            throw;
        }
    }

    static Color ControlTint(Color baseColor)
    {
        return Color.FromArgb(Math.Min(255, baseColor.R + 13), Math.Min(255, baseColor.G + 13), Math.Min(255, baseColor.B + 13));
    }

    static float ExtraHeight(ItemAppearance? style, float em)
    {
        switch (style) {
        case ItemAppearance.Bars: return em * .85f;
        case ItemAppearance.Gauge: return em * 1.65f;
        case ItemAppearance.Trend: return em * 1.2f;
        default: return 0;
        }
    }

    static void DrawTrend(Graphics graphics, MetricHistory history, RectangleF area, Color color, float scale)
    {
        if (history.Count < 2) return;
        double max = 1;
        for (int i = 0; i < history.Count; i++) max = Math.Max(max, history[i] ?? 0);
        using (var path = new GraphicsPath())
        using (var pen = new Pen(color, 1.45f * scale) { LineJoin = LineJoin.Round }) {
            PointF? last = null;
            for (int i = 0; i < history.Count; i++) {
                double? value = history[i];
                if (!value.HasValue) { path.StartFigure(); last = null; continue; }
                var point = new PointF(area.Left + area.Width * i / (history.Count - 1),
                    area.Bottom - area.Height * (float)(value.Value / max));
                if (last.HasValue) path.AddLine(last.Value, point);
                last = point;
            }
            if (path.PointCount > 1) graphics.DrawPath(pen, path);
        }
    }

    static void DrawMeter(Graphics graphics, OverlayMode mode, RectangleF tile, double? value, Color color, float dpi)
    {
        float progress = value.HasValue ? (float)value.Value : 0;
        Color track = Color.FromArgb(82, color);
        if (mode == OverlayMode.Bars) {
            float inset = Math.Min(8 * dpi, tile.Width / 4);
            float left = tile.Left + inset;
            float width = tile.Width - inset * 2;
            float height = 4 * dpi;
            float bottom = tile.Bottom - 7 * dpi;
            FillRound(graphics, new RectangleF(left, bottom - height, width, height), height / 2, track);
            if (progress > 0) FillRound(graphics,
                new RectangleF(left, bottom - height, width * progress, height), height / 2, color);
            return;
        }

        float diameter = Math.Min(tile.Width - 16 * dpi, Math.Max(16 * dpi, (tile.Height - 4 * dpi) * .85f));
        if (diameter <= 0) return;
        float centerX = tile.Left + tile.Width / 2;
        var arc = new RectangleF(centerX - diameter / 2, tile.Top + 7 * dpi, diameter, diameter);
        using (var pen = new Pen(track, 3.5f * dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round }) {
            graphics.DrawArc(pen, arc, 198, 144);
            if (progress > 0) {
                pen.Color = color;
                graphics.DrawArc(pen, arc, 198, 144 * progress);
            }
        }
    }

    static void DrawText(Graphics target, TextShape text, Color ink, Pen outline, OverlayTextAlignment alignment,
        float x, float y, float width, float height)
    {
        if (text.Path.PointCount == 0) return;
        var bounds = text.Bounds;
        float shrink = bounds.Width > width ? width / bounds.Width : 1;
        float textWidth = bounds.Width * shrink;
        float offset = alignment == OverlayTextAlignment.Right ? width - textWidth :
            alignment == OverlayTextAlignment.Center ? (width - textWidth) / 2 : 0;
        var state = target.Save();
        target.TranslateTransform(x + offset, y + Math.Max(0, (height - bounds.Height * shrink) / 2));
        target.ScaleTransform(shrink, shrink);
        target.TranslateTransform(-bounds.Left, -bounds.Top);
        if (outline != null) target.DrawPath(outline, text.Path);
        using (var brush = new SolidBrush(ink)) target.FillPath(brush, text.Path);
        target.Restore(state);
    }

    sealed class TextShape
    {
        internal readonly GraphicsPath Path;
        internal readonly RectangleF Bounds;
        internal TextShape(GraphicsPath path, RectangleF bounds) { Path = path; Bounds = bounds; }
    }

    sealed class TextLayout : IDisposable
    {
        readonly FontFamily family;
        readonly Font font;
        readonly Bitmap surface = new Bitmap(1, 1);
        readonly Graphics graphics;
        readonly StringFormat format = StringFormat.GenericTypographic;
        readonly Regex number;
        readonly float[] centers = new float[10];
        readonly float digitWidth;

        internal TextLayout(FontFamily family, FontStyle face, float em)
        {
            this.family = family;
            font = new Font(family, em, face, GraphicsUnit.Pixel);
            graphics = Graphics.FromImage(surface);
            graphics.PageUnit = GraphicsUnit.Pixel;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
            string separator = Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator);
            number = new Regex(@"([0-9]+)(?:(" + separator + @")([0-9]+))?");
            for (int i = 0; i < centers.Length; i++) {
                string digit = ((char)('0' + i)).ToString();
                using (var path = new GraphicsPath()) {
                    Add(path, digit, 0, format);
                    var bounds = path.GetBounds();
                    centers[i] = bounds.Left + bounds.Width / 2;
                    digitWidth = Math.Max(digitWidth, Math.Max(bounds.Width, Measure(digit)));
                }
            }
        }

        internal TextShape Create(OverlayRow row)
        {
            string text = row.Text;
            var path = new GraphicsPath();
            try {
                if (row.Fields == null) {
                    using (var regular = StringFormat.GenericDefault) Add(path, text, 0, regular);
                    return new TextShape(path, path.GetBounds());
                }

                // Use the advance width for alignment, including empty digit cells at either edge.
                float x = 0;
                int prefix = text.Length - row.Value.Length;
                int end = 0;
                foreach (NumericField field in row.Fields) {
                    int start = prefix + field.Start;
                    x = Literal(path, text.Substring(end, start - end), x);
                    x = FixedNumber(path, text.Substring(start, field.Length), field.Digits, x);
                    end = start + field.Length;
                }
                x = Literal(path, text.Substring(end), x);
                var ink = path.GetBounds();
                return new TextShape(path, new RectangleF(0, ink.Top, x, ink.Height));
            } catch {
                path.Dispose();
                throw;
            }
        }

        float FixedNumber(GraphicsPath path, string text, int minimum, float x)
        {
            if (text == "—") {
                float advance = Measure(text);
                float width = Math.Max(advance, minimum * digitWidth);
                Add(path, text, x + width - advance, format);
                return x + width;
            }
            int end = 0;
            foreach (Match match in number.Matches(text)) {
                x = Literal(path, text.Substring(end, match.Index - end), x);
                string integer = match.Groups[1].Value;
                int cells = Math.Max(minimum, integer.Length);
                Digits(path, integer, x + (cells - integer.Length) * digitWidth);
                x += cells * digitWidth;
                if (match.Groups[2].Success) {
                    x = Literal(path, match.Groups[2].Value, x);
                    x = Digits(path, match.Groups[3].Value, x);
                }
                end = match.Index + match.Length;
            }
            return Literal(path, text.Substring(end), x);
        }

        float Digits(GraphicsPath path, string digits, float x)
        {
            foreach (char digit in digits) {
                Add(path, digit.ToString(), x + digitWidth / 2 - centers[digit - '0'], format);
                x += digitWidth;
            }
            return x;
        }

        float Literal(GraphicsPath path, string text, float x)
        {
            Add(path, text, x, format);
            return x + Measure(text);
        }

        float Measure(string text) { return graphics.MeasureString(text, font, PointF.Empty, format).Width; }

        void Add(GraphicsPath path, string text, float x, StringFormat style)
        {
            if (!string.IsNullOrWhiteSpace(text))
                path.AddString(text, family, (int)font.Style, font.Size, new PointF(x, 0), style);
        }

        public void Dispose()
        {
            format.Dispose();
            graphics.Dispose();
            surface.Dispose();
            font.Dispose();
        }
    }

    internal static void FillRound(Graphics graphics, RectangleF bounds, float radius, Color color)
    {
        radius = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2);
        if (radius <= 0) return;
        float diameter = radius * 2;
        using (var path = new GraphicsPath())
        using (var brush = new SolidBrush(color)) {
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            graphics.FillPath(brush, path);
        }
    }

    static FontFamily ResolveFont(string name, out FontStyle face)
    {
        if (!string.IsNullOrWhiteSpace(name)) {
            FontFamily family = null;
            try {
                family = new FontFamily(name);
                foreach (FontStyle candidate in PreferredStyles) {
                    if (!family.IsStyleAvailable(candidate)) continue;
                    face = candidate;
                    return family;
                }
            } catch (ArgumentException) { }
            if (family != null) family.Dispose();
        }

        var fallback = FontFamily.GenericSansSerif;
        face = fallback.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
        return fallback;
    }

    internal static int Clamp(int value, int min, int max) { return Math.Max(min, Math.Min(max, value)); }
}
