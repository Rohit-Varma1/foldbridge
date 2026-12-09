import Foundation

/// Port of AndroidImeLease.cs: selects the already-enabled FoldBridge keyboard only while the
/// phone owns control, remembers the user's keyboard at each entry, and restores it on return.
final class AndroidImeLease {
    static let foldBridgeIme = "com.rohitvarma.foldbridge.control/com.rohitvarma.foldbridge.inputmethod.FoldBridgeInputMethodService"

    private let adb: AdbRunner
    private let serial: String
    let autoSwitchAvailable: Bool
    private let lock = NSLock()
    private var restoreIme: String?
    private var lastUserIme: String?
    private var ownsSelection = false

    private init(adb: AdbRunner, serial: String, autoSwitchAvailable: Bool) {
        self.adb = adb; self.serial = serial; self.autoSwitchAvailable = autoSwitchAvailable
    }

    static func create(_ adb: AdbRunner, serial: String) -> AndroidImeLease {
        let available: Bool
        do {
            let enabled = try adb.run(["-s", serial, "shell", "ime", "list", "-s"], timeout: 5)
            available = enabled.exitCode == 0 && containsIme(enabled.standardOutput, foldBridgeIme)
        } catch {
            available = false
        }
        DiagnosticLog.write("ime", "autoSwitch=\(available ? "ready" : "unavailable_enable_foldbridge_keyboard")")
        return AndroidImeLease(adb: adb, serial: serial, autoSwitchAvailable: available)
    }

    func activate() throws {
        // Always ask the phone: it hands its keyboard back by itself when the Mac's restore is
        // late or lost, so a remembered "already selected" can be stale.
        guard autoSwitchAvailable else { return }
        let result: KeyboardSwitch
        do {
            result = try switchKeyboard(
                "case \"$c\" in ''|null|\(Self.quote(Self.foldBridgeIme))) ;; *) ime set \(Self.quote(Self.foldBridgeIme)) >/dev/null 2>&1;; esac")
        } catch {
            // The switch may have happened before the command failed; restore the user's last
            // known keyboard if FoldBridge's is now selected.
            if let lastUserIme = lock.withLock({ self.lastUserIme }) {
                lock.withLock { restoreIme = lastUserIme; ownsSelection = true }
                try? restore()
            }
            throw error
        }
        guard let current = result.before else {
            DiagnosticLog.write("ime", "finish=current_unknown;action=skip")
            return
        }
        if current == Self.foldBridgeIme {
            // Still selected from an earlier entry; keep the keyboard remembered then.
            if let lastUserIme = lock.withLock({ self.lastUserIme }) {
                lock.withLock { restoreIme = restoreIme ?? lastUserIme; ownsSelection = true }
            }
            return
        }
        lock.withLock { restoreIme = current; lastUserIme = current; ownsSelection = true }
        if result.after == Self.foldBridgeIme { return }
        guard result.after != nil else {
            try? restore()
            throw FoldBridgeError("Android keyboard switch could not be verified")
        }
        DiagnosticLog.write("ime", "finish=android_declined_switch")
        lock.withLock { ownsSelection = false; restoreIme = nil }
    }

    func restore() throws {
        guard let target = lock.withLock({ ownsSelection ? restoreIme : nil }) else { return }
        guard Self.isSafeComponent(target) else {
            DiagnosticLog.write("ime", "finish=restore_skipped;reason=unsafe_name")
            lock.withLock { ownsSelection = false; restoreIme = nil }
            return
        }
        let result = try switchKeyboard(
            "if [ \"$c\" = \(Self.quote(Self.foldBridgeIme)) ]; then ime set \(Self.quote(target)) >/dev/null 2>&1; fi")
        guard let current = result.before else { return }
        if current != Self.foldBridgeIme {
            // The user already chose another keyboard on the phone; leave it alone.
            lock.withLock { ownsSelection = false; restoreIme = nil }
            return
        }
        if result.after == target {
            lock.withLock { ownsSelection = false; restoreIme = nil }
        } else {
            DiagnosticLog.write("ime", "finish=restore_unverified")
        }
    }

    static func containsIme(_ output: String, _ component: String) -> Bool {
        output.split(whereSeparator: \.isNewline).contains { $0.trimmingCharacters(in: .whitespaces) == component }
    }

    struct KeyboardSwitch: Equatable {
        var before: String?
        var after: String?
    }

