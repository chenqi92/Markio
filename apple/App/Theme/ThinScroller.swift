#if os(macOS)
import AppKit
import SwiftUI

/// 极细悬浮滚动条：不画底槽，平时 3pt 细胶囊，悬停或拖动时微展至 5pt，外接鼠标或远程桌面也不退回 16pt 传统粗轨。
final class ThinScroller: NSScroller {
    override class var isCompatibleWithOverlayScrollers: Bool { true }

    override class func scrollerWidth(for controlSize: NSControl.ControlSize, scrollerStyle: NSScroller.Style) -> CGFloat { 8 }

    var tintInk: NSColor? {
        didSet {
            if tintInk != oldValue { needsDisplay = true }
        }
    }

    private var isHovered = false
    private var isDraggingKnob = false
    private var hoverArea: NSTrackingArea?

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        scrollerStyle = .overlay
        controlSize = .small
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hoverArea { removeTrackingArea(hoverArea) }
        let area = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: nil)
        addTrackingArea(area)
        hoverArea = area
    }

    override func mouseEntered(with event: NSEvent) {
        isHovered = true
        needsDisplay = true
    }

    override func mouseExited(with event: NSEvent) {
        isHovered = false
        needsDisplay = true
    }

    override func trackKnob(with event: NSEvent) {
        isDraggingKnob = true
        needsDisplay = true
        defer {
            isDraggingKnob = false
            needsDisplay = true
        }
        super.trackKnob(with: event)
    }

    override func drawKnobSlot(in slotRect: NSRect, highlight flag: Bool) {
        // 不画灰色底槽，保持通透悬浮。
    }

    override func drawKnob() {
        let knob = rect(for: .knob)
        guard knob.width > 0, knob.height > 0 else { return }
        let isVertical = bounds.height >= bounds.width
        let active = isHovered || isDraggingKnob
        let thick: CGFloat = active ? 5.0 : 3.0
        let edge: CGFloat = active ? 1.5 : 2.0
        let pill: NSRect
        if isVertical {
            let h = min(max(22, knob.height - 4), max(8, bounds.height - 4))
            let y = min(max(2, knob.minY + 2), max(2, bounds.height - h - 2))
            pill = NSRect(x: max(0, bounds.maxX - thick - edge), y: y, width: thick, height: h)
        } else {
            let w = min(max(22, knob.width - 4), max(8, bounds.width - 4))
            let x = min(max(2, knob.minX + 2), max(2, bounds.width - w - 2))
            pill = NSRect(x: x, y: max(0, bounds.maxY - thick - edge), width: w, height: thick)
        }
        let alpha: CGFloat = isDraggingKnob ? 0.58 : (isHovered ? 0.45 : 0.28)
        let base = tintInk ?? NSColor.labelColor
        base.withAlphaComponent(alpha).setFill()
        NSBezierPath(roundedRect: pill, xRadius: thick / 2, yRadius: thick / 2).fill()
    }
}

/// 锁定 `.overlay` 悬浮样式与极细滑块的滚动容器，供排版与源码视图直接复用。
final class OverlayScrollView: NSScrollView {
    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        installThinScrollers(tint: nil)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    override var scrollerStyle: NSScroller.Style {
        get { .overlay }
        set { super.scrollerStyle = .overlay }
    }

    func applyScrollerTint(_ color: NSColor?) {
        installThinScrollers(tint: color)
    }

    fileprivate func installThinScrollers(tint: NSColor?) {
        if !(verticalScroller is ThinScroller) {
            verticalScroller = ThinScroller(frame: .zero)
        }
        if !(horizontalScroller is ThinScroller) {
            horizontalScroller = ThinScroller(frame: .zero)
        }
        (verticalScroller as? ThinScroller)?.tintInk = tint
        (horizontalScroller as? ThinScroller)?.tintInk = tint
        autohidesScrollers = true
        super.scrollerStyle = .overlay
    }
}

/// 把当前窗口内由 SwiftUI `ScrollView` / `List` 生成的 `NSScrollView` 也统一收细为 `.overlay` + `ThinScroller`。
struct WindowScrollerTamer: NSViewRepresentable {
    let ink: NSColor

    func makeNSView(context: Context) -> Probe {
        let probe = Probe()
        probe.ink = ink
        return probe
    }

    func updateNSView(_ probe: Probe, context: Context) {
        guard probe.ink != ink else { return }
        probe.ink = ink
        probe.tameWindow()
    }

    final class Probe: NSView {
        var ink: NSColor = .secondaryLabelColor

        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func viewWillMove(toWindow newWindow: NSWindow?) {
            if newWindow == nil { NotificationCenter.default.removeObserver(self) }
            super.viewWillMove(toWindow: newWindow)
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            NotificationCenter.default.removeObserver(self)
            guard window != nil else { return }
            let center = NotificationCenter.default
            center.addObserver(self, selector: #selector(scrollerStyleChanged), name: NSScroller.preferredScrollerStyleDidChangeNotification, object: nil)
            center.addObserver(self, selector: #selector(scrollWillStart(_:)), name: NSScrollView.willStartLiveScrollNotification, object: nil)
            DispatchQueue.main.async { [weak self] in
                self?.tameWindow()
            }
        }

        deinit {
            NotificationCenter.default.removeObserver(self)
        }

        @objc private func scrollerStyleChanged() {
            tameWindow()
        }

        @objc private func scrollWillStart(_ note: Notification) {
            guard let scroll = note.object as? NSScrollView, scroll.window === window else { return }
            Self.tame(scroll, ink: ink)
        }

        func tameWindow() {
            guard let root = window?.contentView else { return }
            Self.walk(root, ink: ink)
        }

        private static func walk(_ view: NSView, ink: NSColor) {
            if let scroll = view as? NSScrollView {
                tame(scroll, ink: ink)
            }
            for child in view.subviews {
                walk(child, ink: ink)
            }
        }

        private static func tame(_ scroll: NSScrollView, ink: NSColor) {
            if let overlay = scroll as? OverlayScrollView {
                overlay.applyScrollerTint(ink)
                return
            }
            if scroll.hasVerticalScroller {
                if !(scroll.verticalScroller is ThinScroller) {
                    scroll.verticalScroller = ThinScroller(frame: .zero)
                }
                (scroll.verticalScroller as? ThinScroller)?.tintInk = ink
            }
            if scroll.hasHorizontalScroller {
                if !(scroll.horizontalScroller is ThinScroller) {
                    scroll.horizontalScroller = ThinScroller(frame: .zero)
                }
                (scroll.horizontalScroller as? ThinScroller)?.tintInk = ink
            }
            scroll.autohidesScrollers = true
            scroll.scrollerStyle = .overlay
        }
    }
}
#endif
