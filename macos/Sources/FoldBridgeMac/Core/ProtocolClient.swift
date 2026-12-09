import Foundation

struct ClipboardPasteResult: Equatable {
    var requestId: String
    var accepted: Bool
    var diagnostic: String
}

struct ClipboardReadResult: Equatable {
    var requestId: String
    var text: String?
    var diagnostic: String
}

struct ClipboardSyncResult: Equatable {
    var requestId: String
    var active: Bool
    var sequence: Int64
    var text: String?
    var diagnostic: String
}

struct PointerReadyResult: Equatable {
    var ready: Bool
    var diagnostic: String
}

/// Blocking newline-delimited socket with bounded reads. `abort()` may be called from any
/// thread and immediately unblocks a pending read so input release never waits on the phone.
final class LineSocket {
    static let maximumLineBytes = 512 * 1024

    private let fd: Int32
    private let writeLock = NSLock()
    private let stateLock = NSLock()
    private var buffer = Data()
    private var aborted = false
    private var closed = false

    init(loopbackPort port: Int, timeout: TimeInterval = 10) throws {
        fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { throw FoldBridgeError("Could not create the FoldBridge socket") }
        var enabled: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &enabled, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, IPPROTO_TCP, TCP_NODELAY, &enabled, socklen_t(MemoryLayout<Int32>.size))
        var sendTimeout = timeval(tv_sec: 5, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &sendTimeout, socklen_t(MemoryLayout<timeval>.size))

        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = UInt16(port).bigEndian
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        let result = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { connect(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        guard result == 0 else {
            let code = errno
            Darwin.close(fd)
            throw FoldBridgeError("Could not connect to the ADB forward on port \(port): \(String(cString: strerror(code)))")
        }
    }

    deinit { close() }

    func sendLine(_ line: String) throws {
        var data = Data(line.utf8)
        data.append(0x0A)
        try writeLock.withLock {
            try data.withUnsafeBytes { raw in
                var offset = 0
                while offset < raw.count {
                    let written = Darwin.write(fd, raw.baseAddress!.advanced(by: offset), raw.count - offset)
                    if written < 0 {
                        if errno == EINTR { continue }
                        throw FoldBridgeError("Android closed the FoldBridge connection (\(String(cString: strerror(errno))))")
                    }
                    offset += written
                }
            }
        }
    }

    func readLine(timeout: TimeInterval) throws -> String {
        let deadline = Date().addingTimeInterval(timeout)
        while true {
            if let newline = buffer.firstIndex(of: 0x0A) {
                let line = buffer[buffer.startIndex..<newline]
                buffer.removeSubrange(buffer.startIndex...newline)
                return String(decoding: line, as: UTF8.self)
            }
            if buffer.count > Self.maximumLineBytes {
                throw FoldBridgeError("Android sent an oversized FoldBridge message")
            }
            if stateLock.withLock({ aborted }) { throw FoldBridgeError("The FoldBridge connection was closed") }
            let remaining = deadline.timeIntervalSinceNow
            if remaining <= 0 { throw TimeoutError() }
            var descriptor = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
            let ready = poll(&descriptor, 1, Int32(min(remaining, 0.25) * 1000) + 1)
            if ready < 0 {
                if errno == EINTR { continue }
                throw FoldBridgeError("FoldBridge socket poll failed")
            }
            if ready == 0 { continue }
            var chunk = [UInt8](repeating: 0, count: 16 * 1024)
            let count = Darwin.read(fd, &chunk, chunk.count)
            if count == 0 { throw FoldBridgeError("Android closed the FoldBridge connection") }
            if count < 0 {
                if errno == EINTR || errno == EAGAIN { continue }
                throw FoldBridgeError("Android closed the FoldBridge connection (\(String(cString: strerror(errno))))")
            }
            buffer.append(contentsOf: chunk[0..<count])
        }
    }

    /// Unblocks readers and writers without releasing the descriptor they may still use.
    func abort() {
        stateLock.withLock {
            guard !aborted else { return }
            aborted = true
            shutdown(fd, SHUT_RDWR)
        }
    }

    func close() {
        abort()
        stateLock.withLock {
            guard !closed else { return }
            closed = true
            Darwin.close(fd)
        }
    }

    struct TimeoutError: Error {}
}

/// Android did not answer a request in time; the connection is treated as lost and retried.
struct ReplyTimeoutError: LocalizedError {
    var replyType: String
    var timeout: TimeInterval
    var errorDescription: String? { "Android did not answer with \(replyType) within \(Int(timeout)) seconds" }
}

/// Requests waiting for Android, oldest first. Android answers every request in order on one
/// connection, so each reply belongs to the oldest request still waiting.
final class ReplyQueue {
    final class Pending {
        private let condition = NSCondition()
        private var result: Result<[String: Any], Error>?
        private var abandoned = false

