import Foundation

/// Checks for the wireless smoothness work ported from the Windows companion.
enum WirelessChecks {
    static let all: [(String, () throws -> Void)] = [
        ("sendsClampedPhoneMovement", sendsClampedPhoneMovement),
        ("keepsPendingEntryInputInOrder", keepsPendingEntryInputInOrder),
        ("keepsLinkWarmNearThePhone", keepsLinkWarmNearThePhone),
        ("parsesKeyboardSwitch", parsesKeyboardSwitch),
        ("detectsAdbBurstMode", detectsAdbBurstMode),
        ("sendsEntryWithoutWaitingForAnOlderReply", sendsEntryWithoutWaitingForAnOlderReply),
        ("sendsOneWayKeepAlives", sendsOneWayKeepAlives),
        ("followsPhoneDisplayChanges", followsPhoneDisplayChanges),
        ("takesDisplayGeometryOutOfTheReplyStream", takesDisplayGeometryOutOfTheReplyStream),
    ]

    static func followsPhoneDisplayChanges() throws {
        let configuration = HandoffConfiguration(display: HandoffChecks.laptop, desktopEdge: .right)
        let machine = DisplayBridgeStateMachine(androidWidth: 100, androidHeight: 200, routes: configuration.routes)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1900, y: 540))
        try check(machine.process(dx: 30, dy: 0, cursor: ScreenPoint(x: 1930, y: 540)).enteredAndroid)
        _ = machine.process(dx: 0, dy: 90, cursor: .zero) // y = 190 in portrait
        machine.updateAndroidSize(width: 200, height: 100)
        try equal(-10, machine.process(dx: 0, dy: -10, cursor: .zero).dy) // y = 89
        try equal(10, machine.process(dx: 0, dy: 50, cursor: .zero).dy) // stops at y = 99
        try equal(169, machine.process(dx: 500, dy: 0, cursor: .zero).dx)
    }

    static func takesDisplayGeometryOutOfTheReplyStream() throws {
        let server = try FakeAndroid { index, message in
            switch index {
            case 0:
                let features = message["features"] as? [String] ?? []
                try check(features.contains("display_geometry"), "hello did not announce the feature")
                return FakeAndroid.helloAck
            default:
                return #"{"type":"display_geometry","displayWidth":2410,"displayHeight":1080}"# + "\n" +
                    #"{"type":"pong","timestampMs":\#(message["timestampMs"] as? NSNumber ?? 0)}"#
            }
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        let changed = DispatchSemaphore(value: 0)
        var reported: (Int, Int)?
        client.displayGeometry.onChange { width, height in reported = (width, height); changed.signal() }
        try client.handshake(sessionId: "geometry")
        try client.heartbeat()
        try check(changed.wait(timeout: .now() + 3) == .success, "display size was not reported")
        try equal(2410, reported?.0)
        try equal(1080, reported?.1)
        client.close()
        try server.finish()
    }

    static func sendsClampedPhoneMovement() throws {
        let configuration = HandoffConfiguration(display: HandoffChecks.laptop, desktopEdge: .right)
        let machine = DisplayBridgeStateMachine(androidWidth: 100, androidHeight: 200, routes: configuration.routes)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1900, y: 540))
        let entry = machine.process(dx: 30, dy: 0, cursor: ScreenPoint(x: 1930, y: 540))
        try check(entry.enteredAndroid)
        try equal(30, entry.dx)
        // At the bottom edge, +30 then -30 must leave the phone 30 px above it.
        let down = machine.process(dx: 0, dy: 150, cursor: .zero)
        try equal(99, down.dy)
        try check(!machine.process(dx: 0, dy: 30, cursor: .zero).sendMovement)
        try equal(-30, machine.process(dx: 0, dy: -30, cursor: .zero).dy)
        // A dead-end edge sends nothing once the pointer is against it.
        try equal(69, machine.process(dx: 200, dy: 0, cursor: .zero).dx)
        try check(!machine.process(dx: 50, dy: 0, cursor: .zero).sendMovement)
    }

    static func keepsPendingEntryInputInOrder() throws {
        let pending = PendingEntryInput<String>()
        pending.addMovement(dx: 5, dy: 0)
        pending.addMovement(dx: 3, dy: 1)
        try check(pending.tryAdd("down"))
        pending.addMovement(dx: 2, dy: 2)
        try check(pending.tryAdd("up"))
        pending.addMovement(dx: 1, dy: 0)
        try equal(2, pending.eventCount)
        let described = pending.take().map { item -> String in
            switch item {
            case let .move(dx, dy): return "move(\(dx),\(dy))"
            case let .event(event): return event
            }
        }
        try equal(["move(8,1)", "down", "move(2,2)", "up", "move(1,0)"], described)
        try equal(0, pending.take().count)
        for _ in 0..<PendingEntryInput<String>.maximumEvents { try check(pending.tryAdd("wheel")) }
        try check(!pending.tryAdd("wheel"))
        pending.clear()
        try equal(0, pending.eventCount)
    }

    static func keepsLinkWarmNearThePhone() throws {
        let routes = HandoffConfiguration(display: HandoffChecks.laptop, desktopEdge: .left).routes
        try check(LinkWarmth.isNearEntryEdge(routes, ScreenPoint(x: LinkWarmth.nearEdgeDistance, y: 500)))
        try check(!LinkWarmth.isNearEntryEdge(routes, ScreenPoint(x: LinkWarmth.nearEdgeDistance + 1, y: 500)))
        let warmth = LinkWarmth()
        try check(!warmth.shouldKeepWarm(phoneHasControl: false, now: 10_000))
        try check(warmth.shouldKeepWarm(phoneHasControl: true, now: 10_000))
        warmth.cursorMoved(routes, ScreenPoint(x: 50, y: 500), now: 10_000)
        try check(warmth.shouldKeepWarm(phoneHasControl: false, now: 11_000))
        try check(!warmth.shouldKeepWarm(phoneHasControl: false, now: 12_000))
        warmth.controlReturned(now: 20_000)
        try check(warmth.shouldKeepWarm(phoneHasControl: false, now: 22_900))
        try check(!warmth.shouldKeepWarm(phoneHasControl: false, now: 23_001))
    }

    static func parsesKeyboardSwitch() throws {
        let parsed = AndroidImeLease.parseKeyboardSwitch(
            "before=com.google.android.inputmethod.latin/com.android.inputmethod.latin.LatinIME\r\nafter=\(AndroidImeLease.foldBridgeIme)\n")
        try equal("com.google.android.inputmethod.latin/com.android.inputmethod.latin.LatinIME", parsed.before)
        try equal(AndroidImeLease.foldBridgeIme, parsed.after)
        try equal(AndroidImeLease.KeyboardSwitch(), AndroidImeLease.parseKeyboardSwitch("before=null\nafter=\n"))
        try check(AndroidImeLease.isSafeComponent(AndroidImeLease.foldBridgeIme))
        try check(AndroidImeLease.isSafeComponent("com.example/.Outer$Inner"))
        try check(!AndroidImeLease.isSafeComponent("com.example/.Ime'; reboot; '"))
        try check(!AndroidImeLease.isSafeComponent("com.example/.Imé"))
        try check(!AndroidImeLease.isSafeComponent(""))
    }

    static func detectsAdbBurstMode() throws {
        try check(AdbConnectionTools.hasDelayedAck("shell_v2,cmd,delayed_ack,abb_exec\n"))
        try check(!AdbConnectionTools.hasDelayedAck("shell_v2,not_delayed_ack,delayed_acks"))
        try equal("Version 37.0.0-14910828", AdbConnectionTools.versionLine(
            "Android Debug Bridge version 1.0.41\nVersion 37.0.0-14910828\nInstalled as /opt/adb\n"))
        try equal("unknown", AdbConnectionTools.versionLine("Android Debug Bridge version 1.0.32"))
    }

    static func sendsEntryWithoutWaitingForAnOlderReply() throws {
        var pollId = ""
        let server = try FakeAndroid { index, message in
            switch index {
            case 0: return FakeAndroid.helloAck
            case 1:
                // Hold the poll's reply until the entry has arrived.
                pollId = message["requestId"] as? String ?? ""
                return nil
            default:
                try check(message["type"] as? String == "control_enter", "entry waited behind the poll")
                return #"{"type":"clipboard_sync","requestId":"\#(pollId)","active":true,"sequence":0,"diagnostic":"test"}"# +
                    "\n" + #"{"type":"control_enter_ack","ready":true,"diagnostic":"phone-test"}"#
            }
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "pipeline")
        var pollResult: Result<ClipboardSyncResult, Error>?
        let pollDone = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            pollResult = Result { try client.pollClipboard(afterSequence: 0) }
            pollDone.signal()
        }
        Thread.sleep(forTimeInterval: 0.2)
        let entry = try client.sendControlEnter(androidEdge: .left, normalizedPosition: 0.5, destinations: [])
        try check(entry.ready && entry.diagnostic == "phone-test", "entry reply was not matched to the entry")
        try check(pollDone.wait(timeout: .now() + 3) == .success, "poll never completed")
        let sync = try pollResult!.get()
        try check(sync.active && sync.sequence == 0, "poll reply was not matched to the poll")
        client.close()
        try server.finish()
    }

    static func sendsOneWayKeepAlives() throws {
        let server = try FakeAndroid { index, _ in index == 0 ? FakeAndroid.helloAck : nil }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "keepalive")
        let before = client.lastSentMilliseconds
        Thread.sleep(forTimeInterval: 0.01)
        try client.sendKeepAlive()
        try check(client.lastSentMilliseconds > before, "keep-alive did not record its send time")
        Thread.sleep(forTimeInterval: 0.2)
        client.close()
        try server.finish()
        try equal("keepalive", server.received.last?["type"] as? String)
        try equal(1, server.received.last?.count)
    }
}
