import AppKit
import SwiftUI

struct SettingsView: View {
    @ObservedObject var model: AppModel
    @State private var pairing = false

    var body: some View {
        ZStack {
            GlassBackground().ignoresSafeArea()
            AmbientGlow().ignoresSafeArea()
            ScrollView {
                VStack(spacing: 16) {
                    HeaderView(model: model)
                    LayoutCard(model: model)
                    HStack(alignment: .top, spacing: 16) {
                        PhoneCard(model: model, pairing: $pairing)
                        FeelCard(model: model)
                    }
                    HStack(alignment: .top, spacing: 16) {
                        SetupCard(model: model)
                        ShortcutsCard()
                    }
                    Text("FoldBridge for Mac \(AppDelegate.version) · protocol \(FoldBridgeProtocolClient.productVersion) · closing this window keeps FoldBridge in the menu bar")
                        .font(.system(size: 10.5))
                        .foregroundStyle(FB.tertiary)
                        .padding(.top, 2)
                }
                .padding(.horizontal, 24)
                .padding(.top, 34)
                .padding(.bottom, 22)
            }
            .scrollIndicators(.never)
        }
        .preferredColorScheme(.dark)
        .tint(FB.accent)
        .sheet(isPresented: $pairing) { PairingSheet(model: model, isPresented: $pairing) }
    }
}

// MARK: Header

private struct HeaderView: View {
    @ObservedObject var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 14) {
                Image(nsImage: NSApp.applicationIconImage)
                    .resizable()
                    .frame(width: 56, height: 56)
                    .shadow(color: FB.accent.opacity(0.4), radius: 12)
                VStack(alignment: .leading, spacing: 3) {
                    Text("FoldBridge")
                        .font(.system(size: 26, weight: .bold, design: .rounded))
                        .foregroundStyle(LinearGradient(colors: [.white, .white.opacity(0.8)], startPoint: .top, endPoint: .bottom))
                    Text("Your Mac's mouse and keyboard, continued onto your phone.")
                        .font(.system(size: 12.5))
                        .foregroundStyle(FB.secondary)
                }
                Spacer()
                StatusPill(state: model.status.state, text: model.controlOnPhone ? "On your phone" : model.status.summary)
                    .help(model.status.detail)
                if model.running {
                    Button { model.actions.stop() } label: { Label("Stop", systemImage: "stop.fill") }
                        .buttonStyle(QuietButtonStyle())
                        .keyboardShortcut(".", modifiers: .command)
                } else {
                    Button { model.actions.start() } label: { Label("Start", systemImage: "play.fill") }
                        .buttonStyle(GradientButtonStyle())
                        .keyboardShortcut(.defaultAction)
                }
            }
            if model.status.state != .active || model.notice != nil {
                HStack(alignment: .top, spacing: 8) {
                    Image(systemName: model.notice != nil || model.status.state == .error ? "exclamationmark.triangle.fill" : "info.circle")
                        .foregroundStyle(model.notice != nil || model.status.state == .error ? FB.amber : FB.secondary)
                    VStack(alignment: .leading, spacing: 2) {
                        if let notice = model.notice {
                            Text(notice.summary).font(.system(size: 12, weight: .semibold)).foregroundStyle(.white)
                            Text(notice.detail).font(.system(size: 11.5)).foregroundStyle(FB.secondary)
                        } else {
                            Text(model.status.detail).font(.system(size: 11.5)).foregroundStyle(FB.secondary)
                        }
                    }
                    Spacer()
                }
                .padding(10)
                .background(Color.white.opacity(0.04), in: RoundedRectangle(cornerRadius: 11, style: .continuous))
                .transition(.opacity.combined(with: .move(edge: .top)))
            }
        }
        .animation(.easeOut(duration: 0.2), value: model.status)
    }
}

// MARK: Layout

private struct LayoutCard: View {
    @ObservedObject var model: AppModel

