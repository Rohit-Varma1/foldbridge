import Foundation

// Keyboard, scroll, navigation, clipboard and keyboard-handoff checks. Where a Windows test
// exists (Program.cs, HorizontalSwipeTests.cs, ImeHandoffWorkerTests.cs) it is ported as-is.
enum InputChecks {
    static let all: [(String, () throws -> Void)] = [
        ("scalesAndroidWheelSpeed", scalesAndroidWheelSpeed),
        ("updatesLiveInputSpeeds", updatesLiveInputSpeeds),
        ("mapsDedicatedMouseNavigation", mapsDedicatedMouseNavigation),
        ("oneSwipePerBurst", oneSwipePerBurst),
        ("rejectsVerticalNoiseAndReversals", rejectsVerticalNoiseAndReversals),
        ("resetsSwipeBetweenControlSessions", resetsSwipeBetweenControlSessions),
        ("translatesMouseWheelLines", translatesMouseWheelLines),
        ("accumulatesTrackpadScrolling", accumulatesTrackpadScrolling),
        ("mapsTrackpadSidewaysToSwipe", mapsTrackpadSidewaysToSwipe),
        ("mapsEmergencyStopShortcut", mapsEmergencyStopShortcut),
        ("mapsAndroidNavigationShortcuts", mapsAndroidNavigationShortcuts),
        ("mapsEditingAndClipboardKeys", mapsEditingAndClipboardKeys),
        ("sendsTypedTextOnly", sendsTypedTextOnly),
        ("boundsClipboardText", boundsClipboardText),
        ("recognizesEnabledFoldBridgeIme", recognizesEnabledFoldBridgeIme),
        ("skipsObsoleteKeyboardRestore", skipsObsoleteKeyboardRestore),
        ("serializesRunningKeyboardRestore", serializesRunningKeyboardRestore),
        ("transfersClipboardText", transfersClipboardText),
        ("pollsAndroidClipboard", pollsAndroidClipboard),
        ("sendsKeyboardAndSwipeMessages", sendsKeyboardAndSwipeMessages),
    ]

    static func scalesAndroidWheelSpeed() throws {
        try equal(-72, WheelScaling.scale(-120, speedPercent: 60))
        try equal(48, WheelScaling.scale(120, speedPercent: 40))
        try equal(120, WheelScaling.scale(120, speedPercent: 100))
        try equal(48, WheelScaling.scale(120, speedPercent: 1))
        try equal(-120, WheelScaling.scale(-120, speedPercent: 999))
        try equal(0, WheelScaling.scale(0, speedPercent: 60))
        try equal(1, WheelScaling.scale(1, speedPercent: 40))
    }

    static func updatesLiveInputSpeeds() throws {
        let settings = LiveInputSettings(pointerSpeedPercent: 100, scrollSpeedPercent: 60)
        try equal(100, settings.pointerSpeedPercent)
        try equal(60, settings.scrollSpeedPercent)
        settings.update(pointerSpeedPercent: 200, scrollSpeedPercent: 40)
        try equal(200, settings.pointerSpeedPercent)
        try equal(40, settings.scrollSpeedPercent)
        settings.update(pointerSpeedPercent: 999, scrollSpeedPercent: 1)
        try equal(200, settings.pointerSpeedPercent)
        try equal(40, settings.scrollSpeedPercent)
    }

    static func mapsDedicatedMouseNavigation() throws {
        var tick: Int64 = 1_000
        let mapper = MouseNavigationMapper(clock: { tick })
        try equal(nil, mapper.process(isDown: false, button: .middle))
        try equal(nil, mapper.process(isDown: true, button: .middle))
        try equal("home", mapper.process(isDown: false, button: .middle))
        try equal(nil, mapper.process(isDown: false, button: .middle))

        try equal("back", mapper.process(isDown: true, button: .thumbBack))
        try equal(nil, mapper.process(isDown: true, button: .thumbBack))
        try equal(nil, mapper.process(isDown: false, button: .thumbBack))
        tick += 100
        try equal("back", mapper.process(isDown: true, button: .thumbBack))
        try equal(nil, mapper.process(isDown: false, button: .thumbBack))

        mapper.reset()
        try equal("back", mapper.process(isDown: false, button: .thumbBack))
        try equal(nil, mapper.process(isDown: false, button: .thumbBack))
        tick += 100
        try equal("back", mapper.process(isDown: false, button: .thumbBack))

        mapper.reset()
        try equal("recents", mapper.process(isDown: true, button: .thumbForward))
        try equal(nil, mapper.process(isDown: true, button: .thumbForward))
        try equal(nil, mapper.process(isDown: false, button: .thumbForward))
        tick += 100
        try equal("recents", mapper.process(isDown: true, button: .thumbForward))
        try equal(nil, mapper.process(isDown: false, button: .thumbForward))
        try equal(nil, mapper.process(isDown: false, button: .middle))
    }

