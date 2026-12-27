import AppKit

extension NSColor {
    convenience init(hex: String) {
        let magnitude = UInt32(hex.dropFirst(), radix: 16) ?? 0
        self.init(srgbRed: CGFloat((magnitude >> 16) & 255) / 255,
                  green: CGFloat((magnitude >> 8) & 255) / 255,
                  blue: CGFloat(magnitude & 255) / 255, alpha: 1)
    }

    var hex: String {
        guard let rgb = usingColorSpace(.sRGB) else { return "#000000" }
        return String(format: "#%02X%02X%02X",
                      Int((rgb.redComponent * 255).rounded()),
                      Int((rgb.greenComponent * 255).rounded()),
                      Int((rgb.blueComponent * 255).rounded()))
    }
}

private struct DashboardLayout {
    let preferences: Preferences
    let rows: [DisplayRow]
    let font: NSFont
    let columns: Int
    let cellWidth: CGFloat
    let rowHeights: [CGFloat]
    let textHeight: CGFloat
    let spacing: CGFloat
    let trendHeight: CGFloat
    let headerHeight: CGFloat
    let padding: CGFloat = 10
    let size: NSSize

    init(preferences: Preferences, rows: [DisplayRow], editing: Bool) {
        self.preferences = preferences
        let independent = preferences.useDisplayItems == true
        let displayRows = editing && !independent ? [DisplayRow(label: "", value: UiLanguage.text("拖动浮窗"), fraction: nil)] + rows : rows
        self.rows = displayRows
        let pointSize = CGFloat(preferences.fontSize)
        let face = NSFontManager.shared.font(withFamily: preferences.fontFamily, traits: [], weight: 5, size: pointSize)
            ?? NSFont.systemFont(ofSize: pointSize, weight: .medium)
        font = face
        spacing = CGFloat(preferences.spacing)
        trendHeight = preferences.showHistory == true && displayRows.contains(where: { $0.trend != nil }) ? 19 : 0
        let rowLength = displayRows.count
        let preferredColumns = independent ? preferences.itemColumns ?? preferences.columns : preferences.columns
        let columnCount = independent || preferences.mode == .dashboard ? max(1, min(preferredColumns, rowLength)) : 1
        columns = columnCount
        let width = CGFloat(preferences.width)
        let lineHeight = ceil(font.ascender - font.descender + 3)
        textHeight = lineHeight
        headerHeight = independent && editing ? lineHeight + (rows.isEmpty ? 0 : spacing) : 0
        if independent || preferences.mode == .dashboard {
            let minimum: CGFloat = independent && preferences.itemColumns != nil ? 1 : 45
            cellWidth = max(minimum, (width - spacing * CGFloat(columnCount - 1)) / CGFloat(columnCount))
        } else if preferences.mode == .text {
            let widthUsed = displayRows.map { ($0.text as NSString).size(withAttributes: [.font: face]).width }.max() ?? 0
            cellWidth = min(width, max(1, ceil(widthUsed)))
        } else {
            cellWidth = width
        }
        let rowCount = (rowLength + columnCount - 1) / columnCount
        let historySpace = trendHeight
        let heights = (0..<rowCount).map { index in
            displayRows.dropFirst(index * columnCount).prefix(columnCount).map { row in
                let style = Self.style(for: row, preferences: preferences)
                return Self.height(for: style, text: lineHeight) + (independent ? 0 : historySpace)
            }.max() ?? lineHeight
        }
        rowHeights = heights
        size = NSSize(width: padding * 2 + cellWidth * CGFloat(columnCount) + spacing * CGFloat(columnCount - 1),
                      height: padding * 2 + headerHeight + heights.reduce(0, +) + spacing * CGFloat(max(0, rowCount - 1)))
    }

    private static func style(for row: DisplayRow, preferences: Preferences) -> ItemStyle {
        if preferences.useDisplayItems == true { return row.style ?? .text }
        switch preferences.mode {
        case .text: return .text
        case .bars: return .bars
        case .dashboard: return .gauge
        }
    }