    var body: some View {
        Card("Desk layout", subtitle: "Drag the phone to any edge of any display. The pointer crosses there.", symbol: "rectangle.3.group",
             trailing: AnyView(phoneChip)) {
            LayoutEditorView(model: model)
            HStack(spacing: 8) {
                chip(symbol: "arrow.left.and.right", text: positionText)
                if let bridge = model.bridgeDisplay {
                    chip(symbol: "point.3.connected.trianglepath.dotted", text: "Bridges to \(bridge.name)")
                }
                Spacer()
                Picker("", selection: Binding(
                    get: { model.placement?.edge ?? .right },
                    set: { edge in if let id = model.placement?.displayID { model.actions.setLayout(id, edge) } })) {
                    ForEach(HandoffEdge.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                .pickerStyle(.segmented)
                .frame(width: 250)
                .labelsHidden()
                .help("Which side of the display the phone sits on")
            }
        }
    }

    private var positionText: String {
        guard let display = model.selectedDisplay, let edge = model.placement?.edge else { return "Choose a display" }
        return "Phone \(edge == .top ? "above" : edge == .bottom ? "below" : "to the \(edge.rawValue) of") \(display.name)"
    }

    private var phoneChip: some View {
        HStack(spacing: 6) {
            Image(systemName: "iphone.gen3").font(.system(size: 11, weight: .semibold))
            Text(model.phoneLabel ?? "No phone yet").font(.system(size: 11.5, weight: .medium))
        }
        .foregroundStyle(.white.opacity(0.85))
        .padding(.vertical, 5)
        .padding(.horizontal, 10)
        .background(Color.white.opacity(0.07), in: Capsule())
    }

    private func chip(symbol: String, text: String) -> some View {
        HStack(spacing: 6) {
            Image(systemName: symbol).font(.system(size: 10.5, weight: .semibold)).foregroundStyle(FB.accent)
            Text(text).font(.system(size: 11.5, weight: .medium)).foregroundStyle(.white.opacity(0.85)).lineLimit(1)
        }
        .padding(.vertical, 5)
        .padding(.horizontal, 10)
        .background(FB.accent.opacity(0.10), in: Capsule())
    }
}

// MARK: Phone

private struct PhoneCard: View {
    @ObservedObject var model: AppModel
    @Binding var pairing: Bool
    @State private var spin = false

    var body: some View {
        Card("Phone", subtitle: "Choose which phone FoldBridge controls.", symbol: "iphone.gen3",
             trailing: AnyView(refreshButton)) {
            VStack(spacing: 6) {
                DeviceRow(symbol: "wand.and.stars", title: "Automatic", detail: "The only phone connected by USB", transport: nil,
                          selected: model.deviceSerial == nil) { model.actions.choosePhone(nil) }
                ForEach(model.devices.filter(\.isAuthorized), id: \.serial) { device in
                    DeviceRow(symbol: device.isWireless ? "wifi" : "cable.connector", title: device.label.replacingOccurrences(of: "_", with: " "),
                              detail: device.serial, transport: device.isWireless ? "Wi-Fi" : "USB",
                              selected: model.deviceSerial == device.serial) { model.actions.choosePhone(device.serial) }
                }
                if let saved = model.deviceSerial, !model.devices.contains(where: { $0.serial == saved && $0.isAuthorized }) {
                    DeviceRow(symbol: "exclamationmark.circle", title: "Not connected", detail: saved, transport: nil, selected: true) {}
                        .opacity(0.7)
                }
                let pending = model.devices.filter { !$0.isAuthorized }
                if !pending.isEmpty {
                    Text("\(pending.count) device\(pending.count == 1 ? "" : "s") waiting for USB debugging approval on the phone.")
                        .font(.system(size: 11)).foregroundStyle(FB.amber).frame(maxWidth: .infinity, alignment: .leading)
                }
            }
            HStack {
                Button { pairing = true } label: { Label("Pair over Wi-Fi…", systemImage: "wifi") }
                    .buttonStyle(QuietButtonStyle())
                Spacer()
                Text("FoldBridge switches on on the chosen phone by itself.").font(.system(size: 10.5)).foregroundStyle(FB.tertiary)
            }
        }
        .frame(maxWidth: .infinity)
    }

    private var refreshButton: some View {
        Button { model.actions.refreshDevices() } label: {
            Image(systemName: "arrow.clockwise")
                .font(.system(size: 11.5, weight: .semibold))
                .rotationEffect(.degrees(model.refreshingDevices ? 360 : 0))
                .animation(model.refreshingDevices ? .linear(duration: 0.9).repeatForever(autoreverses: false) : .default, value: model.refreshingDevices)
                .frame(width: 26, height: 26)
                .background(Color.white.opacity(0.07), in: Circle())
        }
        .buttonStyle(.plain)
        .foregroundStyle(.white.opacity(0.85))
        .help("Look for phones again")
    }
}

private struct DeviceRow: View {
    var symbol: String
    var title: String
    var detail: String
    var transport: String?
    var selected: Bool
    var action: () -> Void
    @State private var hovered = false

    var body: some View {
        Button(action: action) {
            HStack(spacing: 10) {
                Image(systemName: symbol)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(selected ? AnyShapeStyle(FB.gradient) : AnyShapeStyle(FB.secondary))
                    .frame(width: 28, height: 28)
                    .background(Color.white.opacity(0.06), in: Circle())
                VStack(alignment: .leading, spacing: 1) {
                    Text(title).font(.system(size: 12.5, weight: .semibold)).foregroundStyle(.white)
                    Text(detail).font(.system(size: 10.5, design: .monospaced)).foregroundStyle(FB.tertiary).lineLimit(1).truncationMode(.middle)
                }
                Spacer(minLength: 6)
                if let transport {
                    Text(transport).font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(transport == "USB" ? FB.mint : FB.accent)
                        .padding(.vertical, 3).padding(.horizontal, 7)
                        .background((transport == "USB" ? FB.mint : FB.accent).opacity(0.12), in: Capsule())
                }
                Image(systemName: selected ? "checkmark.circle.fill" : "circle")
                    .foregroundStyle(selected ? AnyShapeStyle(FB.accent) : AnyShapeStyle(Color.white.opacity(0.25)))
            }
            .padding(8)
            .background(selected ? FB.accent.opacity(0.13) : Color.white.opacity(hovered ? 0.06 : 0.025),
                        in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(selected ? FB.accent.opacity(0.35) : .clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovered = $0 }
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

// MARK: Feel

private struct FeelCard: View {
    @ObservedObject var model: AppModel
    @State private var brightness: Double = 44

    var body: some View {
        Card("Feel", subtitle: "Changes apply instantly, even while you are on the phone.", symbol: "slider.horizontal.3") {
            VStack(alignment: .leading, spacing: 7) {
                label("Pointer speed", symbol: "cursorarrow.motionlines")
                PillPicker(options: LiveInputSettings.pointerPresets.map { ($0.percent, $0.title) },
                           selection: model.pointerSpeed) { model.actions.setPointerSpeed($0) }
            }
            VStack(alignment: .leading, spacing: 7) {
                label("Scroll speed", symbol: "scroll")
                PillPicker(options: LiveInputSettings.scrollPresets.map { ($0.percent, String($0.title.split(separator: " ").first ?? "")) },
                           selection: model.scrollSpeed) { model.actions.setScrollSpeed($0) }
            }
            VStack(alignment: .leading, spacing: 7) {
                HStack {
                    label("Mac edge hint", symbol: "rectangle.righthalf.inset.filled.arrow.right")
                    Spacer()
                    Text("\(Int(brightness))%").font(.system(size: 11, weight: .semibold, design: .rounded)).foregroundStyle(FB.secondary)
                }
                HStack(spacing: 12) {
                    Slider(value: $brightness, in: 20...100, step: 1) { editing in
                        if !editing { model.actions.saveLabelBrightness(Int(brightness)) }
                    }
                    .onChange(of: brightness) { model.actions.previewLabelBrightness(Int(brightness)) }
                    HintPreview().opacity(brightness / 100)
                }
            }
        }
        .frame(maxWidth: .infinity)
        .onAppear { brightness = Double(model.labelBrightness) }
        .onChange(of: model.labelBrightness) { brightness = Double(model.labelBrightness) }
    }

    private func label(_ text: String, symbol: String) -> some View {
        Label(text, systemImage: symbol)
            .font(.system(size: 12, weight: .medium))
            .foregroundStyle(.white.opacity(0.88))
    }
}

/// The exact look of the Mac edge pill, previewed at the chosen brightness.
private struct HintPreview: View {
    var body: some View {
        Text("Phone  →")
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(Color(red: 241 / 255, green: 245 / 255, blue: 249 / 255))
            .padding(.vertical, 6)
            .padding(.horizontal, 12)
            .background(Color(red: 15 / 255, green: 23 / 255, blue: 42 / 255), in: RoundedRectangle(cornerRadius: 11, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 11, style: .continuous).strokeBorder(Color(red: 96 / 255, green: 165 / 255, blue: 250 / 255)))
    }
}

// MARK: Setup

private struct SetupCard: View {
    @ObservedObject var model: AppModel

    var body: some View {
        Card("Setup", subtitle: "Permissions and tools FoldBridge relies on.", symbol: "checklist") {
            SetupRow(symbol: "hand.raised.fill", title: "Accessibility",
                     detail: model.accessibilityGranted ? "Allowed — FoldBridge can move input to the phone" : "Needed to capture the mouse and keyboard",
                     good: model.accessibilityGranted) {
                if !model.accessibilityGranted {
                    Button("Allow…") { model.actions.openAccessibility() }.buttonStyle(GradientButtonStyle())
                }
            }
            SetupRow(symbol: "terminal", title: "Android platform-tools",
                     detail: model.resolvedAdbPath ?? "adb not found — install platform-tools or choose it",
                     good: model.resolvedAdbPath != nil, monospaced: model.resolvedAdbPath != nil) {
                HStack(spacing: 6) {
                    if model.explicitAdbPath != nil {
                        Button("Automatic") { model.actions.resetAdb() }.buttonStyle(QuietButtonStyle())
                    }
                    Button("Choose…") { model.actions.chooseAdb() }.buttonStyle(QuietButtonStyle())
                }
            }
            SetupRow(symbol: "power", title: "Open at login", detail: "Start FoldBridge quietly in the menu bar", good: nil) {
                Toggle("", isOn: Binding(get: { model.openAtLogin }, set: { model.actions.setOpenAtLogin($0) }))
                    .toggleStyle(.switch)
                    .labelsHidden()
                    .controlSize(.small)
            }
            SetupRow(symbol: "doc.text.magnifyingglass", title: "Diagnostic log", detail: "Content-free: no typed or copied text", good: nil) {
                Button("Open") { model.actions.openLog() }.buttonStyle(QuietButtonStyle())
            }
        }
        .frame(maxWidth: .infinity)
    }
}

private struct SetupRow<Accessory: View>: View {
    var symbol: String
    var title: String
    var detail: String
    var good: Bool?
    var monospaced = false
    @ViewBuilder var accessory: Accessory

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: symbol)
                .font(.system(size: 11.5, weight: .semibold))
                .foregroundStyle(good == false ? FB.amber : FB.secondary)
                .frame(width: 26, height: 26)
                .background(Color.white.opacity(0.06), in: Circle())
            VStack(alignment: .leading, spacing: 1) {
                HStack(spacing: 5) {
                    Text(title).font(.system(size: 12.5, weight: .semibold)).foregroundStyle(.white)
                    if let good {
                        Image(systemName: good ? "checkmark.circle.fill" : "exclamationmark.circle.fill")
                            .font(.system(size: 11)).foregroundStyle(good ? FB.mint : FB.amber)
                    }
                }
                Text(detail)
                    .font(monospaced ? .system(size: 10.5, design: .monospaced) : .system(size: 11))
                    .foregroundStyle(FB.tertiary)
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
            Spacer(minLength: 8)
            accessory
        }
    }
}

// MARK: Shortcuts

private struct ShortcutsCard: View {
    private let rows: [(keys: [String], text: String)] = [
        (["⌃", "⌥", "Q"], "Emergency stop"),
        (["esc"], "Back"),
        (["⌃", "⌥", "H"], "Home"),
        (["⌃", "⌥", "R"], "Recents"),
        (["⌃", "⌥", "A"], "App Search"),
        (["⇧", "↩"], "New line"),
        (["⌘", "V"], "Paste Mac text"),
        (["⌘", "C"], "Copy from phone"),
        (["middle click"], "Home"),
        (["rear thumb"], "Back"),
        (["front thumb"], "Recents"),
        (["two-finger ⇆"], "Swipe once"),
        (["3-finger ↑"], "Home"),
        (["3-finger ↑ hold"], "Recents"),
        (["3-finger ←"], "Back"),
        (["3-finger →"], "Previous app"),
        (["3-finger ↓"], "Notifications"),
        (["3-finger tap"], "App Search"),
    ]

    var body: some View {
        Card("On the phone", subtitle: "Keys, mouse buttons and trackpad gestures while the phone has control.", symbol: "keyboard") {
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 10), GridItem(.flexible())], alignment: .leading, spacing: 9) {
                ForEach(Array(rows.enumerated()), id: \.offset) { _, row in
                    HStack(spacing: 4) {
                        ForEach(row.keys, id: \.self) { KeyCap(key: $0) }
                        Text(row.text).font(.system(size: 11.5)).foregroundStyle(FB.secondary).padding(.leading, 4).lineLimit(1)
                    }
                }
            }
        }
        .frame(maxWidth: .infinity)
    }
}

// MARK: Pairing

private struct PairingSheet: View {
    @ObservedObject var model: AppModel
    @Binding var isPresented: Bool
    @State private var address = ""
    @State private var code = ""
    @State private var connectAddress = ""
    @State private var working = false
    @State private var result: Result<String, FoldBridgeError>?

