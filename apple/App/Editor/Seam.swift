#if os(iOS)
import UIKit

/// 换行是 `\r\n` 的笔记里，系统的方向键会停在这两个字符中间。在那里打的字，存好以后会从中间断成两行。
struct Seam {
    /// 上一次停在哪里，看得出是往哪边走的。
    private var last = NSRange(location: 0, length: 0)

    /// 往右迈进去的接着到下一行，别的都退回这一行的末尾。
    mutating func settle(_ now: NSRange, in text: NSString) -> NSRange {
        func moved(_ at: Int, _ was: Int) -> Int {
            guard at > 0, at < text.length, text.character(at: at) == 10, text.character(at: at - 1) == 13 else { return at }
            return was == at - 1 ? at + 1 : at - 1
        }
        let start = moved(now.location, last.location), end = now.length == 0 ? start : moved(NSMaxRange(now), NSMaxRange(last))
        last = NSRange(location: start, length: max(0, end - start))
        return last
    }
}

@MainActor
extension UITextView {
    /// 停在中间的该挪到哪里，不用挪就是空的。拼到一半的不动。
    func outside(_ seam: inout Seam) -> NSRange? {
        guard markedTextRange == nil else { return nil }
        let next = seam.settle(selectedRange, in: textStorage.mutableString)
        return next == selectedRange ? nil : next
    }

    /// 停在一行的开头退格，系统只退掉换行的后一半，那一行还是断着的。先把整个换行选上，一起退掉。
    func grasp() {
        let at = selectedRange, text = textStorage.mutableString
        guard markedTextRange == nil, at.length == 0, at.location > 1, text.character(at: at.location - 1) == 10, text.character(at: at.location - 2) == 13 else { return }
        selectedRange = NSRange(location: at.location - 2, length: 2)
    }
}
#endif
