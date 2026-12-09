import AppKit
import Carbon.HIToolbox
import CoreGraphics

private enum ProtocolEvent {
    case enter(edge: HandoffEdge, normalizedPosition: Double, generation: Int, dx: Int, dy: Int)
    case exit
    case move(dx: Int, dy: Int)
    case mouseDown(String)
    case mouseUp(String)
    case wheel(Int)
    case touchScroll(TouchScrollTranslator.Message)
    case horizontalSwipe(Int)
    case text(String)
    case keyCommand(String)
    case androidAction(String)
}

struct SessionNotice: Equatable {
    var summary: String
    var detail: String
}

/// The Mac counterpart of WindowsEdgeHandoffSession. Input callbacks only update state and
/// queue compact protocol events; one sender thread owns socket writes. Every stop, error,
/// and emergency path releases the Mac cursor synchronously before any network cleanup.
final class MacHandoffSession {
    private static let clipboardInactiveWarningPolls = 20

    private let client: FoldBridgeProtocolClient
    private let configuration: HandoffConfiguration
    private let inputSettings: LiveInputSettings
    private let edgeDestinations: [EdgeDestinationLabel]
    private let requestStop: () -> Void
    private let notice: (SessionNotice) -> Void
    private let controlChanged: (Bool) -> Void
    private let imeLease: AndroidImeLease?
    private let imeHandoff: ImeHandoffWorker?
    private let stateMachine: DisplayBridgeStateMachine
    private let cursorGate = MacCursorGate()
    private let controlHealth = AndroidControlHealthState()
    private let pendingEntryMovement = PendingPointerMovementBuffer()
    private let unavailableMovement = PendingPointerMovementBuffer()
    private let pendingEntryInput = PendingEntryInput<ProtocolEvent>()
    private let linkWarmth = LinkWarmth()
    private var warming = true
    private let pointerScaler = PointerDeltaScaler()
    private let scrollTranslator = ScrollTranslator()
    private let horizontalSwipe = HorizontalSwipeGate()
    private let mouseNavigation = MouseNavigationMapper()
    private let sync = NSLock()
    private var appliedPointerSpeed: Int

    private let queueCondition = NSCondition()
    private var queue: [ProtocolEvent] = []
    private var queueClosed = false

    private let failureCondition = NSCondition()
    private var failure: Error?
    private var stopping = false

    private var tapHost: EventTapHost?
    private var trackpad: TrackpadContacts?
    private var gestureTapHost: EventTapHost?
    private var scrollFilter = ThreeFingerScrollFilter()
    private var touchScroll = TouchScrollTranslator()
    /// Clicks macOS makes from a three-finger tap; their releases are dropped too.
    private var droppedButtons = Set<String>()
    private let senderFinished = DispatchSemaphore(value: 0)
    private var driftReported = false
    private var imeActivation: ImeHandoffWorker.Request?
    private var androidClipboardSequence: Int64 = 0
    private var clipboardInactivePolls = 0
    private var clipboardGeneration = 0

    init(
        client: FoldBridgeProtocolClient,
        configuration: HandoffConfiguration,
        inputSettings: LiveInputSettings,
        imeLease: AndroidImeLease?,
        notice: @escaping (SessionNotice) -> Void = { _ in },
        controlChanged: @escaping (Bool) -> Void = { _ in },
        requestStop: @escaping () -> Void
    ) {
        self.controlChanged = controlChanged
        self.client = client
        self.configuration = configuration
        self.inputSettings = inputSettings
        self.imeLease = imeLease
        self.notice = notice
        self.requestStop = requestStop
        imeHandoff = imeLease.map { lease in
            ImeHandoffWorker(activate: { try lease.activate() }, restore: { try lease.restore() })
        }
        appliedPointerSpeed = inputSettings.pointerSpeedPercent
        edgeDestinations = EdgeDestinationLabels.fromRoutes(configuration.routes)
        stateMachine = DisplayBridgeStateMachine(
            androidWidth: client.displayWidth,
            androidHeight: client.displayHeight,
            routes: configuration.routes)
        client.displayGeometry.onChange { [weak self] width, height in
            guard let self else { return }
            self.sync.withLock { self.stateMachine.updateAndroidSize(width: width, height: height) }
            DiagnosticLog.write("pointer", "android_display=\(width)x\(height)")
        }
    }

