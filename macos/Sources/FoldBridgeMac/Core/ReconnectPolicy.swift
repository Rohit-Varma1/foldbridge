import Foundation

enum ReconnectPolicy {
    static func delay(attempt: Int) -> TimeInterval { TimeInterval(min(max(attempt + 1, 2), 5)) }

    /// Build/protocol mismatches and ambiguous device choices need the user; everything else
    /// (cable pulled, phone app closed, Accessibility not yet granted) retries automatically.
    static func isRetryable(_ error: Error) -> Bool {
        let message = error.localizedDescription
        return !message.hasPrefix("Build mismatch:") &&
            !message.localizedCaseInsensitiveContains("unsupported protocol") &&
            !message.hasPrefix("Multiple authorized") &&
            !message.hasPrefix("ADB was not found")
    }
}
