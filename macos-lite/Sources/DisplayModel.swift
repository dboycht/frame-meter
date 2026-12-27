import Foundation

enum OverlayMode: String, CaseIterable, Codable {
    case text, bars, dashboard

    var title: String {
        switch self {
        case .text: return UiLanguage.text("纯文字")
        case .bars: return UiLanguage.text("条形面板")
        case .dashboard: return UiLanguage.text("仪表盘")
        }
    }
}

enum Metric: String, CaseIterable, Codable {
    case cpu, ram, ramCapacity, battery, disk, download, upload, thermal, swap, power

    var title: String {
        switch self {
        case .cpu: return "CPU"
        case .ram: return UiLanguage.text("内存")
        case .ramCapacity: return UiLanguage.text("内存容量")
        case .battery: return UiLanguage.text("电池")
        case .disk: return UiLanguage.text("启动卷")
        case .download: return UiLanguage.text("网络下行")
        case .upload: return UiLanguage.text("网络上行")
        case .thermal: return UiLanguage.text("系统热状态")
        case .swap: return UiLanguage.text("交换空间")
        case .power: return UiLanguage.text("电池供电状态")
        }
    }
}

enum PowerState: String {
    case charging = "充电中"
    case external = "外接电源"
    case battery = "电池供电"
    case notApplicable = "不适用"
}

struct SavedPosition: Codable, Equatable {
    var x: Double
    var y: Double
}

struct Preferences: Codable, Equatable {
    var language: String?
    var mode: OverlayMode = .text
    var metrics: [Metric] = [.cpu, .ram, .ramCapacity]
    var template = ""
    var fontFamily = ""
    var fontSize = 18
    var textColor = "#ECF4F1"
    var accentColor = "#B9F66E"
    var backgroundColor = "#18242D"
    var opacity = 88
    var transparent = true
    var width = 345
    var columns = 2
    var spacing = 7
    var refreshMilliseconds = 1000
    var position: SavedPosition?
    var showHistory: Bool?
    var historyLength: Int?
    var presets: [UserPreset]?
    var useDisplayItems: Bool?
    var itemColumns: Int?
    var displayItems: [DisplayItem]?
    var foreignMetrics: [String]?

    func normalized() -> Self {
        var value = self
        if language != "en" && language != "zh" { value.language = nil }
        value.metrics = Metric.allCases.filter { metrics.contains($0) }
        value.template = Template.limit(template)
        value.fontFamily = String(fontFamily.prefix(100))
        value.fontSize = min(42, max(10, fontSize))
        value.width = min(560, max(185, width))
        value.opacity = min(100, max(20, opacity))
        value.columns = min(3, max(1, columns))
        value.itemColumns = itemColumns.map { min(4, max(1, $0)) }
        value.spacing = min(24, max(2, spacing))
        value.refreshMilliseconds = min(3000, max(500, refreshMilliseconds))
        value.historyLength = TrendHistory.capacity(historyLength ?? 30)
        if let presets { value.presets = Array(presets.prefix(30)) }
        value.displayItems = displayItems.map { $0.prefix(DisplayItem.maxItems).map { $0.normalized() } }
        if let point = position, !point.x.isFinite || !point.y.isFinite { value.position = nil }
        let defaults = Self()
        if !Self.isColor(value.textColor) { value.textColor = defaults.textColor }
        if !Self.isColor(value.accentColor) { value.accentColor = defaults.accentColor }
        if !Self.isColor(value.backgroundColor) { value.backgroundColor = defaults.backgroundColor }
        return value
    }

    static func isColor(_ input: String) -> Bool {
        input.utf8.count == 7 && input.first == "#" &&
            input.utf8.dropFirst().allSatisfy { (48...57).contains($0) || (65...70).contains($0) || (97...102).contains($0) }
    }
}

struct PreferencesStore {
    enum SaveError: LocalizedError {
        case unreadableConfiguration(URL)

        var errorDescription: String? {
            switch self {
            case let .unreadableConfiguration(url):
                return UiLanguage.text("现有设置文件无法读取，已保留原文件。请先备份或移走该文件，再保存当前设置。") + "\n" + url.path
            }
        }
    }

    let url: URL

    static let local = Self(url: FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Frame Meter Lite Mac", isDirectory: true)
        .appendingPathComponent("settings.json"))

    func load() -> Preferences {
        guard let data = try? Data(contentsOf: url),
              let value = try? JSONDecoder().decode(Preferences.self, from: data) else {
            return Preferences()
        }
        return value.normalized()
    }

