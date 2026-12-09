import Foundation

/// Port of LinkWarmth.cs. A phone's Wi-Fi radio naps when traffic pauses, and the next message
/// waits for it to wake: over a relayed path, round trips measured 150-400 ms with traffic every
/// 250 ms or more, but about 50 ms with traffic every 100 ms or less. Keep-alives are sent only
/// while the phone has control, shortly after it returns control, and while the Mac cursor is
/// near a phone edge, so an idle desktop never keeps the phone awake.
final class LinkWarmth {
    static let keepAliveIntervalMilliseconds: Int64 = 60
    /// Quartz points; about 600 Retina pixels, matching the Windows distance.
    static let nearEdgeDistance = 300
    private static let nearEdgeHoldMilliseconds: Int64 = 1_500
    private static let afterExitHoldMilliseconds: Int64 = 3_000

    private let lock = NSLock()
    private var warmUntil: Int64 = 0

    func cursorMoved(_ routes: [HandoffRoute], _ cursor: ScreenPoint, now: Int64) {
        if Self.isNearEntryEdge(routes, cursor) { extend(now, Self.nearEdgeHoldMilliseconds) }
    }

    func controlReturned(now: Int64) { extend(now, Self.afterExitHoldMilliseconds) }

    func shouldKeepWarm(phoneHasControl: Bool, now: Int64) -> Bool {
        phoneHasControl || lock.withLock { now < warmUntil }
    }

    static func isNearEntryEdge(_ routes: [HandoffRoute], _ cursor: ScreenPoint) -> Bool {
        routes.contains { route in
            let bounds = route.display.bounds
            guard bounds.contains(cursor) else { return false }
            let distance: Int
            switch route.desktopEdge {
            case .left: distance = cursor.x - bounds.left
            case .right: distance = bounds.right - 1 - cursor.x
            case .top: distance = cursor.y - bounds.top
            case .bottom: distance = bounds.bottom - 1 - cursor.y
            }
            return distance <= nearEdgeDistance
        }
    }

    private func extend(_ now: Int64, _ hold: Int64) {
        lock.withLock { warmUntil = max(warmUntil, now + hold) }
    }
}
