import Foundation

/// Pointer and scroll speeds that can change while a session runs, like the Windows app.
final class LiveInputSettings {
    private let lock = NSLock()
    private var pointer: Int
    private var scroll: Int

    init(pointerSpeedPercent: Int, scrollSpeedPercent: Int) {
        pointer = HandoffConfiguration.normalizePointerSpeedPercent(pointerSpeedPercent)
        scroll = HandoffConfiguration.normalizeScrollSpeedPercent(scrollSpeedPercent)
    }

    var pointerSpeedPercent: Int { lock.withLock { pointer } }
    var scrollSpeedPercent: Int { lock.withLock { scroll } }

    func update(pointerSpeedPercent: Int, scrollSpeedPercent: Int) {
        lock.withLock {
            pointer = HandoffConfiguration.normalizePointerSpeedPercent(pointerSpeedPercent)
            scroll = HandoffConfiguration.normalizeScrollSpeedPercent(scrollSpeedPercent)
        }
    }

    static let pointerPresets: [(percent: Int, title: String)] = [(100, "Normal"), (150, "Fast"), (200, "Very fast")]
    static let scrollPresets: [(percent: Int, title: String)] = [
        (40, "Gentle — smallest feed movement"), (60, "Slow"), (80, "Balanced"), (100, "Fast"),
    ]
}

enum WheelScaling {
    /// Port of WindowsEdgeHandoffSession.ScaleWheelDelta: never rounds a real scroll to zero.
    static func scale(_ delta: Int, speedPercent: Int) -> Int {
        guard delta != 0 else { return 0 }
        let percent = HandoffConfiguration.normalizeScrollSpeedPercent(speedPercent)
        let scaled = (Double(delta) * Double(percent) / 100).rounded(.toNearestOrAwayFromZero)
        if scaled == 0 { return delta > 0 ? 1 : -1 }
        return Int(min(max(scaled, Double(Int32.min)), Double(Int32.max)))
    }
}

/// Converts macOS scroll events into the Win32 wheel units the Android companion expects
/// (120 per traditional detent; positive scrolls the view up / content down).
///
/// Mouse wheels arrive as whole lines. Trackpads and Magic Mouse arrive as many small
/// point deltas; Android turns every message into a swipe of at least 72dp, so continuous
/// deltas are accumulated until they amount to half a detent before a message is sent.
final class ScrollTranslator {
    static let unitsPerLine = 120
    static let unitsPerPoint = 1.2
    static let continuousSendThreshold = 60

    private var verticalRemainder = 0.0
    private var horizontalRemainder = 0.0
    private var pendingVertical = 0

    struct Output: Equatable {
        /// Raw vertical intent, used for swipe-direction gating.
        var verticalIntent = 0
        /// Vertical units to send now (already accumulated for continuous devices).
        var verticalToSend = 0
        var horizontal = 0
    }

    func beginGesture() {
        verticalRemainder = 0
        horizontalRemainder = 0
        pendingVertical = 0
    }

    func translate(isContinuous: Bool, lineY: Int, lineX: Int, pointY: Double, pointX: Double) -> Output {
        guard isContinuous else {
            let vertical = lineY * Self.unitsPerLine
            // macOS positive X scrolls content right; Win32 positive horizontal is view-right.
            return Output(verticalIntent: vertical, verticalToSend: vertical, horizontal: -lineX * Self.unitsPerLine)
        }
        let vertical = Self.whole(pointY * Self.unitsPerPoint, &verticalRemainder)
        let horizontal = Self.whole(-pointX * Self.unitsPerPoint, &horizontalRemainder)
        var send = 0
        if vertical != 0 {
            if pendingVertical != 0 && (pendingVertical > 0) != (vertical > 0) { pendingVertical = 0 }
            pendingVertical += vertical
            if abs(pendingVertical) >= Self.continuousSendThreshold {
                send = pendingVertical
                pendingVertical = 0
            }
        }
        return Output(verticalIntent: vertical, verticalToSend: send, horizontal: horizontal)
    }

    private static func whole(_ value: Double, _ remainder: inout Double) -> Int {
        let total = value + remainder
        guard total.isFinite else { remainder = 0; return 0 }
        let result = total.rounded(.towardZero)
        remainder = total - result
        return Int(min(max(result, -1_000_000), 1_000_000))
    }
}

/// Port of HorizontalSwipeGate.cs: at most one horizontal swipe per continuous burst, and
/// never while a vertical scroll is clearly in progress.
final class HorizontalSwipeGate {
    private static let intentThreshold = 60
    private static let quietMilliseconds: Int64 = 240
    private let lock = NSLock()
    private var lastEvent: Int64?
    private var horizontal = 0
    private var vertical = 0
    private var swiped = false
    private var verticalGesture = false

