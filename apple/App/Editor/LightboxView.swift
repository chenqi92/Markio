import MarkioText
import SwiftUI

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 正文图片点开看大图：支持双指/滚轮/双击缩放、拖动，多张图左右方向键切换。
struct LightboxView: View {
    let editor: Editor
    let initialTarget: String
    let onClose: () -> Void

    @Environment(\.skin) private var skin
    @State private var targets: [String] = []
    @State private var index = 0
    @State private var image: PlatformImage?
    @State private var scale: CGFloat = 1
    @State private var steadyScale: CGFloat = 1
    @State private var offset: CGSize = .zero
    @State private var steadyOffset: CGSize = .zero
    @FocusState private var isFocused: Bool

    private var currentTarget: String {
        guard targets.indices.contains(index) else { return initialTarget }
        return targets[index]
    }

    var body: some View {
        ZStack {
            Color.black.opacity(0.84)
                .ignoresSafeArea()
                .onTapGesture(perform: close)

            if let image {
                platformImage(image)
                    .resizable()
                    .scaledToFit()
                    .scaleEffect(scale)
                    .offset(offset)
                    .padding(28)
                    .gesture(magnifyGesture.simultaneously(with: dragGesture))
                    .onTapGesture(count: 2, perform: toggleZoom)
                    #if os(macOS)
                    .overlay {
                        WheelZoomCatcher { delta in
                            let next = min(6, max(1, scale * (1 + delta * 0.015)))
                            scale = next
                            steadyScale = next
                            if next <= 1.01 {
                                offset = .zero
                                steadyOffset = .zero
                            }
                        }
                    }
                    #endif
            } else {
                ProgressView()
                    .tint(.white)
            }

            controls
        }
        .focusable()
        .focused($isFocused)
        .focusEffectDisabled()
        .onKeyPress(.escape) {
            close()
            return .handled
        }
        .onKeyPress(.leftArrow) {
            step(-1)
            return .handled
        }
        .onKeyPress(.rightArrow) {
            step(1)
            return .handled
        }
        .onAppear {
            prepareTargets()
            isFocused = true
        }
        .task(id: currentTarget) {
            resetTransform()
            image = await editor.pictures.fullImage(currentTarget)
        }
    }

    @ViewBuilder
    private func platformImage(_ img: PlatformImage) -> Image {
        #if os(macOS)
        Image(nsImage: img)
        #else
        Image(uiImage: img)
        #endif
    }

    private var controls: some View {
        ZStack {
            VStack {
                HStack {
                    if targets.count > 1 {
                        Text("\(index + 1) / \(targets.count)")
                            .font(skin.font(.ui, 13).monospacedDigit())
                            .foregroundStyle(.white.opacity(0.85))
                            .padding(.horizontal, 10)
                            .padding(.vertical, 5)
                            .background(.black.opacity(0.45), in: .capsule)
                    }
                    Spacer()
                    circleButton("xmark", label: "关闭", action: close)
                }
                .padding(16)
                Spacer()
            }

            if targets.count > 1 {
                HStack {
                    circleButton("chevron.left", label: "上一张") { step(-1) }
                        .disabled(index == 0)
                        .opacity(index == 0 ? 0.3 : 1)
                    Spacer()
                    circleButton("chevron.right", label: "下一张") { step(1) }
                        .disabled(index >= targets.count - 1)
                        .opacity(index >= targets.count - 1 ? 0.3 : 1)
                }
                .padding(.horizontal, 16)
            }
        }
    }

    private func circleButton(_ symbol: String, label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 36, height: 36)
                .background(.black.opacity(0.5), in: .circle)
                .contentShape(.circle)
        }
        .buttonStyle(.plain)
        .pointerHover(cornerRadius: 18, wash: .white.opacity(0.16))
        .accessibilityLabel(label)
    }

    private var magnifyGesture: some Gesture {
        MagnifyGesture()
            .onChanged { value in
                scale = min(6, max(1, steadyScale * value.magnification))
            }
            .onEnded { _ in
                steadyScale = scale
                if scale <= 1.01 {
                    Motion.run(Motion.quick) {
                        scale = 1
                        steadyScale = 1
                        offset = .zero
                        steadyOffset = .zero
                    }
                }
            }
    }

    private var dragGesture: some Gesture {
        DragGesture()
            .onChanged { value in
                guard scale > 1.01 else { return }
                offset = CGSize(
                    width: steadyOffset.width + value.translation.width,
                    height: steadyOffset.height + value.translation.height
                )
            }
            .onEnded { _ in
                steadyOffset = offset
            }
    }

    private func toggleZoom() {
        Motion.run(Motion.quick) {
            if scale > 1.05 {
                resetTransform()
            } else {
                scale = 2
                steadyScale = 2
            }
        }
    }

    private func resetTransform() {
        scale = 1
        steadyScale = 1
        offset = .zero
        steadyOffset = .zero
    }

    private func prepareTargets() {
        let parsed = analyze(editor.draft.text).links
            .filter { ($0.kind == .image || $0.kind == .embed) && !$0.target.isEmpty && !$0.target.lowercased().hasSuffix(".svg") }
            .map(\.target)
        var unique: [String] = []
        for t in parsed where !unique.contains(t) {
            unique.append(t)
        }
        if !unique.contains(initialTarget) {
            unique.insert(initialTarget, at: 0)
        }
        targets = unique
        index = unique.firstIndex(of: initialTarget) ?? 0
    }

    private func step(_ delta: Int) {
        let next = index + delta
        guard targets.indices.contains(next) else { return }
        Motion.run(Motion.quick) {
            index = next
        }
    }

    private func close() {
        Motion.run(Motion.quick) {
            onClose()
        }
    }
}

#if os(macOS)
private struct WheelZoomCatcher: NSViewRepresentable {
    let onZoom: (CGFloat) -> Void

    final class Catcher: NSView {
        var onZoom: (CGFloat) -> Void = { _ in }
        override func hitTest(_ point: NSPoint) -> NSView? {
            switch NSApp.currentEvent?.type {
            case .scrollWheel: super.hitTest(point)
            default: nil
            }
        }
        override func scrollWheel(with event: NSEvent) {
            if abs(event.scrollingDeltaY) > 0.1 {
                onZoom(event.scrollingDeltaY)
            } else {
                super.scrollWheel(with: event)
            }
        }
    }

    func makeNSView(context: Context) -> Catcher { Catcher() }
    func updateNSView(_ view: Catcher, context: Context) { view.onZoom = onZoom }
}
#endif
