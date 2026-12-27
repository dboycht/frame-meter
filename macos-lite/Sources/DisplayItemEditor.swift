import AppKit

final class DisplayItemEditor: NSObject, NSTextFieldDelegate {
    private let enabled = NSButton(checkboxWithTitle: UiLanguage.text("使用独立显示项"), target: nil, action: nil)
    private let selection = NSPopUpButton()
    private let template = NSTextField()
    private let token = NSPopUpButton()
    private let style = NSPopUpButton()
    private let rule = NSPopUpButton()
    private let threshold = NSTextField()
    private let tint = NSColorWell()
    private let alertTint = NSColorWell()
    private let overrideTint = NSButton(checkboxWithTitle: UiLanguage.text("自定义颜色"), target: nil, action: nil)
    private let overrideAlert = NSButton(checkboxWithTitle: UiLanguage.text("自定义提醒色"), target: nil, action: nil)
    private let fields = NSStackView()
    private var actions: [NSButton] = []
    private var items: [DisplayItem] = []
    private var index = 0
    var onChange: (() -> Void)?
    var isEnabled: Bool { enabled.state == .on }
    var displayItems: [DisplayItem] { items }

    func attach(to stack: NSStackView) {
        template.placeholderString = UiLanguage.text("例如 CPU {cpu}")
        template.delegate = self
        template.setAccessibilityLabel(UiLanguage.text("显示项模板"))
        threshold.placeholderString = "0"
        threshold.delegate = self
        threshold.setAccessibilityLabel(UiLanguage.text("提醒阈值"))
        selection.setAccessibilityLabel(UiLanguage.text("选择显示项"))
        tint.setAccessibilityLabel(UiLanguage.text("显示项颜色"))
        alertTint.setAccessibilityLabel(UiLanguage.text("提醒颜色"))
        token.addItems(withTitles: Template.tokens.map { "{\($0)}" })
        style.addItems(withTitles: ItemStyle.allCases.map(\.title))
        rule.addItems(withTitles: ThresholdRule.allCases.map(\.title))
        actions = [button(UiLanguage.text("添加"), #selector(add)), button(UiLanguage.text("复制"), #selector(copyItem)),
                   button(UiLanguage.text("删除"), #selector(remove)), button(UiLanguage.text("上移"), #selector(moveUp)),
                   button(UiLanguage.text("下移"), #selector(moveDown))]
        [enabled, template, style, rule, threshold, tint, alertTint, overrideTint, overrideAlert].forEach {
            $0.target = self
            $0.action = #selector(change)
        }
        selection.target = self
        selection.action = #selector(selectItem)

        stack.addArrangedSubview(enabled)
        stack.addArrangedSubview(selection)
        selection.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        stack.addArrangedSubview(NSStackView(views: actions))
        fields.orientation = .vertical
        fields.alignment = .leading
        fields.spacing = 9
        stack.addArrangedSubview(fields)
        fields.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        fields.addArrangedSubview(template)
        template.widthAnchor.constraint(equalTo: fields.widthAnchor).isActive = true
        fields.addArrangedSubview(NSStackView(views: [token, button(UiLanguage.text("插入"), #selector(insert)), style]))
        fields.addArrangedSubview(NSStackView(views: [overrideTint, tint]))
        fields.addArrangedSubview(NSStackView(views: [rule, threshold]))
        threshold.widthAnchor.constraint(equalToConstant: 85).isActive = true
        fields.addArrangedSubview(NSStackView(views: [overrideAlert, alertTint]))
        let hint = NSTextField(wrappingLabelWithString: UiLanguage.text("图表和提醒取第一个已识别的数值占位符。阈值单位为百分比数值、GiB 或 B/s，缺失数据时不触发提醒。"))
        hint.textColor = .secondaryLabelColor
        fields.addArrangedSubview(hint)
        hint.widthAnchor.constraint(lessThanOrEqualTo: fields.widthAnchor).isActive = true
    }

    func restore(_ preferences: Preferences) {
        enabled.state = preferences.useDisplayItems == true ? .on : .off
        items = preferences.displayItems ?? []
        index = min(index, max(0, items.count - 1))
        refresh()
    }

    private func button(_ title: String, _ action: Selector) -> NSButton {
        NSButton(title: title, target: self, action: action)
    }

    private func refresh() {
        selection.removeAllItems()
        for position in items.indices {
            selection.addItem(withTitle: title(for: position))
        }
        let hasItem = items.indices.contains(index)
        selection.isEnabled = isEnabled && hasItem
        actions[0].isEnabled = isEnabled && items.count < DisplayItem.maxItems
        actions[1].isEnabled = actions[0].isEnabled && hasItem
        actions[2].isEnabled = isEnabled && hasItem && items.count > 1
        actions[3].isEnabled = isEnabled && hasItem && index > 0
        actions[4].isEnabled = isEnabled && hasItem && index + 1 < items.count
        fields.isHidden = !isEnabled || !hasItem
        guard hasItem else { return }
        selection.selectItem(at: index)
        let item = items[index]
        template.stringValue = item.template
        style.selectItem(at: ItemStyle.allCases.firstIndex(of: item.style) ?? 0)
        rule.selectItem(at: ThresholdRule.allCases.firstIndex(of: item.rule) ?? 0)
        threshold.stringValue = String(item.threshold)
        overrideTint.state = item.color == nil ? .off : .on
        overrideAlert.state = item.alertColor == nil ? .off : .on
        tint.color = NSColor(hex: item.color ?? "#5CD6AE")
        alertTint.color = NSColor(hex: item.alertColor ?? "#FF7562")
        updateAvailability()
    }

    private func title(for position: Int) -> String {
        let item = items[position]
        return "\(position + 1)  \(item.style.title)  \(item.template.prefix(22))"
    }

    private func updateAvailability() {
        tint.isEnabled = overrideTint.state == .on
        threshold.isEnabled = rule.indexOfSelectedItem > 0
        overrideAlert.isEnabled = threshold.isEnabled
        alertTint.isEnabled = threshold.isEnabled && overrideAlert.state == .on
    }

    @objc private func selectItem() {
        index = max(0, selection.indexOfSelectedItem)
        refresh()
    }

    @objc private func change() {
        if isEnabled && items.isEmpty {
            items = [DisplayItem()]
            refresh()
        } else if items.indices.contains(index) {
            var item = items[index]
            item.template = template.stringValue
            item.style = ItemStyle.allCases[max(0, style.indexOfSelectedItem)]
            item.rule = ThresholdRule.allCases[max(0, rule.indexOfSelectedItem)]
            let value = threshold.stringValue.replacingOccurrences(of: ",", with: ".")
            item.threshold = Double(value) ?? 0
            item.color = overrideTint.state == .on ? tint.color.hex : nil
            item.alertColor = overrideAlert.state == .on ? alertTint.color.hex : nil
            items[index] = item.normalized()
            selection.item(at: index)?.title = title(for: index)
            selection.isEnabled = isEnabled
            fields.isHidden = !isEnabled
            for action in actions { action.isEnabled = isEnabled }
            actions[0].isEnabled = isEnabled && items.count < DisplayItem.maxItems
            actions[1].isEnabled = actions[0].isEnabled
            actions[2].isEnabled = isEnabled && items.count > 1
            actions[3].isEnabled = isEnabled && index > 0
            actions[4].isEnabled = isEnabled && index + 1 < items.count
            updateAvailability()
        }
        onChange?()
    }

    func controlTextDidChange(_ notification: Notification) { change() }

    @objc private func insert() {
        guard let value = token.titleOfSelectedItem else { return }
        if let editor = template.currentEditor() {
            editor.insertText(value)
        } else {
            template.stringValue += value
        }
        change()
    }

    @objc private func add() { insertItem(DisplayItem()) }
    @objc private func copyItem() {
        guard items.indices.contains(index) else { return }
        insertItem(items[index])
    }
    private func insertItem(_ item: DisplayItem) {
        guard items.count < DisplayItem.maxItems else { return }
        index = items.isEmpty ? 0 : index + 1
        items.insert(item, at: index)
        refresh()
        onChange?()
    }
    @objc private func remove() {
        guard items.count > 1, items.indices.contains(index) else { return }
        items.remove(at: index)
        index = min(index, items.count - 1)
        refresh()
        onChange?()
    }
    @objc private func moveUp() { move(to: index - 1) }
    @objc private func moveDown() { move(to: index + 1) }
    private func move(to next: Int) {
        guard items.indices.contains(index), items.indices.contains(next) else { return }
        items.swapAt(index, next)
        index = next
        refresh()
        onChange?()
    }
}
