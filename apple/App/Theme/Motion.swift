import SwiftUI

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 全应用唯一的动画门禁：
/// - 减弱动态效果开启时：不移动、不缩放，只留 0.15 秒淡入淡出，滚动直接到位。
/// - 正常动画时长严格落在 0.12 至 0.42 秒之间，随时可被打断。
@MainActor
enum Motion {
    static let hover: Double = 0.12
    static let flashIn: Double = 0.12
    static let fade: Double = 0.15
    static let image: Double = 0.18
    static let quick: Double = 0.20
    static let open: Double = 0.28
    static let list: Double = 0.28
    static let jump: Double = 0.32
    static let flashHold: Double = 0.90
    static let flashOut: Double = 0.40
    static let theme: Double = 0.42

    /// 供单测强制开关减弱动态效果。
    static var overrideReduced: Bool?

    static var isReduced: Bool {
        if let overrideReduced { return overrideReduced }
        #if os(macOS)
        return NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        #else
        return UIAccessibility.isReduceMotionEnabled
        #endif
    }

    static var allowsScrollAnimation: Bool { !isReduced }

    static func clamped(_ duration: Double) -> Double {
        min(0.42, max(0.12, duration))
    }

    static func curve(_ duration: Double = open, snappy: Bool = true) -> Animation {
        if isReduced { return .easeOut(duration: fade) }
        let d = clamped(duration)
        return snappy ? .snappy(duration: d) : .easeInOut(duration: d)
    }

    static func run(_ duration: Double = open, snappy: Bool = true, _ body: () -> Void) {
        withAnimation(curve(duration, snappy: snappy), body)
    }

    /// 减弱动态效果时位移归零。
    static func offset(_ distance: CGFloat) -> CGFloat {
        isReduced ? 0 : distance
    }

    /// 减弱动态效果时缩放归一。
    static func scale(_ ratio: CGFloat) -> CGFloat {
        isReduced ? 1 : ratio
    }

    /// 桌面与平板从书架打开文集列表：减弱动态效果只淡入淡出，否则从左 12 点处移入。
    static var bookListTransition: AnyTransition {
        if isReduced { return .opacity }
        return .asymmetric(
            insertion: .offset(x: -12).combined(with: .opacity),
            removal: .opacity
        )
    }

    /// 顶栏/底栏小条进出：减弱动态效果时只淡入淡出。
    static func edgeTransition(_ edge: Edge) -> AnyTransition {
        if isReduced { return .opacity }
        return .move(edge: edge).combined(with: .opacity)
    }

    /// 跳转落点三段高亮：0.12 秒亮起、停 0.9 秒、0.4 秒退掉（减弱动态效果时首尾各 0.15 秒）。可随时取消。
    static func runFlash(
        setAlpha: @escaping @MainActor (CGFloat) -> Void,
        onRemove: @escaping @MainActor () -> Void
    ) -> Task<Void, Never> {
        let inDur = isReduced ? fade : flashIn
        let holdDur = flashHold
        let outDur = isReduced ? fade : flashOut
        return Task { @MainActor in
            defer { onRemove() }
            await animateScalar(from: 0, to: 1, duration: inDur, apply: setAlpha)
            if Task.isCancelled { return }
            try? await Task.sleep(for: .milliseconds(Int(holdDur * 1000)))
            if Task.isCancelled { return }
            await animateScalar(from: 1, to: 0, duration: outDur, apply: setAlpha)
        }
    }

    /// 平滑插值（用于最后 0.6 屏滚动与闪烁透明度），每帧检查取消。
    static func animateScalar(
        from start: CGFloat,
        to end: CGFloat,
        duration: Double,
        easeOut: Bool = true,
        apply: @escaping @MainActor (CGFloat) -> Void
    ) async {
        guard duration > 0 else {
            apply(end)
            return
        }
        let began = ContinuousClock.now
        let total = Duration.milliseconds(Int((duration * 1000).rounded()))
        apply(start)
        while !Task.isCancelled {
            let elapsed = ContinuousClock.now - began
            let raw = Double(elapsed.components.seconds) + Double(elapsed.components.attoseconds) / 1e18
            let t = min(1, max(0, raw / duration))
            let eased = easeOut ? (1 - pow(1 - t, 3)) : t
            apply(start + (end - start) * CGFloat(eased))
            if t >= 1 || elapsed >= total { break }
            try? await Task.sleep(for: .milliseconds(16))
        }
        if !Task.isCancelled { apply(end) }
    }
}

extension View {
    /// 统一受控的状态变化动画，替代散落的 `.animation(...)`。
    @MainActor
    func motion<V: Equatable>(_ duration: Double = Motion.open, snappy: Bool = true, value: V) -> some View {
        animation(Motion.curve(duration, snappy: snappy), value: value)
    }

    /// 指针移上去时 0.12 秒反馈底色。
    @MainActor
    func pointerHover(cornerRadius: CGFloat = 7, wash: Color) -> some View {
        modifier(PointerHoverModifier(cornerRadius: cornerRadius, wash: wash))
    }
}

private struct PointerHoverModifier: ViewModifier {
    let cornerRadius: CGFloat
    let wash: Color
    @State private var isHovered = false

    func body(content: Content) -> some View {
        content
            .background {
                RoundedRectangle(cornerRadius: cornerRadius)
                    .fill(isHovered ? wash : .clear)
            }
            .onHover { over in
                Motion.run(Motion.hover) { isHovered = over }
            }
    }
}
