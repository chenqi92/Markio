#if os(iOS)
import MarkioCore
import UIKit

/// 一张能写的纸。笔画的外形由核心算好，这里只负责填色。
final class InkCanvasView: UIView {
    enum Tool: Equatable {
        case draw(InkTool, InkColor, width: Float)
        /// 整笔擦，或者只擦碰到的那一截。
        case erase(whole: Bool, radius: Float)
    }

    let paper: InkPaper
    var tool: Tool = .draw(.pen, .ink, width: 2)
    var skin: Skin = .standard { didSet { setNeedsDisplay() } }
    var acceptsFinger: Bool {
        get { pen.acceptsFinger }
        set { pen.acceptsFinger = newValue }
    }
    /// 纸上变了：该存盘了，撤销按钮也该更新。
    var onChange: () -> Void = {}

    private lazy var pen = PenRecognizer(target: self, action: #selector(write))
    private var picture: InkPicture
    /// 还没抬笔的那一笔单独一层，每次只更新它，不重画整张纸。
    private let wet = CAShapeLayer()
    private let perInch: Float
    private var erased = false
    private var lastErased: CGPoint?

    init(paper: InkPaper) {
        self.paper = paper
        perInch = paper.size().perInch
        picture = InkPicture(paper)
        super.init(frame: .zero)
        backgroundColor = .clear
        isOpaque = false
        contentMode = .topLeft
        layer.addSublayer(wet)
        addGestureRecognizer(pen)
        isAccessibilityElement = true
        accessibilityIdentifier = "paper"
        accessibilityTraits = .allowsDirectInteraction
        registerForTraitChanges([UITraitUserInterfaceStyle.self]) { (view: InkCanvasView, _) in view.setNeedsDisplay() }
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { nil }

    override func layoutSubviews() {
        super.layoutSubviews()
        paper.grow(width: Float(bounds.width), height: Float(bounds.height))
    }

    override func draw(_ rect: CGRect) {
        guard let context = UIGraphicsGetCurrentContext() else { return }
        picture.draw(in: context, area: rect, skin: skin)
    }

    // MARK: 写

    @objc private func write() {
        switch (tool, pen.state) {
        case let (.draw(kind, color, width), .began), let (.draw(kind, color, width), .changed):
            let style = InkStyle(tool: kind, color: color, width: width)
            show(inkPreview(style: style, points: pen.stroke.points + pen.stroke.guessed, perInch: perInch), kind, color)
        case let (.draw(kind, color, width), .ended):
            let style = InkStyle(tool: kind, color: color, width: width)
            apply(paper.draw(style: style, points: pen.stroke.points))
            hideWet()
        case let (.erase(whole, radius), .began), let (.erase(whole, radius), .changed), let (.erase(whole, radius), .ended):
            if pen.state == .began { (erased, lastErased) = (false, nil) }
            wipe(whole: whole, radius: radius)
        default:
            hideWet()
        }
    }

    /// 从上次擦到的地方接着擦，写得再快也不会跳过去。
    private func wipe(whole: Bool, radius: Float) {
        let fresh = pen.stroke.points.suffix(12).map { CGPoint(x: CGFloat($0.x), y: CGFloat($0.y)) }
        let path = ([lastErased].compactMap(\.self) + fresh).flatMap { [Float($0.x), Float($0.y)] }
        lastErased = fresh.last
        let change = paper.erase(path: path, radius: radius, whole: whole, same: erased)
        guard !change.removed.isEmpty else { return }
        erased = true
        apply(change)
    }

    func undo() { paper.undo().map(apply) }
    func redo() { paper.redo().map(apply) }

    /// 照着核心给的增减更新屏幕，只重画动过的那一块。
    private func apply(_ change: InkChange) {
        let gone = Set(change.removed)
        picture.strokes.filter { gone.contains($0.id) }.forEach { setNeedsDisplay($0.bounds) }
        picture.strokes.removeAll { gone.contains($0.id) }
        for stroke in change.added.map(InkPicture.Stroke.init) {
            picture.strokes.append(stroke)
            setNeedsDisplay(stroke.bounds)
        }
        onChange()
    }

    private func show(_ outline: [Float], _ kind: InkTool, _ tint: InkColor) {
        // 不要系统默认的渐变动画，笔尖走到哪线就到哪。
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        wet.path = InkPicture.path(outline)
        wet.fillColor = InkPicture.color(tint, kind, skin: skin).resolvedColor(with: traitCollection).cgColor
        CATransaction.commit()
    }

    private func hideWet() {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        wet.path = nil
        CATransaction.commit()
    }
}
#endif
