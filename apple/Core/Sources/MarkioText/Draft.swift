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
    public private(set) var text: String

    public init(_ text: String) { self.text = text }

    /// 屏幕上已经改了，来说一声。连着打的字合成一步撤销。
    public func edit(_ range: Range<Int>, with new: String) { fatalError("待写") }

    /// 按键或者点了按钮。空的就照系统平常的来。
    public func press(_ key: TextKey, select: Range<Int>) -> TextChange? { fatalError("待写") }

    public var canUndo: Bool { fatalError("待写") }
    public var canRedo: Bool { fatalError("待写") }
    public func undo() -> TextChange? { fatalError("待写") }
    public func redo() -> TextChange? { fatalError("待写") }

    /// 整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。
    public func replace(with new: String) -> TextChange? { fatalError("待写") }

    /// 从 `ticket` 那一次到现在，哪几行要重新涂。0 是整篇。
    public func paint(since ticket: Int, select: Range<Int>) -> Paint { fatalError("待写") }
}