    static func oneSwipePerBurst() throws {
        let gate = HorizontalSwipeGate()
        try check(gate.horizontal(20, now: 0) == 0 && gate.horizontal(20, now: 10) == 0, "small movements fired early")
        try equal(-1, gate.horizontal(20, now: 20))
        for t in stride(from: Int64(30), to: 1000, by: 10) {
            try equal(0, gate.horizontal(t % 20 == 0 ? 120 : -120, now: t))
        }
        try check(!gate.vertical(5, now: 1000), "horizontal gesture tail also scrolled vertically")
        try equal(1, gate.horizontal(-60, now: 1240))
    }

    static func rejectsVerticalNoiseAndReversals() throws {
        let gate = HorizontalSwipeGate()
        try check(gate.vertical(120, now: 0))
        try equal(0, gate.horizontal(120, now: 10))
        try check(gate.vertical(-120, now: 20))
        gate.reset()
        try check(gate.horizontal(40, now: 0) == 0 && gate.horizontal(-40, now: 10) == 0)
        try check(gate.vertical(40, now: 20))
        try equal(0, gate.horizontal(60, now: 30))
        try equal(-1, gate.horizontal(20, now: 40))
    }

    static func resetsSwipeBetweenControlSessions() throws {
        let gate = HorizontalSwipeGate()
        try equal(0, gate.horizontal(40, now: 0))
        gate.reset()
        try equal(0, gate.horizontal(40, now: 10))
        try equal(-1, gate.horizontal(20, now: 20))
        gate.reset()
        try check(gate.vertical(120, now: 30))
        try equal(1, gate.horizontal(-60, now: 270))
    }

    static func translatesMouseWheelLines() throws {
        let translator = ScrollTranslator()
        // One detent up (macOS positive Y) is one Win32 detent up.
        try equal(ScrollTranslator.Output(verticalIntent: 120, verticalToSend: 120, horizontal: 0),
                  translator.translate(isContinuous: false, lineY: 1, lineX: 0, pointY: 10, pointX: 0))
        try equal(ScrollTranslator.Output(verticalIntent: -360, verticalToSend: -360, horizontal: 0),
                  translator.translate(isContinuous: false, lineY: -3, lineX: 0, pointY: -30, pointX: 0))
        // A tilt wheel's positive X scrolls content right: Win32 view-left.
        try equal(-120, translator.translate(isContinuous: false, lineY: 0, lineX: 1, pointY: 0, pointX: 10).horizontal)
    }

    static func accumulatesTrackpadScrolling() throws {
        let translator = ScrollTranslator()
        translator.beginGesture()
        var sent: [Int] = []
        for _ in 0..<20 {
            let output = translator.translate(isContinuous: true, lineY: 0, lineX: 0, pointY: 5, pointX: 0)
            try equal(6, output.verticalIntent)
            if output.verticalToSend != 0 { sent.append(output.verticalToSend) }
        }
        // 20 × 5pt × 1.2 = 120 units, delivered as two half-detent messages, never 20 tiny ones.
        try equal([60, 60], sent)
        // A reversal discards the opposite partial amount instead of cancelling real intent.
        _ = translator.translate(isContinuous: true, lineY: 0, lineX: 0, pointY: 40, pointX: 0)
        let reversed = translator.translate(isContinuous: true, lineY: 0, lineX: 0, pointY: -50, pointX: 0)
        try equal(-60, reversed.verticalToSend)
    }

    static func mapsTrackpadSidewaysToSwipe() throws {
        let translator = ScrollTranslator()
        let gate = HorizontalSwipeGate()
        var direction = 0
        var now: Int64 = 0
        // Natural scrolling: fingers moving right give positive X; the phone swipes right.
        for _ in 0..<10 where direction == 0 {
            let output = translator.translate(isContinuous: true, lineY: 0, lineX: 0, pointY: 0, pointX: 12)
            direction = gate.horizontal(output.horizontal, now: now)
            now += 16
        }
        try equal(1, direction)
    }

    static func key(_ code: Int, cmd: Bool = false, ctrl: Bool = false, opt: Bool = false, shift: Bool = false, chars: String? = nil, repeating: Bool = false) -> MacKeyAction {
        MacKeyTranslator.translate(MacKeyInput(keyCode: code, command: cmd, control: ctrl, option: opt, shift: shift, characters: chars, isRepeat: repeating))
    }

    static func mapsEmergencyStopShortcut() throws {
        typealias K = MacKeyTranslator.Key
        try equal(.emergencyStop, key(K.q, ctrl: true, opt: true, chars: "q"))
        try equal(.none, key(K.q, ctrl: true, opt: true, repeating: true))
        try equal(.none, key(K.q, cmd: true, ctrl: true, opt: true))
        try equal(.text("q"), key(K.q, chars: "q"))
        try check(key(K.q, ctrl: true) != .emergencyStop)
    }