    var body: some View {
        ZStack {
            GlassBackground()
            VStack(alignment: .leading, spacing: 16) {
                HStack(spacing: 12) {
                    Image(systemName: "wifi")
                        .font(.system(size: 16, weight: .semibold))
                        .foregroundStyle(FB.gradient)
                        .frame(width: 38, height: 38)
                        .background(FB.accent.opacity(0.14), in: RoundedRectangle(cornerRadius: 11, style: .continuous))
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Pair a phone over Wi-Fi").font(.system(size: 16, weight: .bold, design: .rounded))
                        Text("One-time pairing. The code is used once and never saved or logged.")
                            .font(.system(size: 11.5)).foregroundStyle(FB.secondary)
                    }
                }
                VStack(alignment: .leading, spacing: 8) {
                    step(1, "On the phone: Settings → Developer options → Wireless debugging.")
                    step(2, "Tap “Pair device with pairing code” and enter what it shows below.")
                    step(3, "Keep the Mac and phone on the same Wi-Fi.")
                }
                field("Pairing address", placeholder: "192.168.1.20:41731", text: $address)
                field("Six-digit code", placeholder: "123456", text: $code, monospaced: true)
                    .onChange(of: code) { code = String(code.filter(\.isNumber).prefix(6)) }
                field("Connection address (optional)", placeholder: "IP address & port from the Wireless debugging screen", text: $connectAddress)

                if let result {
                    switch result {
                    case .success(let message):
                        Label(message, systemImage: "checkmark.circle.fill").foregroundStyle(FB.mint).font(.system(size: 12, weight: .medium))
                    case .failure(let error):
                        Label(error.message, systemImage: "exclamationmark.triangle.fill").foregroundStyle(FB.amber).font(.system(size: 12, weight: .medium))
                    }
                }
                HStack {
                    if working { ProgressView().controlSize(.small); Text("Pairing…").font(.system(size: 12)).foregroundStyle(FB.secondary) }
                    Spacer()
                    Button(isDone ? "Done" : "Cancel") { isPresented = false }
                        .buttonStyle(QuietButtonStyle())
                        .keyboardShortcut(.cancelAction)
                    if !isDone {
                        Button("Pair") { pair() }
                            .buttonStyle(GradientButtonStyle())
                            .keyboardShortcut(.defaultAction)
                            .disabled(working || code.count != 6 || address.isEmpty)
                            .opacity(working || code.count != 6 || address.isEmpty ? 0.5 : 1)
                    }
                }
            }
            .padding(24)
        }
        .frame(width: 460)
        .preferredColorScheme(.dark)
    }

