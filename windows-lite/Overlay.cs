using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class Overlay : Form
{
    const int Layered = 0x00080000;
    const int Transparent = 0x00000020;
    const int NoActivate = 0x08000000;
    static readonly FontStyle[] PreferredFontStyles = {
        FontStyle.Bold, FontStyle.Regular, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic
    };
    Options style;
    bool editing, painted;
    string current = "";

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
        MouseDown += (sender, args) => {
            if (!editing || args.Button != MouseButtons.Left) return;
            Native.ReleaseCapture();
            Native.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        };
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
        editing = enabled;
        painted = false;
        if (IsHandleCreated) RecreateHandle();
    }

    public void Style(Options options)
    {
        style = options;
        painted = false;
    }

    public void Display(string value)
    {
        string text = editing ? "拖动浮窗\n" + value : value;
        if (text != current) {
            current = text;
            painted = false;
        }
        if (text.Length == 0) { Hide(); return; }
        if (!Visible) Show();
        if (!painted) Draw();
    }

    void Draw()
    {
        if (style == null || current.Length == 0) return;
        float scale = DeviceDpi / 96f;
        float em = Math.Min(48, Math.Max(10, style.FontSize)) * scale * 96f / 72f;
        float outline = style.TextOutline ? Math.Min(6, Math.Max(1, style.OutlineWidth)) * scale : 0;
        int padding = (int)Math.Ceiling(7 * scale + outline);
        FontStyle drawingStyle;
        using (var family = ResolveFontFamily(style.FontName, out drawingStyle))
        using (var path = new GraphicsPath())
        using (var brush = new SolidBrush(Color.FromArgb(style.Text))) {
            path.AddString(current, family, (int)drawingStyle, em, PointF.Empty, StringFormat.GenericDefault);
            RectangleF bounds = path.GetBounds();
            int width = (int)Math.Ceiling(bounds.Width) + padding * 2;
            int height = (int)Math.Ceiling(bounds.Height) + padding * 2;
            using (var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb)) {
                using (var graphics = Graphics.FromImage(image)) {
                    graphics.Clear(style.TextOnly && !editing ? Color.Transparent : Color.FromArgb(27, 31, 38));
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.TranslateTransform(padding - bounds.Left, padding - bounds.Top);
                    if (outline > 0) {
                        using (var pen = new Pen(Color.FromArgb(style.OutlineColor), outline * 2) { LineJoin = LineJoin.Round })
                            graphics.DrawPath(pen, path);
                    }
                    graphics.FillPath(brush, path);
                }
                painted = LayeredBitmap.Apply(Handle, image);
            }
        }
    }

    static FontFamily ResolveFontFamily(string name, out FontStyle drawingStyle)
    {
        if (!string.IsNullOrWhiteSpace(name)) {
            FontFamily family = null;
            try {
                family = new FontFamily(name);
                foreach (FontStyle candidate in PreferredFontStyles) {
                    if (!family.IsStyleAvailable(candidate)) continue;
                    drawingStyle = candidate;
                    return family;
                }
            } catch (ArgumentException) { }
            if (family != null) family.Dispose();
        }

        var fallback = FontFamily.GenericSansSerif;
        drawingStyle = fallback.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
        return fallback;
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
        IntPtr window, IntPtr destination, IntPtr position, ref Size size, IntPtr source,
        ref Point origin, uint colorKey, ref Blend blend, uint flags);

    internal static bool Apply(IntPtr window, Bitmap image)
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
            return UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2);
        } finally {
            if (old != IntPtr.Zero && old != new IntPtr(-1)) SelectObject(dc, old);
            if (surface != IntPtr.Zero) DeleteObject(surface);
            DeleteDC(dc);
        }
    }
}
