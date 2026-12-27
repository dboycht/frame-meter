using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class Overlay : Form
{
    const int Layered = 0x00080000;
    const int Transparent = 0x00000020;
    const int NoActivate = 0x08000000;
    Options style;
    bool editing, painted;
    bool dragging;
    OverlayFrame frame;
    Size contentSize;
    int minimumHeight, dragMinimumHeight;
    Point dragOrigin, lastPointer;
    Rectangle dragBounds;
    ResizeEdge dragEdges;
    float dragScale;
    IList<OverlayRow> current = new OverlayRow[0];
    string fingerprint = "";
    internal Point ContentLocation { get; set; }
    internal event Action<int?, int?> FrameResized;

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DpiChanged += (sender, args) => {
            painted = false;
            if (Visible) BeginInvoke((Action)(() => { if (!IsDisposed && Visible) Draw(); }));
        };
        MouseDown += BeginDrag;
        MouseMove += MoveDrag;
        MouseUp += (sender, args) => { if (args.Button == MouseButtons.Left) Capture = false; };
        MouseCaptureChanged += (sender, args) => { if (!Capture) dragging = false; };
    }

    protected override bool ShowWithoutActivation { get { return !editing; } }

    protected override CreateParams CreateParams
    {
        get {
            CreateParams parameters = base.CreateParams;
            parameters.ExStyle |= Layered;
            if (!editing) parameters.ExStyle |= NoActivate | Transparent;
            return parameters;
        }
    }

    public void Edit(bool enabled)
    {
        if (editing == enabled) return;
        if (Capture) Capture = false;
        editing = enabled;
        Cursor = Cursors.Default;
        painted = false;
        if (IsHandleCreated) RecreateHandle();
    }

    public void Style(Options options)
    {
        style = options;
        painted = false;
    }

    public void Display(IList<OverlayRow> rows)
    {
        string next = string.Join("\n", rows.Select(row => row.Fingerprint));
        current = rows;
        if (next != fingerprint) {
            fingerprint = next;
            painted = false;
        }
        if (rows.Count == 0 && !editing) { Hide(); return; }
        if (!Visible) Show();
        if (!painted) Draw();
    }

    void Draw()
    {
        if (style == null) return;
        float scale = Math.Max(1, DeviceDpi / 96f);
        using (var image = OverlayStyle.Render(style, current, scale, out minimumHeight)) {
            if (!editing) {
                if (image != null) painted = LayeredBitmap.Apply(Handle, image, ContentLocation);
                return;
            }

            if (image == null) minimumHeight = OverlayFrame.Pixels(24, scale);
            contentSize = image?.Size ?? new Size(
                OverlayFrame.Pixels(OverlayStyle.Clamp(style.PanelWidth, DisplayProfile.MinPanelWidth, DisplayProfile.MaxPanelWidth), scale),
                Math.Max(minimumHeight, OverlayFrame.Pixels(OverlayStyle.Clamp(style.PanelHeight, 0, DisplayProfile.MaxPanelHeight), scale)));
            var bounds = new Rectangle(ContentLocation, contentSize);
            frame = new OverlayFrame(bounds, Screen.FromRectangle(bounds).Bounds, scale);
            using (var decorated = DrawFrame(image, frame, scale))
                painted = LayeredBitmap.Apply(Handle, decorated, frame.Window.Location);
        }
    }

    void BeginDrag(object sender, MouseEventArgs args)
    {
        if (!editing || !painted || args.Button != MouseButtons.Left) return;
        dragEdges = frame.EdgeAt(args.Location);
        if (dragEdges == ResizeEdge.None && !frame.Content.Contains(args.Location) && !frame.Handle.Contains(args.Location)) return;
        dragOrigin = lastPointer = System.Windows.Forms.Cursor.Position;
        dragBounds = new Rectangle(ContentLocation, contentSize);
        dragMinimumHeight = minimumHeight;
        dragScale = Math.Max(1, DeviceDpi / 96f);
        dragging = true;
        Capture = true;
    }

    void MoveDrag(object sender, MouseEventArgs args)
    {
        if (!editing) return;
        if (!dragging) {
            Cursor = CursorFor(frame.EdgeAt(args.Location));
            return;
        }
        Point pointer = System.Windows.Forms.Cursor.Position;
        if (pointer == lastPointer) return;
        lastPointer = pointer;
        var delta = new Point(pointer.X - dragOrigin.X, pointer.Y - dragOrigin.Y);
        if (dragEdges == ResizeEdge.None) {
            ContentLocation = Point.Add(dragBounds.Location, new Size(delta));
            Draw();
            return;
        }
        ContentLocation = OverlayFrame.Resize(dragBounds, delta, dragEdges, dragMinimumHeight, dragScale,
            out var width, out var height);
        FrameResized?.Invoke(width, height);
    }

    static Cursor CursorFor(ResizeEdge edges)
    {
        switch (edges) {
        case ResizeEdge.Left:
        case ResizeEdge.Right: return Cursors.SizeWE;
        case ResizeEdge.Top:
        case ResizeEdge.Bottom: return Cursors.SizeNS;
        case ResizeEdge.Left | ResizeEdge.Top:
        case ResizeEdge.Right | ResizeEdge.Bottom: return Cursors.SizeNWSE;
        case ResizeEdge.Right | ResizeEdge.Top:
        case ResizeEdge.Left | ResizeEdge.Bottom: return Cursors.SizeNESW;
        default: return Cursors.SizeAll;
        }
    }

    static Bitmap DrawFrame(Bitmap content, OverlayFrame frame, float scale)
    {
        var image = new Bitmap(frame.Window.Width, frame.Window.Height, PixelFormat.Format32bppPArgb);
        try {
            using (var graphics = Graphics.FromImage(image))
            using (var tint = new SolidBrush(Color.FromArgb(45, 19, 34, 58)))
            using (var border = new Pen(Color.FromArgb(127, 190, 255), Math.Max(1, scale)))
            using (var grip = new SolidBrush(Color.White))
            using (var handle = new SolidBrush(Color.FromArgb(34, 61, 95)))
            using (var font = new Font("Segoe UI", 12 * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter }) {
                var area = frame.Content;
                graphics.FillRectangle(tint, Rectangle.Inflate(area, frame.Grip, frame.Grip));
                if (content != null) graphics.DrawImageUnscaled(content, area.Location);
                graphics.DrawRectangle(border, area.X, area.Y, area.Width, area.Height);
                int half = Math.Max(2, OverlayFrame.Pixels(3, scale));
                int middleX = area.Left + area.Width / 2, middleY = area.Top + area.Height / 2;
                var handles = new[] {
                    new Point(area.Left, area.Top), new Point(middleX, area.Top), new Point(area.Right, area.Top),
                    new Point(area.Left, middleY), new Point(area.Right, middleY),
                    new Point(area.Left, area.Bottom), new Point(middleX, area.Bottom), new Point(area.Right, area.Bottom)
                };
                foreach (var center in handles) {
                    var square = new Rectangle(center.X - half, center.Y - half, half * 2, half * 2);
                    graphics.FillRectangle(grip, square);
                    graphics.DrawRectangle(border, square);
                }
                string label = UiLanguage.Text("拖动浮窗");
                int width = Math.Min(frame.Handle.Width, (int)Math.Ceiling(graphics.MeasureString(label, font).Width) + 2 * frame.Grip);
                var tag = new Rectangle(frame.Handle.X, frame.Handle.Y, width, frame.Handle.Height);
                graphics.FillRectangle(handle, tag);
                graphics.DrawString(label, font, grip, tag, format);
            }
            return image;
        } catch {
            image.Dispose();
            throw;
        }
    }

}

