using System;
using System.Drawing;

internal sealed class ItemGrid
{
    internal readonly RectangleF[] Cells;
    internal readonly float Height;

    internal ItemGrid(float width, float gap, int columns, float headerHeight, float[] heights)
    {
        Cells = new RectangleF[heights.Length];
        float y = headerHeight;
        if (heights.Length == 0) { Height = y; return; }

        columns = Math.Max(1, Math.Min(columns, heights.Length));
        gap = Math.Min(gap, Math.Max(0, (width - columns) / Math.Max(1, columns - 1)));
        float cellWidth = (width - gap * (columns - 1)) / columns;
        if (headerHeight > 0) y += gap;
        for (int first = 0; first < heights.Length; first += columns) {
            if (first > 0) y += gap;
            float rowHeight = 0;
            for (int i = first; i < Math.Min(first + columns, heights.Length); i++) {
                Cells[i] = new RectangleF((i - first) * (cellWidth + gap), y, cellWidth, heights[i]);
                rowHeight = Math.Max(rowHeight, heights[i]);
            }
            y += rowHeight;
        }
        Height = y;
    }
}
