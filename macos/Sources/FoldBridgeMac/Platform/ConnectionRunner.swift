import AppKit

struct ConnectionStatus: Equatable {
    var state: ConnectionState
    var summary: String
    var detail: String
    /// The connected phone's model and screen size in pixels, while active.
    var deviceLabel: String? = nil
    var phoneWidth: Int? = nil
    var phoneHeight: Int? = nil
}

/// Owns one connection attempt loop at a time: ADB device, owned forward, matched protocol
/// session and input session. Transient failures reconnect with a short bounded backoff.
final class ConnectionRunner {
    static let androidPort = 19_772

    private let settings: PersistedSettings
    private let inputSettings: LiveInputSettings
    private let onStatus: (ConnectionStatus) -> Void
    private let onNotice: (SessionNotice) -> Void
    private let onControl: (Bool) -> Void
    private let condition = NSCondition()
    private var stopRequested = false
    private var activeSession: MacHandoffSession?
    private let finished = DispatchSemaphore(value: 0)

    init(
        settings: PersistedSettings,
        inputSettings: LiveInputSettings,
        onStatus: @escaping (ConnectionStatus) -> Void,
        onNotice: @escaping (SessionNotice) -> Void,
        onControl: @escaping (Bool) -> Void = { _ in }
    ) {
        self.onControl = onControl
        self.settings = settings
        self.inputSettings = inputSettings
        self.onStatus = onStatus
        self.onNotice = onNotice
    }

    func start() {
        let thread = Thread { [self] in
            run()
            finished.signal()
        }
        thread.name = "FoldBridge connection"
        thread.start()
    }

    /// Releases input immediately and asks the loop to end. Never blocks on the phone.
    func stop() {
        condition.lock()
        stopRequested = true
        let session = activeSession
        condition.broadcast()
        condition.unlock()
        session?.stop()
    }

    func stopAndWait(timeout: TimeInterval = 8) {
        stop()
        _ = finished.wait(timeout: .now() + timeout)
    }

    private var isStopRequested: Bool {
        condition.lock(); defer { condition.unlock() }
        return stopRequested
    }

    private func run() {
        defer { publish(.stopped, "Stopped", "FoldBridge is not controlling the phone.") }
        let mode = settings.connectionMode ?? .usb
        let adb: AdbRunner
        do {
            publish(.connecting, "Connecting", "Locating ADB…")
            adb = try AdbLocator.find(explicitPath: settings.adbPath)
        } catch {
            publishTerminal(error)
            return
        }
        let adbVersion = (try? adb.run(["version"], timeout: 5)).map { AdbConnectionTools.versionLine($0.standardOutput) } ?? "unknown"
        DiagnosticLog.write("connection", "transport=\(mode.rawValue);adb=\(adb.path);adbVersion=\(adbVersion);chosenDevice=\(settings.deviceSerial != nil)")

        var preferredSerial = settings.deviceSerial
        var preferredLabel: String?
        var connectedOnce = false
        var attempt = 0
        var autoStart = PhoneAutoStartPolicy()

        while !isStopRequested {
            var resolvedSerial: String?
            do {
                let pending: ConnectionState = connectedOnce ? .reconnecting : .connecting
                let title = connectedOnce ? "Reconnecting" : "Connecting"
                publish(pending, title, "Finding \(preferredLabel ?? "your phone") over \(mode.transportName)…")

                // Without Accessibility the input tap cannot exist; do not churn ADB forwards meanwhile.
                guard AccessibilityPermission.isGranted else {
                    throw FoldBridgeError("Allow FoldBridge in System Settings > Privacy & Security > Accessibility.")
                }
                let device: AdbDevice
                do {
                    device = try resolveDevice(adb, mode: mode, requestedSerial: preferredSerial)
                } catch {
                    autoStart.phoneMissing()
                    throw error
                }
                resolvedSerial = device.serial
                if mode == .usb && preferredSerial == nil { preferredSerial = device.serial }
                preferredLabel = device.label
                if mode == .wireless, try !AdbConnectionTools.ensureBurstMode(adb, serial: device.serial) {
                    publish(pending, title, "Restarting ADB for smoother wireless movement…")
                    continue
                }

                guard let configuration = DispatchQueue.main.sync(execute: {
                    SettingsStore.resolveConfiguration(settings, displays: MacDisplays.current())
                }) else { throw FoldBridgeError("macOS reported no connected displays") }

                publish(pending, title, "Opening \(mode.transportName) bridge to \(device.label)…")
                let forward = try AdbForwardLease.create(adb, serial: device.serial, androidPort: Self.androidPort)
                defer { forward.release() }
                let client = try FoldBridgeProtocolClient(hostPort: forward.hostPort)
                defer { client.close() }
                try client.handshake(sessionId: UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased())

                let imeLease = AndroidImeLease.create(adb, serial: device.serial)
                let session = MacHandoffSession(
                    client: client,
                    configuration: configuration,
                    inputSettings: inputSettings,
                    imeLease: imeLease,
                    notice: onNotice,
                    controlChanged: onControl
                ) { [weak self] in
                    DispatchQueue.global().async { self?.stop() }
                }
                condition.lock()
                activeSession = session
                let stopNow = stopRequested
                condition.unlock()
                defer {
                    session.releaseInputCapture(reason: "runner_exit")
                    condition.lock(); activeSession = nil; condition.unlock()
                }
                if stopNow { break }

                connectedOnce = true
                autoStart.phoneConnected()
                attempt = 0
                DiagnosticLog.write("connection", "finish=active;device=\(device.label);android=\(client.displayWidth)x\(client.displayHeight)")
                publish(.active, "FoldBridge is active", deviceLabel: device.label.replacingOccurrences(of: "_", with: " "),
                        phoneWidth: client.displayWidth, phoneHeight: client.displayHeight, detail:
                        "\(device.label) • \(configuration.display.name) • \(mode.transportName) • " +
                        "Phone on the \(configuration.desktopEdge.wireName)" +
                        (imeLease.autoSwitchAvailable ? "" : " • Typing needs the FoldBridge keyboard enabled once on the phone"))
                try session.run()
                if !isStopRequested { throw FoldBridgeError("The FoldBridge input session ended unexpectedly") }
            } catch {
                if isStopRequested { break }
                if let serial = resolvedSerial,
                   error.localizedDescription.hasPrefix(PhoneAutoStart.notListeningPrefix) {
                    if autoStart.phoneNotListening() {
                        publish(connectedOnce ? .reconnecting : .connecting, connectedOnce ? "Reconnecting" : "Connecting",
                                "Turning on FoldBridge on \(preferredLabel ?? "the phone")…")
                        if startFoldBridgeOnPhone(adb, serial: serial) {
                            // Give the phone a moment to open its listener, then connect at once.
                            condition.lock()
                            if !stopRequested { _ = condition.wait(until: Date().addingTimeInterval(0.6)) }
                            condition.unlock()
                            continue
                        }
                    } else if autoStart.leftOffOnPhone {
                        DiagnosticLog.write("connection", "autoStart=skipped;reason=turned_off_on_phone")
                    }
                }
                guard ReconnectPolicy.isRetryable(error) else {
                    publishTerminal(error)
                    waitUntilStopped()
                    return
                }
                attempt += 1
                let delay = ReconnectPolicy.delay(attempt: attempt)
                DiagnosticLog.write("connection", "finish=retrying;attempt=\(attempt);delay=\(Int(delay));message=\(error.localizedDescription)")
                let needsPermission = !AccessibilityPermission.isGranted
                publish(.reconnecting,
                        needsPermission ? "Waiting for Accessibility access" : connectedOnce ? "\(mode.transportName) disconnected — waiting for phone" : "Waiting for phone",
                        "\(error.localizedDescription) Next check in \(Int(delay))s.")
                condition.lock()
                if !stopRequested { _ = condition.wait(until: Date().addingTimeInterval(delay)) }
                condition.unlock()
            }
        }
    }

