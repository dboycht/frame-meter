import CoreGraphics
import Darwin
import Foundation

@main
enum NativeTests {
    static func main() throws {
        let arguments = CommandLine.arguments
        if arguments.count == 4 && arguments[1] == "--exchange" {
            let value = try PresetExchange.readFile(URL(fileURLWithPath: arguments[2]), base: Preferences())
            try PresetExchange.encode(value.preferences, name: value.name).write(to: URL(fileURLWithPath: arguments[3]))
            return
        }
        if CommandLine.arguments.contains("--benchmark") {
            benchmark()
            return
        }
        let before = CPUTicks(user: .max - 2, system: 10, idle: 100, nice: 0)
        let after = CPUTicks(user: 1, system: 12, idle: 106, nice: 0)
        precondition(after.usage(since: before) == 0.5)
        precondition(after.usage(since: after) == nil)
        var cpuWindow = CounterWindow<CPUTicks>()
        precondition(cpuWindow.observe(before, at: 1) == nil)
        precondition(cpuWindow.observe(after, at: 1.001) == nil)
        precondition(cpuWindow.observe(after, at: 2).map { after.usage(since: $0.0) } == .some(0.5))
        precondition(cpuWindow.observe(before, at: 12) == nil)
        precondition(cpuWindow.observe(after, at: 13)?.1 == 1)
        cpuWindow.reset()
        precondition(cpuWindow.observe(after, at: 14) == nil)

        let sample = Sample(cpu: 0.44, memoryUsed: 4_294_967_296, memoryTotal: 8_589_934_592)
        var preferences = Preferences()
        let automatic = Template.rows(preferences, sample: sample)
        precondition(automatic.map(\.value) == ["44%", "50%", "4.00 GiB / 8.00 GiB"])
        preferences.template = "CPU {CPU:2} · {{ram}}\r\n{ram_used} ＋ {unsupported}\n{battery}"
        let custom = Template.rows(preferences, sample: sample)
        precondition(custom.map(\.value) == ["CPU 44% · {ram}", "4.00 GiB ＋ {unsupported}", "—"])
        precondition(custom.map(\.fraction) == [0.44, 0.5, nil])
        precondition(Template.referenced(preferences.template) == ["cpu", "ram_used", "unsupported", "battery"])
        precondition(Template.limit(String(repeating: "x", count: 1000)).count == 900)
        precondition(Template.limit(String(repeating: "x\n", count: 13)).components(separatedBy: "\n").count == 10)
        testNetworkAndHistory()
        testHealth()
        testOverlayPlacement()
        precondition(!UiLanguage.usesEnglish(nil, system: "zh-Hans"))
        precondition(UiLanguage.usesEnglish(nil, system: "en-US") && UiLanguage.usesEnglish("en", system: "zh-Hans"))
        precondition(!UiLanguage.usesEnglish("zh", system: "en-US"))
        precondition(UiLanguage.parse("设置\tSettings\n坏行\n字体\tFont") == ["设置": "Settings", "字体": "Font"])

        let location = URL(fileURLWithPath: ".tmp/macos-lite-tests/check-\(UUID().uuidString)", isDirectory: true)
        let store = PreferencesStore(url: location.appendingPathComponent("settings.json"))
        precondition(store.load() == Preferences())
        precondition(!FileManager.default.fileExists(atPath: location.path))
        preferences.mode = .dashboard
        preferences.position = SavedPosition(x: 125, y: 420)
        preferences.language = "en"
        preferences.fontSize = 300
        preferences.presets = [UserPreset(name: "Custom", settings: preferences)]
        try store.save(preferences)
        let restored = store.load()
        precondition(restored == preferences.normalized() && restored.fontSize == 42 && restored.language == "en")
        precondition(restored.presets?.first?.name == "Custom")
        let preset = UserPreset.builtIn[1].apply(to: restored)
        precondition(preset.mode == .bars && preset.showHistory == true)
        precondition(preset.position == preferences.position && preset.presets == preferences.presets)
        var legacy = try JSONSerialization.jsonObject(with: Data(contentsOf: store.url)) as! [String: Any]
        for key in ["presets", "showHistory", "historyLength"] { legacy.removeValue(forKey: key) }
        let decodedLegacy = try JSONDecoder().decode(Preferences.self, from: JSONSerialization.data(withJSONObject: legacy))
        precondition(decodedLegacy.presets == nil && decodedLegacy.historyLength == nil && decodedLegacy.position == restored.position)
        precondition(decodedLegacy.useDisplayItems == nil && decodedLegacy.displayItems == nil)
        try testDisplayExchange(restored, store: store, sample: sample)
        let invalid = Data("invalid preferences".utf8)
        var future = legacy
        future["mode"] = "futureLayout"
        let unsupported = try JSONSerialization.data(withJSONObject: future)
        for existing in [invalid, unsupported] {
            try existing.write(to: store.url)
            precondition(store.load() == Preferences())
            do {
                try store.save(preferences)
                preconditionFailure("Save replaced an unreadable configuration")
            } catch PreferencesStore.SaveError.unreadableConfiguration(let url) {
                precondition(url == store.url)
            }
            let unchanged = try Data(contentsOf: store.url)
            precondition(unchanged == existing)
        }
        try FileManager.default.removeItem(at: store.url)
        try store.save(preferences)
        precondition(store.load() == restored)
        print("Settings recovery passed: corrupt and unsupported files retained byte-for-byte.")
        try FileManager.default.removeItem(at: location)

        let telemetry = Telemetry()
        let first = telemetry.sample(optional: true, network: true)
        Thread.sleep(forTimeInterval: 0.3)
        let second = telemetry.sample(optional: true, network: true, health: true)
        precondition(first.cpu == nil)
        precondition(first.download == nil && first.upload == nil)
        precondition(second.cpu.map { (0...1).contains($0) } == true)
        precondition(second.memoryTotal == ProcessInfo.processInfo.physicalMemory)
        precondition(second.memoryFraction.map { (0...1).contains($0) } == true)
        if let battery = second.battery { precondition((0...1).contains(battery)) }
        if let disk = second.diskFraction { precondition((0...1).contains(disk)) }
        if let used = second.swapUsed, let total = second.swapTotal { precondition(used <= total) }
        let healthRows = Template.rows(healthPreferences(), sample: second)
        print("Live health: " + healthRows.map(\.text).joined(separator: " | "))
        print("Native tests passed: CPU counters, templates, atomic preferences, and live host telemetry.")
        print(String(format: "Live macOS sample: CPU %.1f%%, memory %.1f%% (%.2f GiB total).",
                     second.cpu! * 100, second.memoryFraction! * 100, Double(second.memoryTotal!) / 1_073_741_824))
        if let down = second.download, let up = second.upload {
            precondition(down >= 0 && up >= 0)
            print(String(format: "Live interface sample: down %.0f B/s, up %.0f B/s.", down, up))
        } else { print("Live interface sample unavailable.") }
    }

