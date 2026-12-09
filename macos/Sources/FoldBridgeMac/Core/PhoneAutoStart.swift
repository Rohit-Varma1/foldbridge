import Foundation

/// Decides when the desktop switches FoldBridge on on the phone over ADB.
///
/// - The phone is reachable but FoldBridge is not listening: start it, once per streak.
/// - FoldBridge stopped listening while this desktop was connected: the user (or a crash)
///   turned it off on the phone, so leave it off until the phone drops off ADB or the desktop
///   starts a new run.
struct PhoneAutoStartPolicy {
    private(set) var leftOffOnPhone = false
    private var triedThisStreak = false
    private var wasConnected = false

    /// The handshake succeeded.
    mutating func phoneConnected() {
        wasConnected = true
        triedThisStreak = false
    }

    /// ADB could not find the phone (reboot, out of range, cable out).
    mutating func phoneMissing() {
        leftOffOnPhone = false
        triedThisStreak = false
        wasConnected = false
    }

    /// The phone is on ADB but FoldBridge is not listening. True when the desktop should send
    /// the start command now.
    mutating func phoneNotListening() -> Bool {
        if wasConnected {
            leftOffOnPhone = true
            wasConnected = false
        }
        if leftOffOnPhone || triedThisStreak { return false }
        triedThisStreak = true
        return true
    }
}

enum PhoneAutoStart {
    static let package = "com.rohitvarma.foldbridge.control"
    static let service = "com.rohitvarma.foldbridge.transport.FoldBridgeService"

    /// `adb -s <serial>` arguments that turn FoldBridge on in the background. Only the ADB
    /// shell may start this service (the phone app guards it with the DUMP permission).
    static func startArguments(serial: String) -> [String] {
        ["-s", serial, "shell", "am", "start-foreground-service",
         "-n", "\(package)/\(service)",
         "-a", "com.rohitvarma.foldbridge.action.START",
         "--es", "source", "desktop"]
    }

    /// `am` prints "Error: …" (and may still exit 0) when the phone refuses, for example an
    /// older FoldBridge whose service is not exported.
    static func succeeded(exitCode: Int32, output: String) -> Bool {
        exitCode == 0 && !output.contains("Error") && !output.contains("Exception")
    }

    static let notListeningPrefix = "FoldBridge is not listening on the phone"
}
