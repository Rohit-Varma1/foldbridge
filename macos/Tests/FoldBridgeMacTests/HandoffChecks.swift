import Foundation

// Ported from windows/FoldBridge.Windows.Tests/Program.cs so both desktops share behavior.
enum HandoffChecks {
    static let all: [(String, () throws -> Void)] = [
        ("staysOnMacAwayFromEdge", staysOnMacAwayFromEdge),
        ("entersAndroidFromRight", entersAndroidFromRight),
        ("returnsAfterContinuingLeft", returnsAfterContinuingLeft),
        ("returnsOnFastEdgeCrossing", returnsOnFastEdgeCrossing),
        ("supportsNegativeScreenCoordinates", supportsNegativeScreenCoordinates),
        ("bridgesBetweenTwoDisplays", bridgesBetweenTwoDisplays),
        ("buffersPendingEntryMovement", buffersPendingEntryMovement),
        ("cancelsPendingEntryOnReverse", cancelsPendingEntryOnReverse),
        ("escapesUnavailableAndroidInput", escapesUnavailableAndroidInput),
        ("keepsSingleSidedPhoneAsDeadEnd", keepsSingleSidedPhoneAsDeadEnd),
        ("detectsBridgeNeighbor", detectsBridgeNeighbor),
        ("keepsRightExternalMonitorFreeWithPhoneLeft", keepsRightExternalMonitorFreeWithPhoneLeft),
        ("supportsLeftPlacement", supportsLeftPlacement),
        ("supportsTopPlacement", supportsTopPlacement),
        ("supportsBottomPlacement", supportsBottomPlacement),
        ("parsesHandoffEdges", parsesHandoffEdges),
        ("labelsEdgeDestinations", labelsEdgeDestinations),
        ("blocksInputUntilReadiness", blocksInputUntilReadiness),
        ("recoversTransientInputHealth", recoversTransientInputHealth),
        ("ignoresStaleReadiness", ignoresStaleReadiness),
        ("scalesPointPixelsWithRemainder", scalesPointPixelsWithRemainder),
        ("resolvesSavedAndMissingDisplays", resolvesSavedAndMissingDisplays),
        ("boundsReconnectDelay", boundsReconnectDelay),
        ("classifiesReconnectFailures", classifiesReconnectFailures),
    ]

    static let laptop = DesktopDisplay(id: "laptop", name: "Built-in", bounds: ScreenRect(left: 0, top: 0, right: 1920, bottom: 1080), isPrimary: true, isBuiltin: true)
    static let external = DesktopDisplay(id: "external", name: "Studio Display", bounds: ScreenRect(left: 1920, top: 0, right: 3840, bottom: 1080), isPrimary: false)

    static func single(_ display: DesktopDisplay, _ edge: HandoffEdge, width: Int = 100, height: Int = 200) -> DisplayBridgeStateMachine {
        DisplayBridgeStateMachine(androidWidth: width, androidHeight: height, routes: HandoffConfiguration(display: display, desktopEdge: edge).routes)
    }

    static func staysOnMacAwayFromEdge() throws {
        let machine = single(laptop, .right, width: 1848, height: 2448)
        let decision = machine.process(dx: 12, dy: 0, cursor: ScreenPoint(x: 1910, y: 500))
        try equal(ControlMode.desktop, machine.mode)
        try equal(DisplayBridgeDecision.none, decision)
    }

    static func entersAndroidFromRight() throws {
        let machine = single(laptop, .right, width: 1848, height: 2448)
        let decision = machine.process(dx: 7, dy: 3, cursor: ScreenPoint(x: 1919, y: 540))
        try equal(ControlMode.android, machine.mode)
        try check(decision.enteredAndroid)
        try check(decision.sendMovement)
        try equal(7, decision.dx)
        try equal(3, decision.dy)
        try near(540.0 / 1079.0, decision.normalizedPosition)
        try equal(HandoffEdge.left, decision.enteredRoute?.androidEdge)
    }

