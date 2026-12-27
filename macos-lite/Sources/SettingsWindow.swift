import AppKit
import UniformTypeIdentifiers

private final class ScrollDocument: NSView {
    override var isFlipped: Bool { true }
}

final class SettingsWindow: NSWindowController, NSWindowDelegate, NSTextViewDelegate {
    var onPreview: ((Preferences) -> Void)?
    var onSave: ((Preferences) throws -> Void)?
    var onClose: ((Bool) -> Void)?
    var onResetPosition: (() -> Void)?
    let preview = DashboardView(preview: true)

    private var draft: Preferences
    private var saved = false
    private let style = NSPopUpButton()
    private let family = NSPopUpButton()
    private var families: [String] = []
    private let fontPointSize = NSSlider(value: 18, minValue: 10, maxValue: 42, target: nil, action: nil)
    private let width = NSSlider(value: 345, minValue: 185, maxValue: 560, target: nil, action: nil)
    private let opacity = NSSlider(value: 88, minValue: 20, maxValue: 100, target: nil, action: nil)
    private let spacing = NSSlider(value: 7, minValue: 2, maxValue: 24, target: nil, action: nil)
    private let refresh = NSSlider(value: 1000, minValue: 500, maxValue: 3000, target: nil, action: nil)
    private let history = NSButton(checkboxWithTitle: "显示微型趋势线", target: nil, action: nil)
    private let historyLength = NSSlider(value: 30, minValue: 10, maxValue: 120, target: nil, action: nil)
    private let presets = NSPopUpButton()
    private let itemEditor = DisplayItemEditor()
    private let presetStatus = NSTextField(wrappingLabelWithString: "选中预设并应用，可在保存前继续修改。")
    private let columns = NSPopUpButton()
    private let itemColumns = NSPopUpButton()
    private let transparent = NSButton(checkboxWithTitle: "透明底板", target: nil, action: nil)
    private let foreground = NSColorWell()
    private let accent = NSColorWell()
    private let background = NSColorWell()
    private let template = NSTextView()
    private let tokens = NSPopUpButton()
    private let templateStatus = NSTextField(wrappingLabelWithString: "")
    private var checks: [(Metric, NSButton)] = []
    private var sliderLabels: [(NSSlider, NSTextField, String)] = []

