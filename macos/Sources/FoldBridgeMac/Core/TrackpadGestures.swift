import Foundation

/// A three-finger trackpad swipe (or tap) and what it does on the phone.
enum TrackpadSwipe: String, CaseIterable {
    case up, upHold = "up_hold", down, left, right, tap

    var androidAction: String {
        switch self {
        case .up: return "home"
        case .upHold: return "recents"
        case .left: return "back"
        case .down: return "notifications"
        case .right: return "previous_app"
        case .tap: return "app_search"
        }
    }

    /// Notifications and previous app need a phone that announced the trackpad_actions feature.
    var needsTrackpadActionsFeature: Bool { self == .down || self == .right }
}

/// One finger (or thumb, or palm) on the trackpad in one frame. Positions are the trackpad's
/// normalized 0...1 coordinates with y growing upwards.
struct TrackpadContact: Equatable {
    var id: Int
    var x: Double
    var y: Double
}

/// What one three-finger touch turned into, for the content-free log.
struct TrackpadTouchResult: Equatable {
    var swipe: TrackpadSwipe?
    /// Why no swipe was recognized, or "swipe".
    var reason: String
    /// Fingers that took part (resting contacts left out).
    var maxFingers: Int
    /// Contacts seen during the touch, including resting thumbs or palms.
    var contacts: Int = 0
    var dx: Double
    var dy: Double
    var stillSeconds: Double
    var seconds: Double
    /// Per contact for touches that were not counted: landed (ms after the touch began, negative
    /// when it was already down), time down (ms) and travel.
    var contactDetail: String = ""

    var logLine: String {
        String(format: "trackpad_touch;result=%@;reason=%@;maxFingers=%d;contacts=%d;dx=%.3f;dy=%.3f;stillMs=%.0f;ms=%.0f",
               swipe?.rawValue ?? "none", reason, maxFingers, contacts, dx, dy, stillSeconds * 1000, seconds * 1000)
            + (contactDetail.isEmpty ? "" : ";detail=\(contactDetail)")
    }
}

/// Turns raw trackpad contacts into at most one three-finger swipe or tap per touch. Each
/// contact is followed on its own, so the direction does not depend on natural scrolling, a
/// finger that briefly loses contact does not cut a swipe short, and a thumb or palm resting
/// on the trackpad does not turn three fingers into four.
///
/// - A contact that has been down a while without moving is resting and never counts.
/// - Three moving contacts start a touch; contacts that barely move during a swipe while the
///   others travel (a palm brushing the trackpad) are left out when deciding.
/// - Touches with four or more moving fingers belong to macOS (Mission Control, Spaces).
final class ThreeFingerSwipeRecognizer {
    /// Minimum travel, as a share of the trackpad, before a swipe counts.
    static let minimumTravel = 0.12
    /// The dominant axis must be this many times the other one.
    static let dominance = 1.6
    /// Holding still this long after moving up turns "up" into "up and hold". Recents opens
    /// right then, while the fingers are still down, like Android's own swipe-up-and-hold.
    /// Rohit's quick swipes hold about 40 ms and his deliberate holds 330 ms or more.
    static let holdSeconds = 0.25
    /// Movement smaller than this counts as holding still.
    static let stillTravel = 0.02
    /// A three-finger tap: barely moves and lifts quickly.
    static let tapTravel = 0.04
    static let tapSeconds = 0.3
    /// A contact down this long that has moved less than `restingTravel` is resting.
    static let restingSeconds = 0.3
    static let restingTravel = 0.025
    /// During a swipe, a contact that stayed down for most of it but travelled less than this
    /// share of the farthest one was along for the ride (a palm), not swiping. A finger that
    /// lifted and landed again mid-swipe is short-lived, so it still counts.
    static let movingShare = 0.5
    static let palmPresence = 0.7

    private struct Track {
        var landed: Double
        var lastSeen: Double
        var start: (x: Double, y: Double)
        var last: (x: Double, y: Double)
        var lifted = false
        var travel: Double { hypot(last.x - start.x, last.y - start.y) }
        var displacement: (x: Double, y: Double) { (last.x - start.x, last.y - start.y) }
    }

    private var tracks: [Int: Track] = [:]
    /// Contacts taking part in the current touch (resting ones excluded when it started).
    private var members = Set<Int>()
    private var touchActive = false
    private var travel = (x: 0.0, y: 0.0)
    private var lastMove: (x: Double, y: Double, time: Double)?
    private var startTime = 0.0
    private var lastTime = 0.0
    private var decided = false
    private var maxMembersDown = 0

    /// True from the moment three moving fingers are down until they all lift.
    var threeFingerTouch: Bool { touchActive }

    /// Compatibility path for tests and callers that only know a finger count and centre:
    /// treats the contacts as moving together.
    func frame(fingers count: Int, x: Double, y: Double, time: Double) -> TrackpadTouchResult? {
        frame(contacts: (0..<count).map { TrackpadContact(id: $0, x: x, y: y) }, time: time)
    }

