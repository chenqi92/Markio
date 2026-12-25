import Observation
import SwiftUI

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 换主题或切换明暗时：先把旧画面截下来盖在顶上，从点击处以 0.42 秒圆形晕开新主题，正好遮住底下长文重排；
/// 减弱动态效果开启时改为 0.15 秒淡出旧画面。
@MainActor @Observable
final class ThemeTransitioner {
    struct Snapshot: Identifiable {
        let id = UUID()
        let image: PlatformImage
        let origin: CGPoint
        let size: CGSize
    }

    private(set) var active: Snapshot?
    private(set) var progress: CGFloat = 0
    private var running: Task<Void, Never>?

    func switchTheme(at globalPoint: CGPoint?, apply: () -> Void) {
        guard let captured = Self.captureWindow(tapHint: globalPoint) else {
            apply()
            return
        }
        running?.cancel()
        active = captured
        progress = 0
        apply()
        let duration = Motion.isReduced ? Motion.fade : Motion.theme
        let token = captured.id
        running = Task { @MainActor [weak self] in
            // 让新主题先完成首帧排版，旧截图稳稳盖在上面不露白。
            try? await Task.sleep(for: .milliseconds(16))
            await Motion.animateScalar(from: 0, to: 1, duration: duration, easeOut: true) { value in
                guard let self, self.active?.id == token else { return }
                self.progress = value
            }
            guard let self, self.active?.id == token else { return }
            self.active = nil
            self.progress = 0
        }
    }

    private static func captureWindow(tapHint: CGPoint?) -> Snapshot? {
        #if os(macOS)
        let window = NSApp.keyWindow ?? NSApp.mainWindow ?? NSApp.windows.first(where: \.isVisible)
        guard let window, let contentView = window.contentView, contentView.bounds.width > 10, contentView.bounds.height > 10 else {
            return nil
        }
        let bounds = contentView.bounds
        guard let rep = contentView.bitmapImageRepForCachingDisplay(in: bounds) else { return nil }
        contentView.cacheDisplay(in: bounds, to: rep)
        let img = NSImage(size: bounds.size)
        img.addRepresentation(rep)
        let mouseInWindow = window.mouseLocationOutsideOfEventStream
        let localInView = contentView.convert(mouseInWindow, from: nil)
        let yTopDown = contentView.isFlipped ? localInView.y : (bounds.height - localInView.y)
        let center = tapHint ?? CGPoint(
            x: min(max(0, localInView.x), bounds.width),
            y: min(max(0, yTopDown), bounds.height)
        )
        return Snapshot(image: img, origin: center, size: bounds.size)
        #else
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        let window = scenes.flatMap(\.windows).first(where: \.isKeyWindow) ?? scenes.flatMap(\.windows).first
        guard let window, window.bounds.width > 10, window.bounds.height > 10 else { return nil }
        let bounds = window.bounds
        let renderer = UIGraphicsImageRenderer(bounds: bounds)
        let img = renderer.image { _ in
            window.drawHierarchy(in: bounds, afterScreenUpdates: false)
        }
        let center = tapHint ?? CGPoint(x: bounds.midX, y: bounds.midY)
        return Snapshot(image: img, origin: center, size: bounds.size)
        #endif
    }
}

/// 挂在根视图上的旧主题遮罩层：奇偶填充挖出一个从点击点扩大的圆孔。
struct ThemeRevealOverlay: View {
    let transitioner: ThemeTransitioner

    var body: some View {
        if let snap = transitioner.active {
            GeometryReader { geo in
                let size = geo.size
                let maxR = Self.maxRadius(from: snap.origin, in: size)
                snapshotImage(snap.image)
                    .frame(width: size.width, height: size.height)
                    .opacity(Motion.isReduced ? Double(1 - transitioner.progress) : 1)
                    .mask {
                        if Motion.isReduced {
                            Rectangle()
                        } else {
                            ThemeCutoutShape(center: snap.origin, radius: maxR * transitioner.progress)
                                .fill(style: FillStyle(eoFill: true))
                        }
                    }
            }
            .ignoresSafeArea()
            .allowsHitTesting(false)
        }
    }

    private static func maxRadius(from p: CGPoint, in size: CGSize) -> CGFloat {
        let d1 = hypot(p.x, p.y)
        let d2 = hypot(size.width - p.x, p.y)
        let d3 = hypot(p.x, size.height - p.y)
        let d4 = hypot(size.width - p.x, size.height - p.y)
        return max(max(d1, d2), max(d3, d4)) + 4
    }

    @ViewBuilder
    private func snapshotImage(_ img: PlatformImage) -> some View {
        #if os(macOS)
        Image(nsImage: img).resizable()
        #else
        Image(uiImage: img).resizable()
        #endif
    }
}

private struct ThemeCutoutShape: Shape {
    var center: CGPoint
    var radius: CGFloat

    func path(in rect: CGRect) -> Path {
        var p = Path()
        p.addRect(rect)
        if radius > 0.5 {
            p.addEllipse(in: CGRect(x: center.x - radius, y: center.y - radius, width: radius * 2, height: radius * 2))
        }
        return p
    }
}

extension EnvironmentValues {
    @Entry var themeTransitioner: ThemeTransitioner?
}
