using System;
using System.Drawing;

[Flags]
internal enum ResizeEdge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

internal struct OverlayFrame
{
    internal readonly Rectangle Window, Content, Handle;
    internal readonly int Grip;

    internal OverlayFrame(Rectangle screenContent, Rectangle screen, float scale)
    {
        Grip = Pixels(6, scale);
        int handleHeight = Pixels(24, scale);
        int handleSpace = handleHeight + Grip;
        int editWidth = Math.Max(screenContent.Width, Pixels(112, scale));
        bool handleBelow = screenContent.Top + screenContent.Height / 2 < screen.Top + screen.Height / 2;
        Window = new Rectangle(screenContent.Left - Grip, screenContent.Top - Grip - (handleBelow ? 0 : handleSpace),
            editWidth + 2 * Grip, screenContent.Height + 2 * Grip + handleSpace);
        Content = new Rectangle(screenContent.Left - Window.Left, screenContent.Top - Window.Top,
            screenContent.Width, screenContent.Height);
        Handle = new Rectangle(Content.Left, handleBelow ? Content.Bottom + 2 * Grip : 0, editWidth, handleHeight);
    }

    internal ResizeEdge EdgeAt(Point point)
    {
        var area = Rectangle.Inflate(Content, Grip, Grip);
        if (!area.Contains(point)) return ResizeEdge.None;
        int x = point.X - Content.Left;
        int y = point.Y - Content.Top;
        var horizontal = x < Grip ? ResizeEdge.Left : x >= Content.Width - Grip ? ResizeEdge.Right : ResizeEdge.None;
        var vertical = y < Grip ? ResizeEdge.Top : y >= Content.Height - Grip ? ResizeEdge.Bottom : ResizeEdge.None;
        return horizontal | vertical;
    }

    internal static int Pixels(int logical, float scale) { return (int)Math.Ceiling(logical * scale); }

    internal static Point Resize(Rectangle original, Point delta, ResizeEdge edges, int minimumHeight, float scale,
        out int? width, out int? height)
    {
        var location = original.Location;
        width = height = null;
        if ((edges & (ResizeEdge.Left | ResizeEdge.Right)) != 0) {
            bool left = (edges & ResizeEdge.Left) != 0;
            int desired = (int)Math.Round((original.Width + (left ? -delta.X : delta.X)) / scale);
            width = OverlayStyle.Clamp(desired, DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth);
            if (left) location.X = original.Right - Pixels(width.Value, scale);
        }
        if ((edges & (ResizeEdge.Top | ResizeEdge.Bottom)) != 0) {
            bool top = (edges & ResizeEdge.Top) != 0;
            int desired = (int)Math.Round((original.Height + (top ? -delta.Y : delta.Y)) / scale);
            height = OverlayStyle.Clamp(desired, 1, DisplayProfile.MaxPanelHeight);
            if (top) location.Y = original.Bottom - Math.Max(minimumHeight, Pixels(height.Value, scale));
        }
        return location;
    }
}
