import AppKit
import SwiftUI

/// FoldBridge's Mac look: dark glass with the same blue as the "Phone →" edge hint and a
/// violet counterpart, in the family of the Clipboard Mac app and the RohitDownloads site.
enum FB {
    static let accent = Color(red: 0.376, green: 0.647, blue: 0.980)
    static let violet = Color(red: 0.655, green: 0.545, blue: 0.980)
    static let mint = Color(red: 0.36, green: 0.86, blue: 0.64)
    static let amber = Color(red: 0.99, green: 0.76, blue: 0.33)
    static let rose = Color(red: 0.98, green: 0.46, blue: 0.52)
    static let card = Color.white.opacity(0.045)
    static let stroke = Color.white.opacity(0.085)
    static let secondary = Color.white.opacity(0.64)
    static let tertiary = Color.white.opacity(0.42)
    static let gradient = LinearGradient(colors: [accent, violet], startPoint: .topLeading, endPoint: .bottomTrailing)
}

struct GlassBackground: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = .hudWindow
        view.blendingMode = .behindWindow
        view.state = .active
        view.appearance = NSAppearance(named: .darkAqua)
        return view
    }

    func updateNSView(_ view: NSVisualEffectView, context: Context) {}
}

/// Two slow, soft color fields drifting behind the glass, like the downloads site.
struct AmbientGlow: View {
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var drift = false

    var body: some View {
        GeometryReader { proxy in
            let w = proxy.size.width, h = proxy.size.height
            ZStack {
                // Radial fields rather than blurred shapes: soft edges at a fraction of the cost.
                Ellipse()
                    .fill(RadialGradient(colors: [FB.accent.opacity(0.30), FB.accent.opacity(0)], center: .center, startRadius: 0, endRadius: w * 0.42))
                    .frame(width: w * 0.95, height: w * 0.8)
                    .offset(x: drift ? -w * 0.20 : -w * 0.34, y: drift ? -h * 0.28 : -h * 0.38)
                Ellipse()
                    .fill(RadialGradient(colors: [FB.violet.opacity(0.24), FB.violet.opacity(0)], center: .center, startRadius: 0, endRadius: w * 0.4))
                    .frame(width: w * 0.9, height: w * 0.8)
                    .offset(x: drift ? w * 0.34 : w * 0.22, y: drift ? h * 0.06 : -h * 0.10)
            }
            .frame(width: w, height: h)
        }
        .allowsHitTesting(false)
        .onAppear {
            guard !reduceMotion else { return }
            withAnimation(.easeInOut(duration: 14).repeatForever(autoreverses: true)) { drift = true }
        }
    }
}

struct Card<Content: View>: View {
    var title: String
    var subtitle: String?
    var symbol: String
    var trailing: AnyView?
    @ViewBuilder var content: Content

    init(_ title: String, subtitle: String? = nil, symbol: String, trailing: AnyView? = nil, @ViewBuilder content: () -> Content) {
        self.title = title
        self.subtitle = subtitle
        self.symbol = symbol
        self.trailing = trailing
        self.content = content()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .center, spacing: 10) {
                Image(systemName: symbol)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(FB.gradient)
                    .frame(width: 28, height: 28)
                    .background(FB.accent.opacity(0.12), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                VStack(alignment: .leading, spacing: 2) {
                    Text(title).font(.system(size: 14, weight: .semibold)).foregroundStyle(.white)
                    if let subtitle {
                        Text(subtitle).font(.system(size: 11.5)).foregroundStyle(FB.secondary)
                    }
                }
                Spacer(minLength: 8)
                if let trailing { trailing }
            }
            content
        }
        .padding(18)
        .background(FB.card, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).strokeBorder(FB.stroke))
    }
}