    static func testOverlayPlacement() {
        let primary = OverlayPlacement.Screen(frame: CGRect(x: 0, y: 0, width: 900, height: 600),
                                              visible: CGRect(x: 0, y: 20, width: 900, height: 550))
        let left = OverlayPlacement.Screen(frame: CGRect(x: -500, y: 50, width: 500, height: 320),
                                           visible: CGRect(x: -500, y: 70, width: 500, height: 280))
        let pair = [primary, left]
        let small = CGSize(width: 200, height: 100)
        let anchor = SavedPosition(x: -200, y: 320)
        precondition(OverlayPlacement.frame(for: anchor, size: small, screens: pair) ==
                     CGRect(x: -200, y: 220, width: 200, height: 100))
        precondition(OverlayPlacement.frame(for: anchor, size: small, screens: [primary]) ==
                     CGRect(x: 0, y: 220, width: 200, height: 100))
        let wide = CGSize(width: 800, height: 560)
        let corner = OverlayPlacement.upperRight(in: left.visible, size: wide)
        let fitted = OverlayPlacement.frame(for: corner, size: wide, screens: pair)!
        precondition(left.visible.contains(fitted) && fitted.size == CGSize(width: 400, height: 280))
        let tall = CGSize(width: 300, height: 900)
        let fittedTall = OverlayPlacement.frame(for: anchor, size: tall, screens: pair)!
        precondition(left.visible.contains(fittedTall) && fittedTall.height == 280)
        precondition(OverlayPlacement.frame(for: anchor, size: small, screens: []) == nil)
        print("Overlay placement tests passed: secondary screen, unplug, corner recovery and oversized layouts.")
    }

    static func healthPreferences() -> Preferences {
        var settings = Preferences()
        settings.metrics = [.thermal, .swap, .power]
        return settings
    }

