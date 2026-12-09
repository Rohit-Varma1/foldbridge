import Foundation

struct FoldBridgeError: LocalizedError, Equatable {
    var message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

struct ProcessResult {
    var exitCode: Int32
    var standardOutput: String
    var standardError: String

    var usefulDiagnostic: String {
        if !standardError.isEmpty { return standardError }
        if !standardOutput.isEmpty { return standardOutput }
        return "ADB returned no diagnostic output"
    }
}

enum ConnectionMode: String, Codable {
    case usb
    case wireless

    var transportName: String { self == .wireless ? "Wi-Fi" : "USB" }
}

struct AdbDevice: Equatable {
    var serial: String
    var state: String
    var description: String

    var isAuthorized: Bool { state == "device" }
    var isWireless: Bool { AdbDevice.isWirelessSerial(serial) }
    var model: String? {
        description.split(separator: " ")
            .first { $0.hasPrefix("model:") }
            .map { String($0.dropFirst("model:".count)) }
    }
    var label: String { model ?? serial }

    static func isWirelessSerial(_ serial: String) -> Bool {
        serial.contains(":") || serial.lowercased().contains("_adb-tls-connect._tcp")
    }
}

enum AdbLocator {
    static func candidates(explicitPath: String?) -> [String] {
        if let explicitPath, !explicitPath.trimmingCharacters(in: .whitespaces).isEmpty {
            return [explicitPath]
        }
        let environment = ProcessInfo.processInfo.environment
        var result: [String] = []
        if let configured = environment["ADB_PATH"], !configured.isEmpty { result.append(configured) }
        for variable in ["ANDROID_SDK_ROOT", "ANDROID_HOME"] {
            if let root = environment[variable], !root.isEmpty {
                result.append((root as NSString).appendingPathComponent("platform-tools/adb"))
            }
        }
        // Apps launched from Finder do not inherit a shell PATH, so check the usual installs.
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        result.append("\(home)/Library/Android/sdk/platform-tools/adb")
        result.append("/opt/homebrew/bin/adb")
        result.append("/usr/local/bin/adb")
        return result
    }

    static func find(explicitPath: String?) throws -> AdbRunner {
        let manager = FileManager.default
        for candidate in candidates(explicitPath: explicitPath) {
            let expanded = (candidate as NSString).expandingTildeInPath
            if manager.isExecutableFile(atPath: expanded) {
                return AdbRunner(path: expanded)
            }
        }
        throw FoldBridgeError(
            "ADB was not found. Install Android platform-tools (Android Studio installs them in " +
            "~/Library/Android/sdk/platform-tools) or choose adb in FoldBridge settings.")
    }
}

final class AdbRunner {
    let path: String
    init(path: String) { self.path = path }

    /// Runs ADB with a bounded timeout. `standardInput` is written once and never logged.
    func run(_ arguments: [String], timeout: TimeInterval = 15, standardInput: String? = nil) throws -> ProcessResult {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: path)
        process.arguments = arguments
        // A server started with this variable negotiates delayed acks with the phone, so a
        // forwarded stream keeps sending while earlier writes are in flight. Without it each
        // write waits a network round trip, which clumps movement over Wi-Fi.
        process.environment = ProcessInfo.processInfo.environment.merging(["ADB_BURST_MODE": "1"]) { _, new in new }
        let output = Pipe(), error = Pipe()
        process.standardOutput = output
        process.standardError = error
        let input = standardInput.map { _ in Pipe() }
        process.standardInput = input ?? FileHandle.nullDevice

        let finished = DispatchSemaphore(value: 0)
        process.terminationHandler = { _ in finished.signal() }
        do {
            try process.run()
        } catch {
            throw FoldBridgeError("Could not run ADB at '\(path)': \(error.localizedDescription)")
        }
        if let input, let standardInput {
            input.fileHandleForWriting.write(Data((standardInput + "\n").utf8))
            try? input.fileHandleForWriting.close()
        }
        // Read concurrently so a chatty command cannot fill a pipe and deadlock.
        var outputData = Data(), errorData = Data()
        let readers = DispatchGroup()
        DispatchQueue.global().async(group: readers) { outputData = output.fileHandleForReading.readDataToEndOfFile() }
        DispatchQueue.global().async(group: readers) { errorData = error.fileHandleForReading.readDataToEndOfFile() }

        if finished.wait(timeout: .now() + timeout) == .timedOut {
            process.terminate()
            _ = finished.wait(timeout: .now() + 2)
            if process.isRunning { kill(process.processIdentifier, SIGKILL) }
            _ = readers.wait(timeout: .now() + 2)
            throw FoldBridgeError("ADB timed out after \(Int(timeout))s: adb \(arguments.first ?? "")")
        }
        _ = readers.wait(timeout: .now() + 2)
        return ProcessResult(
            exitCode: process.terminationStatus,
            standardOutput: String(decoding: outputData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines),
            standardError: String(decoding: errorData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines))
    }
}

