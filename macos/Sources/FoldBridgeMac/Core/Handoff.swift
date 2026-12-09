import Foundation

// Direct ports of the Windows companion's platform-neutral handoff logic
// (EdgeHandoffStateMachine.cs, DisplayBridgeStateMachine.cs, HandoffConfiguration.cs,
// PendingPointerMovementBuffer.cs, AndroidControlHealthState.cs, EdgeDestinationLabels.cs).
// Keep behavior identical so both desktops cross the same phone edges the same way.

enum ControlMode: Equatable {
    case desktop
    case android
}

enum HandoffEdge: String, CaseIterable, Codable {
    case left, right, top, bottom

    var wireName: String { rawValue }

    var opposite: HandoffEdge {
        switch self {
        case .left: return .right
        case .right: return .left
        case .top: return .bottom
        case .bottom: return .top
        }
    }

    var title: String { rawValue.prefix(1).uppercased() + rawValue.dropFirst() }

    static func parse(_ value: String?) -> HandoffEdge? {
        switch value?.trimmingCharacters(in: .whitespaces).lowercased() {
        case "left", "l": return .left
        case "right", "r": return .right
        case "top", "t", "up": return .top
        case "bottom", "b", "down": return .bottom
        default: return nil
        }
    }
}

struct ScreenPoint: Equatable {
    var x: Int
    var y: Int
    static let zero = ScreenPoint(x: 0, y: 0)
}

/// Global desktop rectangle in Quartz points: top-left origin, `right`/`bottom` exclusive.
struct ScreenRect: Equatable {
    var left: Int
    var top: Int
    var right: Int
    var bottom: Int

    var width: Int { max(1, right - left) }
    var height: Int { max(1, bottom - top) }

    func containsX(_ x: Int) -> Bool { x >= left && x < right }
    func containsY(_ y: Int) -> Bool { y >= top && y < bottom }
    func contains(_ point: ScreenPoint) -> Bool { containsX(point.x) && containsY(point.y) }
}

struct DesktopDisplay: Equatable {
    /// Stable identity (the Quartz display UUID) used for saved layout.
    var id: String
    var name: String
    var bounds: ScreenRect
    var isPrimary: Bool
    var isBuiltin: Bool = false
    /// Backing pixels per point, used to convert macOS point deltas to Android pixels.
    var scale: Double = 1

    var description: String {
        "\(name) — \(bounds.width)x\(bounds.height) at (\(bounds.left),\(bounds.top))" +
            (isPrimary ? " [main]" : "")
    }
}

struct HandoffRoute: Equatable {
    var display: DesktopDisplay
    var desktopEdge: HandoffEdge
    var androidEdge: HandoffEdge
}

struct HandoffConfiguration: Equatable {
    static let defaultPointerSpeedPercent = 100
    static let defaultScrollSpeedPercent = 60
    static let defaultMacLabelBrightnessPercent = 44

    var display: DesktopDisplay
    var desktopEdge: HandoffEdge
    var bridgeDisplay: DesktopDisplay?
    var pointerSpeedPercent: Int = defaultPointerSpeedPercent
    var scrollSpeedPercent: Int = defaultScrollSpeedPercent

    var androidEntryEdge: HandoffEdge { desktopEdge.opposite }

    var routes: [HandoffRoute] {
        var result = [HandoffRoute(display: display, desktopEdge: desktopEdge, androidEdge: androidEntryEdge)]
        if let bridgeDisplay {
            result.append(HandoffRoute(display: bridgeDisplay, desktopEdge: desktopEdge.opposite, androidEdge: desktopEdge))
        }
        return result
    }

    static func normalizePointerSpeedPercent(_ value: Int) -> Int { min(max(value, 100), 200) }
    static func normalizeScrollSpeedPercent(_ value: Int) -> Int { min(max(value, 40), 100) }
    static func normalizeMacLabelBrightnessPercent(_ value: Int) -> Int { min(max(value, 20), 100) }

    static func defaultDisplay(_ displays: [DesktopDisplay]) -> DesktopDisplay? {
        displays.sorted {
            $0.bounds.right != $1.bounds.right ? $0.bounds.right > $1.bounds.right : $0.bounds.top < $1.bounds.top
        }.first
    }

