import AppKit
import Foundation
import ServiceManagement

final class FrameMeterApp: NSObject, NSApplicationDelegate {
    private let store = PreferencesStore.local
    private let telemetry = Telemetry()
    private let dashboard = DashboardView(preview: false)
    private let smoke: Bool
    private var preferences = Preferences()
    private var panel: NSPanel?
    private var statusItem: NSStatusItem?
    private var settings: SettingsWindow?
    private var timer: Timer?
    private var lastSample = Sample()
    private var history: TrendHistory?
    private var needOptionalMetrics = false
    private var needHealthMetrics = false
    private var needNetwork = false
    private var visible = true
    private var screenAsleep = false
    private var inactiveSession = false
    private var requestedPosition: SavedPosition?
    private var lastPosition: SavedPosition?
    private var discardPosition: SavedPosition?

    init(smoke: Bool) { self.smoke = smoke }

    func applicationDidFinishLaunching(_ notification: Notification) {
        preferences = smoke ? Preferences() : store.load()
        UiLanguage.apply(preferences.language)
        configureMetrics()
        requestedPosition = preferences.position
        buildPanel()
        buildMenu()
        if smoke {
            runSmoke()
            return
        }

        let workspace = NSWorkspace.shared.notificationCenter
        workspace.addObserver(self, selector: #selector(screensSleep), name: NSWorkspace.screensDidSleepNotification, object: nil)
        workspace.addObserver(self, selector: #selector(screensWake), name: NSWorkspace.screensDidWakeNotification, object: nil)
        workspace.addObserver(self, selector: #selector(sessionInactive), name: NSWorkspace.sessionDidResignActiveNotification, object: nil)
        workspace.addObserver(self, selector: #selector(sessionActive), name: NSWorkspace.sessionDidBecomeActiveNotification, object: nil)
        NotificationCenter.default.addObserver(self, selector: #selector(displayChanged),
                                               name: NSApplication.didChangeScreenParametersNotification, object: nil)
        sampleAndRender()
        resetTimer()
    }

    func applicationWillTerminate(_ notification: Notification) {
        timer?.invalidate()
        NSWorkspace.shared.notificationCenter.removeObserver(self)
        NotificationCenter.default.removeObserver(self)
    }

    private func buildPanel() {
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 10, height: 10),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.title = UiLanguage.text("Frame Meter Lite 浮窗")
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.level = .floating
        panel.hidesOnDeactivate = false
        panel.ignoresMouseEvents = true
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        panel.animationBehavior = .none
        panel.isReleasedWhenClosed = false
        panel.contentView = dashboard
        self.panel = panel
    }

    private func buildMenu() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if smoke { item.isVisible = false }
        if let symbol = NSImage(systemSymbolName: "waveform.path", accessibilityDescription: "Frame Meter Lite") {
            symbol.isTemplate = true
            item.button?.image = symbol
        } else {
            item.button?.title = "FM"
        }
        item.button?.toolTip = "Frame Meter Lite"
        let menu = NSMenu()
        menu.addItem(menuItem(UiLanguage.text("显示浮窗"), #selector(toggleOverlay), key: ""))
        menu.items[0].state = visible ? .on : .off
        menu.addItem(menuItem(UiLanguage.text("设置…"), #selector(openSettings), key: ","))
        menu.addItem(menuItem(UiLanguage.text("关于 Frame Meter Lite"), #selector(showAbout), key: ""))
        menu.addItem(.separator())
        menu.addItem(menuItem(UiLanguage.text("退出"), #selector(quit), key: "q"))
        item.menu = menu
        statusItem = item
    }

    private func menuItem(_ title: String, _ action: Selector, key: String) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
        item.target = self
        return item
    }

    private func configureMetrics() {
        let requested = Template.referenced(by: preferences)
        needOptionalMetrics = preferences.metrics.contains(.disk) || preferences.metrics.contains(.battery) ||
            !requested.isDisjoint(with: ["disk", "battery"])
        let healthTokens: Set<String> = ["thermal", "swap", "power"]
        needHealthMetrics = !requested.isDisjoint(with: healthTokens) ||
            preferences.metrics.contains { healthTokens.contains($0.rawValue) }
        needNetwork = preferences.metrics.contains(.download) || preferences.metrics.contains(.upload) ||
            !requested.isDisjoint(with: ["down", "up"])
        let length = TrendHistory.capacity(preferences.historyLength ?? 30)
        let showHistory = preferences.useDisplayItems == true
            ? preferences.displayItems?.contains(where: { $0.style == .trend }) == true
            : preferences.showHistory == true
        if !showHistory { history = nil }
        else if history?.length != length { history = TrendHistory(length: length) }
    }

    private func sampleAndRender(recordHistory: Bool = true) {
        guard !screenAsleep, !inactiveSession, visible || settings != nil else { return }
        lastSample = telemetry.sample(optional: needOptionalMetrics, network: needNetwork, health: needHealthMetrics)
        if recordHistory { history?.append(lastSample) }
        render()
    }

    private func render() {
        guard let panel, !screenAsleep, !inactiveSession else { return }
        let editing = settings != nil
        let rows = Template.rows(preferences, sample: lastSample)
        settings?.preview.show(preferences, rows: rows, trends: history)
        guard (visible || editing) && (!rows.isEmpty || editing) else { hideOverlay(); return }
        dashboard.show(preferences, rows: rows, editing: editing, trends: history)
        let size = dashboard.desiredSize
        let screens = NSScreen.screens
        guard let screen = NSScreen.main ?? screens.first else { return }
        let anchor = requestedPosition ?? (panel.isVisible ? position(of: panel) : lastPosition) ??
            OverlayPlacement.upperRight(in: screen.visibleFrame, size: size)
        let areas = screens.map { OverlayPlacement.Screen(frame: $0.frame, visible: $0.visibleFrame) }
        guard let frame = OverlayPlacement.frame(for: anchor, size: size, screens: areas) else { return }
        requestedPosition = nil
        if panel.frame != frame { panel.setFrame(frame, display: true) }
        lastPosition = position(of: panel)
        if !panel.isVisible { panel.orderFrontRegardless() }
    }

    private func position(of panel: NSPanel) -> SavedPosition {
        SavedPosition(x: panel.frame.minX, y: panel.frame.maxY)
    }

    private func hideOverlay() {
        if let panel, panel.isVisible { lastPosition = position(of: panel) }
        panel?.orderOut(nil)
    }

    private func resetTimer() {
        timer?.invalidate()
        guard !screenAsleep, !inactiveSession, visible || settings != nil else {
            telemetry.pause()
            return
        }
        let period = Double(preferences.refreshMilliseconds) / 1000
        let next = Timer(timeInterval: period, repeats: true) { [weak self] _ in self?.sampleAndRender() }
        next.tolerance = period * 0.1
        RunLoop.main.add(next, forMode: .common)
        timer = next
    }

    @objc private func toggleOverlay() {
        visible.toggle()
        statusItem?.menu?.items.first?.state = visible ? .on : .off
        if !visible && settings == nil { history?.append(Sample()) }
        sampleAndRender()
        render()
        resetTimer()
    }

    @objc private func openSettings() {
        if let settings {
            activate()
            settings.window?.makeKeyAndOrderFront(nil)
            return
        }

        let previous = preferences
        let previousHistory = history
        if let panel, panel.isVisible { discardPosition = position(of: panel) }
        else { discardPosition = requestedPosition ?? lastPosition ?? previous.position }
        let login = SMAppService.mainApp
        let controller = SettingsWindow(preferences, loginStatus: login.status)
        controller.onResetPosition = { [weak self, weak controller] in
            guard let self, let screen = controller?.window?.screen ?? NSScreen.main else { return }
            self.requestedPosition = OverlayPlacement.upperRight(in: screen.visibleFrame, size: self.dashboard.desiredSize)
            self.render()
        }
        controller.onPreview = { [weak self] draft in
            guard let self else { return }
            let intervalChanged = self.preferences.refreshMilliseconds != draft.refreshMilliseconds
            let hadOptional = self.needOptionalMetrics
            let hadNetwork = self.needNetwork
            let hadHealth = self.needHealthMetrics
            self.preferences = draft
            self.configureMetrics()
            if intervalChanged { self.resetTimer() }
            if hadOptional != self.needOptionalMetrics || hadNetwork != self.needNetwork ||
                hadHealth != self.needHealthMetrics {
                self.sampleAndRender(recordHistory: false)
            } else {
                self.render()
            }
        }
        controller.onSave = { [weak self] draft, loginChange in
            guard let self else { return }
            var value = draft
            if let panel = self.panel, panel.isVisible { value.position = self.position(of: panel) }
            if let loginChange {
                if loginChange { try login.register() } else { try login.unregister() }
            }
            do {
                try self.store.save(value)
            } catch {
                if let loginChange {
                    if loginChange { try login.unregister() } else { try login.register() }
                }
                throw error
            }
            self.preferences = value
            UiLanguage.apply(value.language)
            self.statusItem?.menu?.items[0].title = UiLanguage.text("显示浮窗")
            self.statusItem?.menu?.items[1].title = UiLanguage.text("设置…")
            self.statusItem?.menu?.items[2].title = UiLanguage.text("关于 Frame Meter Lite")
            self.statusItem?.menu?.items[4].title = UiLanguage.text("退出")
            self.panel?.title = UiLanguage.text("Frame Meter Lite 浮窗")
        }
        controller.onClose = { [weak self] saved in
            guard let self else { return }
            if !saved {
                self.preferences = previous
                self.history = previousHistory
                self.requestedPosition = self.discardPosition
            }
            self.configureMetrics()
            self.settings = nil
            self.panel?.ignoresMouseEvents = true
            self.panel?.isMovableByWindowBackground = false
            self.render()
            if !saved && !self.visible { self.lastPosition = self.discardPosition }
            self.resetTimer()
        }
        settings = controller
        panel?.ignoresMouseEvents = false
        panel?.isMovableByWindowBackground = true
        activate()
        controller.showWindow(nil)
        controller.window?.makeKeyAndOrderFront(nil)
        sampleAndRender()
        resetTimer()
    }

    @objc private func showAbout() {
        activate()
        let alert = aboutAlert()
        if alert.runModal() == .alertSecondButtonReturn { NSWorkspace.shared.open(Self.repositoryURL) }
    }

    private static let repositoryURL = URL(string: "https://github.com/dboycht/frame-meter")!

    private func aboutAlert() -> NSAlert {
        let alert = NSAlert()
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""
        alert.messageText = ["Frame Meter Lite", version].filter { !$0.isEmpty }.joined(separator: " ")
        alert.informativeText = [
            UiLanguage.text("原生 macOS 性能浮窗"),
            UiLanguage.text("作者") + "  Mizuki（@dboycht）",
            UiLanguage.text("项目仓库") + "  " + Self.repositoryURL.absoluteString
        ].joined(separator: "\n")
        alert.icon = NSApp.applicationIconImage
        alert.addButton(withTitle: UiLanguage.text("关闭"))
        alert.addButton(withTitle: UiLanguage.text("打开 GitHub 仓库"))
        return alert
    }

    @objc private func quit() { NSApp.terminate(nil) }

    private func activate() {
        if #available(macOS 14, *) { NSApp.activate() }
        else { NSApp.activate(ignoringOtherApps: true) }
    }

    @objc private func displayChanged() { render() }
    @objc private func screensSleep() { screenAsleep = true; suspend() }
    @objc private func screensWake() { screenAsleep = false; resume() }
    @objc private func sessionInactive() { inactiveSession = true; suspend() }
    @objc private func sessionActive() { inactiveSession = false; resume() }

    private func suspend() {
        hideOverlay()
        timer?.invalidate()
        telemetry.pause()
        history?.append(Sample())
    }

    private func resume() {
        sampleAndRender()
        resetTimer()
    }

    private func runSmoke() {
        let initial = telemetry.sample(optional: true, network: true, health: true)
        DispatchQueue.main.asyncAfter(deadline: .now() + .milliseconds(300)) {
            let sample = self.telemetry.sample(optional: true, network: true, health: true)
            UiLanguage.apply("en")
            let nativeSettings = SettingsWindow(Preferences())
            let size = nativeSettings.window?.contentView?.frame.size.width ?? 0
            let metrics = Template.rows(Preferences(), sample: sample)
            var health = Preferences()
            health.metrics = [.thermal, .swap, .power]
            nativeSettings.preview.show(health, rows: Template.rows(health, sample: sample))
            let about = self.aboutAlert()
            let valid = initial.memoryTotal != nil && sample.cpu != nil && size > 0 &&
                nativeSettings.window?.title == "Frame Meter Lite Settings" && nativeSettings.hasFontPreviews &&
                about.informativeText.contains("Mizuki") && about.buttons.count == 2 &&
                self.panel?.ignoresMouseEvents == true && self.statusItem?.menu?.items.count == 5 && metrics.count == 3 &&
                self.renderSmokeStyles(metrics, initial: initial, second: sample)
            if valid { print("GUI smoke: menu/settings constructed; legacy and mixed styles rendered offscreen; click-through configured; live CPU/RAM sampled.") }
            else { FileHandle.standardError.write(Data("GUI smoke failed.\n".utf8)) }
            exit(valid ? 0 : 1)
        }
    }

    private func renderSmokeStyles(_ rows: [DisplayRow], initial: Sample, second: Sample) -> Bool {
        let preview = DashboardView(preview: false)
        let trends = TrendHistory(length: 10)
        trends.append(initial)
        trends.append(second)
        for mode in OverlayMode.allCases {
            var configuration = Preferences()
            configuration.mode = mode
            configuration.showHistory = true
            preview.show(configuration, rows: rows, trends: trends)
            preview.frame = NSRect(origin: .zero, size: preview.desiredSize)
            guard let image = preview.bitmapImageRepForCachingDisplay(in: preview.bounds) else { return false }
            preview.cacheDisplay(in: preview.bounds, to: image)
            if image.pixelsWide <= 0 || image.pixelsHigh <= 0 { return false }
        }
        var mixed = Preferences()
        mixed.useDisplayItems = true
        mixed.columns = 2
        mixed.itemColumns = 1
        mixed.displayItems = zip(ItemStyle.allCases, ["{thermal} · {power}", "{swap}", "{battery}", "{down}"]).map {
            DisplayItem(template: $0.1, style: $0.0, color: "#CCFFAA", rule: .atLeast, threshold: 0)
        }
        let mixedRows = Template.rows(mixed, sample: Sample(cpu: 0.5, memoryUsed: 4, memoryTotal: 8,
                                                          battery: 0.8, download: 1024, thermal: .nominal,
                                                          power: .external, swapUsed: 1 << 30, swapTotal: 2 << 30))
        preview.show(mixed, rows: mixedRows, trends: trends)
        let stacked = preview.desiredSize
        mixed.itemColumns = 4
        preview.show(mixed, rows: mixedRows, trends: trends)
        let grid = preview.desiredSize
        guard grid.height < stacked.height && grid.width == stacked.width else { return false }
        preview.show(mixed, rows: mixedRows, editing: true, trends: trends)
        guard preview.desiredSize.width == grid.width && preview.desiredSize.height > grid.height else { return false }
        preview.show(mixed, rows: mixedRows, trends: trends)
        preview.frame = NSRect(origin: .zero, size: NSSize(width: 184, height: 110))
        guard let image = preview.bitmapImageRepForCachingDisplay(in: preview.bounds) else { return false }
        preview.cacheDisplay(in: preview.bounds, to: image)
        guard image.pixelsWide > 0, image.pixelsHigh > 0 else { return false }
        return true
    }
}

let app = NSApplication.shared
let delegate = FrameMeterApp(smoke: CommandLine.arguments.contains("--smoke-test"))
app.setActivationPolicy(.accessory)
app.delegate = delegate
app.run()