enum AdbDeviceDiscovery {
    static func list(_ adb: AdbRunner) throws -> [AdbDevice] {
        let result = try adb.run(["devices", "-l"])
        guard result.exitCode == 0 else {
            throw FoldBridgeError("ADB device discovery failed: \(result.usefulDiagnostic)")
        }
        return parse(result.standardOutput)
    }

    static func parse(_ output: String) -> [AdbDevice] {
        output.split(whereSeparator: \.isNewline)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.lowercased().hasPrefix("list of devices") && !$0.hasPrefix("*") }
            .compactMap { line in
                let parts = line.split(whereSeparator: \.isWhitespace).map(String.init)
                guard parts.count >= 2 else { return nil }
                return AdbDevice(serial: parts[0], state: parts[1], description: parts.dropFirst(2).joined(separator: " "))
            }
    }

    static func select(_ devices: [AdbDevice], requestedSerial: String?, mode: ConnectionMode) throws -> AdbDevice {
        if let requestedSerial, !requestedSerial.isEmpty {
            // An explicitly chosen phone is honored on either transport.
            guard let requested = devices.first(where: { $0.serial == requestedSerial }) else {
                throw FoldBridgeError("ADB device '\(requestedSerial)' was not found")
            }
            guard requested.isAuthorized else {
                throw FoldBridgeError("ADB device '\(requested.serial)' is \(requested.state); approve debugging on Android")
            }
            return requested
        }

        let matching = devices.filter { $0.isWireless == (mode == .wireless) }
        let authorized = matching.filter(\.isAuthorized)
        if authorized.count == 1 { return authorized[0] }
        if authorized.count > 1 {
            throw FoldBridgeError(mode == .wireless
                ? "Multiple authorized wireless Android devices were found. Choose the phone in FoldBridge's Phone menu."
                : "Multiple authorized USB Android devices were found. Choose the phone in FoldBridge's Phone menu.")
        }
        if !matching.isEmpty {
            let states = matching.map { "\($0.serial)=\($0.state)" }.joined(separator: ", ")
            throw FoldBridgeError("No authorized ADB device found. Current states: \(states)")
        }
        throw FoldBridgeError(mode == .wireless
            ? "No wireless ADB device found. Enable Wireless debugging and keep the Mac and phone on the same Wi-Fi."
            : "No ADB device found. Connect the phone by USB and enable USB debugging")
    }

    /// True when two wireless serials are the same phone on a new Wireless debugging port
    /// (same host, different port). A chosen phone never falls back to a different phone.
    static func isSameWirelessPhone(_ serial: String, _ chosenSerial: String) -> Bool {
        if serial == chosenSerial { return true }
        guard let host = wirelessHost(serial) else { return false }
        return host.caseInsensitiveCompare(wirelessHost(chosenSerial) ?? "") == .orderedSame
    }

    private static func wirelessHost(_ serial: String) -> String? {
        guard let colon = serial.lastIndex(of: ":"), colon > serial.startIndex else { return nil }
        return String(serial[..<colon])
    }

    static func trySelectSingleAuthorizedWireless(_ devices: [AdbDevice]) -> AdbDevice? {
        let authorized = devices.filter { $0.isWireless && $0.isAuthorized }
        return authorized.count == 1 ? authorized[0] : nil
    }
}

/// Exactly one app-owned ADB forward per session. Only this forward is ever removed.
final class AdbForwardLease {
    let serial: String
    let hostPort: Int
    let androidPort: Int
    private let adb: AdbRunner
    private let lock = NSLock()
    private var released = false

    private init(adb: AdbRunner, serial: String, hostPort: Int, androidPort: Int) {
        self.adb = adb; self.serial = serial; self.hostPort = hostPort; self.androidPort = androidPort
    }

    static func create(_ adb: AdbRunner, serial: String, androidPort: Int) throws -> AdbForwardLease {
        var last: ProcessResult?
        for _ in 1...3 {
            let hostPort = try LoopbackPort.findAvailable()
            let result = try adb.run(["-s", serial, "forward", "tcp:\(hostPort)", "tcp:\(androidPort)"])
            if result.exitCode == 0 {
                return AdbForwardLease(adb: adb, serial: serial, hostPort: hostPort, androidPort: androidPort)
            }
            last = result
        }
        throw FoldBridgeError("Could not create ADB forward after 3 attempts (exit \(last?.exitCode ?? -1)): \(last?.usefulDiagnostic ?? "")")
    }