static class LayeredBitmap
{
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Depth;
        public uint Compression, ImageSize;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blend
    {
        public byte Operation, Flags, Alpha, Format;
    }

    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(
        IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(
        IntPtr window, IntPtr destination, ref Point position, ref Size size, IntPtr source,
        ref Point origin, uint colorKey, ref Blend blend, uint flags);

    internal static bool Apply(IntPtr window, Bitmap image, Point position)
    {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        IntPtr surface = IntPtr.Zero, old = IntPtr.Zero;
        try {
            var header = new BitmapHeader {
                Size = (uint)Marshal.SizeOf(typeof(BitmapHeader)), Width = image.Width, Height = -image.Height,
                Planes = 1, Depth = 32
            };
            IntPtr pixels;
            surface = CreateDIBSection(dc, ref header, 0, out pixels, IntPtr.Zero, 0);
            if (surface == IntPtr.Zero) return false;
            old = SelectObject(dc, surface);
            if (old == IntPtr.Zero || old == new IntPtr(-1)) return false;

            var buffer = new byte[image.Width * 4];
            var data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try {
                for (int row = 0; row < image.Height; row++) {
                    Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), buffer, 0, buffer.Length);
                    Marshal.Copy(buffer, 0, IntPtr.Add(pixels, row * buffer.Length), buffer.Length);
                }
            } finally { image.UnlockBits(data); }

            var size = image.Size;
            var origin = Point.Empty;
            var blend = new Blend { Alpha = 255, Format = 1 };
            return UpdateLayeredWindow(window, IntPtr.Zero, ref position, ref size, dc, ref origin, 0, ref blend, 2);
        } finally {
            if (old != IntPtr.Zero && old != new IntPtr(-1)) SelectObject(dc, old);
            if (surface != IntPtr.Zero) DeleteObject(surface);
            DeleteDC(dc);
        }
    }
}