        func complete(_ value: Result<[String: Any], Error>) {
            condition.withLock {
                guard result == nil, !abandoned else { return }
                result = value
                condition.broadcast()
            }
        }

        /// Returns nil on timeout. The slot stays queued, so a late reply cannot be taken for a
        /// newer request's.
        func wait(timeout: TimeInterval) -> Result<[String: Any], Error>? {
            condition.withLock {
                let deadline = Date().addingTimeInterval(timeout)
                while result == nil { if !condition.wait(until: deadline) { break } }
                if result == nil { abandoned = true }
                return result
            }
        }
    }

    private let lock = NSLock()
    private var waiting: [Pending] = []
    private var failure: Error?

    func enqueue(_ pending: Pending) throws {
        try lock.withLock {
            if let failure { throw failure }
            waiting.append(pending)
        }
    }

    func deliver(_ message: [String: Any]) {
        let pending = lock.withLock { waiting.isEmpty ? nil : waiting.removeFirst() }
        pending?.complete(.success(message))
    }

    func fail(_ error: Error) {
        let abandoned = lock.withLock { () -> [Pending] in
            failure = error
            defer { waiting = [] }
            return waiting
        }
        abandoned.forEach { $0.complete(.failure(error)) }
    }
}

/// Android's unsolicited display-size updates, delivered on the reader thread.
final class DisplayGeometryEvents {
    private let lock = NSLock()
    private var handler: ((Int, Int) -> Void)?
    private var size: (width: Int, height: Int)?

    var latest: (width: Int, height: Int)? { lock.withLock { size } }

    func onChange(_ handler: ((Int, Int) -> Void)?) { lock.withLock { self.handler = handler } }

    /// Returns true when `message` was a display-size update rather than a reply.
    func handle(_ message: [String: Any]) -> Bool {
        guard message["type"] as? String == "display_geometry" else { return false }
        guard
            let width = (message["displayWidth"] as? NSNumber)?.intValue,
            let height = (message["displayHeight"] as? NSNumber)?.intValue,
            width > 0, height > 0
        else { return true }
        let handler = lock.withLock { () -> ((Int, Int) -> Void)? in
            size = (width, height)
            return self.handler
        }
        handler?(width, height)
        return true
    }
}

final class FoldBridgeProtocolClient {
    static let protocolVersion = 2
    static let displayGeometryFeature = "display_geometry"
    /// Phone-side capability: understands the notifications and previous_app actions.
    static let trackpadActionsFeature = "trackpad_actions"
    /// Optional capabilities the phone announced in hello_ack.
    private(set) var phoneFeatures: Set<String> = []
    var supportsTrackpadActions: Bool { phoneFeatures.contains(Self.trackpadActionsFeature) }
    /// Phone-side capability: trackpad scrolling as one finger-like touch.
    static let touchScrollFeature = "touch_scroll"
    var supportsTouchScroll: Bool { phoneFeatures.contains(Self.touchScrollFeature) }
    /// Protocol identity shared with the matched Android companion (see ProtocolCodec.APP_VERSION).
    static let productVersion = "0.10.25-dev"

    private let socket: LineSocket
    private let replies = ReplyQueue()
    /// Rotation, fold or unfold mid-session; only phones this client announced the feature to send it.
    let displayGeometry = DisplayGeometryEvents()
    /// Keeps reply order equal to write order.
    private let sendOrder = NSLock()
    private let sentLock = NSLock()
    private var lastSent: Int64 = 0
    private(set) var displayWidth = 0
    private(set) var displayHeight = 0