    func save(_ value: Preferences) throws {
        do {
            let existing = try Data(contentsOf: url)
            guard (try? JSONDecoder().decode(Preferences.self, from: existing)) != nil else {
                throw SaveError.unreadableConfiguration(url)
            }
        } catch let error as NSError where error.domain == NSCocoaErrorDomain &&
            error.code == NSFileReadNoSuchFileError {
            // A first-run save has no previous configuration to preserve.
        }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        let data = try encoder.encode(value.normalized())
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: url, options: .atomic)
    }
}

struct DisplayRow: Equatable {
    var label: String
    var value: String
    var fraction: Double?
    var trend: TrendMetric? = nil
    var raw: Double? = nil
    var style: ItemStyle? = nil
    var color: String? = nil
    var alert = false

    var text: String { (alert ? "▲ " : "") + (label.isEmpty ? value : "\(label)  \(value)") }
}

struct Sample: Equatable {
    var cpu: Double?
    var memoryUsed: UInt64?
    var memoryTotal: UInt64?
    var battery: Double?
    var diskUsed: UInt64?
    var diskTotal: UInt64?
    var download: Double?
    var upload: Double?
    var thermal: ProcessInfo.ThermalState?
    var power: PowerState?
    var swapUsed: UInt64?
    var swapTotal: UInt64?

    var memoryFraction: Double? { Self.fraction(memoryUsed, memoryTotal) }
    var diskFraction: Double? { Self.fraction(diskUsed, diskTotal) }
    var swapFraction: Double? { Self.fraction(swapUsed, swapTotal) }

    private static func fraction(_ used: UInt64?, _ total: UInt64?) -> Double? {
        guard let used, let total, total > 0 else { return nil }
        return min(1, Double(used) / Double(total))
    }
}

struct Template {
    static let maxCharacters = 900
    static let maxLines = 10
    static let tokens = ["cpu", "ram", "ram_used", "ram_total", "ram_capacity", "battery", "disk", "down", "up",
                         "thermal", "swap", "power"]
    static let windowsNumeric = ["fps", "fps_number", "fps_percent", "fps_target", "low", "gpu", "vram", "shared_vram"]
    private static let statusTokens: Set<String> = ["game", "target", "thermal", "power"]
    static let example = "CPU {cpu} · 内存 {ram}\n已用 {ram_used} ／ {ram_total}"
    private static let pattern = try! NSRegularExpression(pattern: #"\{\{|\}\}|\{([a-zA-Z][a-zA-Z0-9_]*)(?::[0-8])?\}"#)

    static func limit(_ input: String) -> String {
        String(input.prefix(maxCharacters))
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
            .components(separatedBy: "\n")
            .prefix(maxLines)
            .joined(separator: "\n")
    }

    static func referenced(_ input: String) -> Set<String> {
        let text = limit(input) as NSString
        return Set(pattern.matches(in: text as String, range: NSRange(location: 0, length: text.length)).compactMap {
            guard $0.range(at: 1).location != NSNotFound else { return nil }
            return text.substring(with: $0.range(at: 1)).lowercased()
        })
    }

    static func referenced(by preferences: Preferences) -> Set<String> {
        if preferences.useDisplayItems == true {
            return (preferences.displayItems ?? []).reduce(into: Set<String>()) { $0.formUnion(referenced($1.template)) }
        }
        return referenced(preferences.template)
    }

    static func rows(_ preferences: Preferences, sample: Sample) -> [DisplayRow] {
        let capacity = pair(sample.memoryUsed, sample.memoryTotal)
        let disk = pair(sample.diskUsed, sample.diskTotal)
        var known = [
            "cpu": DisplayRow(label: "CPU", value: percent(sample.cpu), fraction: sample.cpu, trend: .cpu),
            "ram": DisplayRow(label: UiLanguage.text("内存"), value: percent(sample.memoryFraction), fraction: sample.memoryFraction, trend: .ram),
            "ram_used": DisplayRow(label: UiLanguage.text("内存已用"), value: amount(sample.memoryUsed), fraction: sample.memoryFraction, trend: .ram),
            "ram_total": DisplayRow(label: UiLanguage.text("内存总量"), value: amount(sample.memoryTotal), fraction: nil),
            "ram_capacity": DisplayRow(label: UiLanguage.text("内存容量"), value: capacity, fraction: sample.memoryFraction, trend: .ram),
            "battery": DisplayRow(label: UiLanguage.text("电池"), value: percent(sample.battery), fraction: sample.battery, trend: .battery),
            "disk": DisplayRow(label: UiLanguage.text("启动卷"), value: disk, fraction: sample.diskFraction, trend: .disk),
            "down": DisplayRow(label: UiLanguage.text("网络下行"), value: rate(sample.download), fraction: nil, trend: .download),
            "up": DisplayRow(label: UiLanguage.text("网络上行"), value: rate(sample.upload), fraction: nil, trend: .upload),
            "thermal": DisplayRow(label: UiLanguage.text("系统热状态"), value: thermalLabel(sample.thermal), fraction: nil),
            "power": DisplayRow(label: UiLanguage.text("电池供电"), value: sample.power.map { UiLanguage.text($0.rawValue) } ?? "—", fraction: nil),
            "swap": DisplayRow(label: UiLanguage.text("交换空间"), value: pair(sample.swapUsed, sample.swapTotal),
                               fraction: sample.swapFraction, trend: .swap, raw: gibibytes(sample.swapUsed))
        ]
        known["cpu"]?.raw = sample.cpu.map { $0 * 100 }
        known["ram"]?.raw = sample.memoryFraction.map { $0 * 100 }
        known["ram_used"]?.raw = gibibytes(sample.memoryUsed)
        known["ram_total"]?.raw = gibibytes(sample.memoryTotal)
        known["ram_capacity"]?.raw = gibibytes(sample.memoryUsed)
        known["battery"]?.raw = sample.battery.map { $0 * 100 }
        known["disk"]?.raw = gibibytes(sample.diskUsed)
        known["down"]?.raw = sample.download
        known["up"]?.raw = sample.upload
        for key in windowsNumeric + ["game", "target"] { known[key] = DisplayRow(label: key, value: "—", fraction: nil) }
        if preferences.useDisplayItems == true {
            return (preferences.displayItems ?? []).prefix(DisplayItem.maxItems).map { item in
                let (text, reference) = expand(item.template, values: known, firstNumeric: true)
                let triggered = item.alerts(for: reference?.raw)
                return DisplayRow(label: "", value: text, fraction: reference?.fraction, trend: reference?.trend,
                    raw: reference?.raw, style: item.style,
                    color: triggered ? item.alertColor ?? "#FF7562" : item.color, alert: triggered)
            }
        }
        let source = limit(preferences.template)
        if source.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let supported: [DisplayRow] = preferences.metrics.compactMap { metric in
                switch metric {
                case .ramCapacity: return known["ram_capacity"]
                case .download: return known["down"]
                case .upload: return known["up"]
                default: return known[metric.rawValue]
                }
            }
            return supported + (preferences.foreignMetrics ?? []).map { DisplayRow(label: $0, value: "—", fraction: nil) }
        }
        return source.components(separatedBy: "\n").map { line in
            let (text, reference) = expand(line, values: known, firstNumeric: false)
            return DisplayRow(label: "", value: text, fraction: reference?.fraction, trend: reference?.trend)
        }
    }

