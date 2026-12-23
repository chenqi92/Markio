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