    static func findBridgeNeighbor(
        _ displays: [DesktopDisplay],
        selected: DesktopDisplay,
        edge: HandoffEdge
    ) -> DesktopDisplay? {
        var best: (display: DesktopDisplay, gap: Int, overlap: Int)?
        for candidate in displays where candidate.id != selected.id {
            let gap = directionalGap(selected.bounds, candidate.bounds, edge)
            let overlap = orthogonalOverlap(selected.bounds, candidate.bounds, edge)
            guard gap >= 0, overlap > 0 else { continue }
            if let current = best, current.gap < gap || (current.gap == gap && current.overlap >= overlap) { continue }
            best = (candidate, gap, overlap)
        }
        return best?.display
    }

    private static func directionalGap(_ selected: ScreenRect, _ candidate: ScreenRect, _ edge: HandoffEdge) -> Int {
        switch edge {
        case .left: return selected.left - candidate.right
        case .right: return candidate.left - selected.right
        case .top: return selected.top - candidate.bottom
        case .bottom: return candidate.top - selected.bottom
        }
    }

    private static func orthogonalOverlap(_ selected: ScreenRect, _ candidate: ScreenRect, _ edge: HandoffEdge) -> Int {
        switch edge {
        case .left, .right:
            return max(0, min(selected.bottom, candidate.bottom) - max(selected.top, candidate.top))
        case .top, .bottom:
            return max(0, min(selected.right, candidate.right) - max(selected.left, candidate.left))
        }
    }
}

struct DisplayBridgeDecision: Equatable {
    var enteredRoute: HandoffRoute?
    var exitedRoute: HandoffRoute?
    var sendMovement = false
    var dx = 0
    var dy = 0
    var normalizedPosition = 0.0

    var enteredAndroid: Bool { enteredRoute != nil }
    var exitedAndroid: Bool { exitedRoute != nil }
    static let none = DisplayBridgeDecision()
}

final class DisplayBridgeStateMachine {
    private var androidWidth: Int
    private var androidHeight: Int
    private let routes: [HandoffRoute]
    private var androidX = 0
    private var androidY = 0
    private var lastDesktopCursor: ScreenPoint?
    private var entryRoute: HandoffRoute?

    private(set) var mode: ControlMode = .desktop

    init(androidWidth: Int, androidHeight: Int, routes: [HandoffRoute]) {
        precondition(!routes.isEmpty, "At least one phone handoff route is required")
        self.androidWidth = max(1, androidWidth)
        self.androidHeight = max(1, androidHeight)
        self.routes = routes
    }

    func process(dx: Int, dy: Int, cursor: ScreenPoint) -> DisplayBridgeDecision {
        if mode == .desktop {
            let previous = lastDesktopCursor
            lastDesktopCursor = cursor
            guard let route = routes.first(where: { Self.isEntering($0, dx: dx, dy: dy, cursor: cursor, previous: previous) }) else {
                return .none
            }
            let normalized = Self.normalizedDesktopPosition(route, cursor)
            initializeAndroidPosition(route.androidEdge, normalized)
            entryRoute = route
            mode = .android
            let moved = applyAndroidMovement(dx, dy)
            return DisplayBridgeDecision(
                enteredRoute: route, sendMovement: moved.dx != 0 || moved.dy != 0,
                dx: moved.dx, dy: moved.dy, normalizedPosition: normalized)
        }

        if let exit = routes.first(where: { wouldCrossAndroidEdge($0.androidEdge, dx, dy) }) {
            return exitThrough(exit)
        }
        let moved = applyAndroidMovement(dx, dy)
        return DisplayBridgeDecision(sendMovement: moved.dx != 0 || moved.dy != 0, dx: moved.dx, dy: moved.dy)
    }

    /// Port of UpdateAndroidSize: the phone rotated, folded or unfolded. Android clamps its
    /// pointer into the new display, so the model does the same.
    func updateAndroidSize(width: Int, height: Int) {
        androidWidth = max(1, width)
        androidHeight = max(1, height)
        androidX = min(max(androidX, 0), androidWidth - 1)
        androidY = min(max(androidY, 0), androidHeight - 1)
    }