    static func testHealth() {
        let settings = healthPreferences()
        let sample = Sample(thermal: .serious, power: .charging, swapUsed: 1 << 30, swapTotal: 2 << 30)
        let rows = Template.rows(settings, sample: sample)
        precondition(rows.map(\.value) == ["严重", "1.00 GiB / 2.00 GiB", "充电中"])
        precondition(rows[1].fraction == 0.5 && rows[1].raw == 1)
        let idle = Template.rows(settings, sample: Sample(power: .notApplicable, swapUsed: 0, swapTotal: 0))
        precondition(idle[0].value == "—" && idle[1].fraction == nil && idle[2].value == "不适用")
        precondition(Telemetry.powerState(source: "AC Power", charging: true) == .charging)
        precondition(Telemetry.powerState(source: "AC Power", charging: false) == .external)
        precondition(Telemetry.powerState(source: "Battery Power", charging: false) == .battery)
        precondition(Telemetry.powerState(source: nil, charging: nil) == nil)
        precondition(Telemetry.validSwap(used: 3, total: 2) == nil)
        var mixed = settings
        mixed.useDisplayItems = true
        mixed.displayItems = [DisplayItem(template: "{thermal} · {power} · {swap}", style: .bars,
                                          rule: .atLeast, threshold: 1)]
        precondition(Template.rows(mixed, sample: sample).first?.alert == true)
        precondition(Template.rows(mixed, sample: Sample()).first?.alert == false)
        print("Health metric tests passed: thermal levels, power states, swap and missing data.")
    }