    static func mapsAndroidNavigationShortcuts() throws {
        typealias K = MacKeyTranslator.Key
        try equal(.androidAction("back"), key(K.escape, chars: "\u{1B}"))
        try equal(.androidAction("back"), key(K.b, ctrl: true, opt: true))
        try equal(.androidAction("home"), key(K.h, ctrl: true, opt: true))
        try equal(.androidAction("recents"), key(K.r, ctrl: true, opt: true))
        try equal(.androidAction("app_search"), key(K.a, ctrl: true, opt: true))
        try equal(.none, key(K.h, ctrl: true, opt: true, repeating: true))
        try equal(.none, key(K.s, ctrl: true, opt: true))
    }

    static func mapsEditingAndClipboardKeys() throws {
        typealias K = MacKeyTranslator.Key
        try equal(.command("copy"), key(K.c, cmd: true, chars: "c"))
        try equal(.command("cut"), key(K.x, cmd: true))
        try equal(.command("paste"), key(K.v, cmd: true))
        try equal(.command("select_all"), key(K.a, cmd: true))
        try equal(.command("copy"), key(K.c, ctrl: true))
        try equal(.command("home"), key(K.left, cmd: true))
        try equal(.command("end"), key(K.right, cmd: true))
        try equal(.command("backspace"), key(K.delete, chars: "\u{7F}"))
        try equal(.command("backspace"), key(K.delete, repeating: true))
        try equal(.command("delete"), key(K.forwardDelete))
        try equal(.command("enter"), key(K.returnKey, chars: "\r"))
        try equal(.command("newline"), key(K.returnKey, shift: true, chars: "\r"))
        try equal(.command("enter"), key(K.keypadEnter))
        try equal(.command("tab"), key(K.tab, chars: "\t"))
        try equal(.command("arrow_up"), key(K.up, chars: "\u{F700}"))
        try equal(.command("page_down"), key(K.pageDown))
        try equal(.none, key(K.s, cmd: true, chars: "s"))
    }

    static func sendsTypedTextOnly() throws {
        try equal(.text("a"), key(0, chars: "a"))
        try equal(.text("A"), key(0, shift: true, chars: "A"))
        // Option characters on a Mac layout are real text.
        try equal(.text("é"), key(14, opt: true, chars: "é"))
        try equal(.text("😀"), key(200, chars: "😀"))
        try equal(.none, key(122, chars: "\u{F704}"))
        // Control shortcuts keep Windows parity; other Control/Command chords type nothing.
        try equal(.command("select_all"), key(0, ctrl: true, chars: "\u{01}"))
        try equal(.none, key(MacKeyTranslator.Key.s, ctrl: true, chars: "\u{13}"))
    }

    static func boundsClipboardText() throws {
        try equal("Fold", ClipboardText.normalize("Fold\0ignored"))
        try equal(nil, ClipboardText.normalize(""))
        try equal(nil, ClipboardText.normalize("\0hidden"))
        let oversized = String(repeating: "x", count: ClipboardText.maximumCharacters + 100)
        try equal(ClipboardText.maximumCharacters, ClipboardText.normalize(oversized)?.utf16.count)
        let splitEmoji = String(repeating: "x", count: ClipboardText.maximumCharacters - 1) + "😀tail"
        try equal(ClipboardText.maximumCharacters - 1, ClipboardText.normalize(splitEmoji)?.utf16.count)
    }

    static func recognizesEnabledFoldBridgeIme() throws {
        let output = "com.google.android.inputmethod.latin/com.android.inputmethod.latin.LatinIME\r\n\(AndroidImeLease.foldBridgeIme)\r\n"
        try check(AndroidImeLease.containsIme(output, AndroidImeLease.foldBridgeIme))
        try check(!AndroidImeLease.containsIme(output, "com.example/.MissingIme"))
    }

    static func skipsObsoleteKeyboardRestore() throws {
        let activationStarted = DispatchSemaphore(value: 0)
        let finishActivation = DispatchSemaphore(value: 0)
        let counts = NSLock()
        var activations = 0, restores = 0
        let worker = ImeHandoffWorker(
            activate: {
                counts.withLock { activations += 1 }
                activationStarted.signal()
                finishActivation.wait()
            },
            restore: { counts.withLock { restores += 1 } })
        let firstEntry = worker.setAndroidControl(true)
        try check(activationStarted.wait(timeout: .now() + 5) == .success)
        let obsoleteExit = worker.setAndroidControl(false)
        let latestEntry = worker.setAndroidControl(true)
        finishActivation.signal()
        try check(latestEntry.wait(timeout: 5), "latest entry was not satisfied")
        try check(!firstEntry.wait(timeout: 1) && !obsoleteExit.wait(timeout: 1), "superseded requests should be discarded")
        worker.close()
        try check(counts.withLock { activations == 1 && restores == 0 }, "rapid re-entry unnecessarily restored the keyboard")
    }

