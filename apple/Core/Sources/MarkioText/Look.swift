import Foundation

/// 编辑器照着画的样子：每一行是什么，行里哪几个字是什么，哪些标记这会儿收着。
///
/// 文字还是原文，一个不多一个不少，样子只是附在上面，光标、选区、输入法都不用换算位置。
/// 位置一律按 UTF-16 算。
public struct PaintLine: Equatable, Sendable {
    /// 含换行符。
    public var range: Range<Int>
    public var kind: PaintKind
    /// 在几层引用里。
    public var quote: Int
    /// 在第几层列表里。同一项后面几行也算，要缩到一样的位置。
    public var level: Int
    /// 列表项的第一行才有。
    public var bullet: PaintBullet?
    /// 按起点排好，不出这一行。可以套着：链接里的粗体两样都要。
    public var runs: [PaintRun]
    /// 这会儿收起来的几段，互不重叠。换行符不会在里面。
    public var hidden: [Range<Int>]
    /// 光标碰着、正露出来的标记，画得比正文淡。
    public var shown: [Range<Int>]
    /// 表格的一行里，每一格的内容在哪里。竖线和两边的空格一直收着，由界面对齐。
    public var cells: [PaintCell]

    public init(
        range: Range<Int>, kind: PaintKind, quote: Int = 0, level: Int = 0, bullet: PaintBullet? = nil,
        runs: [PaintRun] = [], hidden: [Range<Int>] = [], shown: [Range<Int>] = [], cells: [PaintCell] = []
    ) {
        (self.range, self.kind, self.quote, self.level, self.bullet) = (range, kind, quote, level, bullet)
        (self.runs, self.hidden, self.shown, self.cells) = (runs, hidden, shown, cells)
    }
}

public enum PaintKind: Equatable, Sendable {
    /// 隔开上下两段的空行，画成段距就好。
    case gap
    /// 真的空着的一行，光标可以停在这里写。
    case blank
    case body
    case heading(level: Int)
    /// 代码、图表的内容。
    case code
    /// 围栏那一行。
    case fence
    case math
    /// 画成一张图的公式、图表。光标不在里面时，图画在头一行上，其余几行收着。
    case drawing(Drawing)
    case tableHead, tableRule, table
    /// 分隔线。
    case rule
    /// 整段只有一张图。`target` 是解码后的目标，`label` 是说明文字。
    case picture(target: String, label: String)
    /// 提示块的第一行。
    case callout(kind: String)
    /// 文档开头的属性。
    case front
    case html
    case footnote
    /// 账号块。光标不在里面时整行都收着，由界面遮住。
    case credential
}

public struct Drawing: Hashable, Sendable {
    public enum Kind: Hashable, Sendable { case formula, diagram }

    public var kind: Kind
    public var source: String
    public var isFirst: Bool
    public var isLast: Bool
    public var isFence: Bool
    /// 光标在里面，露着原文。
    public var isOpen = false

    public init(kind: Kind, source: String, isFirst: Bool, isLast: Bool, isFence: Bool, isOpen: Bool = false) {
        (self.kind, self.source, self.isFirst, self.isLast, self.isFence, self.isOpen) = (kind, source, isFirst, isLast, isFence, isOpen)
    }
}

public struct PaintBullet: Equatable, Sendable {
    public enum Kind: Equatable, Sendable {
        case dot, number
        /// `mark` 是方括号里那个字的位置，勾选只改它。
        case task(done: Bool, mark: Int)
    }

    public var kind: Kind
    /// 后面的空格也算在内，正文从这里往后开始。
    public var range: Range<Int>

    public init(kind: Kind, range: Range<Int>) { (self.kind, self.range) = (kind, range) }
}

public struct PaintRun: Equatable, Sendable {
    public enum Kind: Equatable, Sendable {
        case strong, emphasis, strike, highlight, code, math, html, tag, footnote
        /// 排得出来的公式。收着的时候画成公式，光标碰到了才露出原文。
        case formula(String)
        /// 代码里的几个字。
        case ink(CodeInk)
        /// 夹在字里的图。
        case image(target: String)
        /// `isExternal` 的 `target` 是完整网址，其余的交给链接规则去找。
        case link(target: String, anchor: String?, isExternal: Bool)
    }

    public var range: Range<Int>
    public var kind: Kind

    public init(range: Range<Int>, kind: Kind) { (self.range, self.kind) = (range, kind) }
}

public struct PaintCell: Equatable, Sendable {
    public enum Align: Equatable, Sendable { case start, center, end }

    public var range: Range<Int>
    public var align: Align

    public init(range: Range<Int>, align: Align) { (self.range, self.align) = (range, align) }
}

/// 把 `range` 换成 `text`。
public struct TextEdit: Equatable, Sendable {
    public var range: Range<Int>
    public var text: String

    public init(range: Range<Int>, text: String) { (self.range, self.text) = (range, text) }
}

/// 一次按键、一次撤销要改的地方。
public struct TextChange: Equatable, Sendable {
    /// 从后往前，互不重叠，挨个改过去位置不会错。
    public var edits: [TextEdit]
    /// 改完以后光标都在哪里，从前往后排。空的就让光标跟着原来的字走。
    public var carets: [Range<Int>]

    public init(edits: [TextEdit], carets: [Range<Int>]) { (self.edits, self.carets) = (edits, carets) }

    public init(edits: [TextEdit], select: Range<Int>? = nil) { self.init(edits: edits, carets: select.map { [$0] } ?? []) }

    /// 只要一个的地方用。
    public var select: Range<Int>? {
        get { carets.first }
        set { carets = newValue.map { [$0] } ?? [] }
    }
}

/// 有特别意思的按键和按钮。
public enum TextKey: Equatable, Sendable {
    case enter, backspace, tab, backTab
    case strong, emphasis, strike, highlight, code, link
    case body, heading(level: Int), dots, numbers, tasks, quote
    /// 勾上或去掉选区起点那一行的任务。
    case check
    /// 另起一段放进去：一张图、一张手写、一个表格。
    case insert(block: String)
    /// 写好了的一段放在后面，不像上面那个还留一行接着写。
    case place(block: String)
    /// 放进去以后光标停在里面，`caret` 从 `block` 的开头数起。
    case open(block: String, caret: Int)
}
