import SwiftUI

/// 盖在文字上面、标出找到的地方的一层。只画看得见的，几万处也不慢。
final class Marks: PlatformView {
    private(set) var ranges: [Range<Int>] = []
    private var now: Int?
    private var boxes: [(box: CGRect, isNow: Bool)] = []
    private var skin: Skin?

    init() {
        super.init(frame: .zero)
        #if os(iOS)
        (backgroundColor, isOpaque, isUserInteractionEnabled, contentMode) = (.clear, false, false, .redraw)
        #endif
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    #if os(macOS)
    override var isFlipped: Bool { true }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func isAccessibilityElement() -> Bool { false }
    #endif

    func set(_ ranges: [Range<Int>], now: Int?, skin: Skin) { (self.ranges, self.now, self.skin) = (ranges, now, skin) }

    /// 铺在 `sight` 这一片上。`seen` 是这一片里有哪几个字，`boxes` 给出一段字占着哪几块，都从视图左上角量起。
    func lay(over sight: CGRect, seen: Range<Int>, _ boxes: (Range<Int>) -> [CGRect]) {
        let wasEmpty = self.boxes.isEmpty
        self.boxes = []
        if !ranges.isEmpty {
            var (low, high) = (0, ranges.count)
            while low < high {
                let middle = (low + high) / 2
                if ranges[middle].upperBound < seen.lowerBound { low = middle + 1 } else { high = middle }
            }
            for index in low..<ranges.count {
                if ranges[index].lowerBound > seen.upperBound { break }
                for box in boxes(ranges[index]) { self.boxes.append((box.offsetBy(dx: -sight.minX, dy: -sight.minY), index == now)) }
            }
        }
        if frame != sight { frame = sight }
        if wasEmpty && self.boxes.isEmpty { return }
        #if os(macOS)
        needsDisplay = true
        #else
        setNeedsDisplay()
        #endif
    }

    /// 跳过去的那一处亮一下再淡掉，眼睛才找得到。
    func flash(_ boxes: [CGRect], _ skin: Skin) {
        guard let superview, let first = boxes.first else { return }
        let area = boxes.reduce(first) { $0.union($1) }.insetBy(dx: -4, dy: -4), light = Marks()
        light.frame = area
        light.skin = skin
        light.boxes = boxes.map { ($0.offsetBy(dx: -area.minX, dy: -area.minY), true) }
        superview.addSubview(light)
        #if os(macOS)
        NSAnimationContext.runAnimationGroup { step in
            (step.duration, step.timingFunction) = (1.1, CAMediaTimingFunction(name: .easeIn))
            light.animator().alphaValue = 0
        } completionHandler: { MainActor.assumeIsolated { light.removeFromSuperview() } }
        #else
        UIView.animate(withDuration: 0.8, delay: 0.3, options: [.curveEaseIn, .allowUserInteraction]) { light.alpha = 0 } completion: { _ in light.removeFromSuperview() }
        #endif
    }

    override func draw(_ rect: CGRect) {
        guard let skin else { return }
        for (box, isNow) in boxes {
            let shape = PlatformBezier(roundedRect: box.insetBy(dx: -1, dy: 1), radius: 3)
            skin.platformColor(.accent).withAlphaComponent(isNow ? 0.32 : 0.14).setFill()
            shape.fill()
            guard isNow else { continue }
            skin.platformColor(.accent).setStroke()
            shape.lineWidth = 1.5
            shape.stroke()
        }
    }
}

private extension PlatformBezier {
    convenience init(roundedRect box: CGRect, radius: CGFloat) {
        #if os(macOS)
        self.init(roundedRect: box, xRadius: radius, yRadius: radius)
        #else
        self.init(roundedRect: box, cornerRadius: radius)
        #endif
    }
}