    @discardableResult
    func forceDesktopMode() -> Bool {
        guard mode != .desktop else { return false }
        mode = .desktop
        entryRoute = nil
        return true
    }

    func tryCancelPendingEntry(dx: Int, dy: Int) -> DisplayBridgeDecision {
        guard mode == .android, let entryRoute, wouldCrossAndroidEdge(entryRoute.androidEdge, dx, dy) else { return .none }
        return exitThrough(entryRoute)
    }

    func tryExitWhileInputUnavailable(dx: Int, dy: Int) -> DisplayBridgeDecision {
        guard mode == .android, let exit = routes.first(where: { wouldCrossAndroidEdge($0.androidEdge, dx, dy) }) else { return .none }
        return exitThrough(exit)
    }

    func setDesktopCursorPosition(_ cursor: ScreenPoint) { lastDesktopCursor = cursor }

    static func edgePoint(_ display: ScreenRect, _ edge: HandoffEdge, _ cursor: ScreenPoint) -> ScreenPoint {
        switch edge {
        case .left: return ScreenPoint(x: display.left, y: clampY(display, cursor.y))
        case .right: return ScreenPoint(x: display.right - 1, y: clampY(display, cursor.y))
        case .top: return ScreenPoint(x: clampX(display, cursor.x), y: display.top)
        case .bottom: return ScreenPoint(x: clampX(display, cursor.x), y: display.bottom - 1)
        }
    }

    static func pointAtEdge(_ display: ScreenRect, _ edge: HandoffEdge, _ normalized: Double, inset: Int = 0) -> ScreenPoint {
        let n = min(max(normalized, 0), 1)
        let x = display.left + Int((n * Double(display.width - 1)).rounded())
        let y = display.top + Int((n * Double(display.height - 1)).rounded())
        switch edge {
        case .left: return ScreenPoint(x: min(display.right - 1, display.left + inset), y: clampY(display, y))
        case .right: return ScreenPoint(x: max(display.left, display.right - 1 - inset), y: clampY(display, y))
        case .top: return ScreenPoint(x: clampX(display, x), y: min(display.bottom - 1, display.top + inset))
        case .bottom: return ScreenPoint(x: clampX(display, x), y: max(display.top, display.bottom - 1 - inset))
        }
    }

    private static func isEntering(_ route: HandoffRoute, dx: Int, dy: Int, cursor: ScreenPoint, previous: ScreenPoint?) -> Bool {
        let bounds = route.display.bounds
        let startedOnDisplay = previous.map(bounds.contains) ?? bounds.contains(cursor)
        guard startedOnDisplay else { return false }
        switch route.desktopEdge {
        case .left: return cursor.x <= bounds.left && bounds.containsY(cursor.y) && dx < 0
        case .right: return cursor.x >= bounds.right - 1 && bounds.containsY(cursor.y) && dx > 0
        case .top: return cursor.y <= bounds.top && bounds.containsX(cursor.x) && dy < 0
        case .bottom: return cursor.y >= bounds.bottom - 1 && bounds.containsX(cursor.x) && dy > 0
        }
    }

    private static func normalizedDesktopPosition(_ route: HandoffRoute, _ cursor: ScreenPoint) -> Double {
        let bounds = route.display.bounds
        let value: Double
        switch route.desktopEdge {
        case .left, .right: value = Double(cursor.y - bounds.top) / Double(max(1, bounds.height - 1))
        case .top, .bottom: value = Double(cursor.x - bounds.left) / Double(max(1, bounds.width - 1))
        }
        return min(max(value, 0), 1)
    }

    private func normalizedAndroidPosition(_ edge: HandoffEdge) -> Double {
        switch edge {
        case .left, .right: return Double(androidY) / Double(max(1, androidHeight - 1))
        case .top, .bottom: return Double(androidX) / Double(max(1, androidWidth - 1))
        }
    }

    private func initializeAndroidPosition(_ edge: HandoffEdge, _ normalized: Double) {
        switch edge {
        case .left: androidX = 0; androidY = Self.scale(normalized, androidHeight)
        case .right: androidX = androidWidth - 1; androidY = Self.scale(normalized, androidHeight)
        case .top: androidX = Self.scale(normalized, androidWidth); androidY = 0
        case .bottom: androidX = Self.scale(normalized, androidWidth); androidY = androidHeight - 1
        }
    }