    private static func height(for style: ItemStyle, text: CGFloat) -> CGFloat {
        switch style {
        case .text: return text
        case .bars: return text + 24
        case .gauge: return text + 48
        case .trend: return text + 29
        }
    }

    func draw(showBackground: Bool, history: TrendHistory?) {
        guard !rows.isEmpty || headerHeight > 0 else { return }
        let base = NSColor(hex: preferences.backgroundColor)
        let alpha = CGFloat(preferences.opacity) / 100
        if showBackground {
            rounded(NSRect(origin: .zero, size: size), radius: 14, color: base.withAlphaComponent(alpha))
        }
        if headerHeight > 0 {
            (UiLanguage.text("拖动浮窗") as NSString).draw(in: NSRect(x: padding, y: padding, width: size.width - padding * 2, height: textHeight),
                withAttributes: [.font: font, .foregroundColor: NSColor(hex: preferences.textColor)])
        }

        for (index, row) in rows.enumerated() {
            let x = padding + CGFloat(index % columns) * (cellWidth + spacing)
            let line = index / columns
            let y = padding + headerHeight + rowHeights.prefix(line).reduce(0, +) + CGFloat(line) * spacing
            let style = Self.style(for: row, preferences: preferences)
            let independent = preferences.useDisplayItems == true
            let historySpace: CGFloat = independent ? (style == .trend ? 23 : 0) : trendHeight
            let cellHeight = independent ? Self.height(for: style, text: textHeight) : rowHeights[line]
            let ink = NSColor(hex: row.color ?? preferences.textColor)
            let accent = NSColor(hex: row.color ?? preferences.accentColor)
            let rect = NSRect(x: x, y: y, width: cellWidth, height: cellHeight)
            if style != .text {
                rounded(rect, radius: 9, color: base.blended(withFraction: 0.17, of: .white)?
                    .withAlphaComponent(alpha) ?? base.withAlphaComponent(alpha))
            }

            let main = NSRect(x: x, y: y, width: rect.width, height: rect.height - historySpace)
            let textRect: NSRect
            switch style {
            case .text:
                textRect = main
            case .trend:
                textRect = main.insetBy(dx: 7, dy: 0).offsetBy(dx: 0, dy: 3)
            case .bars:
                textRect = NSRect(x: x + 9, y: y + 7, width: main.width - 18, height: main.height - 22)
                if let fraction = row.fraction {
                    let track = NSRect(x: x + 9, y: main.maxY - 12, width: main.width - 18, height: 4)
                    rounded(track, radius: 2, color: accent.withAlphaComponent(0.24))
                    rounded(NSRect(x: track.minX, y: track.minY, width: track.width * fraction, height: 4), radius: 2, color: accent)
                }
            case .gauge:
                textRect = NSRect(x: x + 6, y: main.midY + 6, width: main.width - 12, height: main.height / 2 - 10)
                if let fraction = row.fraction {
                    let center = NSPoint(x: main.midX, y: main.midY + 4)
                    let radius = min(main.width / 2 - 11, 31)
                    arc(center: center, radius: radius, sweep: 180, color: accent.withAlphaComponent(0.24))
                    if fraction > 0 { arc(center: center, radius: radius, sweep: 180 * fraction, color: accent) }
                }
            }

            let paragraph = NSMutableParagraphStyle()
            paragraph.lineBreakMode = .byTruncatingTail
            paragraph.alignment = style == .gauge ? .center : .left
            let shadow = NSShadow()
            shadow.shadowOffset = NSSize(width: 0, height: -1)
            shadow.shadowBlurRadius = 3
            shadow.shadowColor = NSColor.black.withAlphaComponent(0.7)
            let attributes: [NSAttributedString.Key: Any] = [
                .font: font, .foregroundColor: ink, .paragraphStyle: paragraph, .shadow: shadow
            ]
            (row.text as NSString).draw(with: textRect, options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine],
                                        attributes: attributes)
            if historySpace > 0, let metric = row.trend, let series = history?.series(for: metric) {
                let graph = NSRect(x: x + 7, y: main.maxY + 2, width: rect.width - 14, height: historySpace - 7)
                drawTrend(series, in: graph, color: accent, scaled: metric.isRate)
            }
        }
    }

    private func rounded(_ rect: NSRect, radius: CGFloat, color: NSColor) {
        guard rect.width > 0, rect.height > 0 else { return }
        color.setFill()
        NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius).fill()
    }

    private func arc(center: NSPoint, radius: CGFloat, sweep: Double, color: NSColor) {
        guard radius > 0 else { return }
        color.setStroke()
        let path = NSBezierPath()
        path.appendArc(withCenter: center, radius: radius, startAngle: 180, endAngle: 180 + sweep,
                       clockwise: false)
        path.lineWidth = 4
        path.lineCapStyle = .round
        path.stroke()
    }

    private func drawTrend(_ series: TrendSeries, in rect: NSRect, color: NSColor, scaled: Bool) {
        guard rect.width > 0, rect.height > 0, series.count > 1 else { return }
        let maximum = scaled ? (0..<series.count).reduce(1.0) { max($0, series[$1] ?? 0) } : 1
        let path = NSBezierPath()
        let step = rect.width / CGFloat(series.count - 1)
        var connected = false
        for index in 0..<series.count {
            guard let value = series[index] else { connected = false; continue }
            let point = NSPoint(x: rect.minX + CGFloat(index) * step,
                                y: rect.maxY - rect.height * min(1, max(0, value / maximum)))
            if connected { path.line(to: point) }
            else { path.move(to: point); connected = true }
        }
        path.lineWidth = 1.35
        path.lineJoinStyle = .round
        color.setStroke()
        path.stroke()
    }
}

