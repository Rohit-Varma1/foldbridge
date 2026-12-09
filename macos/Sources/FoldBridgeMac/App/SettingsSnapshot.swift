import AppKit
import SwiftUI

/// Renders the settings window offscreen with sample state, for design review without
/// screen-recording access. Uses the real displays and wallpapers; the phone is simulated.
enum SettingsSnapshot {
    static func render(to url: URL, onPhone: Bool = ProcessInfo.processInfo.environment["FB_ON_PHONE"] != nil) throws {
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.prohibited)
        let model = AppModel()
        model.displays = MacDisplays.current()
        model.notchedDisplays = Set(MacDisplays.screensByID().compactMap { $0.value.safeAreaInsets.top > 0 ? $0.key : nil })
        for (id, screen) in MacDisplays.screensByID() {
            if let wallpaper = NSWorkspace.shared.desktopImageURL(for: screen), let image = NSImage(contentsOf: wallpaper) { model.wallpapers[id] = image }
        }
        let settings = SettingsStore().load()
        if let configuration = SettingsStore.resolveConfiguration(settings, displays: model.displays) {
            let edge = HandoffEdge.parse(ProcessInfo.processInfo.environment["FB_EDGE"]) ?? configuration.desktopEdge
            model.placement = .init(displayID: configuration.display.id, edge: edge)
            model.bridgeDisplayID = configuration.bridgeDisplay?.id
        }
        model.status = ConnectionStatus(state: .active, summary: "FoldBridge is active", detail: "Pixel 11 Pro • Built-in Retina Display • Wi-Fi • Phone on the right",
                                        deviceLabel: "Pixel 11 Pro", phoneWidth: 1080, phoneHeight: 2410)
        model.running = true
        model.controlOnPhone = onPhone
        model.phoneLabel = "Pixel 11 Pro"
        model.phoneAspect = 2410.0 / 1080.0
        model.devices = [
            AdbDevice(serial: "100.64.0.10:5555", state: "device", description: "model:Pixel_11_Pro"),
            AdbDevice(serial: "R5GL74T017N", state: "device", description: "usb:1-1 model:SM_F971U1"),
        ]
        model.deviceSerial = settings.deviceSerial
        model.resolvedAdbPath = try? AdbLocator.find(explicitPath: settings.adbPath).path
        model.accessibilityGranted = AccessibilityPermission.isGranted
        model.labelBrightness = settings.effectiveMacLabelBrightnessPercent

        let size = NSSize(width: 880, height: 1260)
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless], backing: .buffered, defer: false)
        window.appearance = NSAppearance(named: .darkAqua)
        let host = NSHostingView(rootView: SettingsView(model: model).background(Color(red: 0.07, green: 0.08, blue: 0.12)))
        host.frame = NSRect(origin: .zero, size: size)
        window.contentView = host
        host.layoutSubtreeIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.6))
        guard let bitmap = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { throw FoldBridgeError("Could not render") }
        host.cacheDisplay(in: host.bounds, to: bitmap)
        guard let png = bitmap.representation(using: .png, properties: [:]) else { throw FoldBridgeError("Could not encode PNG") }
        try png.write(to: url)
        print("Rendered settings to \(url.path)")
    }
}