    private func wouldCrossAndroidEdge(_ edge: HandoffEdge, _ dx: Int, _ dy: Int) -> Bool {
        switch edge {
        case .left: return dx < 0 && androidX + dx < 0
        case .right: return dx > 0 && androidX + dx >= androidWidth
        case .top: return dy < 0 && androidY + dy < 0
        case .bottom: return dy > 0 && androidY + dy >= androidHeight
        }
    }

    /// Moves the phone pointer model and returns the displacement that actually happened.
    /// Sending this clamped displacement keeps the phone's own sum of deltas equal to this
    /// model even when queued moves merge; raw deltas let the two drift apart at an edge.
    private func applyAndroidMovement(_ dx: Int, _ dy: Int) -> (dx: Int, dy: Int) {
        let previousX = androidX, previousY = androidY
        androidX = min(max(androidX + dx, 0), androidWidth - 1)
        androidY = min(max(androidY + dy, 0), androidHeight - 1)
        return (androidX - previousX, androidY - previousY)
    }

    private func exitThrough(_ route: HandoffRoute) -> DisplayBridgeDecision {
        let normalized = normalizedAndroidPosition(route.androidEdge)
        mode = .desktop
        entryRoute = nil
        return DisplayBridgeDecision(exitedRoute: route, normalizedPosition: normalized)
    }

    private static func scale(_ normalized: Double, _ size: Int) -> Int {
        Int((min(max(normalized, 0), 1) * Double(size - 1)).rounded())
    }

    private static func clampX(_ display: ScreenRect, _ x: Int) -> Int { min(max(x, display.left), display.right - 1) }
    private static func clampY(_ display: ScreenRect, _ y: Int) -> Int { min(max(y, display.top), display.bottom - 1) }
}

struct PointerMovementBatch: Equatable {
    var dx = 0
    var dy = 0
    var eventCount = 0
    var hasMovement: Bool { eventCount > 0 && (dx != 0 || dy != 0) }
}

final class PendingPointerMovementBuffer {
    private var generationValue = 0
    private var dx = 0
    private var dy = 0
    private var eventCount = 0
    private var active = false

    var generation: Int { active ? generationValue : 0 }

    func begin(_ generation: Int) {
        generationValue = generation; dx = 0; dy = 0; eventCount = 0; active = true
    }

    func add(_ generation: Int, dx: Int, dy: Int) {
        guard active, generation == generationValue, dx != 0 || dy != 0 else { return }
        self.dx += dx; self.dy += dy; eventCount += 1
    }

    func snapshot(_ generation: Int) -> PointerMovementBatch {
        guard active, generation == generationValue else { return PointerMovementBatch() }
        return PointerMovementBatch(dx: dx, dy: dy, eventCount: eventCount)
    }

    func take(_ generation: Int) -> PointerMovementBatch {
        let result = snapshot(generation)
        if active && generation == generationValue { clear() }
        return result
    }

    func clear() {
        generationValue = 0; dx = 0; dy = 0; eventCount = 0; active = false
    }
}

struct AndroidControlHealthSnapshot: Equatable {
    var generation: Int
    var isCaptured: Bool
    var isEntryConfirmed: Bool
    var canProcessInput: Bool
}

/// Separates local cursor capture from Android's confirmed pointer readiness; a delayed
/// acknowledgement for an older generation can never revive a returned session.
final class AndroidControlHealthState {
    private let lock = NSLock()
    private var generationValue = 0
    private var captured = false
    private var entryConfirmed = false
    private var inputHealthy = false

    func beginEntry() -> Int {
        lock.withLock {
            generationValue += 1
            captured = true; entryConfirmed = false; inputHealthy = false
            return generationValue
        }
    }

    func confirmEntry(_ generation: Int) -> Bool {
        lock.withLock {
            guard captured, generationValue == generation else { return false }
            entryConfirmed = true; inputHealthy = true
            return true
        }
    }

    func reportInputUnavailable(_ generation: Int) {
        lock.withLock { if captured && entryConfirmed && generationValue == generation { inputHealthy = false } }
    }

