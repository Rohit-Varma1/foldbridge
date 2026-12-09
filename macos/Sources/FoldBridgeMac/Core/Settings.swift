import Foundation

struct PersistedSettings: Codable, Equatable {
    var displayID: String?
    var desktopEdge: String?
    var adbPath: String?
    var connectionMode: ConnectionMode?
    /// A phone chosen from the Phone menu. When absent, the single authorized phone on the
    /// selected transport is used, exactly like the Windows companion.
    var deviceSerial: String?
    var wirelessEndpoint: String?
    var pointerSpeedPercent: Int?
    var scrollSpeedPercent: Int?
    var macLabelBrightnessPercent: Int?
    /// The most recently connected phone, so the layout editor keeps its real shape offline.
    var lastPhoneLabel: String?
    var lastPhoneWidth: Int?
    var lastPhoneHeight: Int?

    var effectiveMacLabelBrightnessPercent: Int {
        HandoffConfiguration.normalizeMacLabelBrightnessPercent(
            macLabelBrightnessPercent ?? HandoffConfiguration.defaultMacLabelBrightnessPercent)
    }
}

final class SettingsStore {
    let url: URL
    private let lock = NSLock()

    init(url: URL = SettingsStore.defaultURL) { self.url = url }

    static var defaultURL: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/FoldBridge", isDirectory: true)
            .appendingPathComponent("settings.json")
    }

    func load() -> PersistedSettings {
        lock.withLock {
            guard let data = try? Data(contentsOf: url),
                  let settings = try? JSONDecoder().decode(PersistedSettings.self, from: data)
            else { return PersistedSettings() }
            return settings
        }
    }

    func update(_ change: (inout PersistedSettings) -> Void) {
        var settings = load()
        change(&settings)
        lock.withLock {
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
            guard let data = try? encoder.encode(settings) else { return }
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: url, options: .atomic)
        }
    }

    /// Resolves the saved layout against the displays that exist right now. A missing saved
    /// display falls back to the right-most display, matching the Windows default.
    static func resolveConfiguration(_ settings: PersistedSettings, displays: [DesktopDisplay]) -> HandoffConfiguration? {
        let saved = displays.first { $0.id == settings.displayID }
        guard let display = saved ?? HandoffConfiguration.defaultDisplay(displays) else { return nil }
        let edge = HandoffEdge.parse(settings.desktopEdge) ?? .right
        return HandoffConfiguration(
            display: display,
            desktopEdge: edge,
            bridgeDisplay: HandoffConfiguration.findBridgeNeighbor(displays, selected: display, edge: edge),
            pointerSpeedPercent: HandoffConfiguration.normalizePointerSpeedPercent(
                settings.pointerSpeedPercent ?? HandoffConfiguration.defaultPointerSpeedPercent),
            scrollSpeedPercent: HandoffConfiguration.normalizeScrollSpeedPercent(
                settings.scrollSpeedPercent ?? HandoffConfiguration.defaultScrollSpeedPercent))
    }
}
