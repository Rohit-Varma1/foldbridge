import AppKit
import SwiftUI

/// Everything the settings window shows, owned and updated by AppDelegate on the main thread.
final class AppModel: ObservableObject {
    struct Actions {
        var start: () -> Void = {}
        var stop: () -> Void = {}
        var setLayout: (_ displayID: String, _ edge: HandoffEdge) -> Void = { _, _ in }
        var choosePhone: (_ serial: String?) -> Void = { _ in }
        var refreshDevices: () -> Void = {}
        var setPointerSpeed: (Int) -> Void = { _ in }
        var setScrollSpeed: (Int) -> Void = { _ in }
        var previewLabelBrightness: (Int) -> Void = { _ in }
        var saveLabelBrightness: (Int) -> Void = { _ in }
        var chooseAdb: () -> Void = {}
        var resetAdb: () -> Void = {}
        var openAccessibility: () -> Void = {}
        var openLog: () -> Void = {}
        var setOpenAtLogin: (Bool) -> Void = { _ in }
        var pair: (_ address: String, _ code: String, _ connect: String?, _ done: @escaping (Result<String, FoldBridgeError>) -> Void) -> Void = { _, _, _, _ in }
    }

    var actions = Actions()

    @Published var status = ConnectionStatus(state: .stopped, summary: "Stopped", detail: "FoldBridge is not controlling the phone.")
    @Published var notice: SessionNotice?
    @Published var running = false
    @Published var controlOnPhone = false

    @Published var displays: [DesktopDisplay] = []
    @Published var wallpapers: [String: NSImage] = [:]
    @Published var notchedDisplays: Set<String> = []
    @Published var placement: LayoutCanvas.Placement?
    @Published var bridgeDisplayID: String?

    @Published var devices: [AdbDevice] = []
    @Published var refreshingDevices = false
    @Published var deviceSerial: String?
    @Published var connectionMode: ConnectionMode = .usb
    /// Last connected phone, remembered so the layout keeps its real shape between sessions.
    @Published var phoneLabel: String?
    @Published var phoneAspect: Double = 2.2

    @Published var pointerSpeed = HandoffConfiguration.defaultPointerSpeedPercent
    @Published var scrollSpeed = HandoffConfiguration.defaultScrollSpeedPercent
    @Published var labelBrightness = HandoffConfiguration.defaultMacLabelBrightnessPercent

    @Published var explicitAdbPath: String?
    @Published var resolvedAdbPath: String?
    @Published var accessibilityGranted = AccessibilityPermission.isGranted
    @Published var openAtLogin = false

    var selectedDisplay: DesktopDisplay? { displays.first { $0.id == placement?.displayID } }
    var bridgeDisplay: DesktopDisplay? { displays.first { $0.id == bridgeDisplayID } }
}