    static func returnsAfterContinuingLeft() throws {
        let machine = single(laptop, .right)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1919, y: 500))
        let reachesEdge = machine.process(dx: -1, dy: 0, cursor: .zero)
        try equal(ControlMode.android, machine.mode)
        try check(reachesEdge.sendMovement)
        try check(!reachesEdge.exitedAndroid)
        let crossesEdge = machine.process(dx: -1, dy: 0, cursor: .zero)
        try equal(ControlMode.desktop, machine.mode)
        try check(crossesEdge.exitedAndroid)
        try check(!crossesEdge.sendMovement)
    }

    static func returnsOnFastEdgeCrossing() throws {
        let machine = single(laptop, .right)
        _ = machine.process(dx: 4, dy: 0, cursor: ScreenPoint(x: 1919, y: 500))
        let decision = machine.process(dx: -20, dy: 0, cursor: .zero)
        try equal(ControlMode.desktop, machine.mode)
        try check(decision.exitedAndroid)
    }

    static func supportsNegativeScreenCoordinates() throws {
        let display = DesktopDisplay(id: "d", name: "d", bounds: ScreenRect(left: -1920, top: -1080, right: 1280, bottom: 1080), isPrimary: true)
        let machine = single(display, .right, width: 100, height: 100)
        let decision = machine.process(dx: 2, dy: 0, cursor: ScreenPoint(x: 1279, y: 0))
        try check(decision.enteredAndroid)
        try near(1080.0 / 2159.0, decision.normalizedPosition)
    }

    static func bridgesBetweenTwoDisplays() throws {
        let configuration = HandoffConfiguration(display: laptop, desktopEdge: .right, bridgeDisplay: external)
        let machine = DisplayBridgeStateMachine(androidWidth: 100, androidHeight: 200, routes: configuration.routes)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1900, y: 540))
        let enteredFromLaptop = machine.process(dx: 30, dy: 0, cursor: ScreenPoint(x: 1930, y: 540))
        try equal(laptop, enteredFromLaptop.enteredRoute?.display)
        try equal(HandoffEdge.left, enteredFromLaptop.enteredRoute?.androidEdge)

        let exitedToExternal = machine.process(dx: 80, dy: 0, cursor: .zero)
        try equal(external, exitedToExternal.exitedRoute?.display)
        try equal(HandoffEdge.left, exitedToExternal.exitedRoute?.desktopEdge)

        let externalReturn = DisplayBridgeStateMachine.pointAtEdge(external.bounds, .left, exitedToExternal.normalizedPosition, inset: 3)
        machine.setDesktopCursorPosition(externalReturn)
        try check(!machine.process(dx: 10, dy: 0, cursor: ScreenPoint(x: 1933, y: 540)).enteredAndroid)

        let enteredFromExternal = machine.process(dx: -20, dy: 0, cursor: ScreenPoint(x: 1913, y: 540))
        try equal(external, enteredFromExternal.enteredRoute?.display)
        try equal(HandoffEdge.right, enteredFromExternal.enteredRoute?.androidEdge)

        let exitedToLaptop = machine.process(dx: -80, dy: 0, cursor: .zero)
        try equal(laptop, exitedToLaptop.exitedRoute?.display)
        try equal(HandoffEdge.right, exitedToLaptop.exitedRoute?.desktopEdge)
    }

    static func buffersPendingEntryMovement() throws {
        let buffer = PendingPointerMovementBuffer()
        buffer.begin(7)
        buffer.add(7, dx: 12, dy: -4)
        buffer.add(6, dx: 500, dy: 500)
        buffer.add(7, dx: 8, dy: 5)
        let expected = PointerMovementBatch(dx: 20, dy: 1, eventCount: 2)
        try equal(expected, buffer.snapshot(7))
        try equal(PointerMovementBatch(), buffer.snapshot(6))
        try equal(expected, buffer.take(7))
        try equal(PointerMovementBatch(), buffer.snapshot(7))
    }

    static func cancelsPendingEntryOnReverse() throws {
        let configuration = HandoffConfiguration(display: laptop, desktopEdge: .right, bridgeDisplay: external)
        let machine = DisplayBridgeStateMachine(androidWidth: 100, androidHeight: 200, routes: configuration.routes)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1900, y: 540))
        try check(machine.process(dx: 4, dy: 0, cursor: ScreenPoint(x: 1919, y: 540)).enteredAndroid)
        let reachesEdge = machine.tryCancelPendingEntry(dx: -4, dy: 0)
        try check(!reachesEdge.exitedAndroid)
        try equal(ControlMode.android, machine.mode)
        let crossesEntryEdge = machine.tryCancelPendingEntry(dx: -5, dy: 0)
        try equal(laptop, crossesEntryEdge.exitedRoute?.display)
        try equal(ControlMode.desktop, machine.mode)
    }

    static func escapesUnavailableAndroidInput() throws {
        let configuration = HandoffConfiguration(display: laptop, desktopEdge: .right, bridgeDisplay: external)
        let machine = DisplayBridgeStateMachine(androidWidth: 100, androidHeight: 200, routes: configuration.routes)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1900, y: 540))
        _ = machine.process(dx: 4, dy: 0, cursor: ScreenPoint(x: 1919, y: 540))
        let exitsFarEdge = machine.tryExitWhileInputUnavailable(dx: 96, dy: 0)
        try equal(external, exitsFarEdge.exitedRoute?.display)
        try equal(ControlMode.desktop, machine.mode)
    }

    static func keepsSingleSidedPhoneAsDeadEnd() throws {
        let machine = single(laptop, .right)
        _ = machine.process(dx: 1, dy: 0, cursor: ScreenPoint(x: 1900, y: 540))
        try check(machine.process(dx: 30, dy: 0, cursor: ScreenPoint(x: 1930, y: 540)).enteredAndroid)
        try check(!machine.process(dx: 200, dy: 0, cursor: .zero).exitedAndroid)
        try check(machine.process(dx: -200, dy: 0, cursor: .zero).exitedAndroid)
    }

    static func detectsBridgeNeighbor() throws {
        let wide = DesktopDisplay(id: "external", name: "e", bounds: ScreenRect(left: 1920, top: 0, right: 4480, bottom: 1440), isPrimary: false)
        let above = DesktopDisplay(id: "above", name: "a", bounds: ScreenRect(left: 0, top: -1200, right: 1920, bottom: 0), isPrimary: false)
        let displays = [laptop, wide, above]
        try equal(wide, HandoffConfiguration.findBridgeNeighbor(displays, selected: laptop, edge: .right))
        try equal(laptop, HandoffConfiguration.findBridgeNeighbor(displays, selected: wide, edge: .left))
        try equal(above, HandoffConfiguration.findBridgeNeighbor(displays, selected: laptop, edge: .top))
    }

    static func keepsRightExternalMonitorFreeWithPhoneLeft() throws {
        try equal(nil, HandoffConfiguration.findBridgeNeighbor([laptop, external], selected: laptop, edge: .left))
        let machine = single(laptop, .left, width: 1848, height: 2448)
        try check(!machine.process(dx: 50, dy: 0, cursor: ScreenPoint(x: 3000, y: 540)).enteredAndroid)
        try check(!machine.process(dx: 100, dy: 0, cursor: ScreenPoint(x: 3839, y: 540)).enteredAndroid)
        try equal(ControlMode.desktop, machine.mode)
    }

    static func supportsLeftPlacement() throws {
        let display = DesktopDisplay(id: "d", name: "d", bounds: ScreenRect(left: -1920, top: 0, right: 0, bottom: 1080), isPrimary: true)
        let machine = single(display, .left)
        let entered = machine.process(dx: -2, dy: 1, cursor: ScreenPoint(x: -1920, y: 270))
        try check(entered.enteredAndroid)
        try equal(HandoffEdge.right, entered.enteredRoute?.androidEdge)
        try near(270.0 / 1079.0, entered.normalizedPosition)
        try check(!machine.process(dx: 2, dy: 0, cursor: .zero).exitedAndroid)
        try check(machine.process(dx: 1, dy: 0, cursor: .zero).exitedAndroid)
    }

    static func supportsTopPlacement() throws {
        let display = DesktopDisplay(id: "d", name: "d", bounds: ScreenRect(left: 100, top: -1080, right: 2020, bottom: 0), isPrimary: true)
        let machine = single(display, .top)
        let entered = machine.process(dx: 2, dy: -3, cursor: ScreenPoint(x: 1060, y: -1080))
        try check(entered.enteredAndroid)
        try equal(HandoffEdge.bottom, entered.enteredRoute?.androidEdge)
        try near(960.0 / 1919.0, entered.normalizedPosition)
        try check(!machine.process(dx: 0, dy: 3, cursor: .zero).exitedAndroid)
        try check(machine.process(dx: 0, dy: 1, cursor: .zero).exitedAndroid)
    }

    static func supportsBottomPlacement() throws {
        let machine = single(laptop, .bottom)
        let entered = machine.process(dx: -1, dy: 3, cursor: ScreenPoint(x: 480, y: 1079))
        try check(entered.enteredAndroid)
        try equal(HandoffEdge.top, entered.enteredRoute?.androidEdge)
        try near(480.0 / 1919.0, entered.normalizedPosition)
        try check(!machine.process(dx: 0, dy: -3, cursor: .zero).exitedAndroid)
        try check(machine.process(dx: 0, dy: -1, cursor: .zero).exitedAndroid)
    }

    static func parsesHandoffEdges() throws {
        try equal(HandoffEdge.left, HandoffEdge.parse("left"))
        try equal(HandoffEdge.right, HandoffEdge.parse("R"))
        try equal(HandoffEdge.top, HandoffEdge.parse("up"))
        try equal(HandoffEdge.bottom, HandoffEdge.parse("bottom"))
        try equal(nil, HandoffEdge.parse("diagonal"))
    }

    static func labelsEdgeDestinations() throws {
        let configuration = HandoffConfiguration(display: laptop, desktopEdge: .right, bridgeDisplay: external)
        let destinations = EdgeDestinationLabels.fromRoutes(configuration.routes)
        try equal([EdgeDestinationLabel(edge: .left, label: "Laptop"), EdgeDestinationLabel(edge: .right, label: "Monitor")], destinations)
        let desktopMac = DesktopDisplay(id: "m", name: "m", bounds: laptop.bounds, isPrimary: true, isBuiltin: false)
        try equal("Mac", EdgeDestinationLabels.label(for: desktopMac))
    }

    static func blocksInputUntilReadiness() throws {
        let health = AndroidControlHealthState()
        let generation = health.beginEntry()
        try check(health.isCaptured)
        try check(!health.isEntryConfirmed)
        try check(!health.canProcessInput)
        try check(health.confirmEntry(generation))
        try check(health.isEntryConfirmed)
        try check(health.canProcessInput)
    }

    static func recoversTransientInputHealth() throws {
        let health = AndroidControlHealthState()
        let generation = health.beginEntry()
        try check(health.confirmEntry(generation))
        health.reportInputUnavailable(generation)
        try check(health.isCaptured && health.isEntryConfirmed && !health.canProcessInput)
        health.reportInputAvailable(generation)
        try check(health.canProcessInput)
    }

    static func ignoresStaleReadiness() throws {
        let health = AndroidControlHealthState()
        let stale = health.beginEntry()
        health.endControl()
        let current = health.beginEntry()
        try check(!health.confirmEntry(stale))
        try check(!health.canProcessInput)
        try check(health.confirmEntry(current))
        try check(health.canProcessInput)
    }

    static func scalesPointPixelsWithRemainder() throws {
        let scaler = PointerDeltaScaler()
        var totalX = 0, totalY = 0
        for _ in 0..<10 {
            let (dx, dy) = scaler.scale(dx: 0.25, dy: -0.25, multiplier: 2)
            totalX += dx; totalY += dy
        }
        try equal(5, totalX)
        try equal(-5, totalY)
        scaler.reset()
        let whole = scaler.scale(dx: 5, dy: 0, multiplier: 1.5)
        try equal(7, whole.dx)
        try equal(8, scaler.scale(dx: 5, dy: 0, multiplier: 1.5).dx)
    }

    static func resolvesSavedAndMissingDisplays() throws {
        var settings = PersistedSettings()
        settings.displayID = "laptop"
        settings.desktopEdge = "right"
        let saved = SettingsStore.resolveConfiguration(settings, displays: [laptop, external])
        try equal(laptop, saved?.display)
        try equal(external, saved?.bridgeDisplay)
        settings.displayID = "unplugged"
        settings.desktopEdge = nil
        let fallback = SettingsStore.resolveConfiguration(settings, displays: [laptop, external])
        try equal(external, fallback?.display)
        try equal(HandoffEdge.right, fallback?.desktopEdge)
        try equal(nil, SettingsStore.resolveConfiguration(settings, displays: []))
    }

    static func boundsReconnectDelay() throws {
        try equal(2, ReconnectPolicy.delay(attempt: 1))
        try equal(3, ReconnectPolicy.delay(attempt: 2))
        try equal(5, ReconnectPolicy.delay(attempt: 99))
    }

    static func classifiesReconnectFailures() throws {
        try check(ReconnectPolicy.isRetryable(FoldBridgeError("Android closed the FoldBridge connection")))
        try check(ReconnectPolicy.isRetryable(FoldBridgeError("ADB device 'fold' was not found")))
        try check(ReconnectPolicy.isRetryable(FoldBridgeError("FoldBridge is not listening on the phone. Open FoldBridge on the phone and start it.")))
        try check(!ReconnectPolicy.isRetryable(FoldBridgeError("Build mismatch: Mac protocol 0.10.25-dev cannot run with Android 0.10.16")))
        try check(!ReconnectPolicy.isRetryable(FoldBridgeError("Android negotiated unsupported protocol v1")))
        try check(!ReconnectPolicy.isRetryable(FoldBridgeError("Multiple authorized wireless Android devices were found")))
    }
}

