import AppKit

/// Plain-text Mac clipboard access. Contents are never logged; callers log lengths only.
enum MacClipboard {
    static func readText() -> String? {
        ClipboardText.normalize(NSPasteboard.general.string(forType: .string))
    }

    /// Writes and reads back the value, retrying briefly like the Windows writer.
    static func writeText(_ text: String) -> Bool {
        guard let normalized = ClipboardText.normalize(text) else { return false }
        for attempt in 0..<3 {
            let pasteboard = NSPasteboard.general
            pasteboard.clearContents()
            if pasteboard.setString(normalized, forType: .string), readText() == normalized { return true }
            if attempt < 2 { Thread.sleep(forTimeInterval: 0.015) }
        }
        return false
    }
}
