import SwiftUI

/// 盖在文字上面、标出找到的地方的一层。只画看得见的，几万处也不慢。
final class Marks: PlatformView {
    private(set) var ranges: [Range<Int>] = []
    private var now: Int?
    private var boxes: [(box: CGRect, isNow: Bool)] = []
    private var skin: Skin?
    private let isFlash: Bool
    private var activeFlashes: [(view: Marks, task: Task<Void, Never>)] = []

    init(isFlash: Bool = false) {
        self.isFlash = isFlash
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

    /// 用户一打字或一滚动，亮色马上收掉。
    func clearFlash() {
        guard !activeFlashes.isEmpty else { return }
        let items = activeFlashes
        activeFlashes.removeAll()
        for item in items {
            item.task.cancel()
            item.view.removeFromSuperview()
        }
    }

    /// 跳过去的那一处亮一下再淡掉：0.12 秒亮起、停 0.9 秒、0.4 秒退掉，颜色用 `Use.Mark`。
    func flash(_ boxes: [CGRect], _ skin: Skin) {
        clearFlash()
        guard let superview, let first = boxes.first else { return }
        let area = boxes.reduce(first) { $0.union($1) }.insetBy(dx: -6, dy: -6), light = Marks(isFlash: true)
        light.frame = area
        light.skin = skin
        light.boxes = boxes.map { ($0.offsetBy(dx: -area.minX, dy: -area.minY), true) }
        light.setOverlayAlpha(0)
        superview.addSubview(light)
        let task = Motion.runFlash { [weak light] alpha in
            light?.setOverlayAlpha(alpha)
        } onRemove: { [weak self, weak light] in
            light?.removeFromSuperview()
            if let light {
                self?.activeFlashes.removeAll { $0.view === light }
            }
        }
        activeFlashes.append((light, task))
    }

    private func setOverlayAlpha(_ value: CGFloat) {
        #if os(macOS)
        alphaValue = value
        #else
        alpha = value
        #endif
    }

    override func draw(_ rect: CGRect) {
        guard let skin else { return }
        if isFlash {
            for (box, _) in boxes {
                let shape = PlatformBezier(roundedRect: box.insetBy(dx: -2, dy: 0), radius: 4)
                skin.platformColor(.mark).withAlphaComponent(0.48).setFill()
                shape.fill()
                skin.platformColor(.mark).withAlphaComponent(0.78).setStroke()
                shape.lineWidth = 1
                shape.stroke()
            }
            return
        }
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