    func horizontal(_ delta: Int, now: Int64) -> Int {
        lock.withLock {
            beginEvent(now)
            if swiped || verticalGesture { return 0 }
            horizontal = min(max(horizontal + delta, -1_000_000), 1_000_000)
            if abs(horizontal) < Self.intentThreshold || abs(horizontal) < 2 * vertical { return 0 }
            swiped = true
            // Positive horizontal wheel means viewport-right, i.e. content-left.
            return horizontal > 0 ? -1 : 1
        }
    }

    func vertical(_ delta: Int, now: Int64) -> Bool {
        lock.withLock {
            beginEvent(now)
            vertical = min(1_000_000, vertical + abs(delta))
            if vertical >= Self.intentThreshold && vertical >= abs(horizontal) { verticalGesture = true }
            return !swiped
        }
    }

    func reset() { lock.withLock { clear() } }

    private func beginEvent(_ now: Int64) {
        if let last = lastEvent, now < last || now - last >= Self.quietMilliseconds { clear() }
        lastEvent = now
    }

    private func clear() {
        lastEvent = nil; horizontal = 0; vertical = 0; swiped = false; verticalGesture = false
    }
}

enum NavigationButton: String {
    case middle, thumbBack = "thumb_back", thumbForward = "thumb_forward"
}

/// Port of MouseNavigationMapper.cs: rear thumb = Back and front thumb = Recents on the
/// button-down edge with a 75 ms duplicate debounce; middle-click = Home on release.
final class MouseNavigationMapper {
    private static let debounceMilliseconds: Int64 = 75
    private let lock = NSLock()
    private let clock: () -> Int64
    private var middleDown = false
    private var backDownObserved = false
    private var forwardDownObserved = false
    private var lastBackDown: Int64?
    private var lastBackUp: Int64?
    private var lastForwardDown: Int64?
    private var lastForwardUp: Int64?

    init(clock: @escaping () -> Int64 = MonotonicClock.milliseconds) { self.clock = clock }

    func process(isDown: Bool, button: NavigationButton) -> String? {
        lock.withLock {
            let now = clock()
            switch (isDown, button) {
            case (true, .thumbBack): return onDown(&backDownObserved, &lastBackDown, now, "back")
            case (false, .thumbBack): return onUp(&backDownObserved, &lastBackUp, now, "back")
            case (true, .thumbForward): return onDown(&forwardDownObserved, &lastForwardDown, now, "recents")
            case (false, .thumbForward): return onUp(&forwardDownObserved, &lastForwardUp, now, "recents")
            case (true, .middle): middleDown = true; return nil
            case (false, .middle):
                defer { middleDown = false }
                return middleDown ? "home" : nil
            }
        }
    }

    func reset() {
        lock.withLock {
            middleDown = false; backDownObserved = false; forwardDownObserved = false
            lastBackDown = nil; lastBackUp = nil; lastForwardDown = nil; lastForwardUp = nil
        }
    }

    private func onDown(_ observed: inout Bool, _ last: inout Int64?, _ now: Int64, _ action: String) -> String? {
        guard accept(&last, now) else { return nil }
        observed = true
        return action
    }

    private func onUp(_ observed: inout Bool, _ last: inout Int64?, _ now: Int64, _ action: String) -> String? {
        guard accept(&last, now) else { return nil }
        defer { observed = false }
        // An orphan release (its press was lost) still acts once as a recovery edge.
        return observed ? nil : action
    }

    private func accept(_ last: inout Int64?, _ now: Int64) -> Bool {
        if let previous = last, now - previous < Self.debounceMilliseconds { return false }
        last = now
        return true
    }
}

enum MonotonicClock {
    static func milliseconds() -> Int64 { Int64(DispatchTime.now().uptimeNanoseconds / 1_000_000) }
}

/// A Mac key press, reduced to what translation needs. `characters` is the layout-translated
/// text macOS attached to the event; it is never logged.
struct MacKeyInput {
    var keyCode: Int
    var command = false
    var control = false
    var option = false
    var shift = false
    var characters: String?
    var isRepeat = false
}

enum MacKeyAction: Equatable {
    case emergencyStop
    case androidAction(String)
    case command(String)
    case text(String)
    /// Consumed while the phone has control, with nothing sent.
    case none
}

/// Mac equivalent of KeyboardInputTranslator.cs. Command replaces Windows Control for
/// editing shortcuts; Control+Option replaces Control+Alt for navigation.
enum MacKeyTranslator {
    enum Key {
        static let a = 0, s = 1, h = 4, c = 8, v = 9, b = 11, q = 12, r = 15, x = 7
        static let returnKey = 36, tab = 48, delete = 51, escape = 53, keypadEnter = 76
        static let home = 115, pageUp = 116, forwardDelete = 117, end = 119, pageDown = 121
        static let left = 123, right = 124, down = 125, up = 126
    }