    /// Blocks until stopped or failed. Heartbeats and Android clipboard polling run here.
    func run() throws {
        let host = EventTapHost(
            handler: { [weak self] type, event in self?.handleEvent(type, event) ?? false },
            onDisabled: { [weak self] reason in
                DiagnosticLog.write("safety", "finish=tap_disabled;reason=\(reason)")
                self?.releaseInputCapture(reason: "tap_disabled")
            })
        try host.start()
        tapHost = host
        // While the phone has control, trackpad gestures belong to the phone: swallow the
        // gesture stream at the hardware level, ahead of apps like AltTab that open their own
        // switchers on a three-finger swipe. On the Mac everything passes through untouched.
        let gestureHost = EventTapHost(
            handler: { [weak self] type, _ in
                type.rawValue == EventTapHost.gestureEventType && self?.controlHealth.isCaptured == true
            },
            onDisabled: { reason in DiagnosticLog.write("trackpad", "gesture_tap=disabled;reason=\(reason)") },
            location: .cghidEventTap,
            mask: EventTapHost.gestureMask,
            name: "FoldBridge gesture tap")
        do {
            try gestureHost.start()
            gestureTapHost = gestureHost
        } catch {
            DiagnosticLog.write("trackpad", "gesture_tap=unavailable")
        }
        let trackpad = TrackpadContacts { [weak self] touch in self?.handleTrackpadTouch(touch) }
        trackpad.start()
        self.trackpad = trackpad

        let sender = Thread { [weak self] in
            self?.runSender()
            self?.senderFinished.signal()
        }
        sender.name = "FoldBridge sender"
        sender.qualityOfService = .userInteractive
        sender.start()

        let warmer = Thread { [weak self] in self?.keepLinkWarm() }
        warmer.name = "FoldBridge keep-alive"
        warmer.start()

        for route in configuration.routes {
            DiagnosticLog.write("handoff", "route=\(route.display.name):\(route.desktopEdge.wireName)<->android:\(route.androidEdge.wireName)")
        }

        defer { shutdown() }
        var nextHeartbeat = Date()
        while true {
            if let error = currentFailure() { throw error }
            if isStopping() { return }
            if Date() >= nextHeartbeat {
                try client.heartbeat()
                nextHeartbeat = Date().addingTimeInterval(2)
            }
            if controlHealth.isEntryConfirmed { try synchronizeAndroidClipboard() }
            failureCondition.lock()
            if failure == nil && !stopping { _ = failureCondition.wait(until: Date().addingTimeInterval(0.25)) }
            failureCondition.unlock()
        }
    }

    /// Stop requested by the user or the connection runner. Safe from any thread.
    func stop() {
        releaseInputCapture(reason: "stop")
        failureCondition.withLock {
            stopping = true
            failureCondition.broadcast()
        }
        client.abortTransport()
        closeQueue()
    }

    /// Releases the Mac cursor immediately. Never waits on the phone or the socket.
    func releaseInputCapture(reason: String) {
        sync.withLock {
            let wasCaptured = controlHealth.isCaptured || stateMachine.mode == .android
            controlHealth.endControl()
            stateMachine.forceDesktopMode()
            pendingEntryMovement.clear()
            pendingEntryInput.clear()
            unavailableMovement.clear()
            pointerScaler.reset()
            horizontalSwipe.reset()
            mouseNavigation.reset()
            if wasCaptured || cursorGate.isCaptured {
                cursorGate.release(to: nil)
                enqueue(.exit)
                imeHandoff?.setAndroidControl(false)
                controlChanged(false)
                DiagnosticLog.write("safety", "finish=input_released;reason=\(reason)")
            }
        }
    }

    // MARK: Input

    private func handleEvent(_ type: CGEventType, _ event: CGEvent) -> Bool {
        if isStopping() { return false }
        switch type {
        case .mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged:
            return handleMovement(type, event)
        case .leftMouseDown, .leftMouseUp, .rightMouseDown, .rightMouseUp, .otherMouseDown, .otherMouseUp:
            return handleButton(type, event)
        case .scrollWheel:
            return handleScroll(event)
        case .keyDown:
            return handleKeyDown(event)
        case .keyUp, .flagsChanged:
            // Never leak a phone-side key release or modifier change to the Mac.
            return controlHealth.isCaptured
        default:
            return false
        }
    }

