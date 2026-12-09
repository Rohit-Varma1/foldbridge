import AppKit
import ApplicationServices
import CoreGraphics

enum AccessibilityPermission {
    static var isGranted: Bool { AXIsProcessTrusted() }

    /// Shows macOS's own prompt that links to Privacy & Security > Accessibility.
    @discardableResult
    static func request() -> Bool {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        return AXIsProcessTrustedWithOptions([key: true] as CFDictionary)
    }
}

/// Hides and freezes the Mac cursor while the phone owns control, and always restores it.
///
/// A background (menu-bar) app can only hide the cursor after opting in through the private
/// `SetsCursorInBackground` connection property, the same technique Barrier and Deskflow use.
/// If that private call is unavailable, the cursor still freezes at the edge but stays visible.
final class MacCursorGate {
    private let lock = NSLock()
    private var hidden = false
    private var captured = false
    private(set) var parkedPoint = CGPoint.zero

    func capture(at point: ScreenPoint) {
        lock.withLock {
            parkedPoint = CGPoint(x: point.x, y: point.y)
            CGWarpMouseCursorPosition(parkedPoint)
            if !hidden {
                PrivateCursorVisibility.allowBackgroundCursorChanges()
                if CGDisplayHideCursor(CGMainDisplayID()) == .success { hidden = true }
            }
            // Re-associating immediately after a warp also clears the short local-event
            // suppression interval; then freeze the cursor so only raw deltas arrive.
            CGAssociateMouseAndMouseCursorPosition(1)
            CGAssociateMouseAndMouseCursorPosition(0)
            captured = true
        }
    }

    /// Re-parks the cursor if another process re-coupled it while the phone has control.
    func reassertIfDrifted(_ location: CGPoint) -> Bool {
        lock.withLock {
            guard captured, abs(location.x - parkedPoint.x) >= 1 || abs(location.y - parkedPoint.y) >= 1 else { return false }
            CGWarpMouseCursorPosition(parkedPoint)
            CGAssociateMouseAndMouseCursorPosition(1)
            CGAssociateMouseAndMouseCursorPosition(0)
            return true
        }
    }

    func release(to point: ScreenPoint?) {
        lock.withLock {
            CGAssociateMouseAndMouseCursorPosition(1)
            if let point {
                CGWarpMouseCursorPosition(CGPoint(x: point.x, y: point.y))
                CGAssociateMouseAndMouseCursorPosition(1)
            }
            if hidden {
                PrivateCursorVisibility.allowBackgroundCursorChanges()
                CGDisplayShowCursor(CGMainDisplayID())
                hidden = false
            }
            captured = false
        }
    }

    var isCaptured: Bool { lock.withLock { captured } }
}

private enum PrivateCursorVisibility {
    private typealias ConnectionFunction = @convention(c) () -> Int32
    private typealias SetPropertyFunction = @convention(c) (Int32, Int32, CFString, CFTypeRef) -> Int32

    private static let functions: (ConnectionFunction, SetPropertyFunction)? = {
        guard let handle = dlopen(nil, RTLD_NOW) else { return nil }
        let connection = dlsym(handle, "_CGSDefaultConnection") ?? dlsym(handle, "CGSMainConnectionID")
        let setProperty = dlsym(handle, "CGSSetConnectionProperty")
        guard let connection, let setProperty else {
            DiagnosticLog.write("cursor", "finish=background_hide_unavailable")
            return nil
        }
        return (unsafeBitCast(connection, to: ConnectionFunction.self), unsafeBitCast(setProperty, to: SetPropertyFunction.self))
    }()

    static func allowBackgroundCursorChanges() {
        guard let (connection, setProperty) = functions else { return }
        let id = connection()
        _ = setProperty(id, id, "SetsCursorInBackground" as CFString, kCFBooleanTrue)
    }
}

/// Session-level event tap on a dedicated run-loop thread. The handler returns `true` to
/// consume an event. Creation fails fast when Accessibility access is missing.
final class EventTapHost {
    typealias Handler = (CGEventType, CGEvent) -> Bool

    private let handler: Handler
    private let onDisabled: (String) -> Void
    private let location: CGEventTapLocation
    private let mask: CGEventMask
    private let name: String
    private var tap: CFMachPort?
    private var runLoop: CFRunLoop?
    private var thread: Thread?
    private let finished = DispatchSemaphore(value: 0)

    init(handler: @escaping Handler, onDisabled: @escaping (String) -> Void,
         location: CGEventTapLocation = .cgSessionEventTap, mask: CGEventMask = EventTapHost.eventMask,
         name: String = "FoldBridge input tap") {
        self.handler = handler
        self.onDisabled = onDisabled
        self.location = location
        self.mask = mask
        self.name = name
    }

    /// Trackpad gesture events (NSEventTypeGesture, 29): the touch stream apps such as AltTab
    /// read three-finger swipes from.
    static let gestureEventType: UInt32 = 29
    static let gestureMask = CGEventMask(1) << CGEventMask(gestureEventType)

    static let eventMask: CGEventMask = [
        CGEventType.mouseMoved, .leftMouseDragged, .rightMouseDragged, .otherMouseDragged,
        .leftMouseDown, .leftMouseUp, .rightMouseDown, .rightMouseUp, .otherMouseDown, .otherMouseUp,
        .scrollWheel, .keyDown, .keyUp, .flagsChanged,
    ].reduce(CGEventMask(0)) { $0 | (CGEventMask(1) << $1.rawValue) }

    func start() throws {
        let ready = DispatchSemaphore(value: 0)
        var startError: Error?
        let thread = Thread { [self] in
            let callback: CGEventTapCallBack = { _, type, event, userInfo in
                let host = Unmanaged<EventTapHost>.fromOpaque(userInfo!).takeUnretainedValue()
                return host.handle(type, event)
            }
            guard let tap = CGEvent.tapCreate(
                tap: location,
                place: .headInsertEventTap,
                options: .defaultTap,
                eventsOfInterest: mask,
                callback: callback,
                userInfo: Unmanaged.passUnretained(self).toOpaque())
            else {
                startError = FoldBridgeError(
                    "macOS blocked FoldBridge's input capture. Allow FoldBridge in System Settings > " +
                    "Privacy & Security > Accessibility, then start again.")
                ready.signal()
                finished.signal()
                return
            }
            self.tap = tap
            self.runLoop = CFRunLoopGetCurrent()
            let source = CFMachPortCreateRunLoopSource(nil, tap, 0)
            CFRunLoopAddSource(CFRunLoopGetCurrent(), source, .commonModes)
            CGEvent.tapEnable(tap: tap, enable: true)
            ready.signal()
            CFRunLoopRun()
            CGEvent.tapEnable(tap: tap, enable: false)
            CFMachPortInvalidate(tap)
            finished.signal()
        }
        thread.name = name
        thread.qualityOfService = .userInteractive
        self.thread = thread
        thread.start()
        ready.wait()
        if let startError { throw startError }
    }

    func stop() {
        if let runLoop {
            CFRunLoopStop(runLoop)
            _ = finished.wait(timeout: .now() + 2)
        }
        runLoop = nil
    }

    private func handle(_ type: CGEventType, _ event: CGEvent) -> Unmanaged<CGEvent>? {
        switch type {
        case .tapDisabledByTimeout, .tapDisabledByUserInput:
            // Fail open first, then resume listening so the next edge crossing still works.
            onDisabled(type == .tapDisabledByTimeout ? "timeout" : "user_input")
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return Unmanaged.passUnretained(event)
        default:
            return handler(type, event) ? nil : Unmanaged.passUnretained(event)
        }
    }
}