    func reportInputAvailable(_ generation: Int) {
        lock.withLock { if captured && entryConfirmed && generationValue == generation { inputHealthy = true } }
    }

    func endControl() {
        lock.withLock {
            generationValue += 1
            captured = false; entryConfirmed = false; inputHealthy = false
        }
    }

    var snapshot: AndroidControlHealthSnapshot {
        lock.withLock {
            AndroidControlHealthSnapshot(
                generation: generationValue,
                isCaptured: captured,
                isEntryConfirmed: captured && entryConfirmed,
                canProcessInput: captured && entryConfirmed && inputHealthy)
        }
    }

    var isCaptured: Bool { snapshot.isCaptured }
    var isEntryConfirmed: Bool { snapshot.isEntryConfirmed }
    var canProcessInput: Bool { snapshot.canProcessInput }
    var generation: Int { snapshot.generation }
}

/// Converts macOS point deltas to Android pixels while keeping fractional remainders,
/// so slow trackpad motion and non-integer multipliers are not lost.
final class PointerDeltaScaler {
    private var remainderX = 0.0
    private var remainderY = 0.0

    func scale(dx: Double, dy: Double, multiplier: Double) -> (dx: Int, dy: Int) {
        (Self.axis(dx * multiplier, &remainderX), Self.axis(dy * multiplier, &remainderY))
    }

    func reset() { remainderX = 0; remainderY = 0 }

    private static func axis(_ value: Double, _ remainder: inout Double) -> Int {
        let total = value + remainder
        guard total.isFinite else { remainder = 0; return 0 }
        let clamped = min(max(total, Double(Int32.min)), Double(Int32.max))
        let whole = clamped.rounded(.towardZero)
        remainder = clamped - whole
        return Int(whole)
    }
}

struct DesktopEdgeDestinationLabel: Equatable {
    var display: DesktopDisplay
    var edge: HandoffEdge
    var label: String
}

struct EdgeDestinationLabel: Equatable {
    var edge: HandoffEdge
    var label: String
}

enum EdgeDestinationLabels {
    static func fromRoutes(_ routes: [HandoffRoute]) -> [EdgeDestinationLabel] {
        var seen = Set<HandoffEdge>()
        return routes.compactMap { route in
            guard seen.insert(route.androidEdge).inserted else { return nil }
            return EdgeDestinationLabel(edge: route.androidEdge, label: label(for: route.display))
        }
    }

    /// The inverse hint on the Mac: one label per real Mac edge that leads to the phone.
    static func forDesktopRoutes(_ routes: [HandoffRoute]) -> [DesktopEdgeDestinationLabel] {
        var seen = Set<String>()
        return routes.compactMap { route in
            guard seen.insert("\(route.display.id)|\(route.desktopEdge.rawValue)").inserted else { return nil }
            return DesktopEdgeDestinationLabel(display: route.display, edge: route.desktopEdge, label: phoneLabel(route.desktopEdge))
        }
    }

    static func phoneLabel(_ edge: HandoffEdge) -> String {
        switch edge {
        case .left: return "←  Phone"
        case .right: return "Phone  →"
        case .top: return "↑  Phone"
        case .bottom: return "Phone  ↓"
        }
    }

    /// Top-left corner (Quartz coordinates) for a label centered on a display edge.
    static func placement(_ area: ScreenRect, _ edge: HandoffEdge, width: Int, height: Int, inset: Int = 12) -> ScreenPoint {
        let width = max(1, width), height = max(1, height), inset = max(0, inset)
        switch edge {
        case .left: return ScreenPoint(x: area.left + inset, y: area.top + (area.height - height) / 2)
        case .right: return ScreenPoint(x: area.right - width - inset, y: area.top + (area.height - height) / 2)
        case .top: return ScreenPoint(x: area.left + (area.width - width) / 2, y: area.top + inset)
        case .bottom: return ScreenPoint(x: area.left + (area.width - width) / 2, y: area.bottom - height - inset)
        }
    }

    static func label(for display: DesktopDisplay) -> String {
        if display.isBuiltin { return "Laptop" }
        return display.isPrimary ? "Mac" : "Monitor"
    }
}