    /// Port of FoldBridgeProtocolClient.cs pipelining: requests are written immediately and a
    /// reader thread matches Android's in-order replies, so a pointer entry never waits behind
    /// a heartbeat or clipboard poll over a slow wireless link.
    init(socket: LineSocket) {
        self.socket = socket
        let replies = replies
        let geometry = displayGeometry
        let reader = Thread {
            while true {
                do {
                    let line = try socket.readLine(timeout: 3600)
                    guard
                        let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)),
                        let root = object as? [String: Any]
                    else {
                        replies.fail(FoldBridgeError("Android sent malformed JSON"))
                        return
                    }
                    if !geometry.handle(root) { replies.deliver(root) }
                } catch is LineSocket.TimeoutError {
                    continue
                } catch {
                    replies.fail(error)
                    return
                }
            }
        }
        reader.name = "FoldBridge replies"
        reader.start()
    }

    convenience init(hostPort: Int) throws {
        self.init(socket: try LineSocket(loopbackPort: hostPort))
    }

    /// When the last line was written, so keep-alives fill only real gaps.
    var lastSentMilliseconds: Int64 { sentLock.withLock { lastSent } }

    func handshake(sessionId: String) throws {
        let root: [String: Any]
        do {
            root = try request(
                ["type": "hello", "version": Self.protocolVersion, "appVersion": Self.productVersion, "sessionId": sessionId,
                 "features": [Self.displayGeometryFeature]],
                expecting: "hello_ack", timeout: 10)
        } catch is ReplyTimeoutError {
            throw FoldBridgeError("Android did not answer the FoldBridge handshake. Open FoldBridge on the phone and start it.")
        } catch let error as FoldBridgeError where error.message.hasPrefix("Android closed") {
            // ADB accepts the forward even when nothing listens on the phone, then closes it.
            throw FoldBridgeError("FoldBridge is not listening on the phone. Open FoldBridge on the phone and start it.")
        }
        let version = try Self.requiredInt(root, "version")
        guard version == Self.protocolVersion else {
            throw FoldBridgeError("Android negotiated unsupported protocol v\(version)")
        }
        let appVersion = try Self.requiredString(root, "appVersion")
        guard appVersion == Self.productVersion else {
            throw FoldBridgeError(
                "Build mismatch: Mac protocol \(Self.productVersion) cannot run with Android \(appVersion). " +
                "Install the matching FoldBridge APK.")
        }
        displayWidth = try Self.requiredInt(root, "displayWidth")
        displayHeight = try Self.requiredInt(root, "displayHeight")
        phoneFeatures = Set((root["features"] as? [Any] ?? []).compactMap { $0 as? String }.prefix(16))
    }

    func heartbeat() throws {
        let timestamp = Int64(Date().timeIntervalSince1970 * 1000)
        let root: [String: Any]
        do {
            root = try request(["type": "ping", "timestampMs": timestamp], expecting: "pong", timeout: 5)
        } catch is ReplyTimeoutError {
            throw FoldBridgeError("Android did not answer the FoldBridge heartbeat within five seconds")
        }
        guard let echoed = (root["timestampMs"] as? NSNumber)?.int64Value, echoed == timestamp else {
            throw FoldBridgeError("Pong timestamp did not match the ping")
        }
    }

    func sendControlEnter(androidEdge: HandoffEdge, normalizedPosition: Double, destinations: [EdgeDestinationLabel]) throws -> PointerReadyResult {
        let root: [String: Any]
        do {
            root = try request([
                "type": "control_enter",
                "edge": androidEdge.wireName,
                "normalizedPosition": normalizedPosition,
                "normalizedY": normalizedPosition,
                "destinations": destinations.map { ["edge": $0.edge.wireName, "label": $0.label] },
            ], expecting: "control_enter_ack", timeout: 2)
        } catch is ReplyTimeoutError {
            DiagnosticLog.write("pointer", "finish=timeout;stage=request_reply")
            throw FoldBridgeError("Android did not confirm that its pointer was ready within two seconds (waiting for request_reply)")
        }
        guard let ready = root["ready"] as? Bool else {
            throw FoldBridgeError("control_enter_ack is missing boolean 'ready'")
        }
        return PointerReadyResult(ready: ready, diagnostic: root["diagnostic"] as? String ?? "source=android;finish=diagnostic_missing")
    }

    func sendControlExit() throws { try send(["type": "control_exit"]) }
    func sendMouseMove(dx: Int, dy: Int) throws { try send(["type": "mouse_move", "dx": dx, "dy": dy]) }

    func sendMouseButton(_ action: String, button: String) throws {
        precondition(action == "mouse_down" || action == "mouse_up")
        try send(["type": action, "button": button])
    }

    func sendMouseWheel(delta: Int) throws { try send(["type": "mouse_wheel", "delta": delta]) }
    func sendTouchScroll(phase: String, dy: Double = 0) throws {
        var message: [String: Any] = ["type": "touch_scroll", "phase": phase]
        if dy != 0 { message["dy"] = (dy * 100).rounded() / 100 }
        try send(message)
    }

    func sendHorizontalSwipe(direction: Int) throws {
        precondition(direction == -1 || direction == 1)
        // Older companions ignore the extension and see a harmless zero wheel.
        try send(["type": "mouse_wheel", "delta": 0, "horizontalSwipe": direction])
    }

    func sendAndroidAction(_ action: String) throws { try send(["type": "android_action", "action": action]) }
    func sendTextInput(_ text: String) throws { try send(["type": "text_input", "text": text]) }
    func sendKeyCommand(_ command: String) throws { try send(["type": "key_command", "command": command]) }

    /// A one-way message every Android build ignores; it only keeps the wireless link awake.
    func sendKeepAlive() throws { try send(["type": "keepalive"]) }

    func sendClipboardPaste(_ text: String) throws -> ClipboardPasteResult {
        guard let bounded = ClipboardText.normalize(text) else { throw FoldBridgeError("Clipboard text cannot be empty") }
        return try request(
            ["type": "clipboard_paste", "text": bounded], expecting: "clipboard_paste_ack"
        ) { requestId, root in
            guard let accepted = root["accepted"] as? Bool else { throw FoldBridgeError("clipboard_paste_ack is missing boolean 'accepted'") }
            return ClipboardPasteResult(
                requestId: requestId, accepted: accepted,
                diagnostic: root["diagnostic"] as? String ?? "source=android;finish=diagnostic_missing;inputLength=0")
        }
    }

    func requestClipboardText(cut: Bool) throws -> ClipboardReadResult {
        try request(
            ["type": "clipboard_read", "operation": cut ? "cut" : "copy"], expecting: "clipboard_text"
        ) { requestId, root in
            ClipboardReadResult(
                requestId: requestId,
                text: ClipboardText.normalize(root["text"] as? String),
                diagnostic: root["diagnostic"] as? String ?? "source=android;finish=diagnostic_missing;resultLength=0")
        }
    }

    func pollClipboard(afterSequence: Int64) throws -> ClipboardSyncResult {
        precondition(afterSequence >= 0)
        return try request(
            ["type": "clipboard_poll", "afterSequence": afterSequence], expecting: "clipboard_sync"
        ) { requestId, root in
            guard let active = root["active"] as? Bool else { throw FoldBridgeError("clipboard_sync is missing boolean 'active'") }
            guard let sequence = (root["sequence"] as? NSNumber)?.int64Value, sequence >= 0 else {
                throw FoldBridgeError("clipboard_sync returned an invalid sequence")
            }
            return ClipboardSyncResult(
                requestId: requestId, active: active, sequence: sequence,
                text: ClipboardText.normalize(root["text"] as? String),
                diagnostic: root["diagnostic"] as? String ?? "source=android;finish=diagnostic_missing;resultLength=0")
        }
    }

    /// One request/reply pair with a fresh request id, bounded to five seconds.
    private func request<Result>(
        _ message: [String: Any],
        expecting type: String,
        parse: (String, [String: Any]) throws -> Result
    ) throws -> Result {
        let requestId = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
        var body = message
        body["requestId"] = requestId
        let root = try request(body, expecting: type, timeout: 5)
        guard root["requestId"] as? String == requestId else {
            throw FoldBridgeError("Android \(type) response did not match its request")
        }
        return try parse(requestId, root)
    }

    private func request(_ message: [String: Any], expecting type: String, timeout: TimeInterval) throws -> [String: Any] {
        let pending = ReplyQueue.Pending()
        try send(message, reply: pending)
        guard let result = pending.wait(timeout: timeout) else {
            throw ReplyTimeoutError(replyType: type, timeout: timeout)
        }
        let root = try result.get()
        try Self.ensureType(root, type)
        return root
    }

    func abortTransport() { socket.abort() }
    func close() { socket.close() }

    private func send(_ message: [String: Any], reply: ReplyQueue.Pending? = nil) throws {
        let data = try JSONSerialization.data(withJSONObject: message, options: [.withoutEscapingSlashes])
        let line = String(decoding: data, as: UTF8.self)
        try sendOrder.withLock {
            if let reply { try replies.enqueue(reply) }
            try socket.sendLine(line)
        }
        sentLock.withLock { lastSent = MonotonicClock.milliseconds() }
    }

    static func ensureType(_ message: [String: Any], _ expected: String) throws {
        let actual = message["type"] as? String
        if actual == "error" {
            throw FoldBridgeError("Android protocol error: \(message["message"] as? String ?? "unknown error")")
        }
        guard actual == expected else {
            throw FoldBridgeError("Expected '\(expected)', received '\(actual ?? "missing type")'")
        }
    }

    private static func requiredInt(_ message: [String: Any], _ name: String) throws -> Int {
        guard let number = message[name] as? NSNumber, CFNumberIsFloatType(number) == false else {
            throw FoldBridgeError("Response is missing integer '\(name)'")
        }
        return number.intValue
    }

    private static func requiredString(_ message: [String: Any], _ name: String) throws -> String {
        guard let value = message[name] as? String else { throw FoldBridgeError("Response is missing string '\(name)'") }
        return value
    }
}
