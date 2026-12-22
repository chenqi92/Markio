#if os(iOS)
import MarkioCore
import UIKit

/// 只收笔的触点，手指照常滚动和选字。没有配对过笔的设备上，可以让手指也能写。
final class PenRecognizer: UIGestureRecognizer {
    /// 一笔从落下到抬起。`isFinal` 之前的采样点里，末尾几个是系统猜的，只用来画，不能存。
    struct Stroke {
        var points: [InkPoint] = []
        var guessed: [InkPoint] = []
    }

    private(set) var stroke = Stroke()
    var acceptsFinger = false { didSet { refresh() } }

    private var tracked: UITouch?
    private var start: TimeInterval = 0
    /// 力度晚一点才到的那几个点，等它来了再改。
    private var waiting: [NSNumber: Int] = [:]

    override init(target: Any?, action: Selector?) {
        super.init(target: target, action: action)
        cancelsTouchesInView = true
        delaysTouchesBegan = false
        refresh()
    }

    private func refresh() {
        let kinds: [UITouch.TouchType] = acceptsFinger ? [.pencil, .direct] : [.pencil]
        allowedTouchTypes = kinds.map { NSNumber(value: $0.rawValue) }
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent) {
        guard tracked == nil, let touch = touches.first else {
            // 写字时手掌落下来，或者又来一根手指，都不算。
            touches.forEach { ignore($0, for: event) }
            // 手指写的时候来了第二根手指，是想滚动或缩放，这一笔作废。
            if let tracked, tracked.type == .direct, stroke.points.count < 8 { fail() }
            return
        }
        tracked = touch
        start = touch.timestamp
        stroke = Stroke()
        waiting = [:]
        collect(touch, event)
        state = .began
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent) {
        guard let tracked, touches.contains(tracked) else { return }
        collect(tracked, event)
        state = .changed
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent) {
        guard let tracked, touches.contains(tracked) else { return }
        collect(tracked, event)
        stroke.guessed = []
        state = .ended
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent) {
        guard let tracked, touches.contains(tracked) else { return }
        state = .cancelled
    }

    override func touchesEstimatedPropertiesUpdated(_ touches: Set<UITouch>) {
        for touch in touches {
            guard let key = touch.estimationUpdateIndex, let at = waiting.removeValue(forKey: key), at < stroke.points.count else { continue }
            stroke.points[at].force = force(touch)
        }
    }

    override func reset() {
        tracked = nil
        waiting = [:]
    }

    private func fail() {
        state = stroke.points.isEmpty ? .failed : .cancelled
    }

    private func collect(_ touch: UITouch, _ event: UIEvent) {
        for sample in event.coalescedTouches(for: touch) ?? [touch] {
            if let key = sample.estimationUpdateIndex, sample.estimatedPropertiesExpectingUpdates.contains(.force) {
                waiting[key] = stroke.points.count
            }
            stroke.points.append(point(sample))
        }
        stroke.guessed = (event.predictedTouches(for: touch) ?? []).map(point)
    }

    private func point(_ touch: UITouch) -> InkPoint {
        let at = touch.preciseLocation(in: view)
        let isPencil = touch.type == .pencil
        return InkPoint(
            x: Float(at.x), y: Float(at.y),
            ms: UInt32(max(0, (touch.timestamp - start) * 1000)),
            force: force(touch),
            altitude: isPencil ? Float(touch.altitudeAngle) : nil,
            azimuth: isPencil ? Float(touch.azimuthAngle(in: view)) : nil
        )
    }

    /// iPhone Duo 的笔没有压力，系统给的是零。给不出就留空，粗细改由快慢决定。
    private func force(_ touch: UITouch) -> Float? {
        guard touch.type == .pencil, touch.maximumPossibleForce > 0, touch.force > 0 else { return nil }
        return Float(min(1, touch.force / touch.maximumPossibleForce))
    }
}
#endif