    init(_ preferences: Preferences) {
        draft = preferences
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 750, height: 530),
                              styleMask: [.titled, .closable, .resizable],
                              backing: .buffered, defer: false)
        super.init(window: window)
        window.title = "Frame Meter Lite 设置"
        window.delegate = self
        window.minSize = NSSize(width: 650, height: 470)
        window.isReleasedWhenClosed = false
        window.center()
        construct(window)
    }

    required init?(coder: NSCoder) { nil }

    private func construct(_ window: NSWindow) {
        let tabs = NSTabView()
        let appearance = NSStackView()
        let editor = NSStackView()
        let items = NSStackView()
        let metrics = NSStackView()
        let presetPage = NSStackView()
        addPage("外观", appearance, to: tabs)
        addPage("显示模板", editor, to: tabs)
        addPage("独立显示项", items, to: tabs)
        addPage("监控指标", metrics, to: tabs)
        addPage("显示预设", presetPage, to: tabs)
        itemColumns.addItems(withTitles: ["沿用原有布局", "一列", "两列", "三列", "四列"])
        items.addArrangedSubview(row("独立项列数", itemColumns))
        itemEditor.attach(to: items)
        itemEditor.onChange = { [weak self] in self?.update() }

        style.addItems(withTitles: OverlayMode.allCases.map(\.title))
        style.selectItem(at: OverlayMode.allCases.firstIndex(of: draft.mode) ?? 0)
        families = NSFontManager.shared.availableFontFamilies
        columns.addItems(withTitles: ["一列", "两列", "三列"])
        appearance.addArrangedSubview(row("显示样式", style))
        appearance.addArrangedSubview(row("字体", family))
        slider("字号", fontPointSize, " pt", on: appearance)
        appearance.addArrangedSubview(row("文字颜色", foreground))
        appearance.addArrangedSubview(row("强调色", accent))
        appearance.addArrangedSubview(row("底色", background))
        appearance.addArrangedSubview(row("底板", transparent))
        slider("不透明度", opacity, "%", on: appearance)
        slider("内容宽度", width, " pt", on: appearance)
        appearance.addArrangedSubview(row("仪表盘列数", columns))
        slider("指标间距", spacing, " pt", on: appearance)

        let description = NSTextField(wrappingLabelWithString: "每行一个显示项。留空时按「监控指标」显示。")
        description.textColor = .secondaryLabelColor
        editor.addArrangedSubview(description)
        description.widthAnchor.constraint(lessThanOrEqualTo: editor.widthAnchor).isActive = true
        let scrollingEditor = NSScrollView()
        scrollingEditor.translatesAutoresizingMaskIntoConstraints = false
        scrollingEditor.borderType = .bezelBorder
        scrollingEditor.hasVerticalScroller = true
        scrollingEditor.documentView = template
        scrollingEditor.heightAnchor.constraint(equalToConstant: 155).isActive = true
        template.isRichText = false
        template.isAutomaticQuoteSubstitutionEnabled = false
        template.isAutomaticDashSubstitutionEnabled = false
        template.isVerticallyResizable = true
        template.autoresizingMask = [.width]
        template.textContainer?.widthTracksTextView = true
        template.textContainerInset = NSSize(width: 7, height: 8)
        template.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        template.string = draft.template
        template.delegate = self
        editor.addArrangedSubview(scrollingEditor)
        scrollingEditor.widthAnchor.constraint(equalTo: editor.widthAnchor).isActive = true

        let captions = ["CPU", "内存占用", "已用内存", "物理内存", "内存容量", "电池", "启动卷", "网络下行", "网络上行",
                        "系统热状态", "交换空间", "电池供电"]
        tokens.addItems(withTitles: zip(Template.tokens, captions).map { "{\($0.0)}  \($0.1)" })
        let actions = NSStackView(views: [tokens, button("插入", #selector(insertToken)), button("示例", #selector(example)),
                                          button("恢复自动", #selector(clearTemplate))])
        actions.orientation = .horizontal
        actions.alignment = .centerY
        editor.addArrangedSubview(actions)
        templateStatus.textColor = .secondaryLabelColor
        editor.addArrangedSubview(templateStatus)
        templateStatus.widthAnchor.constraint(lessThanOrEqualTo: editor.widthAnchor).isActive = true

        for metric in Metric.allCases {
            let checkbox = NSButton(checkboxWithTitle: metric.title, target: self, action: #selector(update))
            checkbox.state = draft.metrics.contains(metric) ? .on : .off
            checks.append((metric, checkbox))
            metrics.addArrangedSubview(checkbox)
        }
        slider("刷新间隔", refresh, " ms", on: metrics)
        metrics.addArrangedSubview(history)
        slider("历史长度", historyLength, " 点", on: metrics)
        let details = NSTextField(wrappingLabelWithString: "启动卷显示主目录所在卷的已用容量。热状态用系统等级表示。无内置电池时，供电状态显示不适用。")
        details.textColor = .secondaryLabelColor
        metrics.addArrangedSubview(details)
        details.widthAnchor.constraint(lessThanOrEqualTo: metrics.widthAnchor).isActive = true
        presetPage.addArrangedSubview(row("显示预设", presets))
        presetPage.addArrangedSubview(NSStackView(views: [
            button("应用", #selector(applyPreset)), button("存为新预设…", #selector(savePreset)),
            button("移除自定义预设", #selector(removePreset))
        ]))
        presetPage.addArrangedSubview(NSStackView(views: [
            button("导入 JSON…", #selector(importPreset)), button("导出当前…", #selector(exportPreset))
        ]))
        presetStatus.textColor = .secondaryLabelColor
        presetPage.addArrangedSubview(presetStatus)
        presetStatus.widthAnchor.constraint(lessThanOrEqualTo: presetPage.widthAnchor).isActive = true

        let previewTitle = NSTextField(labelWithString: "实时预览")
        previewTitle.font = .systemFont(ofSize: 14, weight: .semibold)
        let hint = NSTextField(wrappingLabelWithString: "设置打开时可拖动桌面浮窗。保存或取消后恢复鼠标穿透。")
        hint.textColor = .secondaryLabelColor
        preview.translatesAutoresizingMaskIntoConstraints = false
        preview.heightAnchor.constraint(equalToConstant: 280).isActive = true
        let aside = NSStackView(views: [previewTitle, preview, button("移到屏幕右上角", #selector(resetPosition)), hint])
        aside.orientation = .vertical
        aside.alignment = .leading
        aside.distribution = .fill
        aside.spacing = 10
        aside.widthAnchor.constraint(equalToConstant: 230).isActive = true
        preview.widthAnchor.constraint(equalTo: aside.widthAnchor).isActive = true
        hint.widthAnchor.constraint(equalTo: aside.widthAnchor).isActive = true

        let body = NSStackView(views: [tabs, aside])
        body.orientation = .horizontal
        body.alignment = .top
        body.spacing = 16
        tabs.heightAnchor.constraint(greaterThanOrEqualToConstant: 395).isActive = true
        tabs.setContentHuggingPriority(.defaultLow, for: .horizontal)

        let cancel = button("取消", #selector(cancel))
        cancel.keyEquivalent = "\u{1b}"
        let save = button("保存并锁定", #selector(save))
        save.keyEquivalent = "\r"
        let footer = NSStackView(views: [cancel, save])
        footer.orientation = .horizontal
        footer.spacing = 9
        let content = NSView()
        window.contentView = content
        body.translatesAutoresizingMaskIntoConstraints = false
        footer.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(body)
        content.addSubview(footer)
        NSLayoutConstraint.activate([
            body.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 18),
            body.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -18),
            body.topAnchor.constraint(equalTo: content.topAnchor, constant: 16),
            body.bottomAnchor.constraint(equalTo: footer.topAnchor, constant: -12),
            footer.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -18),
            footer.bottomAnchor.constraint(equalTo: content.bottomAnchor, constant: -14)
        ])

        let controls: [NSControl] = [style, family, columns, itemColumns, transparent, foreground, accent, background,
                                    fontPointSize, width, opacity, spacing, refresh, history, historyLength]
        controls.forEach { $0.target = self; $0.action = #selector(update) }
        loadControls()
        reloadPresets()
        update()
    }

    private func loadControls() {
        itemEditor.restore(draft)
        style.selectItem(at: OverlayMode.allCases.firstIndex(of: draft.mode) ?? 0)
        family.removeAllItems()
        family.addItem(withTitle: "系统字体")
        if !draft.fontFamily.isEmpty && !families.contains(draft.fontFamily) { families.append(draft.fontFamily) }
        families.sort { $0.localizedStandardCompare($1) == .orderedAscending }
        family.addItems(withTitles: families)
        family.selectItem(at: draft.fontFamily.isEmpty ? 0 : (families.firstIndex(of: draft.fontFamily) ?? 0) + 1)
        columns.selectItem(at: draft.columns - 1)
        itemColumns.selectItem(at: draft.itemColumns ?? 0)
        transparent.state = draft.transparent ? .on : .off
        foreground.color = NSColor(hex: draft.textColor)
        accent.color = NSColor(hex: draft.accentColor)
        background.color = NSColor(hex: draft.backgroundColor)
        fontPointSize.integerValue = draft.fontSize
        width.integerValue = draft.width
        opacity.integerValue = draft.opacity
        spacing.integerValue = draft.spacing
        refresh.integerValue = draft.refreshMilliseconds
        history.state = draft.showHistory == true ? .on : .off
        historyLength.integerValue = draft.historyLength ?? 30
        template.string = draft.template
        for (metric, checkbox) in checks { checkbox.state = draft.metrics.contains(metric) ? .on : .off }
    }

    private var availablePresets: [UserPreset] { UserPreset.builtIn + (draft.presets ?? []) }

    private func reloadPresets() {
        presets.removeAllItems()
        presets.addItems(withTitles: availablePresets.map(\.name))
    }

    @objc private func importPreset() {
        guard let window else { return }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.canChooseDirectories = false
        panel.beginSheetModal(for: window) { [weak self] response in
            guard response == .OK, let url = panel.url, let self else { return }
            do {
                let imported = try PresetExchange.readFile(url, base: self.draft)
                self.draft = imported.preferences
                self.loadControls()
                self.update()
                let unknown = Template.referenced(by: self.draft).subtracting(Template.tokens)
                    .union(imported.unknownMetrics).sorted()
                let detail = unknown.isEmpty ? "" : "。不可用指标 " + unknown.prefix(4).joined(separator: "、")
                self.presetStatus.stringValue = "已预览「\(imported.name)」，保存后应用" + detail
            } catch {
                self.presetStatus.stringValue = error.localizedDescription
            }
        }
    }

    @objc private func exportPreset() {
        guard let window else { return }
        update()
        let snapshot = draft
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.json]
        panel.nameFieldStringValue = "Frame Meter Display.json"
        panel.beginSheetModal(for: window) { [weak self] response in
            guard response == .OK, let url = panel.url, let self else { return }
            do {
                try PresetExchange.encode(snapshot, name: "Frame Meter Display").write(to: url, options: .atomic)
                self.presetStatus.stringValue = "已导出当前显示草稿。"
            } catch {
                self.presetStatus.stringValue = error.localizedDescription
            }
        }
    }

    @objc private func applyPreset() {
        let index = presets.indexOfSelectedItem
        guard availablePresets.indices.contains(index) else { return }
        let selected = availablePresets[index]
        draft = selected.apply(to: draft)
        loadControls()
        update()
        presetStatus.stringValue = "正在预览「\(selected.name)」。保存才会应用。"
    }

    @objc private func savePreset() {
        guard let window else { return }
        guard (draft.presets?.count ?? 0) < 30 else {
            presetStatus.stringValue = "最多保存 30 个自定义预设。"
            return
        }
        guard template.string == Template.limit(template.string) else {
            presetStatus.stringValue = "请先把模板缩短至 10 行、900 个字符以内。"
            return
        }
        update()
        let prompt = NSAlert()
        prompt.messageText = "保存新的显示预设"
        prompt.addButton(withTitle: "加入列表")
        prompt.addButton(withTitle: "取消")
        let name = NSTextField(frame: NSRect(x: 0, y: 0, width: 220, height: 24))
        name.placeholderString = "预设名称"
        prompt.accessoryView = name
        prompt.window.initialFirstResponder = name
        prompt.beginSheetModal(for: window) { [weak self] result in
            guard let self, result == .alertFirstButtonReturn else { return }
            let title = name.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !title.isEmpty, title.count <= 30,
                  !self.availablePresets.contains(where: { $0.name.localizedCaseInsensitiveCompare(title) == .orderedSame }) else {
                self.presetStatus.stringValue = "请输入不重名的名称，最多 30 个字符。"
                return
            }
            var items = self.draft.presets ?? []
            items.append(UserPreset(name: title, settings: self.draft))
            self.draft.presets = items
            self.reloadPresets()
            self.presets.selectItem(at: self.availablePresets.count - 1)
            self.presetStatus.stringValue = "已加入「\(title)」，点保存后写入。"
        }
    }

    @objc private func removePreset() {
        var current = draft.presets ?? []
        let index = presets.indexOfSelectedItem - UserPreset.builtIn.count
        guard current.indices.contains(index) else {
            presetStatus.stringValue = "请选择要移除的自定义预设。"
            return
        }
        let name = current.remove(at: index).name
        draft.presets = current
        reloadPresets()
        presetStatus.stringValue = "已从草稿移除「\(name)」。取消可恢复。"
    }

    private func addPage(_ title: String, _ stack: NSStackView, to tabs: NSTabView) {
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 9
        stack.translatesAutoresizingMaskIntoConstraints = false
        let document = ScrollDocument()
        document.translatesAutoresizingMaskIntoConstraints = false
        document.addSubview(stack)
        let scroll = NSScrollView()
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = false
        scroll.documentView = document
        NSLayoutConstraint.activate([
            document.widthAnchor.constraint(equalTo: scroll.contentView.widthAnchor),
            stack.leadingAnchor.constraint(equalTo: document.leadingAnchor, constant: 14),
            stack.trailingAnchor.constraint(equalTo: document.trailingAnchor, constant: -14),
            stack.topAnchor.constraint(equalTo: document.topAnchor, constant: 16),
            stack.bottomAnchor.constraint(equalTo: document.bottomAnchor, constant: -12)
        ])
        let item = NSTabViewItem(identifier: title)
        item.label = title
        item.view = scroll
        tabs.addTabViewItem(item)
    }

    private func row(_ title: String, _ control: NSView) -> NSStackView {
        let label = NSTextField(labelWithString: title)
        label.widthAnchor.constraint(equalToConstant: 75).isActive = true
        let row = NSStackView(views: [label, control])
        row.orientation = .horizontal
        row.alignment = .centerY
        row.spacing = 8
        return row
    }

    private func slider(_ title: String, _ control: NSSlider, _ unit: String, on stack: NSStackView) {
        control.widthAnchor.constraint(equalToConstant: 130).isActive = true
        let label = NSTextField(labelWithString: "")
        label.widthAnchor.constraint(equalToConstant: 73).isActive = true
        label.textColor = .secondaryLabelColor
        sliderLabels.append((control, label, unit))
        let controls = NSStackView(views: [control, label])
        controls.orientation = .horizontal
        stack.addArrangedSubview(row(title, controls))
    }

    private func button(_ title: String, _ action: Selector) -> NSButton {
        NSButton(title: title, target: self, action: action)
    }

    @objc private func update() {
        draft.useDisplayItems = itemEditor.isEnabled
        draft.displayItems = itemEditor.displayItems
        draft.mode = OverlayMode.allCases[max(0, style.indexOfSelectedItem)]
        draft.fontFamily = family.indexOfSelectedItem <= 0 ? "" : families[family.indexOfSelectedItem - 1]
        draft.fontSize = fontPointSize.integerValue
        draft.textColor = foreground.color.hex
        draft.accentColor = accent.color.hex
        draft.backgroundColor = background.color.hex
        draft.width = width.integerValue
        draft.opacity = opacity.integerValue
        draft.transparent = transparent.state == .on
        draft.columns = columns.indexOfSelectedItem + 1
        draft.itemColumns = itemColumns.indexOfSelectedItem > 0 ? itemColumns.indexOfSelectedItem : nil
        draft.spacing = spacing.integerValue
        draft.refreshMilliseconds = refresh.integerValue
        draft.showHistory = history.state == .on
        draft.historyLength = historyLength.integerValue
        draft.metrics = checks.filter { $0.1.state == .on }.map { $0.0 }
        draft.template = Template.limit(template.string)
        let unknown = Template.referenced(draft.template).subtracting(Template.tokens).sorted()
        templateStatus.stringValue = draft.template != template.string ? "预览最多取 10 行、900 个字符。"
            : unknown.isEmpty ? "双花括号可输入原样花括号，例 {{cpu}}。"
            : "原样保留未识别占位符 " + unknown.prefix(4).joined(separator: "、")
        style.isEnabled = !itemEditor.isEnabled
        columns.isEnabled = itemEditor.isEnabled ? draft.itemColumns == nil : draft.mode == .dashboard
        itemColumns.isEnabled = itemEditor.isEnabled
        historyLength.isEnabled = itemEditor.isEnabled || draft.showHistory == true
        sliderLabels.forEach { $0.1.stringValue = "\($0.0.integerValue)\($0.2)" }
        onPreview?(draft.normalized())
    }

    func textDidChange(_ notification: Notification) { update() }
    @objc private func insertToken() {
        let index = tokens.indexOfSelectedItem
        guard Template.tokens.indices.contains(index) else { return }
        window?.makeFirstResponder(template)
        template.insertText("{\(Template.tokens[index])}", replacementRange: template.selectedRange())
        update()
    }
    @objc private func example() { template.string = Template.example; update() }
    @objc private func clearTemplate() { template.string = ""; update() }
    @objc private func cancel() { close() }
    @objc private func resetPosition() { onResetPosition?() }

    @objc private func save() {
        guard template.string == Template.limit(template.string) else {
            let alert = NSAlert()
            alert.messageText = "模板最多 10 行、900 个字符"
            if let window { alert.beginSheetModal(for: window) }
            return
        }
        update()
        do {
            try onSave?(draft.normalized())
            saved = true
            close()
        } catch {
            let alert = NSAlert(error: error)
            if let window { alert.beginSheetModal(for: window) }
        }
    }

    func windowWillClose(_ notification: Notification) { onClose?(saved) }
}
