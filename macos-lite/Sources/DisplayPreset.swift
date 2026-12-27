import Foundation

struct UserPreset: Codable, Equatable {
    let name: String
    private let mode: OverlayMode
    private let metrics: [Metric]
    private let template, fontFamily, textColor, accentColor, backgroundColor: String
    private let fontSize, opacity, width, columns, spacing: Int
    private let transparent: Bool
    private let showHistory: Bool?
    private let historyLength: Int?
    private let useDisplayItems: Bool?
    private let itemColumns: Int?
    private let displayItems: [DisplayItem]?
    private let foreignMetrics: [String]?

    init(name: String, settings: Preferences) {
        self.name = name
        mode = settings.mode
        metrics = settings.metrics
        template = settings.template
        fontFamily = settings.fontFamily
        textColor = settings.textColor
        accentColor = settings.accentColor
        backgroundColor = settings.backgroundColor
        fontSize = settings.fontSize
        opacity = settings.opacity
        width = settings.width
        columns = settings.columns
        spacing = settings.spacing
        transparent = settings.transparent
        showHistory = settings.showHistory
        historyLength = settings.historyLength
        useDisplayItems = settings.useDisplayItems
        itemColumns = settings.itemColumns
        displayItems = settings.displayItems
        foreignMetrics = settings.foreignMetrics
    }

    func apply(to settings: Preferences) -> Preferences {
        var value = settings
        value.mode = mode
        value.metrics = metrics
        value.template = template
        value.fontFamily = fontFamily
        value.textColor = textColor
        value.accentColor = accentColor
        value.backgroundColor = backgroundColor
        value.fontSize = fontSize
        value.opacity = opacity
        value.width = width
        value.columns = columns
        value.spacing = spacing
        value.transparent = transparent
        value.showHistory = showHistory
        value.historyLength = historyLength
        value.useDisplayItems = useDisplayItems
        value.itemColumns = itemColumns
        value.displayItems = displayItems
        value.foreignMetrics = foreignMetrics
        return value.normalized()
    }

    static let builtIn: [UserPreset] = {
        var compact = Preferences()
        compact.fontSize = 15
        compact.spacing = 3
        compact.width = 245
        compact.metrics = [.cpu, .ram, .download, .upload]
        var panel = Preferences()
        panel.mode = .bars
        panel.transparent = false
        panel.metrics = [.cpu, .ram, .download, .upload]
        panel.showHistory = true
        var dashboard = panel
        dashboard.mode = .dashboard
        dashboard.metrics += [.ramCapacity, .battery]
        dashboard.width = 410
        return [
            UserPreset(name: "精简", settings: compact),
            UserPreset(name: "条形面板", settings: panel),
            UserPreset(name: "仪表盘", settings: dashboard)
        ]
    }()
}
