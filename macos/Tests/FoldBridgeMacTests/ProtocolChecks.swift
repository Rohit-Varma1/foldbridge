import Foundation

/// A scripted loopback Android peer. The script receives each client line and returns the
/// reply to send (or nil to send nothing); returning `close` ends the connection.
final class FakeAndroid {
    let port: Int
    private let listener: Int32
    private let done = DispatchSemaphore(value: 0)
    private(set) var received: [[String: Any]] = []
    private var scriptError: Error?

    static let close = "\u{0}close"

    init(script: @escaping (_ index: Int, _ message: [String: Any]) throws -> String?) throws {
        let listener = socket(AF_INET, SOCK_STREAM, 0)
        self.listener = listener
        var enabled: Int32 = 1
        setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, &enabled, socklen_t(MemoryLayout<Int32>.size))
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        _ = withUnsafePointer(to: &address) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(listener, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) } }
        listen(listener, 1)
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &address) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(listener, $0, &length) } }
        port = Int(UInt16(bigEndian: address.sin_port))

        Thread { [self] in
            defer { Darwin.close(listener); done.signal() }
            let connection = accept(listener, nil, nil)
            guard connection >= 0 else { return }
            defer { Darwin.close(connection) }
            var buffer = Data()
            var index = 0
            var chunk = [UInt8](repeating: 0, count: 4096)
            while true {
                let count = read(connection, &chunk, chunk.count)
                if count <= 0 { return }
                buffer.append(contentsOf: chunk[0..<count])
                while let newline = buffer.firstIndex(of: 0x0A) {
                    let line = buffer[buffer.startIndex..<newline]
                    buffer.removeSubrange(buffer.startIndex...newline)
                    let message = (try? JSONSerialization.jsonObject(with: Data(line))) as? [String: Any] ?? [:]
                    received.append(message)
                    do {
                        guard let reply = try script(index, message) else { index += 1; continue }
                        index += 1
                        if reply == Self.close { return }
                        _ = (reply + "\n").withCString { write(connection, $0, strlen($0)) }
                    } catch {
                        scriptError = error
                        return
                    }
                }
            }
        }.start()
    }

    func finish() throws {
        _ = done.wait(timeout: .now() + 5)
        if let scriptError { throw scriptError }
    }

    static let helloAck = #"{"type":"hello_ack","version":2,"appVersion":"0.10.25-dev","displayWidth":1848,"displayHeight":2448}"#
}

enum ProtocolChecks {
    static let all: [(String, () throws -> Void)] = [
        ("handshakesAndHeartbeats", handshakesAndHeartbeats),
        ("rejectsMismatchedAndroidBuild", rejectsMismatchedAndroidBuild),
        ("explainsPhoneNotListening", explainsPhoneNotListening),
        ("requiresPointerReadiness", requiresPointerReadiness),
        ("sendsEdgeDestinationLabels", sendsEdgeDestinationLabels),
        ("boundsPointerReadinessWait", boundsPointerReadinessWait),
        ("sendsInputMessages", sendsInputMessages),
        ("readsPhoneTrackpadActionsFeature", readsPhoneTrackpadActionsFeature),
    ]

    static func readsPhoneTrackpadActionsFeature() throws {
        // Older phones send no features: notifications and previous app stay off.
        let old = try FakeAndroid { _, _ in FakeAndroid.helloAck }
        let oldClient = try FoldBridgeProtocolClient(hostPort: old.port)
        try oldClient.handshake(sessionId: "old")
        try check(!oldClient.supportsTrackpadActions)
        oldClient.close()
        try old.finish()

        let current = try FakeAndroid { _, _ in
            #"{"type":"hello_ack","version":2,"appVersion":"0.10.25-dev","displayWidth":1848,"displayHeight":2448,"features":["trackpad_actions"]}"#
        }
        let client = try FoldBridgeProtocolClient(hostPort: current.port)
        try client.handshake(sessionId: "current")
        try check(client.supportsTrackpadActions)
        client.close()
        try current.finish()
    }

    static func handshakesAndHeartbeats() throws {
        let server = try FakeAndroid { index, message in
            switch index {
            case 0:
                try equal("hello", message["type"] as? String)
                try equal(2, message["version"] as? Int)
                try equal("0.10.25-dev", message["appVersion"] as? String)
                return FakeAndroid.helloAck
            default:
                try equal("ping", message["type"] as? String)
                let stamp = (message["timestampMs"] as? NSNumber)?.int64Value ?? -1
                return #"{"type":"pong","timestampMs":\#(stamp)}"#
            }
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "test")
        try equal(1848, client.displayWidth)
        try equal(2448, client.displayHeight)
        try client.heartbeat()
        client.close()
        try server.finish()
    }

