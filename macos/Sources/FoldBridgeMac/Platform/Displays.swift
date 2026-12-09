import AppKit
import CoreGraphics

enum MacDisplays {
    /// Active displays in Quartz global coordinates (points, top-left origin), which is the
    /// same space mouse events report, so no flipping is needed anywhere in the handoff path.
    static func current() -> [DesktopDisplay] {
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success, count > 0 else { return [] }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &ids, &count) == .success else { return [] }

        let screens = Dictionary(
            NSScreen.screens.compactMap { screen -> (CGDirectDisplayID, NSScreen)? in
                guard let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber else { return nil }
                return (number.uint32Value, screen)
            },
            uniquingKeysWith: { first, _ in first })

        return ids.prefix(Int(count)).compactMap { id in
            // Skip hardware mirrors; only the mirror source is a real handoff surface.
            if CGDisplayIsInMirrorSet(id) != 0 && CGDisplayMirrorsDisplay(id) != kCGNullDirectDisplay { return nil }
            let bounds = CGDisplayBounds(id)
            let screen = screens[id]
            let scale: Double
            if let mode = CGDisplayCopyDisplayMode(id), mode.width > 0 {
                scale = Double(mode.pixelWidth) / Double(mode.width)
            } else {
                scale = Double(screen?.backingScaleFactor ?? 1)
            }
            let builtin = CGDisplayIsBuiltin(id) != 0
            return DesktopDisplay(
                id: stableID(id),
                name: screen?.localizedName ?? (builtin ? "Built-in Display" : "Display \(id)"),
                bounds: ScreenRect(
                    left: Int(bounds.minX.rounded(.down)),
                    top: Int(bounds.minY.rounded(.down)),
                    right: Int(bounds.maxX.rounded(.down)),
                    bottom: Int(bounds.maxY.rounded(.down))),
                isPrimary: CGDisplayIsMain(id) != 0,
                isBuiltin: builtin,
                scale: max(1, scale))
        }
    }

    private static func stableID(_ id: CGDirectDisplayID) -> String {
        if let uuid = CGDisplayCreateUUIDFromDisplayID(id)?.takeRetainedValue(),
           let text = CFUUIDCreateString(nil, uuid) as String? {
            return text
        }
        return "display-\(id)"
    }
}

extension MacDisplays {
    /// NSScreens keyed by the same stable display id used in settings and the layout editor.
    static func screensByID() -> [String: NSScreen] {
        var result: [String: NSScreen] = [:]
        for screen in NSScreen.screens {
            guard let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber,
                  let uuid = CGDisplayCreateUUIDFromDisplayID(number.uint32Value)?.takeRetainedValue(),
                  let id = CFUUIDCreateString(nil, uuid) as String?
            else { continue }
            result[id] = screen
        }
        return result
    }
}