    private static func expand(_ line: String, values: [String: DisplayRow], firstNumeric: Bool) -> (String, DisplayRow?) {
        let text = line as NSString
        var offset = 0, output = ""
        var representative: DisplayRow?
        for match in pattern.matches(in: line, range: NSRange(location: 0, length: text.length)) {
            output += text.substring(with: NSRange(location: offset, length: match.range.location - offset))
            defer { offset = NSMaxRange(match.range) }
            let token = match.range(at: 1)
            if token.location == NSNotFound {
                output += String(text.substring(with: match.range).prefix(1))
            } else if let value = values[text.substring(with: token).lowercased()] {
                let key = text.substring(with: token).lowercased()
                output += value.value
                if representative == nil && ((firstNumeric && !statusTokens.contains(key)) || value.trend != nil) {
                    representative = value
                }
            } else {
                output += text.substring(with: match.range)
            }
        }
        output += text.substring(from: offset)
        return (output, representative)
    }

    private static func gibibytes(_ bytes: UInt64?) -> Double? { bytes.map { Double($0) / 1_073_741_824 } }

    private static func thermalLabel(_ value: ProcessInfo.ThermalState?) -> String {
        guard let value else { return "—" }
        switch value {
        case .nominal: return UiLanguage.text("正常")
        case .fair: return UiLanguage.text("升高")
        case .serious: return UiLanguage.text("严重")
        case .critical: return UiLanguage.text("临界")
        @unknown default: return "—"
        }
    }

    private static func amount(_ bytes: UInt64?) -> String {
        bytes.map { String(format: "%.2f GiB", Double($0) / 1_073_741_824) } ?? "—"
    }

    private static func pair(_ used: UInt64?, _ total: UInt64?) -> String {
        guard let used, let total else { return "—" }
        return "\(amount(used)) / \(amount(total))"
    }

    private static func percent(_ fraction: Double?) -> String {
        fraction.map { String(format: "%.0f%%", $0 * 100) } ?? "—"
    }

    private static func rate(_ bytes: Double?) -> String {
        guard let bytes else { return "—" }
        if bytes >= 1_048_576 { return String(format: "%.2f MiB/s", bytes / 1_048_576) }
        if bytes >= 1024 { return String(format: "%.1f KiB/s", bytes / 1024) }
        return String(format: "%.0f B/s", bytes)
    }
}
