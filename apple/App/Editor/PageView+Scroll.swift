import MarkioText
import SwiftUI

/// 翻到哪里。没排过的行，高矮是系统估的，长文里照着翻会差出几十段；所以翻过去排好了再对，对准了才停。
extension PageView {
    /// 这个字在哪一行，从正文顶上量起。
    private func line(at place: Int) -> CGRect? {
        guard let manager = textLayoutManager, let at = manager.location(manager.documentRange.location, offsetBy: min(place, words.length)) else { return nil }
        manager.ensureLayout(for: NSTextRange(location: at))
        guard let piece = manager.textLayoutFragment(for: at) else { return nil }
        let line = piece.textLineFragment(for: at, isUpstreamAffinity: false) ?? piece.textLineFragments.last
        return (line?.typographicBounds ?? CGRect(origin: .zero, size: piece.layoutFragmentFrame.size)).offsetBy(dx: 0, dy: piece.layoutFragmentFrame.minY)
    }

    /// 最上面露着的那一行从哪个字开始。停在开头就没有。
    var topPlace: Int? {
        let top = sight.lowerBound
        guard top > 1, let manager = textLayoutManager, let piece = manager.textLayoutFragment(for: CGPoint(x: 0, y: top + 4)) else { return nil }
        let line = piece.textLineFragments.last { $0.typographicBounds.minY + piece.layoutFragmentFrame.minY <= top + 4 }
        return manager.offset(from: manager.documentRange.location, to: piece.rangeInElement.location) + (line?.characterRange.location ?? 0)
    }

    func box(of range: Range<Int>) -> CGRect? {
        guard let head = line(at: range.lowerBound), let tail = line(at: max(range.lowerBound, range.upperBound - 1)) else { return nil }
        #if os(macOS)
        let seen = enclosingScrollView?.contentView.bounds.origin ?? .zero
        #else
        let seen = contentOffset
        #endif
        return head.union(tail).offsetBy(dx: origin.x - seen.x, dy: origin.y - seen.y)
    }

    var perch: Perch {
        let sight = sight
        guard sight.lowerBound > 1, let manager = textLayoutManager, let piece = manager.textLayoutFragment(for: CGPoint(x: 0, y: sight.lowerBound)) else { return Perch() }
        let box = piece.layoutFragmentFrame
        return Perch(
            place: manager.offset(from: manager.documentRange.location, to: piece.rangeInElement.location),
            part: box.height > 0 ? min(max((sight.lowerBound - box.minY) / box.height, 0), 1) : 0, isEnd: isAtEnd)
    }

    func sit(at perch: Perch) {
        if perch == Perch() { return _ = scroll(to: -1_000_000) }
        for _ in 0..<6 {
            if perch.isEnd {
                if scroll(to: tall) { continue } else { return }
            }
            guard let manager = textLayoutManager, let at = manager.location(manager.documentRange.location, offsetBy: min(perch.place, words.length)) else { return }
            manager.ensureLayout(for: NSTextRange(location: at))
            guard let box = manager.textLayoutFragment(for: at)?.layoutFragmentFrame else { return }
            if !scroll(to: box.minY + box.height * perch.part) { return }
        }
    }

    // MARK: 标出找到的

    func mark(_ ranges: [Range<Int>], now: Int?) {
        marks.set(ranges, now: now, skin: editor.page.skin)
        layMarks()
    }

    func layMarks() {
        guard let manager = textLayoutManager, let seen = manager.textViewportLayoutController.viewportRange else { return }
        let head = manager.documentRange.location, from = manager.offset(from: head, to: seen.location), to = manager.offset(from: head, to: seen.endLocation)
        let sight = sight, area = CGRect(x: 0, y: sight.lowerBound + origin.y, width: bounds.width, height: sight.upperBound - sight.lowerBound)
        marks.lay(over: area, seen: from..<to, boxes)
    }

    /// 这几个字占着哪几块。
    private func boxes(_ range: Range<Int>) -> [CGRect] {
        guard let manager = textLayoutManager else { return [] }
        let head = manager.documentRange.location, origin = origin
        guard let start = manager.location(head, offsetBy: range.lowerBound), let end = manager.location(head, offsetBy: range.upperBound), let range = NSTextRange(location: start, end: end) else { return [] }
        var out: [CGRect] = []
        manager.enumerateTextSegments(in: range, type: .standard, options: .rangeNotRequired) { _, box, _, _ in
            if box.width > 0.5 { out.append(box.offsetBy(dx: origin.x, dy: origin.y)) }
            return true
        }
        return out
    }

    func flash(_ range: Range<Int>) { if range.upperBound <= words.length { marks.flash(boxes(range), editor.page.skin) } }

    /// 专注的时候，正在写的这一行总停在差不多的高度，纸在动，眼睛不动。
    func center(_ place: Int) {
        guard let line = line(at: place) else { return }
        let height = sight.upperBound - sight.lowerBound
        _ = scroll(to: line.midY - height * 0.42)
    }

    /// 已经看得见就不动。`atTop` 是要它正好在最上面。
    func show(_ range: NSRange, atTop: Bool) {
        for _ in 0..<8 {
            guard let line = line(at: range.location) else { return scrollRangeToVisible(range) }
            let sight = sight
            if !atTop, line.minY >= sight.lowerBound, line.maxY <= sight.upperBound { return }
            let moved = scroll(to: line.minY - (atTop ? 0 : (sight.upperBound - sight.lowerBound) / 4))
            if !moved { return }
        }
    }
}
