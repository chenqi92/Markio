import CoreGraphics
import MarkioText

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 点在了纸上的什么东西上。
enum PageTarget {
    /// 任务前面的方框，在第几个字。
    case box(Int)
    case link(Goal)
    /// 一张手写，在第几个字。
    case ink(String)
    /// 还没取到这台设备上的图。
    case later(String)
    /// 正文里的照片，点开看大图。
    case picture(String)
}

extension NSTextLayoutManager {
    /// 这一点上的链接。`point` 从正文左上角算起。
    func goal(at point: CGPoint) -> Goal? {
        guard let fragment = textLayoutFragment(for: point) else { return nil }
        let frame = fragment.layoutFragmentFrame
        for line in fragment.textLineFragments {
            let box = line.typographicBounds.offsetBy(dx: frame.minX, dy: frame.minY)
            guard box.contains(point) else { continue }
            let at = line.characterIndex(for: CGPoint(x: point.x - box.minX, y: point.y - box.minY))
            guard NSLocationInRange(at, line.characterRange) else { return nil }
            return line.attributedString.attribute(.goal, at: at, effectiveRange: nil) as? Goal
        }
        return nil
    }
}

extension Editor {
    /// `point` 从正文左上角算起。
    func target(at point: CGPoint, in manager: NSTextLayoutManager) -> PageTarget? {
        guard let fragment = manager.textLayoutFragment(for: point), let start = offset(of: fragment, in: manager),
              let look = look(at: start), let first = fragment.textLineFragments.first
        else { return nil }
        let frame = fragment.layoutFragmentFrame
        if case .task = look.bullet {
            let baseline = frame.minY + first.typographicBounds.minY + look.baseline
            let box = LineFragment.box(look, page: page, left: 0, baseline: baseline)
            if box.insetBy(dx: -10, dy: -(44 - box.height) / 2).contains(point) { return .box(start) }
        }
        if let picture = look.picture, point.y < frame.minY + picture.size.height, point.x < look.indent + picture.size.width {
            if picture.isLater { return .later(picture.target) }
            if picture.isInk { return .ink(picture.target) }
            return .picture(picture.target)
        }
        return look.isFolded ? nil : manager.goal(at: point).map(PageTarget.link)
    }

    private func offset(of fragment: NSTextLayoutFragment, in manager: NSTextLayoutManager) -> Int? {
        guard let content = manager.textContentManager else { return nil }
        return content.offset(from: content.documentRange.location, to: fragment.rangeInElement.location)
    }

    /// 勾上，或者去掉勾。光标留在原来的地方。
    func check(at place: Int) {
        press(.check, at: NSRange(location: place, length: 0))
    }
}