    /// Asks the phone over ADB to switch FoldBridge on in the background.
    private func startFoldBridgeOnPhone(_ adb: AdbRunner, serial: String) -> Bool {
        let started = MonotonicClock.milliseconds()
        guard let result = try? adb.run(PhoneAutoStart.startArguments(serial: serial), timeout: 10) else {
            DiagnosticLog.write("connection", "autoStart=failed;reason=adb_error")
            return false
        }
        let output = result.standardOutput + " " + result.standardError
        let ok = PhoneAutoStart.succeeded(exitCode: result.exitCode, output: output)
        DiagnosticLog.write("connection", "autoStart=\(ok ? "sent" : "refused");elapsedMs=\(MonotonicClock.milliseconds() - started)" +
                            (ok ? "" : ";adb=\(output.replacingOccurrences(of: "\n", with: " ").prefix(160))"))
        return ok
    }

    private func resolveDevice(_ adb: AdbRunner, mode: ConnectionMode, requestedSerial: String?) throws -> AdbDevice {
        let devices = try AdbDeviceDiscovery.list(adb)
        guard mode == .wireless else {
            return try AdbDeviceDiscovery.select(devices, requestedSerial: requestedSerial, mode: .usb)
        }
        if let requestedSerial, devices.contains(where: { $0.serial == requestedSerial && $0.isAuthorized }) {
            return try AdbDeviceDiscovery.select(devices, requestedSerial: requestedSerial, mode: .wireless)
        }
        // Wireless serials can change port: accept the same phone on a new port. When a phone was
        // chosen, never fall back to a different one; FoldBridge would take it over and turn
        // FoldBridge on there.
        if let requestedSerial,
           let samePhone = devices.first(where: {
               $0.isWireless && $0.isAuthorized && AdbDeviceDiscovery.isSameWirelessPhone($0.serial, requestedSerial)
           }) {
            return samePhone
        }
        if requestedSerial == nil, let automatic = AdbDeviceDiscovery.trySelectSingleAuthorizedWireless(devices) { return automatic }
        if let endpoint = settings.wirelessEndpoint, !endpoint.isEmpty {
            try AdbConnectionTools.connectWireless(adb, endpoint: endpoint)
            return try AdbDeviceDiscovery.select(try AdbDeviceDiscovery.list(adb), requestedSerial: endpoint, mode: .wireless)
        }
        return try AdbDeviceDiscovery.select(devices, requestedSerial: requestedSerial, mode: .wireless)
    }

    /// A terminal error stays visible until the user stops or changes settings.
    private func waitUntilStopped() {
        condition.lock()
        while !stopRequested { condition.wait() }
        condition.unlock()
    }

    private func publishTerminal(_ error: Error) {
        DiagnosticLog.write("connection", "finish=failed;message=\(error.localizedDescription)")
        publish(.error, "Connection failed", error.localizedDescription)
    }

    private func publish(_ state: ConnectionState, _ summary: String, _ detail: String) {
        onStatus(ConnectionStatus(state: state, summary: summary, detail: detail))
    }

    private func publish(_ state: ConnectionState, _ summary: String, deviceLabel: String, phoneWidth: Int, phoneHeight: Int, detail: String) {
        onStatus(ConnectionStatus(
            state: state, summary: summary, detail: detail,
            deviceLabel: deviceLabel, phoneWidth: phoneWidth, phoneHeight: phoneHeight))
    }
}