enum EdgeLabelChecks {
    static let all: [(String, () throws -> Void)] = [
        ("labelsAllMacPhoneEdges", labelsAllMacPhoneEdges),
        ("labelsBridgeRoutesOnBothDisplays", labelsBridgeRoutesOnBothDisplays),
        ("positionsMacPhoneLabels", positionsMacPhoneLabels),
        ("boundsMacLabelBrightness", boundsMacLabelBrightness),
        ("showsPhoneHintsOnlyWhileConnected", showsPhoneHintsOnlyWhileConnected),
        ("startsPhoneOncePerStreak", startsPhoneOncePerStreak),
        ("leavesPhoneOffAfterUserStopsIt", leavesPhoneOffAfterUserStopsIt),
        ("buildsPhoneStartCommand", buildsPhoneStartCommand),
        ("keepsChosenPhone", keepsChosenPhone),
        ("recognizesThreeFingerSwipes", recognizesThreeFingerSwipes),
        ("recognizesSwipeUpAndHold", recognizesSwipeUpAndHold),
        ("ignoresSmallFourAndTwoFingerTouches", ignoresSmallFourAndTwoFingerTouches),
        ("dropsThreeFingerScrollAndMomentum", dropsThreeFingerScrollAndMomentum),
        ("keepsSwipeWhenAFingerSlipsOff", keepsSwipeWhenAFingerSlipsOff),
        ("explainsMissedTouches", explainsMissedTouches),
        ("opensRecentsWhileHolding", opensRecentsWhileHolding),
        ("recognizesThreeFingerTap", recognizesThreeFingerTap),
        ("ignoresRestingThumbAndPalm", ignoresRestingThumbAndPalm),
        ("scrollsAsOneFingerTouch", scrollsAsOneFingerTouch),
    ]