    func release() {
        let shouldRelease = lock.withLock { () -> Bool in
            if released { return false }
            released = true
            return true
        }
        guard shouldRelease else { return }
        do {
            let result = try adb.run(["-s", serial, "forward", "--remove", "tcp:\(hostPort)"], timeout: 5)
            DiagnosticLog.write("connection", result.exitCode == 0
                ? "finish=forward_removed;port=\(hostPort)"
                : "finish=forward_remove_failed;port=\(hostPort);message=\(result.usefulDiagnostic)")
        } catch {
            DiagnosticLog.write("connection", "finish=forward_remove_failed;port=\(hostPort);message=\(error.localizedDescription)")
        }
    }
}

enum AdbConnectionTools {
    private static let burstModeLock = NSLock()
    private static var burstModeRestartAttempted = false

    /// Port of EnsureBurstModeAsync. Returns false after restarting the ADB server so it comes
    /// back with burst mode. The server is restarted only when it lacks burst mode itself, at
    /// most once per run; an ADB too old for burst mode, or a phone without delayed acks, is
    /// logged and left alone.
    static func ensureBurstMode(_ adb: AdbRunner, serial: String) throws -> Bool {
        let device = try adb.run(["-s", serial, "features"], timeout: 5)
        if device.exitCode == 0 && hasDelayedAck(device.standardOutput) {
            DiagnosticLog.write("connection", "adbDelayedAck=true")
            return true
        }
        let host = try adb.run(["host-features"], timeout: 5)
        let hostBurstMode = host.exitCode == 0 && hasDelayedAck(host.standardOutput)
        DiagnosticLog.write("connection", "adbDelayedAck=false;hostBurstMode=\(hostBurstMode)")
        if hostBurstMode { return true } // The phone itself does not offer delayed acks.
        let alreadyAttempted = burstModeLock.withLock { () -> Bool in
            defer { burstModeRestartAttempted = true }
            return burstModeRestartAttempted
        }
        if alreadyAttempted {
            DiagnosticLog.write("connection", "finish=burst_mode_unavailable;reason=adb_too_old;fix=update_android_platform_tools")
            return true
        }
        _ = try adb.run(["kill-server"], timeout: 5)
        DiagnosticLog.write("connection", "finish=adb_server_restarted;reason=enable_burst_mode")
        return false
    }

    static func hasDelayedAck(_ featuresOutput: String) -> Bool {
        featuresOutput
            .split(whereSeparator: { $0 == "," || $0.isNewline })
            .contains { $0.trimmingCharacters(in: .whitespaces) == "delayed_ack" }
    }

    /// The platform-tools release line, such as "Version 37.0.0-14910828".
    static func versionLine(_ versionOutput: String) -> String {
        versionOutput
            .split(whereSeparator: \.isNewline)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .first { $0.hasPrefix("Version ") } ?? "unknown"
    }

    static func connectWireless(_ adb: AdbRunner, endpoint: String) throws {
        let result = try adb.run(["connect", endpoint], timeout: 10)
        let text = (result.standardOutput + " " + result.standardError).lowercased()
        guard result.exitCode == 0, text.contains("connected to") || text.contains("already connected") else {
            throw FoldBridgeError(
                "Wireless ADB could not reach the phone. Confirm Wireless debugging is on, both devices " +
                "are on the same Wi-Fi, and the address is current. ADB: \(result.usefulDiagnostic)")
        }
    }

    /// One-time Wireless debugging pairing. The code goes to ADB on standard input and is
    /// never saved, logged or placed in a process argument.
    static func pairWireless(_ adb: AdbRunner, endpoint: String, code: String) throws {
        let result = try adb.run(["pair", endpoint], timeout: 20, standardInput: code)
        let text = (result.standardOutput + " " + result.standardError).lowercased()
        guard result.exitCode == 0, text.contains("successfully paired") else {
            throw FoldBridgeError(
                "Pairing failed. Reopen 'Pair device with pairing code' on the phone and use its " +
                "current address and six-digit code.")
        }
    }
}

enum LoopbackPort {
    static func findAvailable() throws -> Int {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { throw FoldBridgeError("Could not create a loopback socket") }
        defer { close(fd) }
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = 0
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        let bound = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        guard bound == 0 else { throw FoldBridgeError("Could not reserve a loopback port") }
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        let named = withUnsafeMutablePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(fd, $0, &length) }
        }
        guard named == 0 else { throw FoldBridgeError("Could not read the reserved loopback port") }
        return Int(UInt16(bigEndian: address.sin_port))
    }
}
