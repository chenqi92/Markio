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
    private let source: Source
    /// 上次取的整篇文字，和从那以后改过的一段：原来在哪里，现在在哪里。
    private var known: String
    private var stale: (old: Range<Int>, new: Range<Int>)?
    /// 有个占两个位置的字被切开过，剩下的半个写不进文字，整篇只能从头拼。
    private var isTorn = false
    private var index: LineIndex?

    private var done: [Step] = []
    private var undone: [Step] = []
    /// 上次打字是什么时候，几个光标各停在哪里。空的是另起一步。
    private var typed: (time: TimeInterval, carets: [Int])?
    /// 现在几点。测试里换成假的。
    var clock: () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }

    /// 界面说过已经涂到屏幕上的，和刚给出去、还不知道涂了没有的。
    private var applied: Screen?
    private var offered: Screen?
    private var tickets = 0

    /// 连着打的字算一步，停下这么久就另起一步。
    private static let pause = 1.0
    private static let mostSteps = 2000
    /// 大文件整篇排一次序就是几千万个字，记得太多会把内存用完。
    private static let mostWeight = 1 << 27

    /// `isPlain` 的只当一串字：不是 Markdown 的文件、太大的文件。不解析，也没有样子可涂。
    ///
    /// `language` 是文件的扩展名或者语言的名字，成对、缩进、加注释照它来。
    public init(_ text: String, isPlain: Bool = false, language: String? = nil) {
        document = Document(text, isPlain: isPlain)
        source = Source(language ?? (isPlain ? nil : "markdown"))
        known = text
    }

    public var isPlain: Bool { document.isPlain }

    /// 现在的文字，查找、跳转都在它上面算。用完就放手，别留着：留着的时候改字，整篇要多抄一份。
    public var units: [UInt16] { document.units }

    /// 每一行从哪里开始，头一次用到时才算。
    public var lines: LineIndex {
        if let index { return index }
        let index = LineIndex(document.units)
        self.index = index
        return index
    }

    public var text: String {
        guard let stale else { return known }
        // 只换掉改过的一段，几十兆的文件不用从头拼。
        if isTorn { known = String(units: document.units) } else { known.replace(stale.old, with: document.units, stale.new) }
        self.stale = nil
        return known
    }

    /// 屏幕上已经改了，来说一声。连着打的字合成一步撤销。
    public func edit(_ range: Range<Int>, with new: String) {
        let range = range.clamped(to: 0..<document.units.count), units = new.units
        guard !range.isEmpty || !units.isEmpty else { return }
        type(Step(patches: [Step.Patch(at: range.lowerBound, old: Array(document.units[range]), new: units)]))
    }

    /// 几处一起改，算一步撤销。几处不分先后，互相不能重叠；`before` 是改之前的光标，撤销时放回去。
    public func edit(_ change: TextChange, from before: [Range<Int>] = []) {
        commit(change.edits, from: before, to: change.carets)
    }

    /// 源码视图里做一个动作：打字、退格、走动、加光标。`carets` 跟着变，只挪光标的没有要改的地方。
    public func act(_ action: CaretAction, _ carets: inout Carets) -> TextChange {
        carets.clamp(to: document.units.count)
        let before = carets.ranges
        if let typed = markdown(action, before) {
            carets = Carets([typed.select])
            return commit(typed.edits, from: before, to: carets.ranges)
        }
        let edits = carets.act(action, document.units, source) { lines }
        switch action {
        case .type where !edits.isEmpty, .delete where !edits.isEmpty:
            let step = step(edits, before, carets.ranges)
            type(step)
            return TextChange(edits: step.edits, carets: carets.ranges)
        default: return commit(edits, from: before, to: carets.ranges)
        }
    }

    /// Markdown 的列表、引用里只有一个光标时，回车和制表键照排版视图的规矩。
    private func markdown(_ action: CaretAction, _ carets: [Range<Int>]) -> Page.Typed? {
        guard source.isMarkdown, carets.count == 1 else { return nil }
        let key: TextKey
        switch action {
        case .enter: key = .enter
        case .tab: key = .tab
        case .backTab: key = .backTab
        default: return nil
        }
        // 没有语法树的，只看光标前后连着的几行。
        let near = isPlain ? document.read { $0.paragraph(around: carets[0]) } : 0..<0
        let page = isPlain ? Document(String(units: document.units[near])) : document, newline = isPlain ? document.read(\.newline) : nil
        let select = carets[0].lowerBound - near.lowerBound..<carets[0].upperBound - near.lowerBound
        let typed: Page.Typed? = page.read { text in
            let page = Page(page, text, newline: newline)
            guard page.holds(select) else { return nil }
            let line = page[page.line(at: select.lowerBound)]
            guard !line.isTable, key == .enter ? line.bullet != nil || line.quote > 0 : line.level > 0 && !line.isVerbatim else { return nil }
            return page.press(key, select)
        }
        guard var typed else { return nil }
        func move(_ range: Range<Int>) -> Range<Int> { range.lowerBound + near.lowerBound..<range.upperBound + near.lowerBound }
        for at in typed.edits.indices { typed.edits[at].range = move(typed.edits[at].range) }
        typed.select = move(typed.select)
        return typed
    }

    /// 按键或者点了按钮。空的就照系统平常的来。
    public func press(_ key: TextKey, select: Range<Int>) -> TextChange? {
        if isPlain { return pressPlain(key, select) }
        guard let typed = document.read({ Page(document, $0).press(key, select) }) else { return nil }
        return commit(typed.edits, from: [select], to: [typed.select])
    }

    /// 续写的能不能直接接在光标那里。代码、公式、图表里头的接着写；围栏那一行、表格、文件头、账号块、网页片段里的不行，要放到整块后面。
    public func joins(at place: Int) -> Bool {
        isPlain || document.read { text in
            let page = Page(document, text), line = page[page.line(at: place)]
            return switch line.kind {
            case .fence, .tableHead, .tableRule, .table, .front, .html, .credential: false
            case let .drawing(own): !own.isFence && !(line.inner + 1 < line.tail && text[line.inner] == 36 && text[line.inner + 1] == 36)
            default: true
            }
        }
    }

    /// 一串字里只有回车接缩进、退格删掉空的一对特别。
    private func pressPlain(_ key: TextKey, _ select: Range<Int>) -> TextChange? {
        var carets = Carets([select])
        switch key {
        case .enter: return act(.enter, &carets)
        case .backspace where select.isEmpty && document.read({ Source.isPair(around: select.lowerBound, in: $0) }): return act(.delete(.left), &carets)
        case .place(let block):
            // 放在选中的那几行后面，自己另起一行。
            let units = document.units
            var end = select.upperBound
            if !select.isEmpty, units[end - 1] == 10 { end -= end > select.lowerBound + 1 && units[end - 2] == 13 ? 2 : 1 }
            while end < units.count, units[end] != 10, units[end] != 13 { end += 1 }
            let text = (units.isEmpty ? "" : document.read { $0.newline }) + block
            return commit([TextEdit(range: end..<end, text: text)], from: [select], to: [end + text.utf16.count..<end + text.utf16.count])
        default: return nil
        }
    }

    /// 整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。
    public func replace(with new: String) -> TextChange? {
        let step = Step.between(document.units, new.units)
        guard !step.patches.isEmpty else { return nil }
        commit(step)
        return TextChange(edits: step.edits)
    }

    private func step(_ edits: [TextEdit], _ before: [Range<Int>], _ after: [Range<Int>]) -> Step {
        let sorted = edits.sorted { ($0.range.lowerBound, $0.range.upperBound) < ($1.range.lowerBound, $1.range.upperBound) }
        return Step(patches: sorted.map { Step.Patch(at: $0.range.lowerBound, old: Array(document.units[$0.range]), new: $0.text.units) }, before: before, after: after)
    }

    /// 几处一起改算一步。没有要改的不算，撤销的时候才不会按了没反应。
    @discardableResult private func commit(_ edits: [TextEdit], from before: [Range<Int>], to after: [Range<Int>]) -> TextChange {
        let step = step(edits, before, after)
        if !edits.isEmpty { commit(step) }
        return TextChange(edits: step.edits, carets: after)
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
        return TextChange(edits: step.edits, carets: step.carets)
    }

    /// 打的字、退的格，接得上就和上一步算在一起。
    private func type(_ step: Step) {
        change(step.patches)
        undone.removeAll()
        let now = clock(), last = typed
        var shift = 0
        // 补了另一半括号的，光标不在新字的后面。
        typed = (now, step.after.count == step.patches.count ? step.after.map(\.upperBound) : step.patches.map { patch in
            shift += patch.new.count - patch.old.count
            return patch.end + shift
        })
        let isSoon = last.map { last in
            now - last.time < Self.pause && last.carets.count == step.patches.count
                && zip(last.carets, step.patches).allSatisfy { $1.at <= $0 && $0 <= $1.end }
        } ?? false
        if isSoon, !done.isEmpty, done[done.count - 1].join(step) { return }
        remember(step)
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
        guard step.weight > 1 << 20 else { return }
        var (weight, keeps) = (0, 0)
        for step in done.reversed() {
            weight += step.weight
            if weight > Self.mostWeight, keeps > 0 { break }
            keeps += 1
        }
        done.removeFirst(done.count - keeps)
    }

    private func change(_ patches: [Step.Patch]) {
        noteStale(patches)
        document.edit(patches)
        index?.edit(patches.map { ($0.at..<$0.end, $0.new.count) }, in: document.units)
        for patch in patches.reversed() {
            applied?.edit(patch.at..<patch.end, count: patch.new.count)
            offered?.edit(patch.at..<patch.end, count: patch.new.count)
        }
    }

    /// 从上次取整篇文字到现在，改过的合成一段。
    private func noteStale(_ patches: [Step.Patch]) {
        guard let head = patches.first, let tail = patches.last else { return }
        isTorn = isTorn || document.read { text in patches.contains { text.isInside($0.at) || text.isInside($0.end) } }
        let now = stale?.new ?? head.at..<head.at, was = stale?.old ?? head.at..<head.at
        let (before, after) = (max(0, now.lowerBound - head.at), max(0, tail.end - now.upperBound))
        stale = (
            was.lowerBound - before..<was.upperBound + after,
            now.lowerBound - before..<now.upperBound + after + patches.reduce(0) { $0 + $1.new.count - $1.old.count })
    }

    // MARK: 样子

    /// 从 `ticket` 那一次到现在，哪几行要重新涂。0 是从头涂，长文先要 `first` 这一段，别的用 `lines` 慢慢取。
    ///
    /// `select` 是空的表示没在写，这时标记全收着。
    public func paint(since ticket: Int, select: Range<Int>?, first: Range<Int>? = nil) -> Paint {
        if let offered, offered.ticket == ticket { applied = offered }
        if applied?.ticket != ticket { applied = nil }
        tickets += 1
        guard !isPlain else { return Paint(ticket: tickets, lines: []) }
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

extension Units {
    /// 在占两个位置的字中间。
    fileprivate func isInside(_ at: Int) -> Bool { at > 0 && base[at - 1] & 0xFC00 == 0xD800 && self[at] & 0xFC00 == 0xDC00 }

    /// 光标所在的连着几行，前后隔着空行。再长也只要这么多行。
    fileprivate func paragraph(around range: Range<Int>) -> Range<Int> {
        let most = 200
        var (from, to) = (lineStart(range.lowerBound), lineEnd(range.upperBound))
        for _ in 0..<most where from > 0 {
            let line = lineStart(before(from))
            if skipBlanks(line, to: lineEnd(line)) == lineEnd(line) { break }
            from = line
        }
        for _ in 0..<most {
            guard let line = lineAfter(to), skipBlanks(line, to: lineEnd(line)) < lineEnd(line) else { break }
            to = lineEnd(line)
        }
        return from..<to
    }
}

extension String {
    /// 只把 `old` 那一段换掉，前后照搬。`units` 是换完的全文，`new` 是那一段现在在哪里。
    fileprivate mutating func replace(_ old: Range<Int>, with units: [UInt16], _ new: Range<Int>) {
        makeContiguousUTF8()
        // 全是 ASCII 的不用数。
        let isEven = utf8.count == units.count - new.count + old.count
        let (head, tail) = isEven ? (new.lowerBound, units.count - new.upperBound) : (units.width(0..<new.lowerBound), units.width(new.upperBound..<units.count))
        replaceSubrange(utf8.index(startIndex, offsetBy: head)..<utf8.index(endIndex, offsetBy: -tail), with: String(units: units[new]))
    }
}

extension [UInt16] {
    /// 写成 UTF-8 有多少个字节。成对的两半各算两个。
    fileprivate func width(_ range: Range<Int>) -> Int {
        withUnsafeBufferPointer { units in
            var total = range.count
            for at in range {
                let unit = units[at]
                total &+= (unit >= 0x80 ? 1 : 0) &+ (unit >= 0x800 ? 1 : 0) &- (unit & 0xF800 == 0xD800 ? 1 : 0)
            }
            return total
        }
    }
}