    static func keepsSwipeWhenAFingerSlipsOff() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        var time = 0.0
        var found: [TrackpadSwipe] = []
        func feed(_ count: Int, _ y: Double, _ x: Double = 0.5) {
            if let swipe = recognizer.frame(fingers: count, x: x, y: y, time: time)?.swipe { found.append(swipe) }
            time += 0.008
        }
        for count in 1...3 { feed(count, 0.30) }
        for step in 0...10 { feed(3, 0.30 + Double(step) * 0.01) }      // 0.10 up with three
        for step in 0...6 { feed(2, 0.45 + Double(step) * 0.02, 0.52) }  // one slips off; centre jumps
        for step in 0...6 { feed(3, 0.40 + 0.12 + Double(step) * 0.02) } // lands again
        feed(1, 0.6); feed(0, 0.6)
        try equal([.up], found)
    }

    static func explainsMissedTouches() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        var results: [TrackpadTouchResult] = []
        var time = 0.0
        func touch(_ fingers: Int, dx: Double, dy: Double) {
            for count in 1...fingers { _ = recognizer.frame(fingers: count, x: 0.5, y: 0.4, time: time); time += 0.008 }
            for step in 0...30 {
                let p = Double(step) / 30
                _ = recognizer.frame(fingers: fingers, x: 0.5 + dx * p, y: 0.4 + dy * p, time: time); time += 0.008
            }
            if let result = recognizer.frame(fingers: 0, x: 0, y: 0, time: time) { results.append(result) }
            time += 0.5
        }
        touch(3, dx: 0.02, dy: 0.08)
        touch(4, dx: 0, dy: 0.4)
        touch(3, dx: 0.2, dy: 0.2)
        touch(2, dx: 0, dy: 0.4) // two fingers never report: that is scrolling
        try equal(["too_short", "four_or_more_fingers", "diagonal"], results.map(\.reason))
        try check(results[0].logLine.hasPrefix("trackpad_touch;result=none;reason=too_short;maxFingers=3;"))
    }

    /// Replays a touch like the ones recorded on Rohit's trackpad: fingers land one by one,
    /// the full set travels, then the fingers lift one by one.
    static func replay(_ recognizer: ThreeFingerSwipeRecognizer, fingers: Int = 3, dx: Double, dy: Double,
                       moveSeconds: Double = 0.3, holdSeconds: Double = 0) -> [TrackpadSwipe] {
        var found: [TrackpadSwipe] = []
        var time = 100.0
        let start = (x: 0.5, y: 0.4)
        func feed(_ count: Int, _ x: Double, _ y: Double) {
            if let swipe = recognizer.frame(fingers: count, x: x, y: y, time: time)?.swipe { found.append(swipe) }
            time += 0.008
        }
        for count in 1...fingers { feed(count, start.x + 0.01, start.y) }
        let steps = max(1, Int(moveSeconds / 0.008))
        for step in 0...steps {
            let progress = Double(step) / Double(steps)
            feed(fingers, start.x + dx * progress, start.y + dy * progress)
        }
        for _ in 0..<Int(holdSeconds / 0.008) { feed(fingers, start.x + dx, start.y + dy) }
        for count in stride(from: fingers - 1, through: 0, by: -1) { feed(count, start.x + dx, start.y + dy) }
        return found
    }

    static func recognizesThreeFingerSwipes() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        try equal([.up], replay(recognizer, dx: 0.0, dy: 0.475))
        try equal([.down], replay(recognizer, dx: -0.008, dy: -0.453))
        try equal([.left], replay(recognizer, dx: -0.236, dy: 0.040))
        try equal([.right], replay(recognizer, dx: 0.224, dy: -0.047))
        try check(!recognizer.threeFingerTouch, "every finger lifted")
        try equal("home", TrackpadSwipe.up.androidAction)
        try equal("recents", TrackpadSwipe.upHold.androidAction)
        try equal("back", TrackpadSwipe.left.androidAction)
        try equal("previous_app", TrackpadSwipe.right.androidAction)
        try equal("notifications", TrackpadSwipe.down.androidAction)
    }

    static func recognizesSwipeUpAndHold() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        // Recorded: 0.275 up, 1.4 s in total.
        try equal([.upHold], replay(recognizer, dx: 0.019, dy: 0.275, moveSeconds: 0.35, holdSeconds: 1.0))
        // A slow swipe that keeps moving until the lift is still Home.
        try equal([.up], replay(recognizer, dx: 0.0, dy: 0.4, moveSeconds: 0.9))
        // Rohit's missed Recents attempts held still 328-344 ms: now Recents.
        try equal([.upHold], replay(recognizer, dx: 0.03, dy: 0.22, moveSeconds: 0.2, holdSeconds: 0.33))
        // A quick swipe that rests about 40 ms before lifting stays Home.
        try equal([.up], replay(recognizer, dx: 0.004, dy: 0.32, moveSeconds: 0.17, holdSeconds: 0.04))
        // Holding still without moving up first is not Recents.
        try equal([], replay(recognizer, dx: 0.0, dy: 0.02, moveSeconds: 0.1, holdSeconds: 0.6))
    }

    static func scrollsAsOneFingerTouch() throws {
        var t = TouchScrollTranslator()
        let speed = HandoffConfiguration.defaultScrollSpeedPercent
        // A slow downward scroll: one touch that follows every step, then lifts.
        var all: [TouchScrollTranslator.Message] = []
        all += t.process(phase: 1, momentum: 0, pointX: 0, pointY: 1, speedPercent: speed, horizontalSwipeFired: false)
        try check(!t.isTouching, "waits for clear vertical movement")
        all += t.process(phase: 2, momentum: 0, pointX: 0, pointY: 2, speedPercent: speed, horizontalSwipeFired: false)
        try check(t.isTouching)
        all += t.process(phase: 2, momentum: 0, pointX: 0.2, pointY: 4, speedPercent: speed, horizontalSwipeFired: false)
        all += t.process(phase: 4, momentum: 0, pointX: 0, pointY: 0, speedPercent: speed, horizontalSwipeFired: false)
        // macOS coasting after the lift is ignored.
        all += t.process(phase: 0, momentum: 1, pointX: 0, pointY: 30, speedPercent: speed, horizontalSwipeFired: false)
        all += t.process(phase: 0, momentum: 3, pointX: 0, pointY: 0, speedPercent: speed, horizontalSwipeFired: false)
        try equal([.begin, .move(4.5), .move(6.0), .end], all)

        // A sideways swipe never puts a touch down.
        var side = TouchScrollTranslator()
        var sideways: [TouchScrollTranslator.Message] = []
        sideways += side.process(phase: 1, momentum: 0, pointX: 6, pointY: 0.5, speedPercent: speed, horizontalSwipeFired: false)
        sideways += side.process(phase: 2, momentum: 0, pointX: 9, pointY: 1, speedPercent: speed, horizontalSwipeFired: true)
        sideways += side.process(phase: 2, momentum: 0, pointX: 2, pointY: 9, speedPercent: speed, horizontalSwipeFired: false)
        sideways += side.process(phase: 4, momentum: 0, pointX: 0, pointY: 0, speedPercent: speed, horizontalSwipeFired: false)
        try equal([], sideways)

        // The scroll speed setting scales the distance: Gentle 40% is two thirds of default.
        try near(1.0, TouchScrollTranslator.scale(speedPercent: 40))
        try near(1.5, TouchScrollTranslator.scale(speedPercent: 60))
        try near(2.5, TouchScrollTranslator.scale(speedPercent: 100))
    }

    /// Per-contact replay: `fingers` move by (dx, dy); `thumb` rests the whole time (landed a
    /// second earlier); `palm` lands with the fingers and does not move.
    static func contactReplay(_ recognizer: ThreeFingerSwipeRecognizer, time: inout Double, fingers: Int = 3,
                              dx: Double, dy: Double, moveSeconds: Double = 0.3, holdSeconds: Double = 0,
                              thumb: Bool = false, palm: Bool = false, liftThumb: Bool = true) -> [TrackpadTouchResult] {
        var results: [TrackpadTouchResult] = []
        func feed(_ contacts: [TrackpadContact]) {
            if let result = recognizer.frame(contacts: contacts, time: time) { results.append(result) }
            time += 0.008
        }
        let thumbContact = TrackpadContact(id: 90, x: 0.15, y: 0.1)
        let palmContact = TrackpadContact(id: 91, x: 0.85, y: 0.05)
        var extras: [TrackpadContact] = thumb ? [thumbContact] : []
        if thumb { for _ in 0..<125 { feed(extras) } } // resting for a second first
        if palm { extras.append(palmContact) }
        func hand(_ count: Int, _ p: Double) -> [TrackpadContact] {
            (0..<count).map { TrackpadContact(id: 10 + $0, x: 0.4 + Double($0) * 0.08 + dx * p, y: 0.4 + dy * p) } + extras
        }
        for count in 1...fingers { feed(hand(count, 0)) }
        let steps = max(1, Int(moveSeconds / 0.008))
        for step in 0...steps { feed(hand(fingers, Double(step) / Double(steps))) }
        for _ in 0..<Int(holdSeconds / 0.008) { feed(hand(fingers, 1)) }
        for count in stride(from: fingers - 1, through: 0, by: -1) { feed(hand(count, 1)) }
        if !liftThumb && thumb { feed([thumbContact]) } else { feed([]) }
        return results
    }

    static func ignoresRestingThumbAndPalm() throws {
        var time = 0.0
        let recognizer = ThreeFingerSwipeRecognizer()
        // Rohit's misses: a resting fourth contact with three fingers swiping up or tapping.
        try equal([.up], contactReplay(recognizer, time: &time, dx: 0, dy: 0.45, thumb: true).map(\.swipe))
        try equal([.tap], contactReplay(recognizer, time: &time, dx: 0.005, dy: 0, moveSeconds: 0.1, thumb: true).map(\.swipe))
        try equal([.upHold], contactReplay(recognizer, time: &time, dx: 0, dy: 0.3, holdSeconds: 0.4, thumb: true).map(\.swipe))
        // A palm landing with the fingers and not moving is not a fourth finger.
        try equal([.left], contactReplay(recognizer, time: &time, dx: -0.25, dy: 0.02, palm: true).map(\.swipe))
        // Four real fingers still belong to macOS.
        let four = contactReplay(recognizer, time: &time, fingers: 4, dx: 0, dy: 0.4)
        try equal([nil], four.map(\.swipe))
        try equal("four_or_more_fingers", four.first?.reason)
        try check(four.first?.logLine.contains(";detail=") == true, "missed touches explain each contact")
        // The thumb stays down between two swipes.
        var steady = 0.0
        let resting = ThreeFingerSwipeRecognizer()
        try equal([.up], contactReplay(resting, time: &steady, dx: 0, dy: 0.4, thumb: true, liftThumb: false).map(\.swipe))
        try equal([.down], contactReplay(resting, time: &steady, dx: 0, dy: -0.4, thumb: true).map(\.swipe))
        // Two fingers scrolling with a thumb resting is not a three-finger touch.
        let scroll = ThreeFingerSwipeRecognizer()
        var t = 0.0
        let thumb = TrackpadContact(id: 90, x: 0.15, y: 0.1)
        for _ in 0..<60 { _ = scroll.frame(contacts: [thumb], time: t); t += 0.008 }
        for step in 0...40 {
            let y = 0.4 + Double(step) * 0.01
            _ = scroll.frame(contacts: [thumb, TrackpadContact(id: 1, x: 0.5, y: y), TrackpadContact(id: 2, x: 0.6, y: y)], time: t)
            t += 0.008
            try check(!scroll.threeFingerTouch, "two-finger scroll with a resting thumb")
        }
    }

    static func recognizesThreeFingerTap() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        // A tap: three fingers down for about 0.12 s, barely moving.
        try equal([.tap], replay(recognizer, dx: 0.01, dy: 0.005, moveSeconds: 0.1))
        try equal("app_search", TrackpadSwipe.tap.androidAction)
        try check(!TrackpadSwipe.tap.needsTrackpadActionsFeature)
        // Resting three fingers for a while is not a tap.
        try equal([], replay(recognizer, dx: 0.01, dy: 0.0, moveSeconds: 0.1, holdSeconds: 0.5))
        // A short swipe that is neither tap nor swipe stays nothing.
        try equal([], replay(recognizer, dx: 0.0, dy: 0.08, moveSeconds: 0.15))
    }

    static func opensRecentsWhileHolding() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        var time = 0.0
        var events: [(TrackpadSwipe?, Int)] = []
        func feed(_ count: Int, _ y: Double) {
            if let result = recognizer.frame(fingers: count, x: 0.5, y: y, time: time) { events.append((result.swipe, count)) }
            time += 0.008
        }
        for count in 1...3 { feed(count, 0.3) }
        for step in 0...25 { feed(3, 0.3 + Double(step) * 0.01) }
        for _ in 0..<50 { feed(3, 0.55) } // hold 0.4 s
        feed(2, 0.55); feed(1, 0.55); feed(0, 0.55)
        try equal(1, events.count)
        try equal(TrackpadSwipe.upHold, events[0].0)
        try equal(3, events[0].1) // fired while all three fingers were still down
    }

    static func ignoresSmallFourAndTwoFingerTouches() throws {
        let recognizer = ThreeFingerSwipeRecognizer()
        try equal([], replay(recognizer, dx: 0.03, dy: 0.05))
        try equal([], replay(recognizer, fingers: 4, dx: 0.0, dy: 0.45))
        try equal([], replay(recognizer, fingers: 2, dx: 0.0, dy: 0.45))
        try equal([], replay(recognizer, dx: 0.2, dy: 0.2)) // diagonal: no clear direction
    }

    static func dropsThreeFingerScrollAndMomentum() throws {
        var filter = ThreeFingerScrollFilter()
        // Three-finger swipe: began, changed, ended while touching, then momentum after lifting.
        try check(filter.shouldDrop(phase: 1, momentum: 0, threeFingerTouch: true))
        try check(filter.shouldDrop(phase: 2, momentum: 0, threeFingerTouch: true))
        try check(filter.shouldDrop(phase: 4, momentum: 0, threeFingerTouch: true))
        try check(filter.shouldDrop(phase: 0, momentum: 1, threeFingerTouch: false))
        try check(filter.shouldDrop(phase: 0, momentum: 2, threeFingerTouch: false))
        try check(filter.shouldDrop(phase: 0, momentum: 3, threeFingerTouch: false))
        // A normal two-finger scroll afterwards goes through.
        try check(!filter.shouldDrop(phase: 1, momentum: 0, threeFingerTouch: false))
        try check(!filter.shouldDrop(phase: 2, momentum: 0, threeFingerTouch: false))
        try check(!filter.shouldDrop(phase: 0, momentum: 1, threeFingerTouch: false))
        // A mouse wheel always goes through.
        try check(!filter.shouldDrop(phase: 0, momentum: 0, threeFingerTouch: false))
    }

    static func keepsChosenPhone() throws {
        try check(AdbDeviceDiscovery.isSameWirelessPhone("100.64.0.10:5555", "100.64.0.10:5555"))
        // Same phone, new Wireless debugging port.
        try check(AdbDeviceDiscovery.isSameWirelessPhone("192.168.1.20:41731", "192.168.1.20:37123"))
        // A different phone is never taken for the chosen one.
        try check(!AdbDeviceDiscovery.isSameWirelessPhone("100.64.0.12:5555", "100.64.0.10:5555"))
        try check(!AdbDeviceDiscovery.isSameWirelessPhone(
            "adb-R5CX10ABCDE-abc123._adb-tls-connect._tcp", "adb-1A2B3C-def456._adb-tls-connect._tcp"))
        try check(!AdbDeviceDiscovery.isSameWirelessPhone("emulator-5556", "R5CX10ABCDE"))
    }

    static func startsPhoneOncePerStreak() throws {
        var policy = PhoneAutoStartPolicy()
        try check(policy.phoneNotListening(), "first not-listening should start the phone")
        try check(!policy.phoneNotListening(), "a refused start must not repeat every retry")
        policy.phoneMissing()
        try check(policy.phoneNotListening(), "after the phone left ADB and came back, try again")
    }

    static func leavesPhoneOffAfterUserStopsIt() throws {
        var policy = PhoneAutoStartPolicy()
        try check(policy.phoneNotListening())
        policy.phoneConnected()
        // FoldBridge stops listening while connected: the user turned it off on the phone.
        try check(!policy.phoneNotListening())
        try check(policy.leftOffOnPhone)
        try check(!policy.phoneNotListening())
        // The user turns it back on themselves; later drops behave the same way.
        policy.phoneConnected()
        try check(!policy.phoneNotListening())
        // The phone leaving ADB (restart, out of range) clears the choice.
        policy.phoneMissing()
        try check(!policy.leftOffOnPhone)
        try check(policy.phoneNotListening())
    }

    static func buildsPhoneStartCommand() throws {
        try equal(
            ["-s", "100.64.0.10:5555", "shell", "am", "start-foreground-service",
             "-n", "com.rohitvarma.foldbridge.control/com.rohitvarma.foldbridge.transport.FoldBridgeService",
             "-a", "com.rohitvarma.foldbridge.action.START", "--es", "source", "desktop"],
            PhoneAutoStart.startArguments(serial: "100.64.0.10:5555"))
        try check(PhoneAutoStart.succeeded(exitCode: 0, output: "Starting service: Intent { act=com.rohitvarma.foldbridge.action.START }"))
        try check(!PhoneAutoStart.succeeded(exitCode: 0, output: "Error: Requires permission not exported from uid 10234"))
        try check(!PhoneAutoStart.succeeded(exitCode: 255, output: ""))
        try check(FoldBridgeError("FoldBridge is not listening on the phone. Open FoldBridge on the phone and start it.")
            .localizedDescription.hasPrefix(PhoneAutoStart.notListeningPrefix))
    }

    static func showsPhoneHintsOnlyWhileConnected() throws {
        try check(ConnectionState.active.showsPhoneEdgeHints)
        for state in [ConnectionState.stopped, .connecting, .reconnecting, .error] {
            try check(!state.showsPhoneEdgeHints, "\(state) should hide the phone hints")
        }
    }

    static func labelsAllMacPhoneEdges() throws {
        let display = HandoffChecks.laptop
        let labels = EdgeDestinationLabels.forDesktopRoutes([
            HandoffRoute(display: display, desktopEdge: .left, androidEdge: .right),
            HandoffRoute(display: display, desktopEdge: .right, androidEdge: .left),
            HandoffRoute(display: display, desktopEdge: .top, androidEdge: .bottom),
            HandoffRoute(display: display, desktopEdge: .bottom, androidEdge: .top),
            HandoffRoute(display: display, desktopEdge: .bottom, androidEdge: .top),
        ])
        try equal(["←  Phone", "Phone  →", "↑  Phone", "Phone  ↓"], labels.map(\.label))
    }

    static func labelsBridgeRoutesOnBothDisplays() throws {
        let configuration = HandoffConfiguration(display: HandoffChecks.laptop, desktopEdge: .right, bridgeDisplay: HandoffChecks.external)
        let labels = EdgeDestinationLabels.forDesktopRoutes(configuration.routes)
        try equal(DesktopEdgeDestinationLabel(display: HandoffChecks.laptop, edge: .right, label: "Phone  →"), labels[0])
        try equal(DesktopEdgeDestinationLabel(display: HandoffChecks.external, edge: .left, label: "←  Phone"), labels[1])
    }

    static func positionsMacPhoneLabels() throws {
        // Same expectations as the Windows PositionsWindowsPhoneLabels test.
        let display = ScreenRect(left: -1920, top: -120, right: 0, bottom: 960)
        try equal(ScreenPoint(x: -1908, y: 400), EdgeDestinationLabels.placement(display, .left, width: 100, height: 40))
        try equal(ScreenPoint(x: -112, y: 400), EdgeDestinationLabels.placement(display, .right, width: 100, height: 40))
        try equal(ScreenPoint(x: -1010, y: -108), EdgeDestinationLabels.placement(display, .top, width: 100, height: 40))
        try equal(ScreenPoint(x: -1010, y: 908), EdgeDestinationLabels.placement(display, .bottom, width: 100, height: 40))
    }

    static func boundsMacLabelBrightness() throws {
        try equal(20, HandoffConfiguration.normalizeMacLabelBrightnessPercent(0))
        try equal(67, HandoffConfiguration.normalizeMacLabelBrightnessPercent(67))
        try equal(100, HandoffConfiguration.normalizeMacLabelBrightnessPercent(120))
        try equal(44, PersistedSettings().effectiveMacLabelBrightnessPercent)
    }
}

