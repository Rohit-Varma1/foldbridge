import AppKit

/// Engineering diagnostics, mirroring the Windows CLI:
///   FoldBridgeMac --list-displays | --list-devices | --once | --pointer-demo [--serial S] [--adb PATH]
enum DiagnosticCommand {
    static func run(_ arguments: [String]) -> Int32 {
        DiagnosticLog.echoToStandardError = false
        var serial: String?
        var adbPath: String?
        var command: String?
        var index = 0
        while index < arguments.count {
            let argument = arguments[index]
            switch argument {
            case "--serial", "--adb":
                guard index + 1 < arguments.count else { return usage("\(argument) requires a value") }
                if argument == "--serial" { serial = arguments[index + 1] } else { adbPath = arguments[index + 1] }
                index += 1
            case "--render-settings":
                guard index + 1 < arguments.count else { return usage("--render-settings requires an output path") }
                command = argument
                serial = arguments[index + 1]
                index += 1
            case "--list-displays", "--list-devices", "--once", "--pointer-demo":
                guard command == nil else { return usage("Use only one command") }
                command = argument
            case "--help", "-h":
                return usage(nil)
            default:
                return usage("Unknown option \(argument)")
            }
            index += 1
        }

        do {
            switch command {
            case "--list-displays":
                let displays = MacDisplays.current()
                print("Detected Mac displays:")
                for (number, display) in displays.enumerated() {
                    print("  \(number + 1). \(display.description) scale=\(display.scale) id=\(display.id)")
                }
            case "--list-devices":
                let adb = try AdbLocator.find(explicitPath: adbPath ?? SettingsStore().load().adbPath)
                print("ADB: \(adb.path)")
                for device in try AdbDeviceDiscovery.list(adb) {
                    print("  \(device.serial)  \(device.state)  \(device.label)  \(device.isWireless ? "Wi-Fi" : "USB")")
                }
            case "--render-settings":
                try SettingsSnapshot.render(to: URL(fileURLWithPath: serial ?? "settings.png"))
            case "--once", "--pointer-demo":
                try connect(serial: serial, adbPath: adbPath, pointerDemo: command == "--pointer-demo")
            default:
                return usage(nil)
            }
            return 0
        } catch {
            FileHandle.standardError.write(Data("Error: \(error.localizedDescription)\n".utf8))
            return 1
        }
    }

    private static func connect(serial: String?, adbPath: String?, pointerDemo: Bool) throws {
        let settings = SettingsStore().load()
        let adb = try AdbLocator.find(explicitPath: adbPath ?? settings.adbPath)
        let devices = try AdbDeviceDiscovery.list(adb)
        let requested = serial ?? settings.deviceSerial
        let device: AdbDevice
        if let requested {
            device = try AdbDeviceDiscovery.select(devices, requestedSerial: requested, mode: .usb)
        } else if let usb = try? AdbDeviceDiscovery.select(devices, requestedSerial: nil, mode: .usb) {
            device = usb
        } else {
            device = try AdbDeviceDiscovery.select(devices, requestedSerial: nil, mode: .wireless)
        }
        print("Device: \(device.label) (\(device.serial))")

        let forward = try AdbForwardLease.create(adb, serial: device.serial, androidPort: ConnectionRunner.androidPort)
        defer {
            forward.release()
            print("Forward removed: tcp:\(forward.hostPort)")
        }
        print("Forward: tcp:\(forward.hostPort) -> tcp:\(forward.androidPort)")
        let client = try FoldBridgeProtocolClient(hostPort: forward.hostPort)
        defer { client.close() }
        try client.handshake(sessionId: "mac-diagnostic")
        print("Handshake: protocol v\(FoldBridgeProtocolClient.protocolVersion) \(FoldBridgeProtocolClient.productVersion); Android display \(client.displayWidth)x\(client.displayHeight)")
        try client.heartbeat()
        print("Ping/Pong: OK")
        guard pointerDemo else { return }

        let ready = try client.sendControlEnter(
            androidEdge: .left,
            normalizedPosition: 0.5,
            destinations: [EdgeDestinationLabel(edge: .left, label: "Laptop")])
        print("control_enter_ack: ready=\(ready.ready) \(ready.diagnostic)")
        guard ready.ready else { throw FoldBridgeError("Android pointer control is not ready") }
        let width = client.displayWidth, height = client.displayHeight
        let box = (x: max(160, width * 3 / 5), y: max(160, height * 3 / 5))
        for (dx, dy) in [(width / 5, 0), (0, -height / 10), (box.x, 0), (0, box.y), (-box.x, 0), (0, -box.y)] {
            try smooth(client, dx: dx, dy: dy, steps: 40)
        }
        try client.sendControlExit()
        try client.heartbeat()
        print("Pointer demo: complete")
    }

    private static func smooth(_ client: FoldBridgeProtocolClient, dx: Int, dy: Int, steps: Int) throws {
        var sentX = 0, sentY = 0
        for step in 1...steps {
            let targetX = dx * step / steps, targetY = dy * step / steps
            try client.sendMouseMove(dx: targetX - sentX, dy: targetY - sentY)
            sentX = targetX; sentY = targetY
            Thread.sleep(forTimeInterval: 0.012)
        }
    }

    private static func usage(_ error: String?) -> Int32 {
        if let error { FileHandle.standardError.write(Data("\(error)\n".utf8)) }
        print("""
        Usage: FoldBridgeMac [--adb PATH] [--serial DEVICE] COMMAND
          --list-displays   Print the Mac display layout
          --list-devices    Print ADB devices
          --once            Handshake and one heartbeat, then exit
          --pointer-demo    Show the Android pointer, draw a rectangle, hide it
          --render-settings PATH  Render the settings window to a PNG (UI review)
        Without a command FoldBridge starts as a menu-bar app.
        """)
        return error == nil ? 0 : 2
    }
}