/// A capsule segmented control whose highlight glides between choices.
struct PillPicker: View {
    var options: [(value: Int, title: String)]
    var selection: Int
    var onSelect: (Int) -> Void
    @Namespace private var highlight
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        HStack(spacing: 2) {
            ForEach(options, id: \.value) { option in
                let selected = option.value == selection
                Button {
                    withAnimation(reduceMotion ? nil : .spring(response: 0.32, dampingFraction: 0.8)) { onSelect(option.value) }
                } label: {
                    Text(option.title)
                        .font(.system(size: 11.5, weight: selected ? .semibold : .medium))
                        .foregroundStyle(selected ? Color.white : FB.secondary)
                        .padding(.vertical, 6)
                        .frame(maxWidth: .infinity)
                        .background {
                            if selected {
                                Capsule().fill(FB.gradient.opacity(0.85))
                                    .matchedGeometryEffect(id: "pill", in: highlight)
                                    .shadow(color: FB.accent.opacity(0.35), radius: 6, y: 2)
                            }
                        }
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(selected ? .isSelected : [])
            }
        }
        .padding(3)
        .background(Color.white.opacity(0.06), in: Capsule())
        .overlay(Capsule().strokeBorder(FB.stroke))
    }
}

struct KeyCap: View {
    var key: String

    var body: some View {
        Text(key)
            .font(.system(size: 11, weight: .semibold, design: .rounded))
            .foregroundStyle(.white.opacity(0.92))
            .padding(.horizontal, 6)
            .frame(minWidth: 22, minHeight: 22)
            .background(
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(LinearGradient(colors: [.white.opacity(0.13), .white.opacity(0.06)], startPoint: .top, endPoint: .bottom)))
            .overlay(RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(.white.opacity(0.14)))
            .shadow(color: .black.opacity(0.35), radius: 0, y: 1)
    }
}

struct GradientButtonStyle: ButtonStyle {
    var tint: LinearGradient = FB.gradient

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 12.5, weight: .semibold))
            .foregroundStyle(.white)
            .padding(.vertical, 8)
            .padding(.horizontal, 16)
            .background(tint.opacity(configuration.isPressed ? 0.75 : 1), in: Capsule())
            .overlay(Capsule().strokeBorder(.white.opacity(0.18)))
            .shadow(color: FB.accent.opacity(0.35), radius: 10, y: 3)
            .scaleEffect(configuration.isPressed ? 0.97 : 1)
    }
}

struct QuietButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 12, weight: .medium))
            .foregroundStyle(.white.opacity(0.88))
            .padding(.vertical, 6)
            .padding(.horizontal, 12)
            .background(Color.white.opacity(configuration.isPressed ? 0.14 : 0.07), in: Capsule())
            .overlay(Capsule().strokeBorder(FB.stroke))
    }
}

struct StatusPill: View {
    var state: ConnectionState
    var text: String
    @State private var pulse = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var color: Color {
        switch state {
        case .active: return FB.mint
        case .connecting, .reconnecting: return FB.amber
        case .error: return FB.rose
        case .stopped: return .white.opacity(0.4)
        }
    }

    private var pulses: Bool { state == .active || state == .connecting || state == .reconnecting }

    var body: some View {
        HStack(spacing: 8) {
            ZStack {
                Circle().fill(color.opacity(0.35)).frame(width: 16, height: 16)
                    .scaleEffect(pulse ? 1 : 0.4).opacity(pulse ? 0 : 1)
                Circle().fill(color).frame(width: 8, height: 8)
                    .shadow(color: color.opacity(0.8), radius: 4)
            }
            .frame(width: 16, height: 16)
            Text(text).font(.system(size: 12, weight: .semibold)).foregroundStyle(.white.opacity(0.92)).lineLimit(1)
        }
        .padding(.vertical, 6)
        .padding(.horizontal, 12)
        .background(color.opacity(0.10), in: Capsule())
        .overlay(Capsule().strokeBorder(color.opacity(0.30)))
        .onAppear(perform: restartPulse)
        .onChange(of: state) { restartPulse() }
    }

    private func restartPulse() {
        pulse = false
        guard pulses, !reduceMotion else { return }
        withAnimation(.easeOut(duration: 1.6).repeatForever(autoreverses: false)) { pulse = true }
    }
}
