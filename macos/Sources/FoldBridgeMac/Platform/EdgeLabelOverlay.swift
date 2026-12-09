import AppKit

/// Mac counterpart of WindowsEdgeDestinationOverlay: a small "Phone →" pill on each Mac edge
/// that leads to the phone. Panels never take focus, ignore the mouse, and follow every Space.
final class EdgeLabelOverlay {
    private var panels: [NSPanel] = []
    private var shownKey: String?

    func show(_ configuration: HandoffConfiguration, brightnessPercent: Int) {
        let labels = EdgeDestinationLabels.forDesktopRoutes(configuration.routes)
        let key = labels.map { "\($0.display.id)|\($0.display.bounds)|\($0.edge)" }.joined(separator: ";")
        if key == shownKey && !panels.isEmpty {
            setBrightness(brightnessPercent)
            return
        }
        hide()
        shownKey = key
        for label in labels {
            let panel = makePanel(label, alpha: Self.alpha(brightnessPercent))
            panel.orderFrontRegardless()
            panels.append(panel)
        }
        DiagnosticLog.write("layout", "source=mac_edge_labels;finish=shown;count=\(panels.count)")
    }

    func setBrightness(_ percent: Int) {
        for panel in panels { panel.alphaValue = Self.alpha(percent) }
    }

    func hide() {
        for panel in panels { panel.orderOut(nil) }
        panels.removeAll()
        shownKey = nil
    }

    private static func alpha(_ percent: Int) -> CGFloat {
        CGFloat(HandoffConfiguration.normalizeMacLabelBrightnessPercent(percent)) / 100
    }

    private func makePanel(_ label: DesktopEdgeDestinationLabel, alpha: CGFloat) -> NSPanel {
        let font = NSFont.systemFont(ofSize: 12.5, weight: .semibold)
        let textSize = (label.label as NSString).size(withAttributes: [.font: font])
        let size = NSSize(width: max(82, ceil(textSize.width) + 28), height: max(34, ceil(textSize.height) + 16))

        // Keep the pill inside the usable area so the menu bar or Dock never covers it.
        let area = Self.usableArea(of: label.display)
        let origin = EdgeDestinationLabels.placement(area, label.edge, width: Int(size.width), height: Int(size.height))
        let primaryTop = NSScreen.screens.first?.frame.maxY ?? CGFloat(area.bottom)
        let frame = NSRect(x: CGFloat(origin.x), y: primaryTop - CGFloat(origin.y) - size.height, width: size.width, height: size.height)

        let panel = NSPanel(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isFloatingPanel = true
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.ignoresMouseEvents = true
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.alphaValue = alpha
        panel.title = "FoldBridge phone edge"
        panel.contentView = PillView(text: label.label, font: font, frame: NSRect(origin: .zero, size: size))
        return panel
    }

    /// The display's visible frame (without menu bar and Dock) in Quartz coordinates.
    private static func usableArea(of display: DesktopDisplay) -> ScreenRect {
        guard let primaryTop = NSScreen.screens.first?.frame.maxY,
              let screen = NSScreen.screens.first(where: {
                  let frame = $0.frame
                  return Int(frame.minX) == display.bounds.left &&
                      Int(primaryTop - frame.maxY) == display.bounds.top &&
                      Int(frame.width) == display.bounds.width
              })
        else { return display.bounds }
        let visible = screen.visibleFrame
        return ScreenRect(
            left: Int(visible.minX), top: Int(primaryTop - visible.maxY),
            right: Int(visible.maxX), bottom: Int(primaryTop - visible.minY))
    }

    private final class PillView: NSView {
        private let text: String
        private let font: NSFont

        init(text: String, font: NSFont, frame: NSRect) {
            self.text = text
            self.font = font
            super.init(frame: frame)
        }

        required init?(coder: NSCoder) { nil }

        override func draw(_ dirtyRect: NSRect) {
            // Same palette as the Windows label: slate fill, blue edge, near-white text.
            let path = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 13, yRadius: 13)
            NSColor(srgbRed: 15 / 255, green: 23 / 255, blue: 42 / 255, alpha: 1).setFill()
            path.fill()
            NSColor(srgbRed: 96 / 255, green: 165 / 255, blue: 250 / 255, alpha: 1).setStroke()
            path.lineWidth = 1
            path.stroke()
            let attributes: [NSAttributedString.Key: Any] = [
                .font: font,
                .foregroundColor: NSColor(srgbRed: 241 / 255, green: 245 / 255, blue: 249 / 255, alpha: 1),
            ]
            let size = (text as NSString).size(withAttributes: attributes)
            (text as NSString).draw(
                at: NSPoint(x: (bounds.width - size.width) / 2, y: (bounds.height - size.height) / 2),
                withAttributes: attributes)
        }
    }
}