final class DashboardView: NSView {
    private var layout = DashboardLayout(preferences: Preferences(), rows: [], editing: false)
    private var backdrop = false
    private var previousPreferences: Preferences?
    private var previousRows: [DisplayRow] = []
    private var previousEditing = false
    private var history: TrendHistory?
    private var historyRevision: UInt?
    let preview: Bool

    init(preview: Bool) {
        self.preview = preview
        super.init(frame: .zero)
        setAccessibilityElement(true)
        setAccessibilityLabel(preview ? UiLanguage.text("浮窗实时预览") : UiLanguage.text("性能浮窗"))
    }

    required init?(coder: NSCoder) { nil }
    override var isFlipped: Bool { true }

    func show(_ preferences: Preferences, rows: [DisplayRow], editing: Bool = false, trends: TrendHistory? = nil) {
        let layoutChanged = previousPreferences != preferences || previousRows != rows || previousEditing != editing
        let historyChanged = history !== trends || historyRevision != trends?.revision
        if layoutChanged {
            previousPreferences = preferences
            previousRows = rows
            previousEditing = editing
            layout = DashboardLayout(preferences: preferences, rows: rows, editing: editing)
            backdrop = !preferences.transparent || editing
            setAccessibilityValue(rows.map(\.text).joined(separator: "\n"))
        }
        history = trends
        historyRevision = trends?.revision
        if layoutChanged || historyChanged { needsDisplay = true }
    }

    var desiredSize: NSSize { layout.size }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        if preview {
            NSColor(hex: "#222D38").setFill()
            NSBezierPath(roundedRect: bounds, xRadius: 10, yRadius: 10).fill()
        }
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        let margin: CGFloat = preview ? 20 : 0
        let scale = min(1, min((bounds.width - margin) / layout.size.width,
                               (bounds.height - margin) / layout.size.height))
        guard scale > 0 else { return }
        context.saveGState()
        context.translateBy(x: (bounds.width - layout.size.width * scale) / 2,
                            y: (bounds.height - layout.size.height * scale) / 2)
        context.scaleBy(x: scale, y: scale)
        layout.draw(showBackground: backdrop, history: history)
        context.restoreGState()
    }
}
