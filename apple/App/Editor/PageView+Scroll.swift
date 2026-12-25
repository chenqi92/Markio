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

    func flash(_ range: Range<Int>) {
        guard range.lowerBound <= words.length else { return }
        let clamped = min(max(0, range.lowerBound), words.length)
        let look = editor.look(at: clamped) ?? (clamped > 0 ? editor.look(at: clamped - 1) : nil)
        let isHeading = if case .heading = look?.kind { true } else { false }
        let isTask = if case .task = look?.bullet { true } else { false }
        if range.isEmpty || isHeading || isTask {
            let lineBoxes = wholeLineBoxes(at: clamped, look: look)
            if !lineBoxes.isEmpty {
                marks.flash(lineBoxes, editor.page.skin)
            }
            return
        }
        let end = min(range.upperBound, words.length)
        if clamped < end {
            marks.flash(boxes(clamped..<end), editor.page.skin)
        }
    }

    func clearFlash() {
        marks.clearFlash()
    }

    private func wholeLineBoxes(at place: Int, look: LineLook?) -> [CGRect] {
        guard let manager = textLayoutManager,
              let at = manager.location(manager.documentRange.location, offsetBy: min(place, words.length)) else { return [] }
        manager.ensureLayout(for: NSTextRange(location: at))
        guard let piece = manager.textLayoutFragment(for: at) else { return [] }
        var lines = piece.textLineFragments
        if lines.count > 1, let last = lines.last, last.characterRange.length == 0 {
            lines.removeLast()
        }
        let minY = lines.first?.typographicBounds.minY ?? 0
        let maxY = lines.last?.typographicBounds.maxY ?? max(editor.page.lineHeight, piece.layoutFragmentFrame.height)
        let edge = look?.edge ?? 0
        let rect = CGRect(
            x: origin.x + edge,
            y: origin.y + piece.layoutFragmentFrame.minY + minY,
            width: max(40, editor.page.width - edge),
            height: max(editor.page.lineHeight * 0.85, maxY - minY)
        )
        return [rect]
    }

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

    /// 平滑跳到目标位置：距离超过 0.6 屏时先落到目标前 0.6 屏处，再 0.32 秒滑过去。
    func jump(_ range: NSRange, atTop: Bool) -> Task<Void, Never>? {
        let startTop = sight.lowerBound
        let viewHeight = max(1, sight.upperBound - sight.lowerBound)
        show(range, atTop: atTop)
        let goalTop = sight.lowerBound
        let delta = goalTop - startTop
        guard Motion.allowsScrollAnimation, abs(delta) >= 2 else { return nil }
        let maxGlide = viewHeight * 0.6
        let glideStart = abs(delta) > maxGlide ? (goalTop - (delta > 0 ? maxGlide : -maxGlide)) : startTop
        _ = scroll(to: glideStart)
        return Task { @MainActor [weak self] in
            await Motion.animateScalar(from: glideStart, to: goalTop, duration: Motion.jump) { [weak self] y in
                _ = self?.scroll(to: y)
            }
        }
    }

    func redrawPictures() {
        Self.markNeedsDisplay(self)
    }

    private static func markNeedsDisplay(_ view: PlatformView) {
        #if os(macOS)
        view.needsDisplay = true
        #else
        view.setNeedsDisplay()
        #endif
        for child in view.subviews {
            markNeedsDisplay(child)
        }
    }
}
