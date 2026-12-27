using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class ItemSettings
{
    readonly CheckBox enabled = new CheckBox { Text = UiLanguage.Text("按独立显示项绘制"), AutoSize = true };
    readonly ListBox list = new ListBox { Height = 109, IntegralHeight = false, FormattingEnabled = true };
    readonly TextBox template = new TextBox { MaxLength = 200 };
    readonly ComboBox appearance = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox rule = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly NumericUpDown threshold = new NumericUpDown { Minimum = 0, Maximum = PortablePreset.MaximumThreshold, DecimalPlaces = 2 };
    readonly Button color = new Button { Text = UiLanguage.Text("显示颜色"), AutoSize = true };
    readonly Button alertColor = new Button { Text = UiLanguage.Text("提醒颜色"), AutoSize = true };
    readonly Button useDefault = new Button { Text = UiLanguage.Text("恢复默认色"), AutoSize = true };
    List<DisplayItem> items = new List<DisplayItem>();
    bool filling;
    internal event Action Changed;

    internal ItemSettings(TableLayoutPanel fields, DisplayProfile saved)
    {
        appearance.Items.AddRange(new object[] { UiLanguage.Text("文字"), UiLanguage.Text("条形"), UiLanguage.Text("仪表盘"), UiLanguage.Text("趋势") });
        rule.Items.AddRange(new object[] { UiLanguage.Text("关闭提醒"), UiLanguage.Text("达到或超过阈值"), UiLanguage.Text("等于或低于阈值") });
        var tokens = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 206, DropDownWidth = 330 };
        tokens.Items.AddRange(DisplayTemplate.Placeholders);
        tokens.SelectedIndex = 0;
        var insert = Button(UiLanguage.Text("插入占位符"), () => {
            if (Current == null) return;
            string token = ((DisplayTemplate.Placeholder)tokens.SelectedItem).Token;
            if (template.TextLength - template.SelectionLength + token.Length > template.MaxLength) return;
            template.SelectedText = token;
            template.Focus();
        });
        var add = Button(UiLanguage.Text("添加"), Add);
        var remove = Button(UiLanguage.Text("移除"), () => {
            int index = list.SelectedIndex;
            if (index < 0) return;
            items.RemoveAt(index);
            if (items.Count == 0) {
                filling = true;
                enabled.Checked = false;
                filling = false;
            }
            RefreshList(Math.Min(index, items.Count - 1));
            Changed?.Invoke();
        });
        var previous = Button(UiLanguage.Text("上移"), () => Move(-1));
        var next = Button(UiLanguage.Text("下移"), () => Move(1));
        var duplicate = Button(UiLanguage.Text("复制"), () => {
            if (Current == null || items.Count >= DisplayTemplate.MaxRows) return;
            int index = list.SelectedIndex + 1;
            items.Insert(index, Current.Copy());
            RefreshList(index);
            Changed?.Invoke();
        });

        SettingsShell.Row(fields, "", enabled);
        SettingsShell.Row(fields, "", list);
        SettingsShell.Row(fields, "", Group(add, duplicate, remove, previous, next));
        SettingsShell.Row(fields, UiLanguage.Text("文本模板"), template);
        SettingsShell.Row(fields, "", Group(tokens, insert));
        SettingsShell.Row(fields, "", new Label { Text = UiLanguage.Text(DisplayTemplate.WidthHint), AutoSize = true, MaximumSize = new Size(385, 0) });
        SettingsShell.Row(fields, UiLanguage.Text("显示样式"), appearance);
        SettingsShell.Row(fields, "", Group(color, alertColor, useDefault));
        SettingsShell.Row(fields, UiLanguage.Text("阈值提醒"), rule);
        SettingsShell.Row(fields, UiLanguage.Text("阈值"), threshold);
        SettingsShell.Row(fields, "", new Label { AutoSize = true, Text = UiLanguage.Text("图形与提醒使用本行第一个数值占位符。") });

        foreach (Button button in new[] { color, alertColor, useDefault }) SettingsShell.StyleButton(button, false);
        list.Format += (sender, e) => {
            var item = e.ListItem as DisplayItem;
            if (item != null) e.Value = appearance.Items[(int)item.Appearance] + "  " + item;
        };
        list.SelectedIndexChanged += (sender, e) => { if (!filling) ReadItem(); };
        template.TextChanged += (sender, e) => WriteItem();
        template.Leave += (sender, e) => { if (!filling && Current != null) RefreshList(list.SelectedIndex); };
        appearance.SelectedIndexChanged += (sender, e) => {
            if (filling) return;
            WriteItem();
            RefreshList(list.SelectedIndex);
        };
        rule.SelectedIndexChanged += (sender, e) => WriteItem();
        threshold.ValueChanged += (sender, e) => WriteItem();
        enabled.CheckedChanged += (sender, e) => {
            if (filling) return;
            if (enabled.Checked && items.Count == 0) {
                items = DisplayPreset.BuiltIn()[0].Profile.Items;
                RefreshList(0);
            }
            Changed?.Invoke();
        };
        color.Click += (sender, e) => ChooseColor(false);
        alertColor.Click += (sender, e) => ChooseColor(true);
        useDefault.Click += (sender, e) => {
            if (Current == null) return;
            Current.Color = Current.AlertColor = null;
            ReadItem();
            Changed?.Invoke();
        };
        Restore(saved);
    }

    internal bool Enabled { get { return enabled.Checked; } set { enabled.Checked = value; } }
    internal List<DisplayItem> Snapshot() { return DisplayProfile.CopyItems(items); }
    DisplayItem Current { get { return list.SelectedIndex >= 0 && list.SelectedIndex < items.Count ? items[list.SelectedIndex] : null; } }

    internal void Restore(DisplayProfile profile)
    {
        filling = true;
        enabled.Checked = profile.HasIndependentItems;
        items = DisplayProfile.CopyItems(profile.Items);
        filling = false;
        RefreshList(items.Count != 0 ? 0 : -1);
    }

    void Add()
    {
        if (items.Count >= DisplayTemplate.MaxRows) return;
        items.Add(new DisplayItem());
        RefreshList(items.Count - 1);
        Changed?.Invoke();
    }

    void Move(int step)
    {
        int index = list.SelectedIndex, destination = index + step;
        if (index < 0 || destination < 0 || destination >= items.Count) return;
        var item = items[index];
        items.RemoveAt(index);
        items.Insert(destination, item);
        RefreshList(destination);
        Changed?.Invoke();
    }

    void RefreshList(int selected)
    {
        filling = true;
        list.BeginUpdate();
        list.Items.Clear();
        list.Items.AddRange(items.ToArray());
        list.SelectedIndex = selected;
        list.EndUpdate();
        filling = false;
        ReadItem();
    }

    void ReadItem()
    {
        filling = true;
        DisplayItem item = Current;
        template.Enabled = appearance.Enabled = rule.Enabled = color.Enabled = alertColor.Enabled = useDefault.Enabled = item != null;
        template.Text = item?.Template ?? "";
        appearance.SelectedIndex = item == null ? -1 : (int)item.Appearance;
        rule.SelectedIndex = item == null ? -1 : (int)item.ThresholdRule;
        threshold.Value = item?.Threshold ?? 0;
        threshold.Enabled = item != null && item.ThresholdRule != ThresholdRule.None;
        color.Text = item?.Color == null ? UiLanguage.Text("显示颜色") : UiLanguage.Text("显示色 #") + (item.Color.Value & 0xffffff).ToString("X6");
        alertColor.Text = item?.AlertColor == null ? UiLanguage.Text("提醒颜色") : UiLanguage.Text("提醒色 #") + (item.AlertColor.Value & 0xffffff).ToString("X6");
        filling = false;
    }

    void WriteItem()
    {
        if (filling || Current == null) return;
        Current.Template = template.Text;
        Current.Appearance = (ItemAppearance)Math.Max(0, appearance.SelectedIndex);
        Current.ThresholdRule = (ThresholdRule)Math.Max(0, rule.SelectedIndex);
        Current.Threshold = threshold.Value;
        threshold.Enabled = Current.ThresholdRule != ThresholdRule.None;
        Changed?.Invoke();
    }

    void ChooseColor(bool alert)
    {
        var item = Current;
        if (item == null) return;
        int? saved = alert ? item.AlertColor : item.Color;
        using (var dialog = new ColorDialog { Color = saved.HasValue ? Color.FromArgb(saved.Value) : Color.White }) {
            if (dialog.ShowDialog(list.FindForm()) != DialogResult.OK) return;
            if (alert) item.AlertColor = dialog.Color.ToArgb();
            else item.Color = dialog.Color.ToArgb();
        }
        ReadItem();
        Changed?.Invoke();
    }

    internal static Button Button(string label, Action call)
    {
        var button = new Button { Text = label, AutoSize = true };
        SettingsShell.StyleButton(button, false);
        button.Click += (sender, e) => call();
        return button;
    }

    internal static FlowLayoutPanel Group(params Control[] controls)
    {
        var group = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        group.Controls.AddRange(controls);
        return group;
    }
}

