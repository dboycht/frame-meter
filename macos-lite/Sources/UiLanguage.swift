import Foundation

enum UiLanguage {
    private(set) static var isEnglish = false
    private static let english: [String: String] = {
        guard let url = Bundle.main.url(forResource: "en", withExtension: "tsv"),
              let data = try? String(contentsOf: url, encoding: .utf8) else { return [:] }
        return parse(data)
    }()

    static func parse(_ catalog: String) -> [String: String] {
        var translations = [String: String]()
        for row in catalog.split(separator: "\n") {
            let entry = row.split(separator: "\t", maxSplits: 1, omittingEmptySubsequences: false)
            if entry.count == 2 { translations[String(entry[0])] = String(entry[1]) }
        }
        return translations
    }

    static func usesEnglish(_ preference: String?, system: String) -> Bool {
        if preference == "en" { return true }
        if preference == "zh" { return false }
        return !system.lowercased().hasPrefix("zh")
    }

    static func apply(_ preference: String?) {
        isEnglish = usesEnglish(preference, system: Locale.preferredLanguages.first ?? "en")
    }

    static func text(_ chinese: String) -> String { isEnglish ? english[chinese] ?? chinese : chinese }

    static func format(_ chinese: String, _ value: String) -> String {
        text(chinese).replacingOccurrences(of: "{0}", with: value)
    }
}
