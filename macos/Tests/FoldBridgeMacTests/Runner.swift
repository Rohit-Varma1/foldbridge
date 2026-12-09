import Foundation

struct CheckFailure: Error, CustomStringConvertible {
    var description: String
}

func check(_ condition: Bool, _ message: @autoclosure () -> String = "condition was false", line: Int = #line) throws {
    if !condition { throw CheckFailure(description: "line \(line): \(message())") }
}

func equal<T: Equatable>(_ expected: T, _ actual: T, line: Int = #line) throws {
    if expected != actual { throw CheckFailure(description: "line \(line): expected \(expected), got \(actual)") }
}

func near(_ expected: Double, _ actual: Double, _ tolerance: Double = 0.000001, line: Int = #line) throws {
    if abs(expected - actual) > tolerance { throw CheckFailure(description: "line \(line): expected \(expected), got \(actual)") }
}

@main
enum FoldBridgeChecks {
    static func main() {
        DiagnosticLog.echoToStandardError = false
        DiagnosticLog.writesToDisk = false
        let checks: [(String, () throws -> Void)] = HandoffChecks.all + AdbChecks.all + ProtocolChecks.all + InputChecks.all + EdgeLabelChecks.all + LayoutChecks.all + WirelessChecks.all
        var failures = 0
        for (name, body) in checks {
            do {
                try body()
                print("PASS \(name)")
            } catch {
                failures += 1
                print("FAIL \(name): \(error)")
            }
        }
        print(failures == 0 ? "All \(checks.count) FoldBridge Mac checks passed." : "\(failures) of \(checks.count) checks failed.")
        exit(failures == 0 ? 0 : 1)
    }
}