    private func handleMovement(_ type: CGEventType, _ event: CGEvent) -> Bool {
        sync.lock()
        defer { sync.unlock() }
        if isStopping() { return false }

        let rawDx = event.getDoubleValueField(.mouseEventDeltaX)
        let rawDy = event.getDoubleValueField(.mouseEventDeltaY)
        let location = event.location

        if stateMachine.mode == .desktop {
            // Never start a handoff while a Mac button is held: the matching release would be
            // consumed on the phone and leave a Mac drag stuck.
            if type != .mouseMoved { return false }
            let dx = Int(rawDx.rounded()), dy = Int(rawDy.rounded())
            guard dx != 0 || dy != 0 else { return false }
            let cursor = ScreenPoint(x: Int(location.x.rounded(.down)), y: Int(location.y.rounded(.down)))
            linkWarmth.cursorMoved(configuration.routes, cursor, now: MonotonicClock.milliseconds())
            let decision = stateMachine.process(dx: dx, dy: dy, cursor: cursor)
            guard let route = decision.enteredRoute else { return false }
            beginEntry(route: route, decision: decision, cursor: cursor)
            return true
        }

        if cursorGate.reassertIfDrifted(location), !driftReported {
            driftReported = true
            DiagnosticLog.write("cursor", "finish=reparked_after_drift")
        }
        let speed = inputSettings.pointerSpeedPercent
        if speed != appliedPointerSpeed {
            pointerScaler.reset()
            appliedPointerSpeed = speed
        }
        // macOS reports accelerated deltas in points; Android expects pixels.
        let multiplier = configuration.display.scale * Double(speed) / 100
        let (dx, dy) = pointerScaler.scale(dx: rawDx, dy: rawDy, multiplier: multiplier)
        guard dx != 0 || dy != 0 else { return true }

        let health = controlHealth.snapshot
        if !health.canProcessInput {
            handleUnavailableMovement(health, dx: dx, dy: dy)
            return true
        }
        let decision = stateMachine.process(dx: dx, dy: dy, cursor: .zero)
        if decision.exitedAndroid {
            completeExit(decision, reason: "active_movement", buffered: PointerMovementBatch())
        } else if decision.sendMovement {
            enqueue(.move(dx: decision.dx, dy: decision.dy))
        }
        return true
    }

    private func beginEntry(route: HandoffRoute, decision: DisplayBridgeDecision, cursor: ScreenPoint) {
        let edgePoint = DisplayBridgeStateMachine.edgePoint(route.display.bounds, route.desktopEdge, cursor)
        cursorGate.capture(at: edgePoint)
        pointerScaler.reset()
        horizontalSwipe.reset()
        mouseNavigation.reset()
        scrollTranslator.beginGesture()
        driftReported = false
        let generation = controlHealth.beginEntry()
        pendingEntryMovement.begin(generation)
        pendingEntryInput.clear()
        unavailableMovement.clear()
        DiagnosticLog.write("handoff", "phase=mac_captured;generation=\(generation);androidEdge=\(route.androidEdge.wireName)")
        controlChanged(true)
        enqueue(.enter(edge: route.androidEdge, normalizedPosition: decision.normalizedPosition, generation: generation, dx: decision.dx, dy: decision.dy))
        if IsSecureEventInputEnabled() {
            DiagnosticLog.write("keyboard", "finish=secure_input_active")
            notice(SessionNotice(
                summary: "Mac Secure Keyboard Entry is on",
                detail: "A Mac password field or Terminal's Secure Keyboard Entry blocks typing on the phone. The mouse still works."))
        }
    }

