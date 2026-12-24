import Foundation

/// 某一次涂完以后屏幕上的样子。留着语法树就能算出来，不用把每一行都存一份。
struct Screen {
    var ticket: Int
    let chunks: [Chunk]
    let starts: [Int]
    /// 空的是没在写，标记全收着。
    let select: Range<Int>?
    /// 涂好以后又改过的一段，按现在的位置算。新打的字还没有样子，这一段总要重涂。
    var touched: Range<Int>?

    init(_ document: Document, ticket: Int, select: Range<Int>?) {
        (self.ticket, self.select) = (ticket, select)
        (chunks, starts) = (document.chunks, document.starts)
    }

    mutating func edit(_ range: Range<Int>, count: Int) {
        let old = touched ?? range
        let end = max(old.upperBound, range.upperBound) - range.count + count
        touched = min(old.lowerBound, range.lowerBound)..<max(end, range.lowerBound + count)
    }

    private var ends: [Int] { select.map { [$0.lowerBound, $0.upperBound] } ?? [] }

    /// 位置 `at` 在第几块里。
    func chunk(at place: Int) -> Int { starts.last(at: place) }

    /// 位置 `at` 在这一块的第几行。
    func row(at place: Int, in chunk: Int, _ text: Units) -> Int {
        look(chunk, text).rows.map(\.start).last(at: place - starts[chunk])
    }

    /// 第 `chunk` 块的第 `index` 行，没有算上光标。
    func line(_ chunk: Int, _ index: Int, in text: Units) -> Page.Line {
        let row = row(chunk, index, in: text), start = row.start
        var look = row.row.line
        if row.isGap { look.kind = .gap }
        return Page.Line(look: look.shifted(by: start + row.row.start), inner: start + row.row.inner, tail: start + row.row.end)
    }

    // MARK: 一行

    /// 一行，和看它要知道的几样。
    private struct Row {
        let row: Look.Row
        /// 块的开头。
        let start: Int
        let isGap: Bool

        /// 选了一大段时只看两头：全选不该让整篇的标记一起冒出来。
        func shows(_ mark: Look.Mark, _ select: Range<Int>?) -> Bool {
            guard let select else { return false }
            func isNear(_ place: Int) -> Bool { mark.from <= place - start && place - start <= mark.to }
            return isNear(select.lowerBound) || isNear(select.upperBound)
        }
    }

    /// 连着的空行里，挨着上一段和下一段的那两行只是间隔。文档开头和末尾的不算，光标要能停。
    private func row(_ chunk: Int, _ index: Int, in text: Units) -> Row {
        let rows = look(chunk, text).rows, row = rows[index]
        guard row.isBlank else { return Row(row: row, start: starts[chunk], isGap: false) }
        let before = index > 0 ? rows[index - 1].isBlank : chunk > 0 ? look(chunk - 1, text).rows.last?.isBlank : nil
        let after = index + 1 < rows.count ? rows[index + 1].isBlank : chunk + 1 < chunks.count ? look(chunk + 1, text).rows.first?.isBlank : nil
        let isGap = if let before, let after { !before || !after } else { false }
        return Row(row: row, start: starts[chunk], isGap: isGap)
    }

    /// 没算过的才要原文，那一定是现在的这一份。
    private func look(_ chunk: Int, _ text: Units) -> Look {
        chunks[chunk].look(in: Units(text.base + min(starts[chunk], text.count), count: chunks[chunk].length))
    }

    /// 以前那一次的一行。那时没轮到画的，原文已经不在了，算不出来，就是空的。
    private func past(_ chunk: Int, _ index: Int, in text: Units) -> Row? {
        guard chunks[chunk].isPainted else { return nil }
        let rows = look(chunk, text).rows
        if rows[index].isBlank {
            // 是不是间隔，还要看旁边的那一块。
            if index == 0, chunk > 0, !chunks[chunk - 1].isPainted { return nil }
            if index + 1 == rows.count, chunk + 1 < chunks.count, !chunks[chunk + 1].isPainted { return nil }
        }
        return row(chunk, index, in: text)
    }

    private func isSame(_ row: Row, _ old: Row?, _ then: Screen) -> Bool {
        guard let old else { return false }
        guard row.isGap == old.isGap, row.row.line == old.row.line, row.row.marks.count == old.row.marks.count else { return false }
        return zip(row.row.marks, old.row.marks).allSatisfy {
            $0.start == $1.start && $0.end == $1.end && row.shows($0, select) == old.shows($1, then.select)
        }
    }

    private func draw(_ row: Row) -> PaintLine {
        var line = row.row.line
        if row.isGap { line.kind = .gap }
        if case .drawing(var drawing) = line.kind {
            drawing.isOpen = row.row.marks.contains { row.shows($0, select) }
            line.kind = .drawing(drawing)
        }
        for mark in row.row.marks where mark.start < mark.end {
            if row.shows(mark, select) { Self.add(mark, to: &line.shown) } else { Self.add(mark, to: &line.hidden) }
        }
        return line.shifted(by: row.start + row.row.start)
    }