    private var isDone: Bool {
        if case .success = result { return true }
        return false
    }

    private func pair() {
        working = true
        result = nil
        model.actions.pair(address, code, connectAddress.isEmpty ? nil : connectAddress) { outcome in
            working = false
            result = outcome
            if case .success = outcome { code = "" }
        }
    }

    private func step(_ number: Int, _ text: String) -> some View {
        HStack(alignment: .top, spacing: 9) {
            Text("\(number)")
                .font(.system(size: 10.5, weight: .bold, design: .rounded))
                .frame(width: 19, height: 19)
                .background(FB.accent.opacity(0.18), in: Circle())
                .foregroundStyle(FB.accent)
            Text(text).font(.system(size: 12)).foregroundStyle(.white.opacity(0.85))
        }
    }

    private func field(_ title: String, placeholder: String, text: Binding<String>, monospaced: Bool = false) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            Text(title).font(.system(size: 11, weight: .semibold)).foregroundStyle(FB.secondary)
            TextField(placeholder, text: text)
                .textFieldStyle(.plain)
                .font(monospaced ? .system(size: 15, weight: .semibold, design: .monospaced) : .system(size: 12.5))
                .padding(.vertical, 8)
                .padding(.horizontal, 10)
                .background(Color.white.opacity(0.06), in: RoundedRectangle(cornerRadius: 9, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 9, style: .continuous).strokeBorder(FB.stroke))
        }
    }
}
