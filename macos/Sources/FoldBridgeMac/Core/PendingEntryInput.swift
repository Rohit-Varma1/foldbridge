import Foundation

/// Port of PendingEntryInput.cs. Clicks, wheel turns and keys made after the Mac captured the
/// cursor but before the phone confirmed its pointer used to be dropped, so a quick
/// cross-and-click did nothing. They are kept in order with the movement between them, so each
/// click lands where it was made, and are replayed once the phone is ready.
final class PendingEntryInput<Event> {
    enum Item {
        case move(dx: Int, dy: Int)
        case event(Event)
    }

    static var maximumEvents: Int { 64 }

    private var items: [Item] = []
    private var segmentDx = 0
    private var segmentDy = 0
    /// Held clicks, wheel turns and keys, not counting movement.
    private(set) var eventCount = 0

    func addMovement(dx: Int, dy: Int) {
        segmentDx += dx
        segmentDy += dy
    }

    /// Returns false when the bounded buffer is full and the event was dropped.
    @discardableResult
    func tryAdd(_ event: Event) -> Bool {
        guard eventCount < Self.maximumEvents else { return false }
        flushSegment()
        items.append(.event(event))
        eventCount += 1
        return true
    }

    /// Everything held so far, in order, ending with any trailing movement.
    func take() -> [Item] {
        flushSegment()
        defer { items = []; eventCount = 0 }
        return items
    }

    func clear() {
        items = []
        eventCount = 0
        segmentDx = 0
        segmentDy = 0
    }

    private func flushSegment() {
        guard segmentDx != 0 || segmentDy != 0 else { return }
        items.append(.move(dx: segmentDx, dy: segmentDy))
        segmentDx = 0
        segmentDy = 0
    }
}
