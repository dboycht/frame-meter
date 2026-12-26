import AppKit

private final class ScrollDocument: NSView {
    override var isFlipped: Bool { true }
}

final class SettingsWindow: NSWindowController, NSWindowDelegate, NSTextViewDelegate {
    var onPreview: ((Preferences) -> Void)?
    var onSave: ((Preferences) throws -> Void)?
    var onClose: ((Bool) -> Void)?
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
    private let columns = NSPopUpButton()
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
        let metrics = NSStackView()
        addPage("外观", appearance, to: tabs)
        addPage("显示模板", editor, to: tabs)
        addPage("监控指标", metrics, to: tabs)

        style.addItems(withTitles: OverlayMode.allCases.map(\.title))
        style.selectItem(at: OverlayMode.allCases.firstIndex(of: draft.mode) ?? 0)
        family.addItem(withTitle: "系统字体")
        families = NSFontManager.shared.availableFontFamilies
        if !draft.fontFamily.isEmpty && !families.contains(draft.fontFamily) { families.append(draft.fontFamily) }
        families.sort { $0.localizedStandardCompare($1) == .orderedAscending }
        family.addItems(withTitles: families)
        family.selectItem(at: draft.fontFamily.isEmpty ? 0 : (families.firstIndex(of: draft.fontFamily) ?? 0) + 1)
        columns.addItems(withTitles: ["一列", "两列", "三列"])
        columns.selectItem(at: draft.columns - 1)
        transparent.state = draft.transparent ? .on : .off
        foreground.color = NSColor(hex: draft.textColor)
        accent.color = NSColor(hex: draft.accentColor)
        background.color = NSColor(hex: draft.backgroundColor)
        fontPointSize.integerValue = draft.fontSize
        width.integerValue = draft.width
        opacity.integerValue = draft.opacity
        spacing.integerValue = draft.spacing
        refresh.integerValue = draft.refreshMilliseconds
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

        tokens.addItems(withTitles: Template.tokens.map { "{\($0)}" })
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
        let details = NSTextField(wrappingLabelWithString: "启动卷显示用户主目录所在卷的已用容量。电池在检测到内置电池时出数。")
        details.textColor = .secondaryLabelColor
        metrics.addArrangedSubview(details)
        details.widthAnchor.constraint(lessThanOrEqualTo: metrics.widthAnchor).isActive = true

        let previewTitle = NSTextField(labelWithString: "实时预览")
        previewTitle.font = .systemFont(ofSize: 14, weight: .semibold)
        let hint = NSTextField(wrappingLabelWithString: "设置打开时可拖动桌面浮窗。保存或取消后恢复鼠标穿透。")
        hint.textColor = .secondaryLabelColor
        preview.translatesAutoresizingMaskIntoConstraints = false
        preview.heightAnchor.constraint(equalToConstant: 280).isActive = true
        let aside = NSStackView(views: [previewTitle, preview, hint])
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

        let controls: [NSControl] = [style, family, columns, transparent, foreground, accent, background,
                                    fontPointSize, width, opacity, spacing, refresh]
        controls.forEach { $0.target = self; $0.action = #selector(update) }
        update()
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
        draft.spacing = spacing.integerValue
        draft.refreshMilliseconds = refresh.integerValue
        draft.metrics = checks.filter { $0.1.state == .on }.map { $0.0 }
        draft.template = Template.limit(template.string)
        let unknown = Template.referenced(draft.template).subtracting(Template.tokens).sorted()
        templateStatus.stringValue = draft.template != template.string ? "预览最多取 10 行、900 个字符。"
            : unknown.isEmpty ? "双花括号可输入原样花括号，例 {{cpu}}。"
            : "原样保留未识别占位符 " + unknown.prefix(4).joined(separator: "、")
        columns.isEnabled = draft.mode == .dashboard
        sliderLabels.forEach { $0.1.stringValue = "\($0.0.integerValue)\($0.2)" }
        onPreview?(draft.normalized())
    }

    func textDidChange(_ notification: Notification) { update() }
    @objc private func insertToken() {
        guard let title = tokens.titleOfSelectedItem else { return }
        window?.makeFirstResponder(template)
        template.insertText(title, replacementRange: template.selectedRange())
        update()
    }
    @objc private func example() { template.string = Template.example; update() }
    @objc private func clearTemplate() { template.string = ""; update() }
    @objc private func cancel() { close() }

    @objc private func save() {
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
