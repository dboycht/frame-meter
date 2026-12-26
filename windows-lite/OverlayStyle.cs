using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;

internal static class OverlayStyle
{
    static readonly FontStyle[] PreferredStyles = {
        FontStyle.Bold, FontStyle.Regular, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic
    };

    internal static Bitmap Render(Options options, IList<OverlayRow> rows, float scale, bool editing)
    {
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
        var entries = new List<OverlayRow>(rows);
        if (editing) entries.Insert(0, new OverlayRow { Label = "", Value = "拖动浮窗" });
        if (entries.Count == 0) return null;

        FontStyle face;
        using (var family = ResolveFont(options.FontName, out face))
        using (var edge = stroke > 0 ? new Pen(Color.FromArgb(options.OutlineColor), stroke * 2) { LineJoin = LineJoin.Round } : null) {
            var paths = entries.Select(row => CreateText(row.Text, family, face, em)).ToArray();
            try {
                float columnWidth = Math.Max(Clamp(options.PanelWidth, 156, 640) * scale, em * 7);
                float maxText = paths.Max(path => path.GetBounds().Width);
                float maxTextHeight = paths.Max(path => path.GetBounds().Height);
                float lineHeight = Math.Max(maxTextHeight, em * 1.16f);
                int columns = mode == OverlayMode.Dashboard ? Math.Min(entries.Count, Clamp(options.Columns, 1, 4)) : 1;
                int rowCount = (entries.Count + columns - 1) / columns;
                float inset = padding + stroke;
                float cellWidth = mode == OverlayMode.Text ? Math.Min(columnWidth, Math.Max(1, maxText)) :
                    mode == OverlayMode.Dashboard ? columnWidth / columns : columnWidth;
                float graphHeight = mode == OverlayMode.Dashboard ? em * 1.6f :
                    mode == OverlayMode.Bars ? em * .35f : 0;
                float cellHeight = lineHeight + graphHeight + (mode == OverlayMode.Text ? 0 : padding);
                int width = (int)Math.Ceiling(inset * 2 + cellWidth * columns + gap * (columns - 1));
                int height = (int)Math.Ceiling(inset * 2 + cellHeight * rowCount + gap * (rowCount - 1));
                var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                try {
                    using (var graphics = Graphics.FromImage(image)) {
                        graphics.Clear(Color.Transparent);
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        if (!options.TextOnly || editing)
                            FillRound(graphics, new RectangleF(0, 0, width, height), 12 * scale, panel);
                        for (int i = 0; i < entries.Count; i++) {
                            float x = inset + (i % columns) * (cellWidth + gap);
                            float y = inset + (i / columns) * (cellHeight + gap);
                            var tile = new RectangleF(x, y, cellWidth, cellHeight);
                            if (mode != OverlayMode.Text) {
                                Color tileTint = Color.FromArgb(options.TextOnly && !editing ? panel.A : Math.Min(panel.A, (byte)185),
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
                foreach (var path in paths) path.Dispose();
            }
        }
    }

    static void DrawMeter(Graphics graphics, OverlayMode mode, RectangleF tile, double? value, Color color, float dpi)
    {
        float progress = value.HasValue ? (float)value.Value : 0;
        Color track = Color.FromArgb(82, color);
        if (mode == OverlayMode.Bars) {
            float left = tile.Left + 8 * dpi;
            float width = Math.Max(1, tile.Width - 16 * dpi);
            float height = 4 * dpi;
            float bottom = tile.Bottom - 7 * dpi;
            FillRound(graphics, new RectangleF(left, bottom - height, width, height), height / 2, track);
            if (progress > 0) FillRound(graphics,
                new RectangleF(left, bottom - height, width * progress, height), height / 2, color);
            return;
        }

        float diameter = Math.Min(tile.Width - 16 * dpi, Math.Max(16 * dpi, (tile.Height - 4 * dpi) * .85f));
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

    static void DrawText(Graphics target, GraphicsPath path, Color ink, Pen outline, OverlayTextAlignment alignment,
        float x, float y, float width, float height)
    {
        if (path.PointCount == 0) return;
        var bounds = path.GetBounds();
        float shrink = bounds.Width > width ? width / bounds.Width : 1;
        float textWidth = bounds.Width * shrink;
        float offset = alignment == OverlayTextAlignment.Right ? width - textWidth :
            alignment == OverlayTextAlignment.Center ? (width - textWidth) / 2 : 0;
        var state = target.Save();
        target.TranslateTransform(x + offset, y + Math.Max(0, (height - bounds.Height * shrink) / 2));
        target.ScaleTransform(shrink, shrink);
        target.TranslateTransform(-bounds.Left, -bounds.Top);
        if (outline != null) target.DrawPath(outline, path);
        using (var brush = new SolidBrush(ink)) target.FillPath(brush, path);
        target.Restore(state);
    }

    static GraphicsPath CreateText(string text, FontFamily family, FontStyle face, float em)
    {
        var path = new GraphicsPath();
        if (!string.IsNullOrWhiteSpace(text))
            path.AddString(text, family, (int)face, em, PointF.Empty, StringFormat.GenericDefault);
        return path;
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