    /// Reads the selected keyboard into `$c`, runs `command`, and reads it again, all in one
    /// device shell. Over a relayed wireless link every separate adb command costs several
    /// network round trips; three per switch took about two seconds.
    private func switchKeyboard(_ command: String) throws -> KeyboardSwitch {
        let result = try adb.run([
            "-s", serial, "shell",
            "c=$(settings get secure default_input_method); " + command +
                "; echo \"before=$c\"; echo \"after=$(settings get secure default_input_method)\"",
        ], timeout: 3)
        return result.exitCode == 0 ? Self.parseKeyboardSwitch(result.standardOutput) : KeyboardSwitch()
    }

    static func parseKeyboardSwitch(_ output: String) -> KeyboardSwitch {
        var parsed = KeyboardSwitch()
        for line in output.split(whereSeparator: \.isNewline).map({ $0.trimmingCharacters(in: .whitespaces) }) {
            if line.hasPrefix("before=") { parsed.before = imeValue(String(line.dropFirst("before=".count))) }
            if line.hasPrefix("after=") { parsed.after = imeValue(String(line.dropFirst("after=".count))) }
        }
        return parsed
    }

    private static func imeValue(_ value: String) -> String? {
        value.isEmpty || value == "null" ? nil : value
    }

    /// Keyboard components are package/class names; anything else is never sent to a shell.
    static func isSafeComponent(_ component: String) -> Bool {
        !component.isEmpty && component.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || "./_$".contains($0)) }
    }

    private static func quote(_ component: String) -> String {
        precondition(isSafeComponent(component), "Unsafe keyboard component")
        return "'\(component)'"
    }
}

/// Port of ImeHandoffWorker.cs: keyboard ownership changes run off the input and sender
/// threads, pending requests collapse to the newest one, and an obsolete out-and-back does
/// not restore and re-select the keyboard again.
final class ImeHandoffWorker {
    final class Request {
        let active: Bool
        private let condition = NSCondition()
        private var result: Bool?

        init(active: Bool) { self.active = active }

        var isCompleted: Bool { condition.withLock { result != nil } }

        func complete(_ value: Bool) {
            condition.withLock {
                guard result == nil else { return }
                result = value
                condition.broadcast()
            }
        }

        /// Returns false on timeout or failure; callers continue either way.
        @discardableResult
        func wait(timeout: TimeInterval) -> Bool {
            condition.withLock {
                let deadline = Date().addingTimeInterval(timeout)
                while result == nil { if !condition.wait(until: deadline) { return false } }
                return result ?? false
            }
        }
    }

    private let activate: () throws -> Void
    private let restore: () throws -> Void
    private let lock = NSLock()
    private var requested: Request?
    private var running = false
    private var closed = false
    private let idle = NSCondition()

    init(activate: @escaping () throws -> Void, restore: @escaping () throws -> Void) {
        self.activate = activate
        self.restore = restore
    }

    @discardableResult
    func setAndroidControl(_ active: Bool) -> Request {
        lock.lock()
        defer { lock.unlock() }
        if closed {
            let request = Request(active: active)
            request.complete(false)
            return request
        }
        if let current = requested, current.active == active, !current.isCompleted { return current }
        requested?.complete(false)
        let request = Request(active: active)
        requested = request
        if !running {
            running = true
            let thread = Thread { [self] in reconcile() }
            thread.name = "FoldBridge keyboard handoff"
            thread.start()
        }
        return request
    }

    /// Stops accepting changes and waits briefly for an in-flight ADB operation.
    func close(timeout: TimeInterval = 4) {
        lock.withLock {
            closed = true
            requested?.complete(false)
        }
        idle.withLock {
            let deadline = Date().addingTimeInterval(timeout)
            while lock.withLock({ running }) { if !idle.wait(until: deadline) { break } }
        }
    }

    private func reconcile() {
        while true {
            let request: Request? = lock.withLock {
                guard !closed, let current = requested, !current.isCompleted else {
                    running = false
                    return nil
                }
                return current
            }
            guard let request else {
                idle.withLock { idle.broadcast() }
                return
            }
            let started = MonotonicClock.milliseconds()
            var succeeded = false
            var finish = "completed"
            do {
                try (request.active ? activate : restore)()
                succeeded = true
            } catch {
                finish = "failed"
            }
            DiagnosticLog.write("ime", "target=\(request.active ? "android" : "mac");finish=\(finish);elapsedMs=\(MonotonicClock.milliseconds() - started)")
            lock.withLock {
                if let latest = requested, latest === request || (succeeded && latest.active == request.active) {
                    latest.complete(succeeded)
                }
            }
        }
    }
}
