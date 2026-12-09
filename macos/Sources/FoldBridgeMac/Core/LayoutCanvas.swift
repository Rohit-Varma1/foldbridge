import CoreGraphics
import Foundation

/// Geometry for the desk-layout editor: fits the real display arrangement into a canvas,
/// places the phone tile beside the chosen edge, and snaps a dragged tile to the nearest
/// display edge. Pure so the snapping rules can be checked without a window.
struct LayoutCanvas {
    struct Placement: Equatable {
        var displayID: String
        var edge: HandoffEdge
    }

    static let phoneHeight: CGFloat = 84
    static let gap: CGFloat = 12

    /// Phones beside a display stand upright; above or below one they lie sideways, which
    /// keeps the drawn displays large.
    static func isLandscape(_ edge: HandoffEdge) -> Bool { edge == .top || edge == .bottom }

    let displays: [DesktopDisplay]
    let size: CGSize
    let phoneSize: CGSize
    private let scale: CGFloat
    private let origin: CGPoint
    private let union: CGRect

    /// `phoneAspect` is the phone screen's height divided by its width.
    init(displays: [DesktopDisplay], size: CGSize, phoneAspect: Double = 2.2) {
        self.displays = displays
        self.size = size
        let aspect = CGFloat(min(max(phoneAspect, 1.2), 2.6))
        phoneSize = CGSize(width: (Self.phoneHeight / aspect).rounded(), height: Self.phoneHeight)
        let union = displays.map(Self.cgRect).reduce(CGRect.null) { $0.union($1) }
        self.union = union.isNull ? CGRect(x: 0, y: 0, width: 1, height: 1) : union
        // Leave room for the phone on every side, since it can be dragged to any edge. Its short
        // side faces the display in every orientation.
        let padX = phoneSize.width + Self.gap * 2
        let padY = phoneSize.width + Self.gap * 2
        let available = CGSize(width: max(1, size.width - padX * 2), height: max(1, size.height - padY * 2))
        scale = min(available.width / self.union.width, available.height / self.union.height)
        let drawn = CGSize(width: self.union.width * scale, height: self.union.height * scale)
        origin = CGPoint(x: (size.width - drawn.width) / 2, y: (size.height - drawn.height) / 2)
    }

    func rect(for display: DesktopDisplay) -> CGRect {
        let bounds = Self.cgRect(display)
        return CGRect(
            x: origin.x + (bounds.minX - union.minX) * scale,
            y: origin.y + (bounds.minY - union.minY) * scale,
            width: bounds.width * scale,
            height: bounds.height * scale)
    }

    func phoneRect(_ placement: Placement) -> CGRect? {
        guard let display = displays.first(where: { $0.id == placement.displayID }) else { return nil }
        let host = rect(for: display)
        let landscape = Self.isLandscape(placement.edge)
        let w = landscape ? phoneSize.height : phoneSize.width
        let h = landscape ? phoneSize.width : phoneSize.height
        var frame: CGRect
        switch placement.edge {
        case .left: frame = CGRect(x: host.minX - Self.gap - w, y: host.midY - h / 2, width: w, height: h)
        case .right: frame = CGRect(x: host.maxX + Self.gap, y: host.midY - h / 2, width: w, height: h)
        case .top: frame = CGRect(x: host.midX - w / 2, y: host.minY - Self.gap - h, width: w, height: h)
        case .bottom: frame = CGRect(x: host.midX - w / 2, y: host.maxY + Self.gap, width: w, height: h)
        }
        // A display directly beyond this edge leaves no gap: straddle the seam instead, which
        // is exactly where the phone bridges the two displays.
        let overlapsNeighbor = displays.contains { $0.id != display.id && rect(for: $0).intersects(frame) }
        if overlapsNeighbor {
            switch placement.edge {
            case .left: frame.origin.x = host.minX - w / 2
            case .right: frame.origin.x = host.maxX - w / 2
            case .top: frame.origin.y = host.minY - h / 2
            case .bottom: frame.origin.y = host.maxY - h / 2
            }
        }
        return frame
    }

    /// The display edge whose phone position is closest to `point` (a dragged tile's center).
    func nearestPlacement(to point: CGPoint) -> Placement? {
        var best: (placement: Placement, distance: CGFloat)?
        for display in displays {
            for edge in HandoffEdge.allCases {
                let placement = Placement(displayID: display.id, edge: edge)
                guard let frame = phoneRect(placement) else { continue }
                let distance = hypot(frame.midX - point.x, frame.midY - point.y)
                if best == nil || distance < best!.distance { best = (placement, distance) }
            }
        }
        return best?.placement
    }

    /// The segment of the display edge the pointer crosses, for the glowing edge strip.
    func edgeSegment(_ placement: Placement) -> (start: CGPoint, end: CGPoint)? {
        guard let display = displays.first(where: { $0.id == placement.displayID }) else { return nil }
        let r = rect(for: display)
        switch placement.edge {
        case .left: return (CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.minX, y: r.maxY))
        case .right: return (CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.maxX, y: r.maxY))
        case .top: return (CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.maxX, y: r.minY))
        case .bottom: return (CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.maxX, y: r.maxY))
        }
    }

    private static func cgRect(_ display: DesktopDisplay) -> CGRect {
        CGRect(x: display.bounds.left, y: display.bounds.top, width: display.bounds.width, height: display.bounds.height)
    }
}

enum WirelessEndpoint {
    /// Port of FoldBridgeConnectionOptions.TryNormalizeEndpoint: host:port only, with a port.
    static func normalize(_ value: String?) -> Result<String?, FoldBridgeError> {
        guard let raw = value?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else { return .success(nil) }
        let invalid = FoldBridgeError("Use the address as host:port, for example 192.168.1.20:37123.")
        if raw.contains(where: { $0.isWhitespace || "/@?#".contains($0) }) { return .failure(invalid) }
        guard let components = URLComponents(string: "tcp://\(raw)"),
              let host = components.host, !host.isEmpty,
              let port = components.port, (1...65_535).contains(port)
        else { return .failure(invalid) }
        return .success(raw)
    }
}