    /// Before Android confirms its pointer, movement is buffered and reversing across the entry
    /// edge cancels locally. While Accessibility is briefly unavailable, input freezes but a
    /// deliberate move through any real edge still returns to the Mac.
    private func handleUnavailableMovement(_ health: AndroidControlHealthSnapshot, dx: Int, dy: Int) {
        guard health.isCaptured else { return }
        let buffer = health.isEntryConfirmed ? unavailableMovement : pendingEntryMovement
        if buffer.generation != health.generation { buffer.begin(health.generation) }
        buffer.add(health.generation, dx: dx, dy: dy)
        if !health.isEntryConfirmed { pendingEntryInput.addMovement(dx: dx, dy: dy) }
        let pending = buffer.snapshot(health.generation)
        let decision = health.isEntryConfirmed
            ? stateMachine.tryExitWhileInputUnavailable(dx: pending.dx, dy: pending.dy)
            : stateMachine.tryCancelPendingEntry(dx: pending.dx, dy: pending.dy)
        if decision.exitedAndroid {
            completeExit(decision, reason: health.isEntryConfirmed ? "health_escape" : "pending_entry_cancel", buffered: pending)
        }
    }

    private func completeExit(_ decision: DisplayBridgeDecision, reason: String, buffered: PointerMovementBatch) {
        guard let route = decision.exitedRoute else { return }
        let generation = controlHealth.generation
        let returnPoint = DisplayBridgeStateMachine.pointAtEdge(route.display.bounds, route.desktopEdge, decision.normalizedPosition, inset: 3)
        controlHealth.endControl()
        linkWarmth.controlReturned(now: MonotonicClock.milliseconds())
        pendingEntryMovement.clear()
        pendingEntryInput.clear()
        unavailableMovement.clear()
        pointerScaler.reset()
        horizontalSwipe.reset()
        mouseNavigation.reset()
        stateMachine.setDesktopCursorPosition(returnPoint)
        cursorGate.release(to: returnPoint)
        enqueue(.exit)
        imeHandoff?.setAndroidControl(false)
        controlChanged(false)
        DiagnosticLog.write(
            "handoff",
            "phase=mac_released;reason=\(reason);generation=\(generation);macEdge=\(route.desktopEdge.wireName);" +
            "bufferedEvents=\(buffered.eventCount)")
    }

    private func handleButton(_ type: CGEventType, _ event: CGEvent) -> Bool {
        guard controlHealth.isCaptured else { return false }
        // A three-finger tap is App Search; with tap-to-click macOS may also click. Never send
        // that click, and drop its release so the phone never sees half a press.
        let button = (type == .leftMouseDown || type == .leftMouseUp) ? "left"
            : (type == .rightMouseDown || type == .rightMouseUp) ? "right" : nil
        if let button {
            let isDown = type == .leftMouseDown || type == .rightMouseDown
            if isDown && trackpad?.threeFingerTouchRecently == true {
                droppedButtons.insert(button)
                DiagnosticLog.write("navigation", "trackpad_click=dropped;button=\(button)")
                return true
            }
            if !isDown && droppedButtons.remove(button) != nil { return true }
        }
        switch type {
        case .leftMouseDown: emit(.mouseDown("left"))
        case .leftMouseUp: emit(.mouseUp("left"))
        case .rightMouseDown: emit(.mouseDown("right"))
        case .rightMouseUp: emit(.mouseUp("right"))
        case .otherMouseDown, .otherMouseUp:
            let button: NavigationButton?
            switch event.getIntegerValueField(.mouseEventButtonNumber) {
            case 2: button = .middle
            case 3: button = .thumbBack
            case 4: button = .thumbForward
            default: button = nil
            }
            if let button, let action = mouseNavigation.process(isDown: type == .otherMouseDown, button: button) {
                DiagnosticLog.write("navigation", "button=\(button.rawValue);action=\(action);finish=queued")
                emit(.androidAction(action))
            }
        default: break
        }
        return true
    }

