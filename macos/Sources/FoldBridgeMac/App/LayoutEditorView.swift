import AppKit
import SwiftUI

/// The desk-layout editor: the real Mac displays with their wallpapers, and the phone as a
/// tile that can be dragged to any display edge, where it snaps into place.
struct LayoutEditorView: View {
    @ObservedObject var model: AppModel
    @State private var dragCenter: CGPoint?
    @State private var dragTarget: LayoutCanvas.Placement?
    @State private var hoveredDisplay: String?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        GeometryReader { proxy in
            let canvas = LayoutCanvas(displays: model.displays, size: proxy.size, phoneAspect: model.phoneAspect)
            ZStack(alignment: .topLeading) {
                DotGrid()

                ForEach(model.displays, id: \.id) { display in
                    let rect = canvas.rect(for: display)
                    DisplayTile(
                        display: display,
                        wallpaper: model.wallpapers[display.id],
                        notched: model.notchedDisplays.contains(display.id),
                        selected: display.id == model.placement?.displayID,
                        hovered: hoveredDisplay == display.id,
                        dimmed: model.controlOnPhone)
                        .frame(width: rect.width, height: rect.height)
                        .position(x: rect.midX, y: rect.midY)
                        .onHover { hoveredDisplay = $0 ? display.id : nil }
                        .onTapGesture {
                            // Clicking a display moves the phone to the same side of that display.
                            model.actions.setLayout(display.id, model.placement?.edge ?? .right)
                        }
                        .help("\(display.name) · \(display.bounds.width) × \(display.bounds.height)")
                }

                if let placement = dragTarget ?? model.placement {
                    EdgeGlow(canvas: canvas, placement: placement, strong: dragTarget != nil)
                    if let bridge = model.bridgeDisplay, dragTarget == nil {
                        EdgeGlow(canvas: canvas, placement: .init(displayID: bridge.id, edge: placement.edge.opposite), strong: false)
                    }
                }

                if let target = dragTarget, let ghost = canvas.phoneRect(target) {
                    RoundedRectangle(cornerRadius: ghost.width * 0.24, style: .continuous)
                        .strokeBorder(FB.accent.opacity(0.9), style: StrokeStyle(lineWidth: 1.5, dash: [5, 4]))
                        .background(FB.accent.opacity(0.10), in: RoundedRectangle(cornerRadius: ghost.width * 0.24, style: .continuous))
                        .frame(width: ghost.width, height: ghost.height)
                        .position(x: ghost.midX, y: ghost.midY)
                        .transition(.opacity)
                }

                if let placement = model.placement, let home = canvas.phoneRect(placement) {
                    let center = dragCenter ?? CGPoint(x: home.midX, y: home.midY)
                    let landscape = LayoutCanvas.isLandscape((dragTarget ?? placement).edge)
                    PhoneTile(
                        connected: model.status.state == .active,
                        inControl: model.controlOnPhone,
                        lifted: dragCenter != nil,
                        landscape: landscape)
                        .frame(width: canvas.phoneSize.width, height: canvas.phoneSize.height)
                        .rotationEffect(.degrees(landscape ? -90 : 0))
                        .frame(width: landscape ? canvas.phoneSize.height : canvas.phoneSize.width,
                               height: landscape ? canvas.phoneSize.width : canvas.phoneSize.height)
                        .position(center)
                        .gesture(
                            DragGesture(minimumDistance: 2, coordinateSpace: .named("desk"))
                                .onChanged { value in
                                    dragCenter = CGPoint(x: home.midX + value.translation.width, y: home.midY + value.translation.height)
                                    let target = canvas.nearestPlacement(to: dragCenter!)
                                    if target != dragTarget {
                                        withAnimation(reduceMotion ? nil : .easeOut(duration: 0.15)) { dragTarget = target }
                                    }
                                }
                                .onEnded { _ in
                                    let target = dragTarget
                                    withAnimation(reduceMotion ? nil : .spring(response: 0.38, dampingFraction: 0.72)) {
                                        if let target { model.actions.setLayout(target.displayID, target.edge) }
                                        dragCenter = nil
                                        dragTarget = nil
                                    }
                                })
                        .onHover { inside in
                            if inside { NSCursor.openHand.push() } else { NSCursor.pop() }
                        }
                        .help("Drag the phone to any edge of any display")
                        .accessibilityLabel("Phone position")
                        .accessibilityValue(positionDescription)
                        .accessibilityAdjustableAction { direction in
                            cycleEdge(forward: direction == .increment)
                        }
                }
            }
            .coordinateSpace(name: "desk")
            .animation(reduceMotion ? nil : .spring(response: 0.4, dampingFraction: 0.8), value: model.placement)
        }
        .frame(height: 340)
        .background(Color.black.opacity(0.22), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(FB.stroke))
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
    }

    var positionDescription: String {
        guard let display = model.selectedDisplay, let edge = model.placement?.edge else { return "Not placed" }
        return "\(edge.title) of \(display.name)"
    }

    private func cycleEdge(forward: Bool) {
        guard let placement = model.placement else { return }
        let edges = HandoffEdge.allCases
        let index = edges.firstIndex(of: placement.edge) ?? 0
        let next = edges[(index + (forward ? 1 : edges.count - 1)) % edges.count]
        model.actions.setLayout(placement.displayID, next)
    }
}

