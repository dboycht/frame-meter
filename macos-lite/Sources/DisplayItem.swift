import Foundation

enum ItemStyle: String, Codable, CaseIterable {
    case text, bars, gauge, trend

    var title: String {
        switch self {
        case .text: return UiLanguage.text("文字")
        case .bars: return UiLanguage.text("条形")
        case .gauge: return UiLanguage.text("仪表盘")
        case .trend: return UiLanguage.text("趋势")
        }
    }
}

enum ThresholdRule: String, Codable, CaseIterable {
    case none, atLeast, atMost

    var title: String {
        switch self {
        case .none: return UiLanguage.text("关闭提醒")
        case .atLeast: return UiLanguage.text("达到或超过")
        case .atMost: return UiLanguage.text("等于或低于")
        }
    }
}

struct DisplayItem: Codable, Equatable {
    static let maxCharacters = 200
    static let maxItems = 10
    static let maximumThreshold = 1_000_000_000.0
    var template = "CPU {cpu}"
    var style: ItemStyle = .text
    var color: String?
    var alertColor: String?
    var rule: ThresholdRule = .none
    var threshold = 0.0

    func normalized() -> Self {
        var copy = self
        copy.template = String(template.replacingOccurrences(of: "\r", with: " ")
            .replacingOccurrences(of: "\n", with: " ").prefix(Self.maxCharacters))
        copy.threshold = threshold.isFinite ? min(Self.maximumThreshold, max(0, threshold)) : 0
        if let color, !Preferences.isColor(color) { copy.color = nil }
        if let alertColor, !Preferences.isColor(alertColor) { copy.alertColor = nil }
        return copy
    }

    func alerts(for value: Double?) -> Bool {
        guard let value, value.isFinite else { return false }
        switch rule {
        case .none: return false
        case .atLeast: return value >= threshold
        case .atMost: return value <= threshold
        }
    }
}