enum LayoutChecks {
    static let all: [(String, () throws -> Void)] = [
        ("fitsDisplaysInsideCanvas", fitsDisplaysInsideCanvas),
        ("placesPhoneBesideEachEdge", placesPhoneBesideEachEdge),
        ("straddlesSeamBetweenTouchingDisplays", straddlesSeamBetweenTouchingDisplays),
        ("snapsDraggedPhoneToNearestEdge", snapsDraggedPhoneToNearestEdge),
        ("validatesWirelessEndpoints", validatesWirelessEndpoints),
    ]

    static let size = CGSize(width: 720, height: 360)

    static func fitsDisplaysInsideCanvas() throws {
        let canvas = LayoutCanvas(displays: [HandoffChecks.laptop, HandoffChecks.external], size: size)
        let laptop = canvas.rect(for: HandoffChecks.laptop), external = canvas.rect(for: HandoffChecks.external)
        try near(Double(laptop.maxX), Double(external.minX), 0.001)
        try near(Double(laptop.width / laptop.height), 1920.0 / 1080.0, 0.001)
        for placement in HandoffEdge.allCases.flatMap({ edge in ["laptop", "external"].map { LayoutCanvas.Placement(displayID: $0, edge: edge) } }) {
            let phone = try unwrap(canvas.phoneRect(placement))
            try check(phone.minX >= 0 && phone.minY >= 0 && phone.maxX <= size.width && phone.maxY <= size.height, "\(placement) is off-canvas: \(phone)")
        }
    }