    static func testDisplayExchange(_ saved: Preferences, store: PreferencesStore, sample: Sample) throws {
        var source = Preferences()
        source.useDisplayItems = true
        source.itemColumns = 4
        source.displayItems = [
            DisplayItem(template: "{cpu} / {ram}", style: .gauge, color: "#112233",
                        alertColor: "#FF00FF", rule: .atLeast, threshold: 44),
            DisplayItem(template: "{ram_used}", style: .bars, rule: .atMost, threshold: 4),
            DisplayItem(template: "{battery} · {cpu}", style: .trend, rule: .atMost, threshold: 100),
            DisplayItem(template: "{fps}", style: .text)
        ]
        let rows = Template.rows(source, sample: sample)
        precondition(rows.map(\.style) == [.gauge, .bars, .trend, .text])
        precondition(rows.map(\.alert) == [true, true, false, false])
        precondition(rows[0].text == "▲ 44% / 50%" && rows[0].color == "#FF00FF")
        precondition(rows[2].raw == nil && rows[3].text == "—")

        let portable = try PresetExchange.encode(source, name: "Mixed")
        let imported = try PresetExchange.decode(portable, base: saved)
        let staged = imported.preferences
        precondition(imported.name == "Mixed" && staged.displayItems == source.displayItems)
        precondition(staged.itemColumns == 4 && UserPreset(name: "Grid", settings: staged).apply(to: saved).itemColumns == 4)
        precondition(staged.position == saved.position && staged.presets == saved.presets)
        precondition(staged.language == saved.language)
        precondition(staged.refreshMilliseconds == saved.refreshMilliseconds)
        precondition(store.load() == saved)
        try store.save(staged)
        precondition(store.load() == staged)
        try store.save(saved)
        let roundTrip = try PresetExchange.encode(staged, name: "Mixed")
        precondition(roundTrip == portable)

        let root = try JSONSerialization.jsonObject(with: portable) as! [String: Any]
        var display = root["display"] as! [String: Any]
        var oldDisplay = display
        oldDisplay.removeValue(forKey: "itemColumns")
        var oldRoot = root
        oldRoot["display"] = oldDisplay
        let old = try PresetExchange.decode(JSONSerialization.data(withJSONObject: oldRoot), base: saved)
        precondition(old.preferences.itemColumns == nil)
        precondition(display["position"] == nil && display["refreshMilliseconds"] == nil && display["presets"] == nil)
        var mutated = root
        display["metrics"] = ["cpu", "fps"]
        display["width"] = 1920
        mutated["display"] = display
        let fallback = try PresetExchange.decode(JSONSerialization.data(withJSONObject: mutated), base: saved)
        precondition(fallback.unknownMetrics == ["fps"] && fallback.preferences.metrics == [.cpu])
        precondition(fallback.preferences.displayItems?.last?.template == "{fps}")
        precondition(fallback.preferences.width == 560)

        display["processName"] = "private"
        mutated["display"] = display
        let privateField = try JSONSerialization.data(withJSONObject: mutated)
        display.removeValue(forKey: "processName")
        var items = display["displayItems"] as! [[String: Any]]
        items[0]["color"] = "#12ZZ33"
        items[0]["threshold"] = -1
        display["displayItems"] = items
        mutated["display"] = display
        let invalidItem = try JSONSerialization.data(withJSONObject: mutated)
        mutated = root
        mutated["version"] = 2
        let newVersion = try JSONSerialization.data(withJSONObject: mutated)
        mutated = root
        oldDisplay["itemColumns"] = 5
        mutated["display"] = oldDisplay
        let invalidGrid = try JSONSerialization.data(withJSONObject: mutated)
        let duplicate = Data(#"{"name":"one","\u006eame":"two","version":1}"#.utf8)
        for invalid in [privateField, invalidItem, newVersion, invalidGrid, duplicate, Data(count: PresetExchange.maxBytes + 1)] {
            do {
                _ = try PresetExchange.decode(invalid, base: saved)
                preconditionFailure("Invalid preset was accepted")
            } catch is PresetExchange.Rejection {}
        }
        print("Display preset tests passed: legacy migration, mixed items, thresholds, staging, persistence, and JSON validation.")
    }

    static func testNetworkAndHistory() {
        let ethernet = NetworkInterface(index: 6, name: "en0")
        let other = NetworkInterface(index: 8, name: "en1")
        var deltas = NetworkDeltas()
        precondition(deltas.sample([ethernet: NetworkBytes(received: 490, sent: 30)], at: 10) == nil)
        let rate = deltas.sample([ethernet: NetworkBytes(received: 990, sent: 70)], at: 12)
        precondition(rate?.download == 250 && rate?.upload == 20)
        precondition(deltas.sample([ethernet: NetworkBytes(received: 4, sent: 3)], at: 13) == nil)
        precondition(deltas.sample([other: NetworkBytes(received: 10000, sent: 500)], at: 14) == nil)
        precondition(deltas.sample([other: NetworkBytes(received: 10100, sent: 600)], at: 25) == nil)
        deltas.reset()
        precondition(deltas.sample([other: NetworkBytes(received: 100, sent: 77)], at: 26) == nil)
        let quiet = [other: NetworkBytes(received: 100, sent: 77)]
        let anomalous = [other: NetworkBytes(received: 9_000, sent: 3_000)]
        precondition(deltas.sample(anomalous, at: 26) == nil)
        precondition(deltas.sample(anomalous, at: 25.5) == nil)
        precondition(deltas.sample(anomalous, at: 26.001) == nil)
        let idle = deltas.sample(quiet, at: 27)
        precondition(idle?.download == 0 && idle?.upload == 0)
        precondition(deltas.sample(nil, at: 28) == nil)
        precondition(deltas.sample(nil, at: 29) == nil)
        precondition(deltas.sample(quiet, at: 30) == nil)
        precondition(deltas.sample(quiet, at: 32)?.download == 0)
        precondition(deltas.sample(anomalous, at: 41) == nil)
        precondition(deltas.sample(anomalous, at: 42)?.upload == 0)

        let history = TrendHistory(length: 3)
        for index in 0..<12 { history.append(Sample(download: Double(index))) }
        let series = history.series(for: .download)!
        precondition(history.revision == 12 && history.length == 10 && series.count == 10)
        precondition(series[0] == 2 && series[series.count - 1] == 11)
        precondition(history.series(for: .ram)?[0] == nil)
        history.append(Sample())
        history.append(Sample(download: 0))
        precondition(series[series.count - 2] == nil && series[series.count - 1] == 0)
        var preferences = Preferences()
        preferences.template = "↑ {up} · ↓ {down}"
        let rows = Template.rows(preferences, sample: Sample(download: 4096, upload: 1024))
        precondition(rows.first?.text == "↑ 1.0 KiB/s · ↓ 4.0 KiB/s" && rows.first?.trend == .upload)
        precondition(Template.rows(preferences, sample: Sample(download: 0)).first?.text == "↑ — · ↓ 0 B/s")
        print("Counter window tests passed: gap, duplicate time, backward time, incomplete read, and measured zero.")
    }

    static func benchmark() {
        var initialUsage = rusage()
        getrusage(RUSAGE_SELF, &initialUsage)
        let telemetry = Telemetry()
        let history = TrendHistory(length: 30)
        var preferences = UserPreset.builtIn[1].apply(to: Preferences())
        preferences.template = Template.example + "\n↓ {down} · ↑ {up}"
        let start = ProcessInfo.processInfo.systemUptime
        var samplesWithNetwork = 0
        for index in 0..<8 {
            if index != 0 { Thread.sleep(forTimeInterval: 1) }
            let sample = telemetry.sample(optional: false, network: true)
            history.append(sample)
            precondition(Template.rows(preferences, sample: sample).count == 3)
            if sample.download != nil { samplesWithNetwork += 1 }
        }
        print(String(format: "Headless sampling benchmark: 8 samples over %.2fs, %d usable network deltas.",
                     ProcessInfo.processInfo.systemUptime - start, samplesWithNetwork))
        var lastUsage = rusage()
        if getrusage(RUSAGE_SELF, &lastUsage) == 0 {
            func milliseconds(_ time: timeval) -> Double { Double(time.tv_sec) * 1000 + Double(time.tv_usec) / 1000 }
            let cpu = milliseconds(lastUsage.ru_utime) + milliseconds(lastUsage.ru_stime)
                - milliseconds(initialUsage.ru_utime) - milliseconds(initialUsage.ru_stime)
            print(String(format: "Process CPU time: %.3f ms; peak RSS: %.2f MiB.",
                         cpu, Double(lastUsage.ru_maxrss) / 1_048_576))
        }
    }
}