    private static func add(_ mark: Look.Mark, to ranges: inout [Range<Int>]) {
        if let last = ranges.last, last.upperBound >= mark.start {
            ranges[ranges.count - 1] = last.lowerBound..<max(last.upperBound, mark.end)
        } else {
            ranges.append(mark.start..<mark.end)
        }
    }

    // MARK: 比较

    /// 整篇。
    func lines(in text: Units) -> [PaintLine] {
        chunks.indices.flatMap { chunk in look(chunk, text).rows.indices.map { draw(row(chunk, $0, in: text)) } }
    }

    /// `range` 碰到的几行。
    func lines(within range: Range<Int>, in text: Units) -> [PaintLine] {
        (chunk(at: range.lowerBound)...chunk(at: range.upperBound)).flatMap { chunk in
            let rows = look(chunk, text).rows, start = starts[chunk]
            let first = max(0, rows.map(\.start).last(at: range.lowerBound - start))
            var out: [PaintLine] = []
            for at in rows.indices[min(first, rows.count)...] {
                let own = start + rows[at].start
                // 篇末那个空行也要给出去。
                if own >= range.upperBound, own > range.lowerBound, own < text.count { break }
                out.append(draw(row(chunk, at, in: text)))
            }
            return out
        }
    }

    /// 和 `old` 那一次不一样的几行。
    func lines(since old: Screen, in text: Units) -> [PaintLine] {
        let (count, before) = (chunks.count, old.chunks.count)
        var head = 0
        while head < min(count, before), chunks[head] === old.chunks[head] { head += 1 }
        var tail = 0
        while tail < min(count, before) - head, chunks[count - 1 - tail] === old.chunks[before - 1 - tail] { tail += 1 }
        let middle = head..<count - tail, gone = head..<before - tail

        // 没换过的块里，只有光标碰着的、挨着改动的、刚改过的可能不一样。
        var near = [head - 1, count - tail] + ends.map(chunk(at:))
        for place in old.ends {
            let chunk = old.chunk(at: place)
            near.append(chunk < gone.upperBound ? chunk : chunk - before + count)
        }
        if let touched = old.touched { near += chunk(at: touched.lowerBound)...chunk(at: touched.upperBound) }

        var out: [PaintLine] = []
        func compare(_ index: Int) {
            let twin = index < head ? index : index - count + before
            for place in look(index, text).rows.indices {
                let now = row(index, place, in: text)
                if old.isTouched(now, self) || !isSame(now, old.past(twin, place, in: text), old) { out.append(draw(now)) }
            }
        }
        for index in Set(near).filter({ $0 >= 0 && $0 < head }).sorted() { compare(index) }
        out += changed(middle, old, gone, text)
        for index in Set(near).filter({ $0 >= middle.upperBound && $0 < count }).sorted() { compare(index) }
        return out
    }

    /// 换过的几块。改动前面的行从头数，后面的从尾数，和原来的对着比。
    private func changed(_ middle: Range<Int>, _ old: Screen, _ gone: Range<Int>, _ text: Units) -> [PaintLine] {
        let rows = middle.flatMap { chunk in look(chunk, text).rows.indices.map { (chunk, $0) } }
        // 有一块那时没画过，就数不出原来有几行，对不上号，整个重画。
        let olds = gone.allSatisfy { old.chunks[$0].isPainted } ? gone.flatMap { chunk in old.look(chunk, text).rows.indices.map { (chunk, $0) } } : []
        var out: [PaintLine] = []
        for (index, place) in rows.enumerated() {
            let now = row(place.0, place.1, in: text)
            if old.isTouched(now, self) {
                out.append(draw(now))
                continue
            }
            let isPast = old.touched.map { now.start + now.row.start > $0.upperBound } ?? false
            let twin = isPast ? index - rows.count + olds.count : index
            if olds.indices.contains(twin), isSame(now, old.past(olds[twin].0, olds[twin].1, in: text), old) { continue }
            out.append(draw(now))
        }
        return out
    }

    /// `row` 是 `now` 里的一行，是不是在这一次以后改过。
    private func isTouched(_ row: Row, _ now: Screen) -> Bool {
        guard let touched else { return false }
        let start = row.start + row.row.start, end = start + row.row.line.range.count
        let isLast = row.start == now.starts.last && end == row.start + (now.chunks.last?.length ?? 0)
        return start <= touched.upperBound && (end > touched.lowerBound || isLast)
    }
}

extension PaintLine {
    /// 整行往后挪几个字，行里的位置跟着挪。
    public func shifted(by shift: Int) -> PaintLine {
        func move(_ range: Range<Int>) -> Range<Int> { range.lowerBound + shift..<range.upperBound + shift }
        var line = self
        line.range = move(range)
        if var bullet = line.bullet {
            bullet.range = move(bullet.range)
            if case .task(let isDone, let mark) = bullet.kind { bullet.kind = .task(done: isDone, mark: mark + shift) }
            line.bullet = bullet
        }
        for at in line.runs.indices { line.runs[at].range = move(line.runs[at].range) }
        for at in line.cells.indices { line.cells[at].range = move(line.cells[at].range) }
        line.hidden = hidden.map(move)
        line.shown = shown.map(move)
        return line
    }
}