    static func placesPhoneBesideEachEdge() throws {
        let canvas = LayoutCanvas(displays: [HandoffChecks.laptop], size: size, phoneAspect: 2410.0 / 1080.0)
        let host = canvas.rect(for: HandoffChecks.laptop)
        let right = try unwrap(canvas.phoneRect(.init(displayID: "laptop", edge: .right)))
        try near(Double(right.minX), Double(host.maxX + LayoutCanvas.gap), 0.001)
        try near(Double(right.midY), Double(host.midY), 0.001)
        let top = try unwrap(canvas.phoneRect(.init(displayID: "laptop", edge: .top)))
        try near(Double(top.maxY), Double(host.minY - LayoutCanvas.gap), 0.001)
        // Above or below a display the phone lies sideways.
        try check(top.width > top.height && right.height > right.width)
        try near(Double(canvas.phoneSize.height / canvas.phoneSize.width), 2410.0 / 1080.0, 0.05)
    }

    static func straddlesSeamBetweenTouchingDisplays() throws {
        let canvas = LayoutCanvas(displays: [HandoffChecks.laptop, HandoffChecks.external], size: size)
        let seam = canvas.rect(for: HandoffChecks.laptop).maxX
        let bridge = try unwrap(canvas.phoneRect(.init(displayID: "laptop", edge: .right)))
        try near(Double(bridge.midX), Double(seam), 0.001)
    }

