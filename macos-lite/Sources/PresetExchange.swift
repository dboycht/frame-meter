import Foundation

enum PresetExchange {
    static let schema = "frame-meter-display"
    static let version = 1
    static let maxBytes = 32_768

    enum Rejection: LocalizedError {
        case tooLarge, malformed, unsupported
        var errorDescription: String? {
            switch self {
            case .tooLarge: return UiLanguage.text("显示预设文件超过 32 KiB。")
            case .malformed: return UiLanguage.text("显示预设包含无效字段或超出范围的值。")
            case .unsupported: return UiLanguage.text("不支持该显示预设格式或版本。")
            }
        }
    }

    struct Imported {
        let name: String
        let preferences: Preferences
        let unknownMetrics: [String]
    }

    private struct Envelope: Codable {
        var schema: String
        var version: Int
        var name: String
        var display: Style
    }

    private struct Style: Codable {
        var mode: OverlayMode
        var metrics: [String]
        var template, fontFamily, textColor, accentColor, backgroundColor: String
        var fontSize, opacity, width, columns, spacing: Int
        var transparent: Bool
        var showHistory: Bool?
        var historyLength: Int?
        var useDisplayItems: Bool?
        var itemColumns: Int?
        var displayItems: [DisplayItem]?

        init(_ preferences: Preferences) {
            let value = preferences.normalized()
            mode = value.mode
            let local = value.metrics.map { metric in
                switch metric {
                case .ramCapacity: return "ram_capacity"
                case .download: return "down"
                case .upload: return "up"
                default: return metric.rawValue
                }
            }
            metrics = local + (value.foreignMetrics ?? []).filter { !local.contains($0) }
            template = value.template
            fontFamily = value.fontFamily
            textColor = value.textColor
            accentColor = value.accentColor
            backgroundColor = value.backgroundColor
            fontSize = value.fontSize
            opacity = value.opacity
            width = value.width
            columns = value.columns
            spacing = value.spacing
            transparent = value.transparent
            showHistory = value.showHistory
            historyLength = value.historyLength
            useDisplayItems = value.useDisplayItems
            itemColumns = value.itemColumns
            displayItems = value.displayItems
        }

        var valid: Bool {
            metrics.count <= 20 && metrics.allSatisfy { code in
                code.range(of: #"\A[a-z][a-z0-9_]{0,39}\z"#, options: .regularExpression) != nil
            } &&
            template == Template.limit(template) && fontFamily.count <= 100 &&
            [textColor, accentColor, backgroundColor].allSatisfy(Preferences.isColor) &&
            (10...48).contains(fontSize) && (20...100).contains(opacity) && (156...1920).contains(width) &&
            (1...4).contains(columns) && (0...24).contains(spacing) && (10...120).contains(historyLength ?? 30) &&
            (displayItems?.count ?? 0) <= DisplayItem.maxItems &&
            (useDisplayItems != true || !(displayItems ?? []).isEmpty) &&
            (1...4).contains(itemColumns ?? 1) &&
            (displayItems ?? []).allSatisfy { $0 == $0.normalized() }
        }

        func decode(into base: Preferences) -> (Preferences, [String]) {
            var next = base
            var unknown = [String]()
            next.mode = mode
            next.metrics = metrics.compactMap { code in
                switch code {
                case "ram_capacity": return .ramCapacity
                case "down": return .download
                case "up": return .upload
                default:
                    if let metric = Metric(rawValue: code) { return metric }
                    unknown.append(code)
                    return nil
                }
            }
            next.template = template
            next.fontFamily = fontFamily
            next.textColor = textColor
            next.accentColor = accentColor
            next.backgroundColor = backgroundColor
            next.fontSize = fontSize
            next.opacity = opacity
            next.width = width
            next.columns = columns
            next.spacing = spacing
            next.transparent = transparent
            next.showHistory = showHistory
            next.historyLength = historyLength
            next.useDisplayItems = useDisplayItems
            next.itemColumns = itemColumns
            next.displayItems = displayItems
            next.foreignMetrics = unknown.isEmpty ? nil : Array(Set(unknown)).sorted()
            return (next.normalized(), Array(Set(unknown)).sorted())
        }
    }