    static func rejectsMismatchedAndroidBuild() throws {
        let server = try FakeAndroid { _, _ in
            #"{"type":"hello_ack","version":2,"appVersion":"0.10.5","displayWidth":1848,"displayHeight":2448}"#
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        defer { client.close() }
        do {
            try client.handshake(sessionId: "mismatch")
            throw CheckFailure(description: "mismatched build was accepted")
        } catch let error as FoldBridgeError {
            try check(error.message.hasPrefix("Build mismatch:"))
            try check(!ReconnectPolicy.isRetryable(error))
        }
        client.close()
        try server.finish()
    }

    static func explainsPhoneNotListening() throws {
        let server = try FakeAndroid { _, _ in FakeAndroid.close }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        defer { client.close() }
        do {
            try client.handshake(sessionId: "closed")
            throw CheckFailure(description: "closed connection was accepted")
        } catch let error as FoldBridgeError {
            try check(error.message.contains("not listening on the phone"), error.message)
            try check(ReconnectPolicy.isRetryable(error))
        }
        try server.finish()
    }

    static func requiresPointerReadiness() throws {
        let server = try FakeAndroid { index, message in
            if index == 0 { return FakeAndroid.helloAck }
            try equal("control_enter", message["type"] as? String)
            return #"{"type":"control_enter_ack","ready":false,"diagnostic":"source=router;finish=no_pointer_service"}"#
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "readiness")
        let readiness = try client.sendControlEnter(androidEdge: .left, normalizedPosition: 0.5, destinations: [])
        try check(!readiness.ready)
        try equal("source=router;finish=no_pointer_service", readiness.diagnostic)
        client.close()
        try server.finish()
    }

    static func sendsEdgeDestinationLabels() throws {
        let server = try FakeAndroid { index, message in
            if index == 0 { return FakeAndroid.helloAck }
            try equal("control_enter", message["type"] as? String)
            try equal("left", message["edge"] as? String)
            try near(0.25, message["normalizedPosition"] as? Double ?? -1)
            try near(0.25, message["normalizedY"] as? Double ?? -1)
            let destinations = message["destinations"] as? [[String: String]] ?? []
            try equal([["edge": "left", "label": "Laptop"], ["edge": "right", "label": "Monitor"]], destinations)
            return #"{"type":"control_enter_ack","ready":true,"diagnostic":"source=test;finish=attached"}"#
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "labels")
        let readiness = try client.sendControlEnter(
            androidEdge: .left,
            normalizedPosition: 0.25,
            destinations: [EdgeDestinationLabel(edge: .left, label: "Laptop"), EdgeDestinationLabel(edge: .right, label: "Monitor")])
        try check(readiness.ready)
        client.close()
        try server.finish()
    }

    static func boundsPointerReadinessWait() throws {
        let server = try FakeAndroid { index, _ in index == 0 ? FakeAndroid.helloAck : nil }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "timeout")
        let started = Date()
        do {
            _ = try client.sendControlEnter(androidEdge: .left, normalizedPosition: 0.5, destinations: [])
            throw CheckFailure(description: "missing acknowledgement was accepted")
        } catch let error as FoldBridgeError {
            try check(error.message.contains("within two seconds"))
        }
        let elapsed = Date().timeIntervalSince(started)
        try check(elapsed >= 1.8 && elapsed < 3.5, "waited \(elapsed)s")
        client.close()
        try server.finish()
    }

    static func sendsInputMessages() throws {
        let server = try FakeAndroid { index, _ in index == 0 ? FakeAndroid.helloAck : nil }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "input")
        try client.sendMouseMove(dx: 15, dy: -2)
        try client.sendMouseButton("mouse_down", button: "left")
        try client.sendMouseButton("mouse_up", button: "left")
        try client.sendControlExit()
        Thread.sleep(forTimeInterval: 0.2)
        client.close()
        try server.finish()
        let types = server.received.map { $0["type"] as? String ?? "" }
        try equal(["hello", "mouse_move", "mouse_down", "mouse_up", "control_exit"], types)
        try equal(15, server.received[1]["dx"] as? Int)
        try equal(-2, server.received[1]["dy"] as? Int)
        try equal("left", server.received[2]["button"] as? String)
    }
}