    private func handleScroll(_ event: CGEvent) -> Bool {
        guard controlHealth.isCaptured else {
            scrollFilter.reset()
            return false
        }
        // A three-finger swipe also arrives as a scroll; on the phone it is a gesture instead.
        if scrollFilter.shouldDrop(
            phase: event.getIntegerValueField(.scrollWheelEventScrollPhase),
            momentum: event.getIntegerValueField(.scrollWheelEventMomentumPhase),
            threeFingerTouch: trackpad?.threeFingerTouch ?? false) {
            return true
        }
        let continuous = event.getIntegerValueField(.scrollWheelEventIsContinuous) != 0
        let phase = event.getIntegerValueField(.scrollWheelEventScrollPhase)
        let momentum = event.getIntegerValueField(.scrollWheelEventMomentumPhase)
        if continuous && (phase != 0 || momentum != 0) && client.supportsTouchScroll {
            return handleTouchScroll(event, phase: phase, momentum: momentum)
        }
        if phase == 1 { scrollTranslator.beginGesture() }
        let output = scrollTranslator.translate(
            isContinuous: continuous,
            lineY: Int(event.getIntegerValueField(.scrollWheelEventDeltaAxis1)),
            lineX: Int(event.getIntegerValueField(.scrollWheelEventDeltaAxis2)),
            pointY: event.getDoubleValueField(.scrollWheelEventPointDeltaAxis1),
            pointX: event.getDoubleValueField(.scrollWheelEventPointDeltaAxis2))
        let now = MonotonicClock.milliseconds()
        if output.verticalIntent != 0 {
            let allowed = horizontalSwipe.vertical(output.verticalIntent, now: now)
            if allowed && output.verticalToSend != 0 { emit(.wheel(output.verticalToSend)) }
        }
        if output.horizontal != 0 {
            let direction = horizontalSwipe.horizontal(output.horizontal, now: now)
            if direction != 0 { emit(.horizontalSwipe(direction)) }
        }
        return true
    }

    /// Trackpad (and Magic Mouse) scrolling on a phone that supports it: one finger-like touch
    /// per scroll gesture instead of a series of discrete swipes, so a slow scroll in Reels or
    /// Shorts moves exactly as far as the fingers do. Sideways swipes keep the old one-swipe rule.
    private func handleTouchScroll(_ event: CGEvent, phase: Int64, momentum: Int64) -> Bool {
        let pointY = event.getDoubleValueField(.scrollWheelEventPointDeltaAxis1)
        let pointX = event.getDoubleValueField(.scrollWheelEventPointDeltaAxis2)
        var fired = false
        if momentum == 0 && (phase == 1 || phase == 2) {
            if phase == 1 { scrollTranslator.beginGesture() }
            let output = scrollTranslator.translate(isContinuous: true, lineY: 0, lineX: 0, pointY: pointY, pointX: pointX)
            let now = MonotonicClock.milliseconds()
            if output.verticalIntent != 0 { _ = horizontalSwipe.vertical(output.verticalIntent, now: now) }
            if output.horizontal != 0 && !touchScroll.isTouching {
                let direction = horizontalSwipe.horizontal(output.horizontal, now: now)
                if direction != 0 {
                    fired = true
                    emit(.horizontalSwipe(direction))
                }
            }
        }
        for message in touchScroll.process(phase: phase, momentum: momentum, pointX: pointX, pointY: pointY,
                                           speedPercent: inputSettings.scrollSpeedPercent, horizontalSwipeFired: fired) {
            emit(.touchScroll(message))
        }
        return true
    }

    /// Three-finger swipes while the phone has control: Home, Recents, Back, Notifications,
    /// previous app. On the Mac they do nothing new.
    private func handleTrackpadTouch(_ touch: TrackpadTouchResult) {
        guard controlHealth.isCaptured else { return }
        // Content-free: finger count and travel only, so missed swipes can be explained.
        DiagnosticLog.write("navigation", touch.logLine)
        guard let swipe = touch.swipe else { return }
        if swipe.needsTrackpadActionsFeature && !client.supportsTrackpadActions {
            DiagnosticLog.write("navigation", "trackpad=\(swipe.rawValue);finish=skipped;reason=phone_too_old")
            return
        }
        DiagnosticLog.write("navigation", "trackpad=\(swipe.rawValue);action=\(swipe.androidAction);finish=queued")
        emit(.androidAction(swipe.androidAction))
    }

