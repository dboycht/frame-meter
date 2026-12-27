using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal sealed class PreviewSurface : Control
{
    Options options;
    IList<OverlayRow> rows;
    string fingerprint;

    internal PreviewSurface()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(33, 41, 52);
        AccessibleName = UiLanguage.Text("浮窗实时预览");
        TabStop = false;
        ResizeRedraw = true;
    }

    internal void UpdateView(Options style, IList<OverlayRow> data)
    {
        string key = string.Join("\n", data.Select(row => row.Fingerprint));
        if (style == options && key == fingerprint) return;
        rows = data;
        options = style;
        fingerprint = key;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        var graphics = args.Graphics;
        float dpi = DeviceDpi / 96f;
        float margin = 12 * dpi;
        using (var dots = new SolidBrush(Color.FromArgb(62, 73, 90))) {
            int step = Math.Max(9, (int)(14 * dpi));
            for (int y = step; y < Height; y += step)
                for (int x = step; x < Width; x += step)
                    graphics.FillRectangle(dots, x, y, 1, 1);
        }
        if (options == null || rows == null || rows.Count == 0) {
            TextRenderer.DrawText(graphics, UiLanguage.Text("当前无显示项"), Font, ClientRectangle, Color.FromArgb(191, 204, 217),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        if (Width <= margin * 2 || Height <= margin * 2) return;
        using (Bitmap preview = OverlayStyle.Render(options, rows, dpi, out _)) {
            if (preview == null) return;
            float factor = Math.Min(1, Math.Min((Width - 2 * margin) / preview.Width, (Height - 2 * margin) / preview.Height));
            float width = preview.Width * factor, height = preview.Height * factor;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(preview, (Width - width) / 2, (Height - height) / 2, width, height);
        }
    }
}

internal sealed class SettingsShell : Form
{
    const int InitialClientHeight = 620;
    static readonly Color Ink = Color.FromArgb(28, 41, 58);
    static readonly Color Muted = Color.FromArgb(74, 91, 109);
    static readonly Color Accent = Color.FromArgb(26, 86, 174);
    static readonly Color NavBackground = Color.FromArgb(234, 241, 250);
    readonly Font titleFont, bodyFont;
    readonly Panel content;
    readonly FlowLayoutPanel sidebar;
    readonly List<TableLayoutPanel> pages = new List<TableLayoutPanel>();
    readonly List<Button> navigation = new List<Button>();
    int aboutPage;
    internal readonly FlowLayoutPanel Footer;
    internal readonly PreviewSurface Preview = new PreviewSurface { Dock = DockStyle.Fill };

    internal SettingsShell(Icon icon)
    {
        Text = "Frame Meter Lite";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.Sizable;
        ClientSize = new Size(1000, InitialClientHeight);
        MinimumSize = new Size(820, 475);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        BackColor = Color.White;
        ForeColor = Ink;
        Font = bodyFont = new Font("Segoe UI", 9.5f);
        titleFont = new Font(Font.FontFamily, 17, FontStyle.Bold);

        var body = new Panel { Dock = DockStyle.Fill, Size = ClientSize };
        content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 20, 22, 12), AutoScroll = true };
        sidebar = new FlowLayoutPanel {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Left, Width = 160,
            Padding = new Padding(12, 19, 12, 12), BackColor = NavBackground
        };
        Footer = new FlowLayoutPanel {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            BackColor = Color.FromArgb(242, 246, 250), Height = 56, Padding = new Padding(12, 9, 12, 0)
        };
        var split = new SplitContainer {
            Dock = DockStyle.Fill, Orientation = Orientation.Vertical, Size = new Size(840, 564),
            SplitterWidth = 6, SplitterDistance = 564, Panel1MinSize = 320, Panel2MinSize = 180,
            BackColor = Color.FromArgb(232, 239, 248), TabStop = false
        };
        split.Panel1.Controls.Add(content);
        var previewPane = split.Panel2;
        previewPane.Padding = new Padding(14, 20, 14, 17);
        previewPane.BackColor = Color.FromArgb(244, 247, 251);
        var previewTitle = new Label { Text = UiLanguage.Text("实时预览"), Dock = DockStyle.Top, Height = 27, ForeColor = Ink };
        var previewHelp = new Label {
            Text = UiLanguage.Text("在桌面上拖动浮窗移动，拖动边框调整大小。"), Dock = DockStyle.Bottom, Height = 37,
            ForeColor = Muted, TextAlign = ContentAlignment.MiddleLeft
        };
        previewPane.Controls.Add(Preview);
        previewPane.Controls.Add(previewHelp);
        previewPane.Controls.Add(previewTitle);

        var brand = new Panel { Width = 136, Height = 48, Margin = new Padding(0, 0, 0, 14) };
        var mark = new PictureBox { Image = icon.ToBitmap(), Size = new Size(28, 28),
            SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(3, 3) };
        brand.Controls.Add(mark);
        brand.Controls.Add(new Label {
            Text = "Frame\r\nMeter Lite", AccessibleName = "Frame Meter Lite",
            Location = new Point(36, 1), Size = new Size(100, 45),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom,
            TextAlign = ContentAlignment.MiddleLeft
        });
        sidebar.Controls.Add(brand);
        Disposed += (sender, args) => { mark.Image.Dispose(); titleFont.Dispose(); bodyFont.Dispose(); };

        body.Controls.Add(split);
        body.Controls.Add(sidebar);
        Controls.Add(body);
        Controls.Add(Footer);
    }

    internal void GrowEditorWithWindow(TextBox editor, int initialHeight)
    {
        void ResizeEditor(object sender, EventArgs args)
        {
            float scale = DeviceDpi / 96f;
            int extraHeight = Math.Max(0, ClientSize.Height - (int)Math.Round(InitialClientHeight * scale));
            editor.Height = (int)Math.Round(initialHeight * scale) + extraHeight;
        }

        ClientSizeChanged += ResizeEditor;
        Shown += ResizeEditor;
    }

    internal TableLayoutPanel Page(string name)
    {
        var table = new TableLayoutPanel {
            Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Visible = false
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var title = new Label { Text = name, Font = titleFont, AutoSize = true, Margin = new Padding(0, 0, 0, 15) };
        table.Controls.Add(title, 0, 0);
        table.SetColumnSpan(title, 2);
        table.RowCount = 1;
        content.Controls.Add(table);
        pages.Add(table);

        int index = navigation.Count;
        var button = new Button { Text = name, TextAlign = ContentAlignment.MiddleLeft,
            Width = 136, Height = 37, Margin = new Padding(0, 0, 0, 4) };
        StyleButton(button, false);
        button.FlatAppearance.BorderSize = 0;
        sidebar.Controls.Add(button);
        navigation.Add(button);
        button.Click += (sender, args) => SelectPage(index);
        return table;
    }

    internal void SelectPage(int index)
    {
        content.SuspendLayout();
        for (int i = 0; i < pages.Count; i++) {
            bool selected = i == index;
            pages[i].Visible = selected;
            navigation[i].BackColor = selected ? Color.FromArgb(212, 229, 251) : NavBackground;
            navigation[i].ForeColor = selected ? Accent : Ink;
        }
        content.AutoScrollPosition = Point.Empty;
        content.ResumeLayout(true);
    }

    internal static void Row(TableLayoutPanel fields, string name, Control editor)
    {
        int index = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editor.Margin = new Padding(0, 5, 0, 5);
        editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        if (string.IsNullOrEmpty(name)) {
            fields.Controls.Add(editor, 0, index);
            fields.SetColumnSpan(editor, 2);
        } else {
            fields.Controls.Add(new Label { Text = name, Anchor = AnchorStyles.Left,
                AutoSize = true, Margin = new Padding(0, 3, 7, 3) }, 0, index);
            editor.AccessibleName = editor.AccessibleName ?? name;
            fields.Controls.Add(editor, 1, index);
        }
    }

    internal void About(Icon icon)
    {
        aboutPage = pages.Count;
        var table = Page(UiLanguage.Text("关于"));
        var mark = new PictureBox { Image = icon.ToBitmap(), Height = 50, SizeMode = PictureBoxSizeMode.Zoom };
        Disposed += (sender, args) => mark.Image.Dispose();
        Row(table, "", mark);
        var assembly = Assembly.GetExecutingAssembly();
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        string version = info == null ? assembly.GetName().Version.ToString(3) : info.InformationalVersion;
        Row(table, "", new Label { Text = "Frame Meter Lite  " + version, Font = titleFont, AutoSize = true });
        Row(table, "", new Label { Text = UiLanguage.Text("Windows x64 游戏帧率与系统性能浮窗"), ForeColor = Muted, AutoSize = true });
        Row(table, UiLanguage.Text("作者"), new Label { Text = "Mizuki（@dboycht）", AutoSize = true });
        const string repository = "https://github.com/dboycht/frame-meter";
        var source = new LinkLabel { Text = repository, AutoSize = true, LinkColor = Accent, TabStop = true };
        source.LinkClicked += (sender, args) => {
            try {
                using (var browser = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(repository) { UseShellExecute = true })) { }
            } catch (System.ComponentModel.Win32Exception) {
                MessageBox.Show(this, UiLanguage.Text("无法打开浏览器。仓库地址：") + "\n" + repository, "Frame Meter Lite",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
        Row(table, UiLanguage.Text("项目仓库"), source);
        Row(table, "", new Label { Text = UiLanguage.Text("帧率采集由 Intel PresentMon 提供。"), ForeColor = Muted, AutoSize = true });
    }

    internal void ShowAbout() { SelectPage(aboutPage); }

    internal static void StyleButton(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Accent : Color.FromArgb(245, 248, 252);
        button.ForeColor = primary ? Color.White : Ink;
        button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(204, 216, 231);
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(20, 72, 153) : Color.FromArgb(228, 238, 252);
        button.Padding = new Padding(6, 2, 6, 2);
        button.MinimumSize = new Size(0, 31);
    }
}