private struct DotGrid: View {
    var body: some View {
        Canvas { context, size in
            let spacing: CGFloat = 18
            var y: CGFloat = spacing / 2
            while y < size.height {
                var x: CGFloat = spacing / 2
                while x < size.width {
                    context.fill(Path(ellipseIn: CGRect(x: x - 0.8, y: y - 0.8, width: 1.6, height: 1.6)), with: .color(.white.opacity(0.07)))
                    x += spacing
                }
                y += spacing
            }
        }
        .allowsHitTesting(false)
    }
}

private struct DisplayTile: View {
    var display: DesktopDisplay
    var wallpaper: NSImage?
    var notched: Bool
    var selected: Bool
    var hovered: Bool
    var dimmed: Bool

    var body: some View {
        GeometryReader { proxy in
            let size = proxy.size
            let menuHeight = max(3, size.height * 0.045)
            ZStack(alignment: .top) {
                Group {
                    if let wallpaper {
                        Image(nsImage: wallpaper).resizable().aspectRatio(contentMode: .fill)
                    } else {
                        LinearGradient(colors: [Color(red: 0.16, green: 0.20, blue: 0.36), Color(red: 0.30, green: 0.18, blue: 0.42)],
                                       startPoint: .topLeading, endPoint: .bottomTrailing)
                    }
                }
                .frame(width: size.width, height: size.height)
                .clipped()

                Color.black.opacity(dimmed ? 0.5 : 0.10)

                // Menu bar, with the MacBook camera notch where the screen has one.
                ZStack(alignment: .top) {
                    Rectangle().fill(.black.opacity(0.35)).frame(height: menuHeight)
                    if notched {
                        UnevenRoundedRectangle(bottomLeadingRadius: menuHeight * 0.6, bottomTrailingRadius: menuHeight * 0.6)
                            .fill(.black)
                            .frame(width: size.width * 0.14, height: menuHeight * 1.1)
                    }
                }

                VStack(alignment: .leading, spacing: 1) {
                    Text(display.name).font(.system(size: 10.5, weight: .semibold)).lineLimit(1)
                    Text("\(display.bounds.width) × \(display.bounds.height)" + (display.isPrimary ? " · Main" : ""))
                        .font(.system(size: 9.5, weight: .medium)).foregroundStyle(.white.opacity(0.7))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 7)
                .padding(.vertical, 4)
                .background(.black.opacity(0.45), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
                .padding(7)
            }
            .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .strokeBorder(selected ? FB.accent.opacity(0.95) : .white.opacity(hovered ? 0.4 : 0.2), lineWidth: selected ? 1.5 : 1))
            .shadow(color: .black.opacity(0.45), radius: 14, y: 6)
            .overlay(alignment: .bottom) {
                if display.isBuiltin {
                    // A slim base under the built-in display reads instantly as "MacBook".
                    Capsule()
                        .fill(LinearGradient(colors: [.white.opacity(0.35), .white.opacity(0.12)], startPoint: .top, endPoint: .bottom))
                        .frame(width: size.width * 1.08, height: 4)
                        .offset(y: 6)
                }
            }
        }
        .contentShape(Rectangle())
        .animation(.easeOut(duration: 0.25), value: dimmed)
    }
}

