import AppKit
import ImageIO
import ServiceManagement
import SwiftUI

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate, NSWindowDelegate {
    private let store = SettingsStore()
    private let model = AppModel()
    private var statusItem: NSStatusItem!
    private var settingsWindow: NSWindow?
    private var runner: ConnectionRunner?
    private var restartPending = false
    private var runnerGeneration = 0
    private var permissionTimer: Timer?
    private let edgeLabels = EdgeLabelOverlay()
    private lazy var liveInput: LiveInputSettings = {
        let settings = store.load()
        return LiveInputSettings(
            pointerSpeedPercent: settings.pointerSpeedPercent ?? HandoffConfiguration.defaultPointerSpeedPercent,
            scrollSpeedPercent: settings.scrollSpeedPercent ?? HandoffConfiguration.defaultScrollSpeedPercent)
    }()

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        let menu = NSMenu()
        menu.delegate = self
        statusItem.menu = menu
        installMainMenu()
        DiagnosticLog.write("app", "finish=launched;version=\(Self.version);protocol=\(FoldBridgeProtocolClient.productVersion)")

        model.actions = makeActions()
        syncSettings()
        refreshDisplays()
        updateIcon()

        NotificationCenter.default.addObserver(
            self, selector: #selector(screensChanged),
            name: NSApplication.didChangeScreenParametersNotification, object: nil)
        NSWorkspace.shared.notificationCenter.addObserver(
            self, selector: #selector(wallpaperMayHaveChanged),
            name: NSWorkspace.activeSpaceDidChangeNotification, object: nil)
        permissionTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            guard let self else { return }
            let granted = AccessibilityPermission.isGranted
            if self.model.accessibilityGranted != granted { self.model.accessibilityGranted = granted }
        }

        let firstRun = store.load().displayID == nil
        if !AccessibilityPermission.isGranted && !firstRun { AccessibilityPermission.request() }
        refreshDevices()
        start()
        // First launch opens the settings window so the layout can be set visually.
        if firstRun { showSettings() }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showSettings()
        return true
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        edgeLabels.hide()
        guard let runner else { return .terminateNow }
        self.runner = nil
        // Input is released synchronously inside stop(); then allow ADB cleanup briefly.
        runner.stop()
        DispatchQueue.global().async {
            runner.stopAndWait(timeout: 4)
            DispatchQueue.main.async { sender.reply(toApplicationShouldTerminate: true) }
        }
        return .terminateLater
    }

    // MARK: Settings window

    @objc func showSettings() {
        if settingsWindow == nil {
            let window = NSWindow(
                contentRect: NSRect(x: 0, y: 0, width: 880, height: 900),
                styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                backing: .buffered, defer: false)
            window.title = "FoldBridge"
            window.titlebarAppearsTransparent = true
            window.titleVisibility = .hidden
            window.isReleasedWhenClosed = false
            window.appearance = NSAppearance(named: .darkAqua)
            window.backgroundColor = .clear
            window.isOpaque = false
            window.minSize = NSSize(width: 820, height: 620)
            window.contentView = NSHostingView(rootView: SettingsView(model: model))
            window.delegate = self
            window.setFrameAutosaveName("FoldBridgeSettings")
            if !window.setFrameUsingName("FoldBridgeSettings") { window.center() }
            settingsWindow = window
        }
        refreshDisplays()
        refreshDevices()
        model.accessibilityGranted = AccessibilityPermission.isGranted
        model.openAtLogin = SMAppService.mainApp.status == .enabled
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
        settingsWindow?.makeKeyAndOrderFront(nil)
    }

    func windowWillClose(_ notification: Notification) {
        // Back to a menu-bar-only app once the window is gone.
        NSApp.setActivationPolicy(.accessory)
    }

    private func installMainMenu() {
        // A minimal app menu so ⌘, ⌘W and ⌘Q work while the window is frontmost.
        let main = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Settings…", action: #selector(showSettings), keyEquivalent: ",").target = self
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "Hide FoldBridge", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        appMenu.addItem(withTitle: "Quit FoldBridge", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        main.addItem(appItem)
        let windowItem = NSMenuItem()
        let windowMenu = NSMenu(title: "Window")
        windowMenu.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowItem.submenu = windowMenu
        main.addItem(windowItem)
        NSApp.mainMenu = main
    }

    // MARK: Actions from the window and menu

    private func makeActions() -> AppModel.Actions {
        var actions = AppModel.Actions()
        actions.start = { [weak self] in
            if !AccessibilityPermission.isGranted { AccessibilityPermission.request() }
            self?.start()
        }
        actions.stop = { [weak self] in self?.stop() }
        actions.setLayout = { [weak self] id, edge in self?.setLayout(displayID: id, edge: edge) }
        actions.choosePhone = { [weak self] serial in self?.choosePhone(serial) }
        actions.refreshDevices = { [weak self] in self?.refreshDevices() }
        actions.setPointerSpeed = { [weak self] in self?.setSpeeds(pointer: $0, scroll: nil) }
        actions.setScrollSpeed = { [weak self] in self?.setSpeeds(pointer: nil, scroll: $0) }
        actions.previewLabelBrightness = { [weak self] in self?.edgeLabels.setBrightness($0) }
        actions.saveLabelBrightness = { [weak self] percent in
            self?.store.update { $0.macLabelBrightnessPercent = percent }
            self?.edgeLabels.setBrightness(percent)
            self?.syncSettings()
        }
        actions.chooseAdb = { [weak self] in self?.chooseAdb() }
        actions.resetAdb = { [weak self] in
            self?.store.update { $0.adbPath = nil }
            self?.syncSettings()
            self?.restartIfRunning()
        }
        actions.openAccessibility = { Self.openAccessibilitySettings() }
        actions.openLog = { Self.openLog() }
        actions.setOpenAtLogin = { [weak self] enabled in self?.setOpenAtLogin(enabled) }
        actions.pair = { [weak self] address, code, connect, done in self?.pair(address: address, code: code, connect: connect, done: done) }
        return actions
    }

    private func setLayout(displayID: String, edge: HandoffEdge) {
        let current = store.load()
        guard current.displayID != displayID || HandoffEdge.parse(current.desktopEdge) != edge else { return }
        store.update { $0.displayID = displayID; $0.desktopEdge = edge.rawValue }
        DiagnosticLog.write("settings", "finish=layout_changed;edge=\(edge.rawValue)")
        syncSettings()
        restartIfRunning()
    }

    private func choosePhone(_ serial: String?) {
        store.update {
            $0.deviceSerial = serial
            $0.connectionMode = serial.map { AdbDevice.isWirelessSerial($0) ? .wireless : .usb } ?? .usb
        }
        syncSettings()
        restartIfRunning()
    }

    /// Speeds apply live to the running session, like the Windows app.
    private func setSpeeds(pointer: Int?, scroll: Int?) {
        store.update {
            if let pointer { $0.pointerSpeedPercent = pointer }
            if let scroll { $0.scrollSpeedPercent = scroll }
        }
        liveInput.update(pointerSpeedPercent: pointer ?? liveInput.pointerSpeedPercent, scrollSpeedPercent: scroll ?? liveInput.scrollSpeedPercent)
        DiagnosticLog.write("settings", "finish=live_speed_update;pointerPercent=\(liveInput.pointerSpeedPercent);scrollPercent=\(liveInput.scrollSpeedPercent)")
        syncSettings()
    }

    private func chooseAdb() {
        let panel = NSOpenPanel()
        panel.title = "Choose adb"
        panel.message = "Choose the adb tool from Android platform-tools."
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.showsHiddenFiles = true
        panel.directoryURL = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Android/sdk/platform-tools")
        let present: (NSApplication.ModalResponse) -> Void = { [weak self] response in
            guard response == .OK, let url = panel.url, let self else { return }
            guard FileManager.default.isExecutableFile(atPath: url.path) else {
                self.model.notice = SessionNotice(summary: "That file is not adb", detail: "Choose the adb executable inside platform-tools.")
                return
            }
            self.store.update { $0.adbPath = url.path }
            self.syncSettings()
            self.restartIfRunning()
        }
        if let window = settingsWindow { panel.beginSheetModal(for: window, completionHandler: present) } else { present(panel.runModal()) }
    }

    private func setOpenAtLogin(_ enabled: Bool) {
        do {
            if enabled { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {
            model.notice = SessionNotice(summary: "Open at login could not be changed", detail: error.localizedDescription)
        }
        model.openAtLogin = SMAppService.mainApp.status == .enabled
    }

    private func pair(address: String, code: String, connect: String?, done: @escaping (Result<String, FoldBridgeError>) -> Void) {
        let adbPath = store.load().adbPath
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let outcome: Result<String, FoldBridgeError>
            do {
                guard case .success(let pairing?) = WirelessEndpoint.normalize(address) else {
                    throw FoldBridgeError("Enter the pairing address as host:port, for example 192.168.1.20:41731.")
                }
                guard code.count == 6, code.allSatisfy(\.isNumber) else { throw FoldBridgeError("Enter the six-digit pairing code.") }
                var connectEndpoint: String?
                if let connect {
                    guard case .success(let normalized) = WirelessEndpoint.normalize(connect) else {
                        throw FoldBridgeError("Enter the connection address as host:port.")
                    }
                    connectEndpoint = normalized
                }
                let adb = try AdbLocator.find(explicitPath: adbPath)
                try AdbConnectionTools.pairWireless(adb, endpoint: pairing, code: code)
                DiagnosticLog.write("connection", "finish=wireless_paired")
                if let connectEndpoint {
                    try AdbConnectionTools.connectWireless(adb, endpoint: connectEndpoint)
                    self?.store.update { $0.wirelessEndpoint = connectEndpoint }
                }
                outcome = .success("Paired. The phone appears in the list once it connects over Wi-Fi.")
            } catch let error as FoldBridgeError {
                outcome = .failure(error)
            } catch {
                outcome = .failure(FoldBridgeError(error.localizedDescription))
            }
            DispatchQueue.main.async {
                done(outcome)
                self?.refreshDevices()
            }
        }
    }

    // MARK: Connection

    private func start() {
        guard runner == nil else { return }
        runnerGeneration += 1
        let generation = runnerGeneration
        model.notice = nil
        let runner = ConnectionRunner(
            settings: store.load(),
            inputSettings: liveInput,
            onStatus: { [weak self] status in
                DispatchQueue.main.async { self?.apply(status, generation: generation) }
            },
            onNotice: { [weak self] notice in
                DispatchQueue.main.async { self?.show(notice, generation: generation) }
            },
            onControl: { [weak self] onPhone in
                DispatchQueue.main.async {
                    guard let self, generation == self.runnerGeneration else { return }
                    self.model.controlOnPhone = onPhone
                }
            })
        self.runner = runner
        model.running = true
        runner.start()
    }

    private func stop() {
        guard let runner else { return }
        self.runner = nil
        model.running = false
        model.controlOnPhone = false
        edgeLabels.hide()
        DiagnosticLog.write("app", "finish=stop_requested")
        runner.stop()
    }

    /// Settings and display changes take effect through a clean stop/start.
    private func restartIfRunning() {
        guard let old = runner, !restartPending else { return }
        restartPending = true
        runner = nil
        model.controlOnPhone = false
        old.stop()
        DispatchQueue.global().async {
            old.stopAndWait()
            DispatchQueue.main.async {
                self.restartPending = false
                self.start()
            }
        }
    }

    private func apply(_ status: ConnectionStatus, generation: Int) {
        // Ignore trailing updates from a runner that was already replaced.
        guard generation == runnerGeneration else { return }
        model.status = status
        if status.state == .stopped || status.state == .error { model.controlOnPhone = false }
        model.running = runner != nil || restartPending
        if let label = status.deviceLabel, let width = status.phoneWidth, let height = status.phoneHeight, width > 0 {
            store.update { $0.lastPhoneLabel = label; $0.lastPhoneWidth = width; $0.lastPhoneHeight = height }
            model.phoneLabel = label
            model.phoneAspect = Double(height) / Double(width)
        }
        updateIcon()
        updateEdgeLabels()
    }

    /// The Mac edge hints show only while the phone is connected, and disappear while
    /// FoldBridge is still looking for it, has lost it, has stopped or has failed.
    private func updateEdgeLabels() {
        let running = model.status.state.showsPhoneEdgeHints && runner != nil
        let settings = store.load()
        guard running, let configuration = SettingsStore.resolveConfiguration(settings, displays: MacDisplays.current()) else {
            edgeLabels.hide()
            return
        }
        edgeLabels.show(configuration, brightnessPercent: settings.effectiveMacLabelBrightnessPercent)
    }

    private func show(_ notice: SessionNotice, generation: Int) {
        guard generation == runnerGeneration else { return }
        model.notice = notice
        DiagnosticLog.write("app", "notice=\(notice.summary)")
        statusItem.button?.toolTip = "FoldBridge — \(notice.summary)"
    }

    @objc private func screensChanged() {
        DiagnosticLog.write("app", "finish=screens_changed")
        refreshDisplays()
        restartIfRunning()
    }

    @objc private func wallpaperMayHaveChanged() {
        if settingsWindow?.isVisible == true { loadWallpapers() }
    }

    // MARK: Model sync

    /// Mirrors saved settings into the model, so the window and menu always agree.
    private func syncSettings() {
        let settings = store.load()
        let displays = model.displays.isEmpty ? MacDisplays.current() : model.displays
        let configuration = SettingsStore.resolveConfiguration(settings, displays: displays)
        model.placement = configuration.map { LayoutCanvas.Placement(displayID: $0.display.id, edge: $0.desktopEdge) }
        model.bridgeDisplayID = configuration?.bridgeDisplay?.id
        model.deviceSerial = settings.deviceSerial
        model.connectionMode = settings.connectionMode ?? .usb
        model.pointerSpeed = liveInput.pointerSpeedPercent
        model.scrollSpeed = liveInput.scrollSpeedPercent
        model.labelBrightness = settings.effectiveMacLabelBrightnessPercent
        model.explicitAdbPath = settings.adbPath
        model.resolvedAdbPath = try? AdbLocator.find(explicitPath: settings.adbPath).path
        if model.phoneLabel == nil { model.phoneLabel = settings.lastPhoneLabel }
        if let width = settings.lastPhoneWidth, let height = settings.lastPhoneHeight, width > 0, model.status.phoneWidth == nil {
            model.phoneAspect = Double(height) / Double(width)
        }
    }

    private func refreshDisplays() {
        model.displays = MacDisplays.current()
        model.notchedDisplays = Set(MacDisplays.screensByID().compactMap { id, screen in screen.safeAreaInsets.top > 0 ? id : nil })
        syncSettings()
        loadWallpapers()
    }

    /// Each display's own wallpaper, as a small thumbnail loaded off the main thread.
    private func loadWallpapers() {
        let targets = MacDisplays.screensByID().compactMap { id, screen in
            NSWorkspace.shared.desktopImageURL(for: screen).map { (id, $0) }
        }
        DispatchQueue.global(qos: .utility).async { [weak self] in
            var images: [String: NSImage] = [:]
            for (id, url) in targets {
                guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
                      let image = CGImageSourceCreateThumbnailAtIndex(source, 0, [
                          kCGImageSourceCreateThumbnailFromImageAlways: true,
                          kCGImageSourceThumbnailMaxPixelSize: 720,
                          kCGImageSourceCreateThumbnailWithTransform: true,
                      ] as CFDictionary)
                else { continue }
                images[id] = NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height))
            }
            DispatchQueue.main.async { self?.model.wallpapers = images }
        }
    }

    private func refreshDevices() {
        guard !model.refreshingDevices else { return }
        model.refreshingDevices = true
        let adbPath = store.load().adbPath
        DispatchQueue.global().async {
            let found = (try? AdbDeviceDiscovery.list(AdbLocator.find(explicitPath: adbPath))) ?? []
            DispatchQueue.main.async {
                self.model.devices = found
                self.model.refreshingDevices = false
            }
        }
    }

    // MARK: Menu

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        refreshDevices()
        let status = model.status

        menu.addItem(disabled(model.controlOnPhone ? "On your phone" : status.summary, bold: true))
        for line in wrap(status.detail, width: 52) { menu.addItem(disabled(line)) }
        if let notice = model.notice {
            menu.addItem(.separator())
            menu.addItem(disabled("⚠︎ \(notice.summary)", bold: true))
            for line in wrap(notice.detail, width: 52) { menu.addItem(disabled(line)) }
        }
        menu.addItem(.separator())
        if runner == nil {
            menu.addItem(item("Start FoldBridge", #selector(startClicked)))
        } else {
            menu.addItem(item("Stop FoldBridge", #selector(stopClicked)))
        }
        if !AccessibilityPermission.isGranted {
            menu.addItem(item("Allow Accessibility Access…", #selector(permissionClicked)))
        }
        menu.addItem(item("Settings & Desk Layout…", #selector(showSettings), key: ","))
        menu.addItem(.separator())
        menu.addItem(submenu("Phone", phoneMenu()))
        menu.addItem(submenu("Phone Position", positionMenu()))
        menu.addItem(submenu("Pointer Speed", speedMenu(LiveInputSettings.pointerPresets, current: liveInput.pointerSpeedPercent, action: #selector(pointerSpeedClicked(_:)))))
        menu.addItem(submenu("Scroll Speed", speedMenu(LiveInputSettings.scrollPresets, current: liveInput.scrollSpeedPercent, action: #selector(scrollSpeedClicked(_:)))))
        menu.addItem(.separator())
        menu.addItem(disabled("Emergency stop: ⌃⌥Q"))
        menu.addItem(item("Open Diagnostic Log", #selector(openLogClicked)))
        menu.addItem(item("Quit FoldBridge", #selector(quitClicked), key: "q"))
    }

    private func phoneMenu() -> NSMenu {
        let menu = NSMenu()
        let automatic = item("Automatic (single USB phone)", #selector(phoneClicked(_:)))
        automatic.representedObject = nil
        automatic.state = model.deviceSerial == nil ? .on : .off
        menu.addItem(automatic)
        let authorized = model.devices.filter(\.isAuthorized)
        if !authorized.isEmpty { menu.addItem(.separator()) }
        for device in authorized {
            let entry = item("\(device.label.replacingOccurrences(of: "_", with: " ")) — \(device.isWireless ? "Wi-Fi" : "USB")", #selector(phoneClicked(_:)))
            entry.representedObject = device.serial
            entry.state = model.deviceSerial == device.serial ? .on : .off
            entry.toolTip = device.serial
            menu.addItem(entry)
        }
        if let saved = model.deviceSerial, !authorized.contains(where: { $0.serial == saved }) {
            let entry = item("\(saved) — not connected", #selector(phoneClicked(_:)))
            entry.representedObject = saved
            entry.state = .on
            menu.addItem(entry)
        }
        return menu
    }

    private func positionMenu() -> NSMenu {
        let menu = NSMenu()
        for edge in HandoffEdge.allCases {
            let entry = item("\(edge.title) of \(model.selectedDisplay?.name ?? "the Mac display")", #selector(positionClicked(_:)))
            entry.representedObject = edge.rawValue
            entry.state = edge == model.placement?.edge ? .on : .off
            menu.addItem(entry)
        }
        return menu
    }

    private func speedMenu(_ presets: [(percent: Int, title: String)], current: Int, action: Selector) -> NSMenu {
        let menu = NSMenu()
        for preset in presets {
            let entry = item("\(preset.title) (\(preset.percent)%)", action)
            entry.tag = preset.percent
            entry.state = preset.percent == current ? .on : .off
            menu.addItem(entry)
        }
        return menu
    }

    @objc private func pointerSpeedClicked(_ sender: NSMenuItem) { setSpeeds(pointer: sender.tag, scroll: nil) }
    @objc private func scrollSpeedClicked(_ sender: NSMenuItem) { setSpeeds(pointer: nil, scroll: sender.tag) }
    @objc private func startClicked() { model.actions.start() }
    @objc private func stopClicked() { stop() }
    @objc private func permissionClicked() { Self.openAccessibilitySettings() }
    @objc private func phoneClicked(_ sender: NSMenuItem) { choosePhone(sender.representedObject as? String) }

    @objc private func positionClicked(_ sender: NSMenuItem) {
        guard let edge = HandoffEdge.parse(sender.representedObject as? String),
              let id = model.placement?.displayID ?? MacDisplays.current().first?.id else { return }
        setLayout(displayID: id, edge: edge)
    }

    @objc private func openLogClicked() { Self.openLog() }
    @objc private func quitClicked() { NSApp.terminate(nil) }

    private static func openAccessibilitySettings() {
        AccessibilityPermission.request()
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    private static func openLog() {
        if FileManager.default.fileExists(atPath: DiagnosticLog.url.path) {
            NSWorkspace.shared.open(DiagnosticLog.url)
        } else {
            NSWorkspace.shared.open(DiagnosticLog.url.deletingLastPathComponent())
        }
    }

    // MARK: Helpers

    private func updateIcon() {
        let symbol: String
        switch model.status.state {
        case .active: symbol = "iphone.radiowaves.left.and.right"
        case .connecting, .reconnecting: symbol = "iphone"
        case .error: symbol = "exclamationmark.triangle"
        case .stopped: symbol = "iphone.slash"
        }
        let image = NSImage(systemSymbolName: symbol, accessibilityDescription: "FoldBridge — \(model.status.summary)")
        image?.isTemplate = true
        statusItem.button?.image = image
        statusItem.button?.toolTip = "FoldBridge — \(model.status.summary)"
    }

    private func item(_ title: String, _ action: Selector, key: String = "") -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
        item.target = self
        return item
    }

    private func disabled(_ title: String, bold: Bool = false) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.isEnabled = false
        if bold {
            item.attributedTitle = NSAttributedString(string: title, attributes: [.font: NSFont.boldSystemFont(ofSize: NSFont.systemFontSize)])
        }
        return item
    }

    private func submenu(_ title: String, _ menu: NSMenu) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.submenu = menu
        return item
    }

    private func wrap(_ text: String, width: Int) -> [String] {
        var lines: [String] = [], current = ""
        for word in text.split(separator: " ") {
            if !current.isEmpty && current.count + word.count + 1 > width {
                lines.append(current); current = ""
            }
            current += current.isEmpty ? String(word) : " \(word)"
        }
        if !current.isEmpty { lines.append(current) }
        return lines
    }

    static var version: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
    }
}
