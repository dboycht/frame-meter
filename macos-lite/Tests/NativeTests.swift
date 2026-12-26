import Foundation

@main
enum NativeTests {
    static func main() throws {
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

        let location = URL(fileURLWithPath: ".tmp/macos-lite-tests/check-\(UUID().uuidString)", isDirectory: true)
        let store = PreferencesStore(url: location.appendingPathComponent("settings.json"))
        precondition(store.load() == Preferences())
        precondition(!FileManager.default.fileExists(atPath: location.path))
        preferences.mode = .dashboard
        preferences.position = SavedPosition(x: 125, y: 420)
        preferences.fontSize = 300
        try store.save(preferences)
        let restored = store.load()
        precondition(restored == preferences.normalized() && restored.fontSize == 42)
        let invalid = Data("invalid preferences".utf8)
        try invalid.write(to: store.url)
        precondition(store.load() == Preferences())
        let unchanged = try Data(contentsOf: store.url)
        precondition(unchanged == invalid)
        try FileManager.default.removeItem(at: location)

        let telemetry = Telemetry()
        let first = telemetry.sample(optional: true)
        Thread.sleep(forTimeInterval: 0.3)
        let second = telemetry.sample(optional: true)
        precondition(first.cpu == nil)
        precondition(second.cpu.map { (0...1).contains($0) } == true)
        precondition(second.memoryTotal == ProcessInfo.processInfo.physicalMemory)
        precondition(second.memoryFraction.map { (0...1).contains($0) } == true)
        if let battery = second.battery { precondition((0...1).contains(battery)) }
        if let disk = second.diskFraction { precondition((0...1).contains(disk)) }
        print("Native tests passed: CPU counters, templates, atomic preferences, and live host telemetry.")
        print(String(format: "Live macOS sample: CPU %.1f%%, memory %.1f%% (%.2f GiB total).",
                     second.cpu! * 100, second.memoryFraction! * 100, Double(second.memoryTotal!) / 1_073_741_824))
    }
}