    /// Feeds one contact frame. Returns a result when a three-finger touch ends, or when an
    /// up-and-hold is recognized while the fingers are still down.
    func frame(contacts: [TrackpadContact], time: Double) -> TrackpadTouchResult? {
        let ids = Set(contacts.map(\.id))
        // Movement of members present in both frames; landing or lifting never jumps the centre.
        var stepX = 0.0, stepY = 0.0, stepCount = 0
        for contact in contacts {
            if var track = tracks[contact.id], !track.lifted {
                if touchActive && members.contains(contact.id) {
                    stepX += contact.x - track.last.x
                    stepY += contact.y - track.last.y
                    stepCount += 1
                }
                track.last = (contact.x, contact.y)
                track.lastSeen = time
                tracks[contact.id] = track
            } else {
                tracks[contact.id] = Track(landed: time, lastSeen: time, start: (contact.x, contact.y), last: (contact.x, contact.y))
            }
        }
        for (id, track) in tracks where !ids.contains(id) && !track.lifted { tracks[id]?.lifted = true }

        if !touchActive {
            let moving = contacts.filter { !isResting(tracks[$0.id]!, now: time) }.map(\.id)
            if moving.count >= 3 {
                touchActive = true
                members = Set(moving)
                startTime = time
                travel = (0, 0)
                lastMove = (0, 0, time)
                decided = false
                maxMembersDown = moving.count
            }
            dropLiftedTracks()
            return nil
        }

        // Contacts landing during the touch join it.
        for contact in contacts where tracks[contact.id]!.landed == time { members.insert(contact.id) }
        let membersDown = contacts.filter { members.contains($0.id) }.count
        maxMembersDown = max(maxMembersDown, membersDown)
        if stepCount > 0 {
            travel.x += stepX / Double(stepCount)
            travel.y += stepY / Double(stepCount)
            if let moved = lastMove, hypot(travel.x - moved.x, travel.y - moved.y) >= Self.stillTravel {
                lastMove = (travel.x, travel.y, time)
            }
        }

        if membersDown == 0 {
            let result = decided ? nil : decide(now: lastTime)
            endTouch()
            return result
        }
        lastTime = time
        // Up and hold: decide while the fingers are still down.
        if !decided, membersDown >= 2, let moved = lastMove, time - moved.time >= Self.holdSeconds {
            let result = decide(now: time)
            if result.swipe == .upHold {
                decided = true
                return result
            }
        }
        return nil
    }

    private func isResting(_ track: Track, now: Double) -> Bool {
        now - track.landed >= Self.restingSeconds && track.travel < Self.restingTravel
    }

    private func decide(now: Double) -> TrackpadTouchResult {
        var result = classify(now: now)
        if result.swipe == nil {
            result.contactDetail = tracks.values.sorted { $0.landed < $1.landed }.map {
                String(format: "%.0f/%.0f/%.3f", ($0.landed - startTime) * 1000, ($0.lastSeen - $0.landed) * 1000, $0.travel)
            }.joined(separator: ",")
        }
        return result
    }

    private func classify(now: Double) -> TrackpadTouchResult {
        let memberTracks = members.compactMap { tracks[$0] }
        let farthest = memberTracks.map(\.travel).max() ?? 0
        let still = max(0, now - (lastMove?.time ?? now))
        var result = TrackpadTouchResult(swipe: nil, reason: "swipe", maxFingers: maxMembersDown,
                                         contacts: tracks.count, dx: travel.x, dy: travel.y,
                                         stillSeconds: still, seconds: max(0, now - startTime))
        if farthest >= Self.minimumTravel {
            // A swipe: contacts that rode along without travelling (a palm) are not fingers.
            let duration = max(0.001, now - startTime)
            let alongForRide = memberTracks.filter {
                $0.travel < farthest * Self.movingShare
                    && ($0.lastSeen - max($0.landed, startTime)) >= duration * Self.palmPresence
            }
            let swiping = memberTracks.filter { track in !alongForRide.contains { $0.landed == track.landed && $0.start == track.start } }
            let fingers = maxMembersDown - alongForRide.count
            result.maxFingers = fingers
            guard fingers == 3 else {
                result.reason = fingers >= 4 ? "four_or_more_fingers" : "not_three_fingers"
                return result
            }
            let dx = swiping.map(\.displacement.x).reduce(0, +) / Double(swiping.count)
            let dy = swiping.map(\.displacement.y).reduce(0, +) / Double(swiping.count)
            result.dx = dx
            result.dy = dy
            let horizontal = abs(dx), vertical = abs(dy)
            if vertical >= horizontal * Self.dominance {
                result.swipe = dy > 0 ? (still >= Self.holdSeconds ? .upHold : .up) : .down
            } else if horizontal >= vertical * Self.dominance {
                result.swipe = dx > 0 ? .right : .left
            } else {
                result.reason = "diagonal"
            }
            return result
        }
        if maxMembersDown >= 4 {
            result.reason = "four_or_more_fingers"
        } else if farthest < Self.tapTravel && result.seconds <= Self.tapSeconds {
            result.swipe = .tap
        } else {
            result.reason = "too_short"
        }
        return result
    }

    private func endTouch() {
        touchActive = false
        members = []
        decided = false
        maxMembersDown = 0
        dropLiftedTracks()
        // Contacts still down after the touch (a resting thumb) start over as fresh tracks.
        tracks = tracks.mapValues { track in
            var fresh = track
            fresh.start = track.last
            return fresh
        }
    }

    private func dropLiftedTracks() {
        tracks = tracks.filter { !$0.value.lifted }
    }
}

/// Decides which Mac scroll events belong to a three-finger swipe. With three-finger gestures
/// off in macOS, a three-finger swipe also arrives as a scroll (plus momentum after lifting);
/// while the phone has control those must not scroll the phone.
struct ThreeFingerScrollFilter {
    private var dropping = false

    /// `phase` and `momentum` are the scroll event's gesture and momentum phases.
    mutating func shouldDrop(phase: Int64, momentum: Int64, threeFingerTouch: Bool) -> Bool {
        if phase == 1 {
            // A new scroll gesture decides for itself.
            dropping = threeFingerTouch
        } else if phase == 0 && momentum == 0 {
            // A mouse wheel, not a trackpad gesture.
            dropping = false
        } else if threeFingerTouch {
            dropping = true
        }
        let drop = dropping
        if momentum == 3 { dropping = false }
        return drop
    }

    mutating func reset() { dropping = false }
}