internal sealed class PresetSettings
{
    readonly ComboBox choices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TextBox name = new TextBox { MaxLength = 30 };
    readonly Label status = new Label { AutoSize = true, Text = UiLanguage.Text("预设先应用到草稿，保存后才写入。") };
    readonly DisplayPreset[] builtIn = DisplayPreset.BuiltIn();
    readonly List<DisplayPreset> saved;
    internal event Action<DisplayProfile> Apply;
    internal Func<DisplayProfile> Capture;

    internal PresetSettings(TableLayoutPanel fields, Options options)
    {
        saved = DisplayPreset.CopySaved(options.Presets);
        SettingsShell.Row(fields, UiLanguage.Text("选择预设"), choices);
        SettingsShell.Row(fields, "", ItemSettings.Group(
            ItemSettings.Button(UiLanguage.Text("应用到预览"), ApplySelected), ItemSettings.Button(UiLanguage.Text("移除自定义预设"), Remove)));
        SettingsShell.Row(fields, UiLanguage.Text("新预设名称"), name);
        SettingsShell.Row(fields, "", ItemSettings.Button(UiLanguage.Text("将当前显示存为预设"), Store));
        SettingsShell.Row(fields, "", ItemSettings.Group(
            ItemSettings.Button(UiLanguage.Text("导入 JSON…"), Import), ItemSettings.Button(UiLanguage.Text("导出当前…"), Export)));
        SettingsShell.Row(fields, "", status);
        Refresh(0);
    }

