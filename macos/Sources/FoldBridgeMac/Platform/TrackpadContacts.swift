import Foundation

/// Raw finger contacts from the Mac's trackpads through Apple's private MultitouchSupport
/// framework, the same source BetterTouchTool and MiddleClick use. It only reads; macOS keeps
/// handling every gesture as usual. Feeds a ThreeFingerSwipeRecognizer and reports swipes.
final class TrackpadContacts {
    private typealias CreateList = @convention(c) () -> Unmanaged<CFArray>
    private typealias Register = @convention(c) (UnsafeMutableRawPointer, ContactCallback) -> Void
    private typealias Unregister = @convention(c) (UnsafeMutableRawPointer, ContactCallback) -> Void
    private typealias StartDevice = @convention(c) (UnsafeMutableRawPointer, Int32) -> Void
    private typealias StopDevice = @convention(c) (UnsafeMutableRawPointer) -> Void
    private typealias ContactCallback = @convention(c) (UnsafeMutableRawPointer?, UnsafeMutableRawPointer?, Int32, Double, Int32) -> Int32

    /// Size of one contact record and where its normalized x/y live (stable since macOS 10.x;
    /// checked on macOS 26 with a recorded swipe session on 2026-11-01).
    private static let contactStride = 96
    private static let identifierOffset = 16
    private static let normalizedXOffset = 32
    private static let normalizedYOffset = 36

    /// The C callback has no context pointer, so the one running instance is kept here.
    private static let lock = NSLock()
    nonisolated(unsafe) private static var active: TrackpadContacts?

    private let recognizer = ThreeFingerSwipeRecognizer()
    private let onTouch: (TrackpadTouchResult) -> Void
    private let stateLock = NSLock()
    private var devices: [AnyObject] = []
    private var unregister: Unregister?
    private var stopDevice: StopDevice?

    private static let callback: ContactCallback = { _, contacts, count, timestamp, _ in
        TrackpadContacts.lock.lock()
        let target = TrackpadContacts.active
        TrackpadContacts.lock.unlock()
        target?.receive(contacts, Int(count), timestamp)
        return 0
    }

    init(onTouch: @escaping (TrackpadTouchResult) -> Void) {
        self.onTouch = onTouch
    }

    /// True while three fingers are on the trackpad (until every finger lifts).
    var threeFingerTouch: Bool { stateLock.withLock { recognizer.threeFingerTouch } }

    /// True during a three-finger touch and for a moment after it, when macOS may still turn a
    /// three-finger tap into a click.
    var threeFingerTouchRecently: Bool {
        stateLock.withLock { recognizer.threeFingerTouch || Date() < recentUntil }
    }
    private var recentUntil = Date.distantPast

    /// Starts reading. Returns false (and FoldBridge simply has no trackpad gestures) when
    /// the framework or a trackpad is missing.
    @discardableResult
    func start() -> Bool {
        guard let handle = dlopen("/System/Library/PrivateFrameworks/MultitouchSupport.framework/MultitouchSupport", RTLD_NOW),
              let createSymbol = dlsym(handle, "MTDeviceCreateList"),
              let registerSymbol = dlsym(handle, "MTRegisterContactFrameCallback"),
              let startSymbol = dlsym(handle, "MTDeviceStart")
        else {
            DiagnosticLog.write("trackpad", "finish=unavailable;reason=framework")
            return false
        }
        let createList = unsafeBitCast(createSymbol, to: CreateList.self)
        let register = unsafeBitCast(registerSymbol, to: Register.self)
        let startDevice = unsafeBitCast(startSymbol, to: StartDevice.self)
        unregister = dlsym(handle, "MTUnregisterContactFrameCallback").map { unsafeBitCast($0, to: Unregister.self) }
        stopDevice = dlsym(handle, "MTDeviceStop").map { unsafeBitCast($0, to: StopDevice.self) }

        Self.lock.withLock { Self.active = self }
        devices = createList().takeRetainedValue() as [AnyObject]
        for device in devices {
            let pointer = Unmanaged.passUnretained(device).toOpaque()
            register(pointer, Self.callback)
            startDevice(pointer, 0)
        }
        DiagnosticLog.write("trackpad", "finish=reading;devices=\(devices.count)")
        return !devices.isEmpty
    }

    func stop() {
        for device in devices {
            let pointer = Unmanaged.passUnretained(device).toOpaque()
            unregister?(pointer, Self.callback)
            stopDevice?(pointer)
        }
        devices = []
        Self.lock.withLock { if Self.active === self { Self.active = nil } }
    }

    private func receive(_ contacts: UnsafeMutableRawPointer?, _ count: Int, _ timestamp: Double) {
        var frame: [TrackpadContact] = []
        if let contacts, count > 0 {
            frame.reserveCapacity(count)
            for index in 0..<count {
                let base = index * Self.contactStride
                frame.append(TrackpadContact(
                    id: Int(contacts.load(fromByteOffset: base + Self.identifierOffset, as: Int32.self)),
                    x: Double(contacts.load(fromByteOffset: base + Self.normalizedXOffset, as: Float.self)),
                    y: Double(contacts.load(fromByteOffset: base + Self.normalizedYOffset, as: Float.self))))
            }
        }
        let result = stateLock.withLock { () -> TrackpadTouchResult? in
            let wasThreeFingers = recognizer.threeFingerTouch
            let result = recognizer.frame(contacts: frame, time: timestamp)
            if wasThreeFingers || recognizer.threeFingerTouch { recentUntil = Date().addingTimeInterval(0.3) }
            return result
        }
        if let result { onTouch(result) }
    }
}
