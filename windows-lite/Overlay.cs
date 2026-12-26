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
    IList<OverlayRow> current = new OverlayRow[0];
    string fingerprint = "";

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

    public void Display(IList<OverlayRow> rows)
    {
        string next = string.Join("\n", rows.Select(row => row.Text + "\t" + row.Proportion));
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
        using (var image = OverlayStyle.Render(style, current, DeviceDpi / 96f, editing)) {
            if (image != null) painted = LayeredBitmap.Apply(Handle, image);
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