    private func handleKeyDown(_ event: CGEvent) -> Bool {
        let flags = event.flags
        var length = 0
        var buffer = [UniChar](repeating: 0, count: 8)
        event.keyboardGetUnicodeString(maxStringLength: buffer.count, actualStringLength: &length, unicodeString: &buffer)
        let key = MacKeyInput(
            keyCode: Int(event.getIntegerValueField(.keyboardEventKeycode)),
            command: flags.contains(.maskCommand),
            control: flags.contains(.maskControl),
            option: flags.contains(.maskAlternate),
            shift: flags.contains(.maskShift),
            characters: length > 0 ? String(utf16CodeUnits: buffer, count: min(length, buffer.count)) : nil,
            isRepeat: event.getIntegerValueField(.keyboardEventAutorepeat) != 0)
        let action = MacKeyTranslator.translate(key)

        if action == .emergencyStop {
            // Works from Mac and phone control and never depends on the phone or socket.
            DiagnosticLog.write("safety", "finish=emergency_stop")
            releaseInputCapture(reason: "emergency_stop")
            requestStop()
            return true
        }
        guard controlHealth.isCaptured else { return false }
        switch action {
        case .androidAction(let name): emit(.androidAction(name))
        case .command(let command):
            if ["copy", "cut", "paste"].contains(command) { DiagnosticLog.write("clipboard", "hook command=\(command)") }
            emit(.keyCommand(command))
        case .text(let text): emit(.text(text))
        case .none, .emergencyStop: break
        }
        return true
    }

    /// Sends phone input now, or, while the phone is still confirming a new entry, holds it in
    /// order so a quick cross-and-click still lands. Input during an Accessibility outage is
    /// dropped as before, because Android cannot safely accept it then.
    private func emit(_ event: ProtocolEvent) {
        sync.withLock {
            let health = controlHealth.snapshot
            if health.canProcessInput {
                enqueue(event)
            } else if health.isCaptured && !health.isEntryConfirmed && !pendingEntryInput.tryAdd(event) {
                DiagnosticLog.write("pointer", "finish=pending_input_full;action=dropped")
            }
        }
    }

    /// Fills gaps with a tiny keep-alive near and on the phone so its Wi-Fi radio stays awake.
    private func keepLinkWarm() {
        while sync.withLock({ warming }) && !isStopping() && currentFailure() == nil {
            Thread.sleep(forTimeInterval: Double(LinkWarmth.keepAliveIntervalMilliseconds) / 1000)
            let now = MonotonicClock.milliseconds()
            guard
                linkWarmth.shouldKeepWarm(phoneHasControl: controlHealth.isCaptured, now: now),
                now - client.lastSentMilliseconds >= LinkWarmth.keepAliveIntervalMilliseconds
            else { continue }
            do {
                try client.sendKeepAlive()
            } catch {
                // Keep-alives only reduce latency; the heartbeat reports a broken connection.
                DiagnosticLog.write("connection", "finish=keepalive_stopped")
                return
            }
        }
    }

    // MARK: Sender

    private func enqueue(_ event: ProtocolEvent) {
        queueCondition.withLock {
            guard !queueClosed else { return }
            queue.append(event)
            queueCondition.signal()
        }
    }

    private func closeQueue() {
        queueCondition.withLock {
            queueClosed = true
            queueCondition.broadcast()
        }
    }

    private func nextEvent() -> ProtocolEvent? {
        queueCondition.lock()
        defer { queueCondition.unlock() }
        while queue.isEmpty && !queueClosed { queueCondition.wait() }
        guard !queue.isEmpty else { return nil }
        var event = queue.removeFirst()
        // Coalesce consecutive moves; a queued exit supersedes stale movement.
        if case .move(var totalX, var totalY) = event {
            while let next = queue.first {
                if case .move(let dx, let dy) = next {
                    totalX += dx; totalY += dy
                    queue.removeFirst()
                } else if case .exit = next {
                    queue.removeFirst()
                    return .exit
                } else {
                    break
                }
            }
            event = .move(dx: totalX, dy: totalY)
        }
        return event
    }

    private func runSender() {
        do {
            while let event = nextEvent() { try send(event) }
        } catch {
            fail(error)
        }
    }

