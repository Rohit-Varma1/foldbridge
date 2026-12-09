import Foundation

/// Bounded, content-free diagnostics. Never write typed text or clipboard contents here.
enum DiagnosticLog {
    private static let lock = NSLock()
    private static let maximumBytes = 2 * 1024 * 1024
    static var echoToStandardError = false
    static var writesToDisk = true

    static var url: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Logs/FoldBridge", isDirectory: true)
            .appendingPathComponent("diagnostic.log")
    }

    private static let formatter: ISO8601DateFormatter = {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter
    }()

    static func write(_ category: String, _ message: String) {
        lock.withLock {
            let line = "\(formatter.string(from: Date())) [\(category)] \(message)\n"
            if echoToStandardError { FileHandle.standardError.write(Data(line.utf8)) }
            guard writesToDisk else { return }
            let manager = FileManager.default
            try? manager.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            if let size = (try? manager.attributesOfItem(atPath: url.path))?[.size] as? Int, size > maximumBytes {
                let previous = url.deletingPathExtension().appendingPathExtension("previous.log")
                try? manager.removeItem(at: previous)
                try? manager.moveItem(at: url, to: previous)
            }
            if let handle = try? FileHandle(forWritingTo: url) {
                defer { try? handle.close() }
                _ = try? handle.seekToEnd()
                try? handle.write(contentsOf: Data(line.utf8))
            } else {
                try? Data(line.utf8).write(to: url)
            }
        }
    }
}
