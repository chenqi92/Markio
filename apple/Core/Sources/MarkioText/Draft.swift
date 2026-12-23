import Foundation

/// 屏幕上要重新涂的几行。
public struct Paint: Equatable, Sendable {
    /// 涂完以后屏幕上是哪一次，下次带着它来，只给变了的。
    public var ticket: Int
    public var lines: [PaintLine]

    public init(ticket: Int, lines: [PaintLine]) { (self.ticket, self.lines) = (ticket, lines) }
}

/// 一篇正在写的文字：原文、撤销，和它现在的样子。只在一个线程上用。
public final class Draft {
    private(set) var document: Document
    private var known: String?

    private var done: [Step] = []
    private var undone: [Step] = []
    /// 上次打字是什么时候，光标停在哪里。空的是另起一步。
    private var typed: (time: TimeInterval, caret: Int)?
    /// 现在几点。测试里换成假的。
    var clock: () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }

    /// 界面说过已经涂到屏幕上的，和刚给出去、还不知道涂了没有的。
    private var applied: Screen?
    private var offered: Screen?
    private var tickets = 0

    /// 连着打的字算一步，停下这么久就另起一步。
    private static let pause = 1.0
    private static let mostSteps = 2000

    public init(_ text: String) { document = Document(text) }

    public var text: String {
        if let known { return known }
        let text = String(units: document.units)
        known = text
        return text
    }

    /// 屏幕上已经改了，来说一声。连着打的字合成一步撤销。
    public func edit(_ range: Range<Int>, with new: String) {
        let range = range.clamped(to: 0..<document.units.count), units = new.units
        guard !range.isEmpty || !units.isEmpty else { return }
        let patch = Step.Patch(at: range.lowerBound, old: Array(document.units[range]), new: units)
        change([patch])
        undone.removeAll()
        let now = clock(), caret = patch.at + units.count
        let isSoon = typed.map { now - $0.time < Self.pause && patch.at <= $0.caret && $0.caret <= patch.end } ?? false
        typed = (now, caret)
        if isSoon, !done.isEmpty, done[done.count - 1].join(patch) { return }
        remember(Step(patches: [patch]))
    }

    /// 按键或者点了按钮。空的就照系统平常的来。
    public func press(_ key: TextKey, select: Range<Int>) -> TextChange? {
        guard let typed = document.read({ Page(document, $0).press(key, select) }) else { return nil }
        let step = Step(
            patches: typed.edits.map {
                Step.Patch(at: $0.range.lowerBound, old: Array(document.units[$0.range]), new: $0.text.units)
            })
        guard !step.patches.isEmpty else { return TextChange(edits: [], select: typed.select) }
        commit(step)
        return TextChange(edits: step.edits, select: typed.select)
    }

    /// 整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。
    public func replace(with new: String) -> TextChange? {
        let step = Step.between(document.units, new.units)
        guard !step.patches.isEmpty else { return nil }
        commit(step)
        return TextChange(edits: step.edits)
    }

    // MARK: 撤销

    public var canUndo: Bool { !done.isEmpty }
    public var canRedo: Bool { !undone.isEmpty }

    public func undo() -> TextChange? {
        guard let step = done.popLast() else { return nil }
        undone.append(step)
        return go(step.inverse)
    }

    public func redo() -> TextChange? {
        guard let step = undone.popLast() else { return nil }
        done.append(step)
        return go(step)
    }

    private func go(_ step: Step) -> TextChange {
        change(step.patches)
        typed = nil
        return TextChange(edits: step.edits, select: step.caret)
    }

    private func commit(_ step: Step) {
        change(step.patches)
        undone.removeAll()
        typed = nil
        remember(step)
    }

    private func remember(_ step: Step) {
        done.append(step)
        if done.count > Self.mostSteps { done.removeFirst(done.count - Self.mostSteps) }
    }

    private func change(_ patches: [Step.Patch]) {
        known = nil
        document.edit(patches)
        for patch in patches.reversed() {
            applied?.edit(patch.at..<patch.end, count: patch.new.count)
            offered?.edit(patch.at..<patch.end, count: patch.new.count)
        }
    }

    // MARK: 样子

    /// 从 `ticket` 那一次到现在，哪几行要重新涂。0 是从头涂，长文先要 `first` 这一段，别的用 `lines` 慢慢取。
    ///
    /// `select` 是空的表示没在写，这时标记全收着。
    public func paint(since ticket: Int, select: Range<Int>?, first: Range<Int>? = nil) -> Paint {
        if let offered, offered.ticket == ticket { applied = offered }
        if applied?.ticket != ticket { applied = nil }
        tickets += 1
        let now = Screen(document, ticket: tickets, select: select)
        offered = now
        let lines = document.read { text in
            applied.map { now.lines(since: $0, in: text) } ?? first.map { now.lines(within: $0, in: text) } ?? now.lines(in: text)
        }
        return Paint(ticket: tickets, lines: lines)
    }

    /// 上一次给出去的样子里，`range` 碰到的几行。
    public func lines(in range: Range<Int>) -> [PaintLine] {
        guard let offered, offered.touched == nil else { return [] }
        return document.read { offered.lines(within: range.clamped(to: 0..<$0.count), in: $0) }
    }
}