private struct PhoneTile: View {
    var connected: Bool
    var inControl: Bool
    var lifted: Bool
    var landscape = false
    @State private var breathe = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        GeometryReader { proxy in
            let w = proxy.size.width, h = proxy.size.height
            ZStack {
                RoundedRectangle(cornerRadius: w * 0.24, style: .continuous).fill(Color(white: 0.05))
                RoundedRectangle(cornerRadius: w * 0.19, style: .continuous)
                    .fill(LinearGradient(
                        colors: [FB.accent.opacity(inControl ? 1 : connected ? 0.75 : 0.35), FB.violet.opacity(inControl ? 0.95 : connected ? 0.65 : 0.3)],
                        startPoint: .topLeading, endPoint: .bottomTrailing))
                    .padding(2.5)
                Capsule().fill(.black).frame(width: w * 0.3, height: 3.5).position(x: w / 2, y: 8)
                if inControl {
                    Image(systemName: "cursorarrow")
                        .font(.system(size: 13, weight: .bold))
                        .foregroundStyle(.white)
                        .shadow(color: .black.opacity(0.4), radius: 2)
                        .offset(x: 2, y: 2)
                        .rotationEffect(.degrees(landscape ? 90 : 0))
                        .transition(.scale.combined(with: .opacity))
                } else {
                    Image(systemName: connected ? "dot.radiowaves.left.and.right" : "iphone.slash")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(.white.opacity(connected ? 0.85 : 0.5))
                }
                Capsule().fill(.white.opacity(0.35)).frame(width: w * 0.36, height: 2).position(x: w / 2, y: h - 5)
            }
            .overlay(RoundedRectangle(cornerRadius: w * 0.24, style: .continuous).strokeBorder(.white.opacity(0.3), lineWidth: 1))
        }
        .shadow(color: FB.accent.opacity(inControl ? 0.85 : connected ? (breathe ? 0.5 : 0.25) : 0.1), radius: inControl ? 20 : 10)
        .shadow(color: .black.opacity(lifted ? 0.55 : 0.35), radius: lifted ? 16 : 8, y: lifted ? 10 : 4)
        .scaleEffect(lifted ? 1.08 : 1)
        .animation(.spring(response: 0.3, dampingFraction: 0.7), value: lifted)
        .animation(.easeOut(duration: 0.25), value: inControl)
        .onAppear {
            guard !reduceMotion else { return }
            withAnimation(.easeInOut(duration: 2.2).repeatForever(autoreverses: true)) { breathe = true }
        }
    }
}

/// A glowing strip on the edge the pointer crosses, with a slow shimmer toward the phone.
private struct EdgeGlow: View {
    var canvas: LayoutCanvas
    var placement: LayoutCanvas.Placement
    var strong: Bool
    @State private var phase: CGFloat = 0
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        if let segment = canvas.edgeSegment(placement) {
            let inset: CGFloat = 10
            let horizontal = segment.start.y == segment.end.y
            let start = horizontal ? CGPoint(x: segment.start.x + inset, y: segment.start.y) : CGPoint(x: segment.start.x, y: segment.start.y + inset)
            let end = horizontal ? CGPoint(x: segment.end.x - inset, y: segment.end.y) : CGPoint(x: segment.end.x, y: segment.end.y - inset)
            let line = Path { path in path.move(to: start); path.addLine(to: end) }
            ZStack {
                line.stroke(FB.accent.opacity(strong ? 0.7 : 0.45), style: StrokeStyle(lineWidth: 9, lineCap: .round)).blur(radius: 6)
                line.stroke(FB.gradient, style: StrokeStyle(lineWidth: 3, lineCap: .round))
                line.stroke(.white.opacity(0.85), style: StrokeStyle(lineWidth: 1.5, lineCap: .round, dash: [2, 14], dashPhase: phase))
            }
            .allowsHitTesting(false)
            .onAppear {
                guard !reduceMotion else { return }
                withAnimation(.linear(duration: 1.4).repeatForever(autoreverses: false)) { phase = -32 }
            }
        }
    }
}