    private func send(_ event: ProtocolEvent) throws {
        switch event {
        case let .enter(edge, normalizedPosition, generation, dx, dy):
            let readiness = try client.sendControlEnter(androidEdge: edge, normalizedPosition: normalizedPosition, destinations: edgeDestinations)
            guard readiness.ready else {
                DiagnosticLog.write("pointer", "finish=rejected;generation=\(generation);android=\(readiness.diagnostic)")
                throw FoldBridgeError(
                    "Android pointer control is not ready. Open FoldBridge on the phone and re-enable " +
                    "'FoldBridge pointer control' in Android Accessibility settings. Android: \(readiness.diagnostic)")
            }
            let (confirmed, stillInControl) = confirmEntryAndApplyBufferedMovement(generation)
            DiagnosticLog.write("pointer", "finish=\(confirmed ? "ready" : "stale_ready");generation=\(generation);android=\(readiness.diagnostic)")
            guard confirmed else { return }
            if dx != 0 || dy != 0 { try client.sendMouseMove(dx: dx, dy: dy) }
            if stillInControl { imeActivation = imeHandoff?.setAndroidControl(true) }
        case .exit:
            try client.sendControlExit()
        case let .move(dx, dy):
            try client.sendMouseMove(dx: dx, dy: dy)
        case let .mouseDown(button):
            try client.sendMouseButton("mouse_down", button: button)
        case let .mouseUp(button):
            try client.sendMouseButton("mouse_up", button: button)
        case let .wheel(delta):
            try client.sendMouseWheel(delta: WheelScaling.scale(delta, speedPercent: inputSettings.scrollSpeedPercent))
        case let .horizontalSwipe(direction):
            try client.sendHorizontalSwipe(direction: direction)
        case let .touchScroll(message):
            switch message {
            case .begin: try client.sendTouchScroll(phase: "begin")
            case let .move(dy): try client.sendTouchScroll(phase: "move", dy: dy)
            case .end: try client.sendTouchScroll(phase: "end")
            }
        case let .text(text):
            waitForKeyboard()
            try client.sendTextInput(text)
        case let .keyCommand(command):
            waitForKeyboard()
            try sendKeyCommand(command)
        case let .androidAction(action):
            try client.sendAndroidAction(action)
        }
    }

    /// Typing waits (boundedly) for the FoldBridge keyboard selected at entry.
    private func waitForKeyboard() {
        imeActivation?.wait(timeout: 4)
    }

    private func sendKeyCommand(_ command: String) throws {
        switch command {
        case "paste":
            guard let text = MacClipboard.readText() else {
                DiagnosticLog.write("clipboard", "direction=mac_to_android;finish=mac_clipboard_empty;fallback=android_paste")
                try client.sendKeyCommand(command)
                return
            }
            let result = try client.sendClipboardPaste(text)
            DiagnosticLog.write("clipboard", "request=\(result.requestId.prefix(8)) direction=mac_to_android;android=\(result.diagnostic);inputLength=\(text.utf16.count);accepted=\(result.accepted)")
            if !result.accepted {
                notice(SessionNotice(summary: "Paste was not accepted", detail: "The focused phone field rejected the Mac clipboard text; nothing was inserted."))
            }
        case "copy", "cut":
            let result = try client.requestClipboardText(cut: command == "cut")
            DiagnosticLog.write("clipboard", "request=\(result.requestId.prefix(8)) android=\(result.diagnostic);responseLength=\(result.text?.utf16.count ?? 0)")
            guard let text = result.text else {
                notice(SessionNotice(summary: "Phone copy did not sync", detail: "Android did not expose fresh selected text. The Mac clipboard was left unchanged."))
                return
            }
            let written = MacClipboard.writeText(text)
            DiagnosticLog.write("clipboard", "request=\(result.requestId.prefix(8)) direction=android_to_mac;writeSuccess=\(written)")
            if !written {
                notice(SessionNotice(summary: "Phone copy did not sync", detail: "macOS rejected the new clipboard value. The old Mac clipboard remains."))
            }
        default:
            try client.sendKeyCommand(command)
        }
    }

    private func confirmEntryAndApplyBufferedMovement(_ generation: Int) -> (confirmed: Bool, stillInControl: Bool) {
        sync.withLock {
            guard controlHealth.confirmEntry(generation) else { return (false, false) }
            let buffered = pendingEntryMovement.take(generation)
            clipboardGeneration = generation
            androidClipboardSequence = 0
            clipboardInactivePolls = 0
            // Replay in order: each movement segment, then the click or key made after it.
            for item in pendingEntryInput.take() {
                switch item {
                case let .event(event):
                    enqueue(event)
                case let .move(dx, dy):
                    let decision = stateMachine.process(dx: dx, dy: dy, cursor: .zero)
                    if decision.exitedAndroid {
                        completeExit(decision, reason: "buffered_entry_exit", buffered: buffered)
                        return (true, false)
                    }
                    if decision.sendMovement { enqueue(.move(dx: decision.dx, dy: decision.dy)) }
                }
            }
            return (true, controlHealth.canProcessInput)
        }
    }

