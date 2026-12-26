import Darwin
import Foundation

@main
enum NativeTests {
    static func main() throws {
        if CommandLine.arguments.contains("--benchmark") {
            benchmark()
            return
        }
        let before = CPUTicks(user: .max - 2, system: 10, idle: 100, nice: 0)
        let after = CPUTicks(user: 1, system: 12, idle: 106, nice: 0)
        precondition(after.usage(since: before) == 0.5)
        precondition(after.usage(since: after) == nil)

        let sample = Sample(cpu: 0.44, memoryUsed: 4_294_967_296, memoryTotal: 8_589_934_592)
        var preferences = Preferences()
        let automatic = Template.rows(preferences, sample: sample)
        precondition(automatic.map(\.value) == ["44%", "50%", "4.00 GiB / 8.00 GiB"])
        preferences.template = "CPU {CPU} · {{ram}}\r\n{ram_used} ＋ {unsupported}\n{battery}"
        let custom = Template.rows(preferences, sample: sample)
        precondition(custom.map(\.value) == ["CPU 44% · {ram}", "4.00 GiB ＋ {unsupported}", "—"])
        precondition(custom.map(\.fraction) == [0.44, 0.5, nil])
        precondition(Template.referenced(preferences.template) == ["cpu", "ram_used", "unsupported", "battery"])
        precondition(Template.limit(String(repeating: "x", count: 1000)).count == 900)
        precondition(Template.limit(String(repeating: "x\n", count: 13)).components(separatedBy: "\n").count == 10)
        testNetworkAndHistory()

        let location = URL(fileURLWithPath: ".tmp/macos-lite-tests/check-\(UUID().uuidString)", isDirectory: true)
        let store = PreferencesStore(url: location.appendingPathComponent("settings.json"))
        precondition(store.load() == Preferences())
        precondition(!FileManager.default.fileExists(atPath: location.path))
        preferences.mode = .dashboard
        preferences.position = SavedPosition(x: 125, y: 420)
        preferences.fontSize = 300
        preferences.presets = [UserPreset(name: "Custom", settings: preferences)]
        try store.save(preferences)
        let restored = store.load()
        precondition(restored == preferences.normalized() && restored.fontSize == 42)
        precondition(restored.presets?.first?.name == "Custom")
        let preset = UserPreset.builtIn[1].apply(to: restored)
        precondition(preset.mode == .bars && preset.showHistory == true)
        precondition(preset.position == preferences.position && preset.presets == preferences.presets)
        var legacy = try JSONSerialization.jsonObject(with: Data(contentsOf: store.url)) as! [String: Any]
        for key in ["presets", "showHistory", "historyLength"] { legacy.removeValue(forKey: key) }
        let decodedLegacy = try JSONDecoder().decode(Preferences.self, from: JSONSerialization.data(withJSONObject: legacy))
        precondition(decodedLegacy.presets == nil && decodedLegacy.historyLength == nil && decodedLegacy.position == restored.position)
        let invalid = Data("invalid preferences".utf8)
        try invalid.write(to: store.url)
        precondition(store.load() == Preferences())
        let unchanged = try Data(contentsOf: store.url)
        precondition(unchanged == invalid)
        try FileManager.default.removeItem(at: location)

        let telemetry = Telemetry()
        let first = telemetry.sample(optional: true, network: true)
        Thread.sleep(forTimeInterval: 0.3)
        let second = telemetry.sample(optional: true, network: true)
        precondition(first.cpu == nil)
        precondition(first.download == nil && first.upload == nil)
        precondition(second.cpu.map { (0...1).contains($0) } == true)
        precondition(second.memoryTotal == ProcessInfo.processInfo.physicalMemory)
        precondition(second.memoryFraction.map { (0...1).contains($0) } == true)
        if let battery = second.battery { precondition((0...1).contains(battery)) }
        if let disk = second.diskFraction { precondition((0...1).contains(disk)) }
        print("Native tests passed: CPU counters, templates, atomic preferences, and live host telemetry.")
        print(String(format: "Live macOS sample: CPU %.1f%%, memory %.1f%% (%.2f GiB total).",
                     second.cpu! * 100, second.memoryFraction! * 100, Double(second.memoryTotal!) / 1_073_741_824))
        if let down = second.download, let up = second.upload {
            precondition(down >= 0 && up >= 0)
            print(String(format: "Live interface sample: down %.0f B/s, up %.0f B/s.", down, up))
        } else { print("Live interface sample unavailable.") }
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

        let history = TrendHistory(length: 3)
        for index in 0..<12 { history.append(Sample(download: Double(index))) }
        let series = history.series(for: .download)!
        precondition(history.revision == 12 && history.length == 10 && series.count == 10)
        precondition(series[0] == 2 && series[series.count - 1] == 11)
        precondition(history.series(for: .ram)?[0] == nil)
        var preferences = Preferences()
        preferences.template = "↑ {up} · ↓ {down}"
        let rows = Template.rows(preferences, sample: Sample(download: 4096, upload: 1024))
        precondition(rows.first?.text == "↑ 1.0 KiB/s · ↓ 4.0 KiB/s" && rows.first?.trend == .upload)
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