    static func serializesRunningKeyboardRestore() throws {
        let restoreStarted = DispatchSemaphore(value: 0)
        let finishRestore = DispatchSemaphore(value: 0)
        let state = NSLock()
        var activations = 0, restoring = false, overlap = false
        let worker = ImeHandoffWorker(
            activate: { state.withLock { overlap = overlap || restoring; activations += 1 } },
            restore: {
                state.withLock { restoring = true }
                restoreStarted.signal()
                finishRestore.wait()
                state.withLock { restoring = false }
            })
        try check(worker.setAndroidControl(true).wait(timeout: 5), "first activation failed")
        _ = worker.setAndroidControl(false)
        try check(restoreStarted.wait(timeout: .now() + 5) == .success)
        let reentry = worker.setAndroidControl(true)
        try check(!reentry.isCompleted && state.withLock { activations == 1 }, "activation overlapped an older restore")
        finishRestore.signal()
        try check(reentry.wait(timeout: 5), "re-entry did not activate")
        worker.close()
        try check(state.withLock { activations == 2 && !overlap }, "older restore could overwrite the new keyboard selection")
    }

    static func transfersClipboardText() throws {
        let server = try FakeAndroid { index, message in
            switch index {
            case 0: return FakeAndroid.helloAck
            case 1:
                try equal("clipboard_paste", message["type"] as? String)
                try equal("Mac text", message["text"] as? String)
                let id = message["requestId"] as? String ?? ""
                return #"{"type":"clipboard_paste_ack","requestId":"\#(id)","accepted":true,"diagnostic":"source=ime;finish=commit_accepted;inputLength=8"}"#
            default:
                try equal("clipboard_read", message["type"] as? String)
                try equal("cut", message["operation"] as? String)
                let id = message["requestId"] as? String ?? ""
                return #"{"type":"clipboard_text","requestId":"\#(id)","text":"Fold selection","diagnostic":"source=test"}"#
            }
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "clipboard")
        let paste = try client.sendClipboardPaste("Mac text")
        try check(paste.accepted)
        let read = try client.requestClipboardText(cut: true)
        try equal("Fold selection", read.text)
        client.close()
        try server.finish()
    }

    static func pollsAndroidClipboard() throws {
        let server = try FakeAndroid { index, message in
            if index == 0 { return FakeAndroid.helloAck }
            let id = message["requestId"] as? String ?? ""
            if index == 1 {
                try equal("clipboard_poll", message["type"] as? String)
                try equal(0, message["afterSequence"] as? Int)
                return #"{"type":"clipboard_sync","requestId":"\#(id)","active":true,"sequence":3,"text":"Fresh copy","diagnostic":"source=test"}"#
            }
            // A mismatched request id must be rejected rather than applied to the Mac.
            return #"{"type":"clipboard_sync","requestId":"stale","active":true,"sequence":4,"text":"Old","diagnostic":"source=test"}"#
        }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "poll")
        let first = try client.pollClipboard(afterSequence: 0)
        try check(first.active)
        try equal(Int64(3), first.sequence)
        try equal("Fresh copy", first.text)
        do {
            _ = try client.pollClipboard(afterSequence: 3)
            throw CheckFailure(description: "stale response was accepted")
        } catch let error as FoldBridgeError {
            try check(error.message.contains("did not match"))
        }
        client.close()
        try server.finish()
    }

    static func sendsKeyboardAndSwipeMessages() throws {
        let server = try FakeAndroid { index, _ in index == 0 ? FakeAndroid.helloAck : nil }
        let client = try FoldBridgeProtocolClient(hostPort: server.port)
        try client.handshake(sessionId: "keys")
        try client.sendTextInput("Fold")
        try client.sendKeyCommand("backspace")
        try client.sendMouseWheel(delta: -72)
        try client.sendHorizontalSwipe(direction: -1)
        try client.sendAndroidAction("recents")
        Thread.sleep(forTimeInterval: 0.2)
        client.close()
        try server.finish()
        let messages = Array(server.received.dropFirst())
        try equal(["text_input", "key_command", "mouse_wheel", "mouse_wheel", "android_action"], messages.map { $0["type"] as? String ?? "" })
        try equal("Fold", messages[0]["text"] as? String)
        try equal("backspace", messages[1]["command"] as? String)
        try equal(-72, messages[2]["delta"] as? Int)
        try equal(0, messages[3]["delta"] as? Int)
        try equal(-1, messages[3]["horizontalSwipe"] as? Int)
        try equal("recents", messages[4]["action"] as? String)
    }
}
