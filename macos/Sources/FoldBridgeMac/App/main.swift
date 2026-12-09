import AppKit

let arguments = Array(CommandLine.arguments.dropFirst())
if !arguments.isEmpty && !arguments.allSatisfy({ $0.hasPrefix("-psn_") || $0 == "-NSDocumentRevisionsDebugMode" }) {
    exit(DiagnosticCommand.run(arguments))
}

let application = NSApplication.shared
let delegate = AppDelegate()
application.delegate = delegate
application.setActivationPolicy(.accessory)
application.run()