    private static let envelopeKeys: Set<String> = ["schema", "version", "name", "display"]
    private static let displayKeys: Set<String> = [
        "mode", "metrics", "template", "fontFamily", "textColor", "accentColor", "backgroundColor",
        "fontSize", "opacity", "width", "columns", "spacing", "transparent",
        "showHistory", "historyLength", "useDisplayItems", "itemColumns", "displayItems"
    ]
    private static let itemKeys: Set<String> = ["template", "style", "color", "alertColor", "rule", "threshold"]

    static func encode(_ preferences: Preferences, name: String) throws -> Data {
        let envelope = Envelope(schema: schema, version: version, name: name, display: Style(preferences))
        guard validName(name), envelope.display.valid else { throw Rejection.malformed }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
        let data = try encoder.encode(envelope)
        guard data.count <= maxBytes else { throw Rejection.tooLarge }
        return data
    }

    static func readFile(_ url: URL, base: Preferences) throws -> Imported {
        let file = try FileHandle(forReadingFrom: url)
        defer { try? file.close() }
        return try decode(try file.read(upToCount: maxBytes + 1) ?? Data(), base: base)
    }

    static func decode(_ data: Data, base: Preferences) throws -> Imported {
        guard data.count <= maxBytes else { throw Rejection.tooLarge }
        try validateKeyUniqueness(data)
        guard let envelope = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              envelope["schema"] as? String == schema,
              envelope["version"] as? Int == version else { throw Rejection.unsupported }
        guard Set(envelope.keys) == envelopeKeys,
              let display = envelope["display"] as? [String: Any],
              Set(display.keys).isSubset(of: displayKeys) else { throw Rejection.malformed }
        if let items = display["displayItems"], !(items is NSNull) {
            guard let list = items as? [[String: Any]], list.count <= DisplayItem.maxItems,
                  list.allSatisfy({ Set($0.keys).isSubset(of: itemKeys) }) else { throw Rejection.malformed }
        }
        guard let decoded = try? JSONDecoder().decode(Envelope.self, from: data),
              validName(decoded.name), decoded.display.valid else { throw Rejection.malformed }
        let (staged, unknown) = decoded.display.decode(into: base)
        return Imported(name: decoded.name, preferences: staged, unknownMetrics: unknown)
    }

    private static func validateKeyUniqueness(_ data: Data) throws {
        // Foundation decodes duplicate members last-wins. Check object keys before decoding.
        let bytes = Array(data)
        let whitespace: Set<UInt8> = [9, 10, 13, 32]
        let decoder = JSONDecoder()
        var scopes: [Set<String>] = []
        var index = 0
        while index < bytes.count {
            switch bytes[index] {
            case 123, 91:
                guard scopes.count < 8 else { throw Rejection.malformed }
                scopes.append([])
            case 125, 93:
                guard !scopes.isEmpty else { throw Rejection.malformed }
                scopes.removeLast()
            case 34:
                let start = index
                index += 1
                while index < bytes.count && bytes[index] != 34 {
                    index += bytes[index] == 92 ? 2 : 1
                }
                guard index < bytes.count else { throw Rejection.malformed }
                var next = index + 1
                while next < bytes.count && whitespace.contains(bytes[next]) { next += 1 }
                if next < bytes.count && bytes[next] == 58 {
                    guard !scopes.isEmpty,
                          let key = try? decoder.decode(String.self, from: Data(bytes[start...index])),
                          scopes[scopes.count - 1].insert(key).inserted else { throw Rejection.malformed }
                }
            default: break
            }
            index += 1
        }
        guard scopes.isEmpty else { throw Rejection.malformed }
    }

    private static func validName(_ name: String) -> Bool {
        !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && name.count <= 30 &&
            !name.unicodeScalars.contains(where: CharacterSet.controlCharacters.contains)
    }
}