    // MARK: Android → Mac clipboard and Accessibility health

    /// Port of SynchronizeAndroidClipboardAsync: fresh phone copies land on the Mac while the
    /// phone owns control, and an inactive Accessibility service freezes input safely.
    private func synchronizeAndroidClipboard() throws {
        let (generation, afterSequence) = sync.withLock { (clipboardGeneration, androidClipboardSequence) }
        guard generation == controlHealth.generation else { return }
        let result = try client.pollClipboard(afterSequence: afterSequence)
        if !result.active {
            controlHealth.reportInputUnavailable(generation)
            let polls = sync.withLock { () -> Int in clipboardInactivePolls += 1; return clipboardInactivePolls }
            if polls == 1 { DiagnosticLog.write("pointer", "health=unavailable;action=freeze_input;android=\(result.diagnostic)") }
            if polls == Self.clipboardInactiveWarningPolls && controlHealth.isEntryConfirmed && controlHealth.generation == generation {
                notice(SessionNotice(summary: "Android Accessibility is unavailable", detail: "FoldBridge released the Mac cursor safely and will reconnect automatically."))
                throw FoldBridgeError("Android Accessibility stayed unavailable; Android: \(result.diagnostic)")
            }
            return
        }
        controlHealth.reportInputAvailable(generation)
        let recovered = sync.withLock { () -> Int in
            let polls = clipboardInactivePolls
            clipboardInactivePolls = 0
            if polls > 0 { _ = unavailableMovement.take(generation) }
            return polls
        }
        if recovered > 0 { DiagnosticLog.write("pointer", "health=ready;action=resume_input;inactivePolls=\(recovered)") }
        guard controlHealth.isEntryConfirmed, controlHealth.generation == generation, result.sequence > afterSequence else { return }
        sync.withLock { if clipboardGeneration == generation { androidClipboardSequence = result.sequence } }

        let requestId = result.requestId.prefix(8)
        guard let text = result.text else {
            DiagnosticLog.write("clipboard", "request=\(requestId) direction=android_to_mac;sequence=\(result.sequence);android=\(result.diagnostic);finish=no_android_text")
            notice(SessionNotice(summary: "Phone copy did not sync", detail: "Android reported a new copy but did not expose text. The Mac clipboard was left unchanged."))
            return
        }
        if MacClipboard.readText() == text {
            DiagnosticLog.write("clipboard", "request=\(requestId) direction=android_to_mac;sequence=\(result.sequence);finish=already_current")
            return
        }
        let written = MacClipboard.writeText(text)
        DiagnosticLog.write("clipboard", "request=\(requestId) direction=android_to_mac;sequence=\(result.sequence);android=\(result.diagnostic);writeSuccess=\(written);resultLength=\(text.utf16.count)")
        if !written {
            notice(SessionNotice(summary: "Phone copy did not sync", detail: "macOS rejected the new clipboard value. The old Mac clipboard remains."))
        }
    }

    // MARK: Lifecycle

    private func fail(_ error: Error) {
        releaseInputCapture(reason: "failure")
        failureCondition.withLock {
            if failure == nil && !stopping { failure = error }
            failureCondition.broadcast()
        }
    }

    private func currentFailure() -> Error? { failureCondition.withLock { failure } }
    private func isStopping() -> Bool { failureCondition.withLock { stopping } }

    private func shutdown() {
        client.displayGeometry.onChange(nil)
        sync.withLock { warming = false }
        releaseInputCapture(reason: "session_end")
        tapHost?.stop()
        tapHost = nil
        trackpad?.stop()
        trackpad = nil
        gestureTapHost?.stop()
        gestureTapHost = nil
        // Let a final control_exit reach the phone, but never wait long on it.
        closeQueue()
        if senderFinished.wait(timeout: .now() + 1) == .timedOut {
            client.abortTransport()
            _ = senderFinished.wait(timeout: .now() + 1)
        }
        // Restore the user's Android keyboard after the worker can no longer change it.
        imeHandoff?.close()
        do { try imeLease?.restore() } catch {
            DiagnosticLog.write("ime", "finish=final_restore_failed;message=\(error.localizedDescription)")
        }
    }
}