    internal List<DisplayPreset> Snapshot() { return DisplayPreset.CopySaved(saved); }

    void Import()
    {
        using (var dialog = new OpenFileDialog { Filter = "Frame Meter JSON (*.json)|*.json", CheckFileExists = true }) {
            if (dialog.ShowDialog(choices.FindForm()) != DialogResult.OK || Capture == null) return;
            try {
                DisplayProfile profile = PortablePreset.Read(dialog.FileName, Capture(), out var title, out var unavailable);
                Apply?.Invoke(profile);
                var options = new Options();
                profile.CopyInto(options);
                string[] missing = unavailable.Concat(new DisplayTemplate(options).UnknownTokens()).Distinct().Take(4).ToArray();
                status.Text = UiLanguage.Format("已预览「{0}」，保存后应用。", title) +
                    (missing.Length == 0 ? "" : " " + UiLanguage.Text("不可用指标：") + " " + string.Join(", ", missing));
            } catch (InvalidDataException error) { status.Text = error.Message; }
              catch (IOException error) { status.Text = error.Message; }
              catch (UnauthorizedAccessException) { status.Text = UiLanguage.Text("无法读取该文件。"); }
        }
    }

    void Export()
    {
        using (var dialog = new SaveFileDialog { Filter = "Frame Meter JSON (*.json)|*.json",
            FileName = "Frame Meter Display.json", AddExtension = true }) {
            if (dialog.ShowDialog(choices.FindForm()) != DialogResult.OK || Capture == null) return;
            try {
                byte[] data = PortablePreset.Encode(Capture(), "Frame Meter Display");
                SettingsStore.WriteAtomically(dialog.FileName, output => output.Write(data, 0, data.Length));
                status.Text = UiLanguage.Text("已导出当前显示草稿。");
            } catch (InvalidDataException error) { status.Text = error.Message; }
              catch (IOException error) { status.Text = error.Message; }
              catch (UnauthorizedAccessException) { status.Text = UiLanguage.Text("无法写入该文件。"); }
        }
    }

    void Refresh(int index)
    {
        choices.Items.Clear();
        choices.Items.AddRange(builtIn.Select(preset => (object)UiLanguage.Text(preset.Name))
            .Concat(saved.Select(preset => (object)preset.Name)).ToArray());
        choices.SelectedIndex = Math.Min(index, choices.Items.Count - 1);
    }

    void ApplySelected()
    {
        int index = choices.SelectedIndex;
        if (index < 0) return;
        DisplayPreset preset = index < builtIn.Length ? builtIn[index] : saved[index - builtIn.Length];
        Apply?.Invoke(preset.Profile.Snapshot());
        status.Text = UiLanguage.Format("正在预览「{0}」。", index < builtIn.Length ? UiLanguage.Text(preset.Name) : preset.Name);
    }

    void Store()
    {
        string title = name.Text.Trim();
        if (title.Length == 0 || builtIn.Concat(saved).Any(preset =>
            string.Equals(preset.Name, title, StringComparison.CurrentCultureIgnoreCase))) {
            status.Text = UiLanguage.Text("请填写不重名的预设名称。");
            return;
        }
        if (saved.Count >= 30) { status.Text = UiLanguage.Text("最多保存 30 个自定义预设。"); return; }
        DisplayProfile current = Capture?.Invoke();
        if (current == null) return;
        saved.Add(new DisplayPreset { Name = title, Profile = current });
        name.Clear();
        Refresh(builtIn.Length + saved.Count - 1);
        status.Text = UiLanguage.Text("已加入草稿，点保存后写入。");
    }

    void Remove()
    {
        int index = choices.SelectedIndex - builtIn.Length;
        if (index < 0 || index >= saved.Count) { status.Text = UiLanguage.Text("请选择自定义预设。"); return; }
        saved.RemoveAt(index);
        Refresh(0);
        status.Text = UiLanguage.Text("已从草稿移除，取消可恢复。");
    }
}