    static func translate(_ key: MacKeyInput) -> MacKeyAction {
        if key.control && key.option && !key.command && key.keyCode == Key.q {
            return key.isRepeat ? .none : .emergencyStop
        }
        if key.control && key.option && !key.command {
            let action: String?
            switch key.keyCode {
            case Key.a: action = "app_search"
            case Key.b: action = "back"
            case Key.h: action = "home"
            case Key.r: action = "recents"
            default: action = nil
            }
            if let action { return key.isRepeat ? .none : .androidAction(action) }
            return .none
        }
        if key.keyCode == Key.escape && !key.command && !key.control && !key.option {
            return key.isRepeat ? .none : .androidAction("back")
        }

        let shortcut = key.command || (key.control && !key.option)
        if shortcut {
            switch key.keyCode {
            case Key.a: return .command("select_all")
            case Key.c: return .command("copy")
            case Key.v: return .command("paste")
            case Key.x: return .command("cut")
            case Key.left where key.command: return .command("home")
            case Key.right where key.command: return .command("end")
            default: break
            }
        }

        switch key.keyCode {
        case Key.delete: return .command("backspace")
        case Key.forwardDelete: return .command("delete")
        case Key.tab: return .command("tab")
        case Key.returnKey, Key.keypadEnter: return .command(key.shift ? "newline" : "enter")
        case Key.left: return .command("arrow_left")
        case Key.right: return .command("arrow_right")
        case Key.up: return .command("arrow_up")
        case Key.down: return .command("arrow_down")
        case Key.home: return .command("home")
        case Key.end: return .command("end")
        case Key.pageUp: return .command("page_up")
        case Key.pageDown: return .command("page_down")
        default: break
        }

        if key.command || key.control { return .none }
        guard let text = key.characters, !text.isEmpty,
              !text.unicodeScalars.contains(where: { $0.value < 0x20 || $0.value == 0x7F || (0xF700...0xF8FF).contains($0.value) })
        else { return .none }
        return .text(text)
    }
}

enum ClipboardText {
    static let maximumCharacters = 65_536

    /// Port of WindowsClipboard.NormalizeText: stop at NUL, cap at 65,536 UTF-16 units
    /// without splitting a surrogate pair, and treat empty text as absent.
    static func normalize(_ text: String?) -> String? {
        guard var text, !text.isEmpty else { return nil }
        if let nul = text.firstIndex(of: "\0") { text = String(text[..<nul]) }
        let units = Array(text.utf16)
        if units.count > maximumCharacters {
            var end = maximumCharacters
            if UTF16.isLeadSurrogate(units[end - 1]) && UTF16.isTrailSurrogate(units[end]) { end -= 1 }
            text = String(decoding: units[0..<end], as: UTF16.self)
        }
        return text.isEmpty ? nil : text
    }
}

/// Turns one macOS trackpad scroll gesture into one finger-like touch on the phone (phones that
/// announce touch_scroll). The touch goes down once the gesture is clearly vertical, follows
/// every movement, and lifts when the fingers leave the trackpad. macOS's coasting (momentum)
/// is dropped: Android adds its own fling from the real speed at lift, as with a thumb.
struct TouchScrollTranslator {
    enum Message: Equatable {
        case begin
        case move(Double)
        case end
    }

    /// Phone dp per macOS scroll point at the default scroll speed (60%).
    static let dpPerPoint = 1.5
    /// Vertical travel (points) before the touch goes down, and it must lead the horizontal.
    static let startPoints = 2.0

    private var begun = false
    private var horizontalOnly = false
    private var pendingDp = 0.0
    private var sumX = 0.0
    private var sumY = 0.0

    /// True while the phone is holding a touch for this gesture.
    var isTouching: Bool { begun }

    static func scale(speedPercent: Int) -> Double {
        dpPerPoint * Double(HandoffConfiguration.normalizeScrollSpeedPercent(speedPercent)) / Double(HandoffConfiguration.defaultScrollSpeedPercent)
    }

    /// `phase`/`momentum` are the scroll event's phases; `pointY` > 0 moves content down (the
    /// finger down), already following the Mac's natural-scrolling setting.
    mutating func process(phase: Int64, momentum: Int64, pointX: Double, pointY: Double,
                          speedPercent: Int, horizontalSwipeFired: Bool) -> [Message] {
        if momentum != 0 { return [] }
        switch phase {
        case 1, 2:
            if phase == 1 { reset() }
            if horizontalSwipeFired { horizontalOnly = true }
            sumX += abs(pointX)
            sumY += abs(pointY)
            let dy = pointY * Self.scale(speedPercent: speedPercent)
            if begun { return dy == 0 ? [] : [.move(dy)] }
            pendingDp += dy
            guard !horizontalOnly, sumY >= Self.startPoints, sumY >= sumX else { return [] }
            begun = true
            let first = pendingDp
            pendingDp = 0
            return first == 0 ? [.begin] : [.begin, .move(first)]
        case 4, 128:
            let wasTouching = begun
            reset()
            return wasTouching ? [.end] : []
        default:
            return []
        }
    }

    mutating func reset() {
        begun = false
        horizontalOnly = false
        pendingDp = 0
        sumX = 0
        sumY = 0
    }
}