    static func snapsDraggedPhoneToNearestEdge() throws {
        let canvas = LayoutCanvas(displays: [HandoffChecks.laptop], size: size)
        let host = canvas.rect(for: HandoffChecks.laptop)
        try equal(HandoffEdge.left, canvas.nearestPlacement(to: CGPoint(x: host.minX - 30, y: host.midY + 20))?.edge)
        try equal(HandoffEdge.bottom, canvas.nearestPlacement(to: CGPoint(x: host.midX + 10, y: host.maxY + 40))?.edge)
        try equal(HandoffEdge.right, canvas.nearestPlacement(to: CGPoint(x: host.maxX + 5, y: host.minY + 10))?.edge)
    }

    static func validatesWirelessEndpoints() throws {
        func value(_ text: String?) -> String?? {
            if case .success(let normalized) = WirelessEndpoint.normalize(text) { return .some(normalized) }
            return .none
        }
        try equal(.some(nil), value(nil))
        try equal(.some(nil), value("  "))
        try equal(.some("192.168.1.20:37123"), value(" 192.168.1.20:37123 "))
        try equal(.some("[fe80::1]:37123"), value("[fe80::1]:37123"))
        try equal(nil, value("192.168.1.20"))
        try equal(nil, value("192.168.1.20:0"))
        try equal(nil, value("192.168.1.20:70000"))
        try equal(nil, value("192.168.1.20:37123/path"))
    }

    static func unwrap<T>(_ value: T?, line: Int = #line) throws -> T {
        guard let value else { throw CheckFailure(description: "line \(line): unexpected nil") }
        return value
    }
}
