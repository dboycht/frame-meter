import AppKit
import Foundation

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
    private var visible = true
    private var screenAsleep = false
    private var inactiveSession = false
    private var requestedPosition: SavedPosition?
    private var discardPosition: SavedPosition?

    init(smoke: Bool) { self.smoke = smoke }

    func applicationDidFinishLaunching(_ notification: Notification) {
        preferences = smoke ? Preferences() : store.load()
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
        panel.title = "Frame Meter Lite 浮窗"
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
        menu.addItem(menuItem("显示浮窗", #selector(toggleOverlay), key: ""))
        menu.items[0].state = visible ? .on : .off
        menu.addItem(menuItem("设置…", #selector(openSettings), key: ","))
        menu.addItem(menuItem("关于 Frame Meter Lite", #selector(showAbout), key: ""))
        menu.addItem(.separator())
        menu.addItem(menuItem("退出", #selector(quit), key: "q"))
        item.menu = menu
        statusItem = item
    }

    private func menuItem(_ title: String, _ action: Selector, key: String) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
        item.target = self
        return item
    }

    private func sampleAndRender() {
        guard !screenAsleep, !inactiveSession, visible || settings != nil else { return }
        let optional = preferences.metrics.contains(.disk) || preferences.metrics.contains(.battery) ||
            !Template.referenced(preferences.template).isDisjoint(with: ["disk", "battery"])
        lastSample = telemetry.sample(optional: optional)
        render()
    }

    private func render() {
        guard let panel, !screenAsleep, !inactiveSession else { return }
        let editing = settings != nil
        let rows = Template.rows(preferences, sample: lastSample)
        settings?.preview.show(preferences, rows: rows)
        guard (visible || editing) && (!rows.isEmpty || editing) else { panel.orderOut(nil); return }
        dashboard.show(preferences, rows: rows, editing: editing)
        let size = dashboard.desiredSize
        let screen = NSScreen.main ?? NSScreen.screens.first
        guard let screen else { return }
        let anchor: SavedPosition
        if let requestedPosition {
            anchor = requestedPosition
            self.requestedPosition = nil
        } else if panel.isVisible {
            anchor = position(of: panel)
        } else {
            anchor = SavedPosition(x: screen.visibleFrame.maxX - size.width - 20, y: screen.visibleFrame.maxY - 24)
        }

        let screenPoint = NSPoint(x: anchor.x + 1, y: anchor.y - 1)
        let area = (NSScreen.screens.first { $0.frame.contains(screenPoint) } ?? screen).visibleFrame
        let x = max(area.minX, min(area.maxX - size.width, anchor.x))
        let y = max(area.minY, min(area.maxY - size.height, anchor.y - size.height))
        let frame = NSRect(x: x, y: y, width: size.width, height: size.height)
        if panel.frame != frame { panel.setFrame(frame, display: true) }
        if !panel.isVisible { panel.orderFrontRegardless() }
    }

    private func position(of panel: NSPanel) -> SavedPosition {
        SavedPosition(x: panel.frame.minX, y: panel.frame.maxY)
    }

    private func resetTimer() {
        timer?.invalidate()
        guard !screenAsleep, !inactiveSession, visible || settings != nil else { return }
        let period = Double(preferences.refreshMilliseconds) / 1000
        let next = Timer(timeInterval: period, repeats: true) { [weak self] _ in self?.sampleAndRender() }
        next.tolerance = period * 0.1
        RunLoop.main.add(next, forMode: .common)
        timer = next
    }

    @objc private func toggleOverlay() {
        visible.toggle()
        statusItem?.menu?.items.first?.state = visible ? .on : .off
        if !visible, let panel, panel.isVisible { requestedPosition = position(of: panel) }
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
        if let panel, panel.isVisible { discardPosition = position(of: panel) }
        else { discardPosition = requestedPosition ?? previous.position }
        let controller = SettingsWindow(preferences)
        controller.onPreview = { [weak self] draft in
            guard let self else { return }
            let intervalChanged = self.preferences.refreshMilliseconds != draft.refreshMilliseconds
            self.preferences = draft
            if intervalChanged { self.resetTimer() }
            self.sampleAndRender()
        }
        controller.onSave = { [weak self] draft in
            guard let self else { return }
            var value = draft
            if let panel = self.panel, panel.isVisible { value.position = self.position(of: panel) }
            try self.store.save(value)
            self.preferences = value
        }
        controller.onClose = { [weak self] saved in
            guard let self else { return }
            if !saved {
                self.preferences = previous
                self.requestedPosition = self.discardPosition
            }
            if !self.visible, let panel = self.panel, self.requestedPosition == nil {
                self.requestedPosition = self.position(of: panel)
            }
            self.settings = nil
            self.panel?.ignoresMouseEvents = true
            self.panel?.isMovableByWindowBackground = false
            self.render()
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
        NSApp.orderFrontStandardAboutPanel(options: [
            .applicationName: "Frame Meter Lite",
            .credits: NSAttributedString(string: "原生 macOS 性能浮窗")
        ])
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
        if let panel, panel.isVisible { requestedPosition = position(of: panel) }
        panel?.orderOut(nil)
        timer?.invalidate()
    }

    private func resume() {
        sampleAndRender()
        resetTimer()
    }

    private func runSmoke() {
        let initial = telemetry.sample(optional: true)
        DispatchQueue.main.asyncAfter(deadline: .now() + .milliseconds(300)) {
            let sample = self.telemetry.sample(optional: true)
            let nativeSettings = SettingsWindow(Preferences())
            let size = nativeSettings.window?.contentView?.frame.size.width ?? 0
            let metrics = Template.rows(Preferences(), sample: sample)
            nativeSettings.preview.show(Preferences(), rows: metrics)
            let valid = initial.memoryTotal != nil && sample.cpu != nil && size > 0 &&
                self.panel?.ignoresMouseEvents == true && self.statusItem?.menu?.items.count == 5 && metrics.count == 3 &&
                self.renderSmokeStyles(metrics)
            if valid { print("GUI smoke: AppKit launched, menu and settings constructed, all three styles rendered offscreen, click-through configured, live CPU/RAM sampled.") }
            else { FileHandle.standardError.write(Data("GUI smoke failed.\n".utf8)) }
            exit(valid ? 0 : 1)
        }
    }

    private func renderSmokeStyles(_ rows: [DisplayRow]) -> Bool {
        let preview = DashboardView(preview: false)
        for mode in OverlayMode.allCases {
            var configuration = Preferences()
            configuration.mode = mode
            preview.show(configuration, rows: rows)
            preview.frame = NSRect(origin: .zero, size: preview.desiredSize)
            guard let image = preview.bitmapImageRepForCachingDisplay(in: preview.bounds) else { return false }
            preview.cacheDisplay(in: preview.bounds, to: image)
            if image.pixelsWide <= 0 || image.pixelsHigh <= 0 { return false }
        }
        return true
    }
}

let app = NSApplication.shared
let delegate = FrameMeterApp(smoke: CommandLine.arguments.contains("--smoke-test"))
app.setActivationPolicy(.accessory)
app.delegate = delegate
app.run()
