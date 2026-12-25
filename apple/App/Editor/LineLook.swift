import CoreGraphics
import Foundation
import MarkioText
import SwiftUI

extension NSAttributedString.Key {
    /// 这一行怎么画，见 `LineLook`。
    static let look = NSAttributedString.Key("markio.look")
    /// 字底下垫的颜色：荧光、行内代码。
    static let wash = NSAttributedString.Key("markio.wash")
    /// 中文的强调点在字下面，不把字弄斜。
    static let dots = NSAttributedString.Key("markio.dots")
    /// 点了去哪里，见 `Goal`。
    static let goal = NSAttributedString.Key("markio.goal")
    /// 夹在字里的公式，挂在收起来的头一个字上。见 `InlineMath`。
    static let formula = NSAttributedString.Key("markio.formula")
}

/// 一个链接指向哪里。
final class Goal: NSObject, @unchecked Sendable {
    let target: String
    /// 要翻到哪个标题。
    let anchor: String?
    let isExternal: Bool

    init(target: String, anchor: String?, isExternal: Bool) {
        (self.target, self.anchor, self.isExternal) = (target, anchor, isExternal)
    }

    override func isEqual(_ object: Any?) -> Bool {
        guard let other = object as? Goal else { return false }
        return target == other.target && anchor == other.anchor && isExternal == other.isExternal
    }

    override var hash: Int { target.hashValue }
}

/// 一行怎么画，挂在这一行的文字上，排版时取用。生成以后不再变。
final class LineLook: NSObject, @unchecked Sendable {
    /// 连成一片的几行共用一块底，或者一条竖线。
    enum Block: Equatable, Sendable { case code, front, credential, table, quote, callout(String) }

    enum Bullet: Equatable, Sendable { case dot(level: Int), number(String), task(done: Bool) }

    /// 表格的一格，位置从行首算起。`left` 是这一格的左边。
    struct Cell: Equatable, @unchecked Sendable {
        var start, end: Int
        var align: PaintCell.Align
        /// 带着样子的内容。放不下、要自己折行画时，原文收起来了，照这一份画。
        var words = NSAttributedString()
        var ink = PlatformColor.black
        var left: CGFloat = 0
        var width: CGFloat = 0
    }

    struct Picture: Equatable, Sendable {
        var target: String
        var label: String
        var size: CGSize = .zero
        var desiredWidth: CGFloat?
        var isInk = false
        var isLater = false
        var isRemote = false
        var laterName = ""
        var percent: Int?
    }

    /// 画出来的公式、图表。
    struct Figure: Equatable, Sendable {
        enum Sight: Equatable, Sendable { case formula(MathPicture, tag: String?), diagram(DiagramPicture), waiting }

        var sight: Sight
        /// 画多大。
        var size: CGSize
        var scale: CGFloat = 1
        /// 露着原文，这是底下的样子。
        var isPreview = false
    }

    let kind: PaintKind
    let block: Block?
    let quote: Int
    /// 正文从纸的左边缩进多少。
    let indent: CGFloat
    /// 这一片的底色从哪里开始，比正文靠左。
    let edge: CGFloat
    /// 接着往下打字用的样子，不受光标旁边收起来的标记影响。
    let font: PlatformFont
    let ink: PlatformColor
    let bullet: Bullet?
    /// 基线离这一行顶上多远。系统把字放在行底，要往上挪一点才在正中。
    let baseline: CGFloat
    /// 整行的原文都收着，只看得到画出来的东西。
    let isFolded: Bool
    let above, below: CGFloat
    let picture: Picture?
    let figure: Figure?
    let cells: [Cell]
    /// 格子放不下，字由我们自己折行画。
    let isWrapped: Bool
    /// 表格的一行原本是什么，位置从行首算起。自己折行的时候样子都换掉了，重新放得下时照它恢复。
    let plain: PaintLine?
    /// 是不是这一片的头一行、末一行。
    let isFirst, isLast: Bool
    /// 大标题印在一条通栏的色带上。
    let isBand: Bool
    /// 专注的时候，不在写的那几段画淡。
    let isDim: Bool

    struct Plan {
        var kind: PaintKind = .body
        var block: Block?
        var quote = 0
        var indent: CGFloat = 0
        var edge: CGFloat = 0
        var font = PlatformFont.systemFont(ofSize: 17)
        var ink = PlatformColor.black
        var bullet: Bullet?
        var baseline: CGFloat = 0
        var isFolded = false
        var above: CGFloat = 0
        var below: CGFloat = 0
        var picture: Picture?
        var figure: Figure?
        var cells: [Cell] = []
        var isWrapped = false
        var plain: PaintLine?
        var isFirst = true
        var isLast = true
        var isBand = false
        var isDim = false
    }

    init(_ draft: Plan) {
        kind = draft.kind
        block = draft.block
        quote = draft.quote
        indent = draft.indent
        edge = draft.edge
        font = draft.font
        ink = draft.ink
        bullet = draft.bullet
        baseline = draft.baseline
        isFolded = draft.isFolded
        above = draft.above
        below = draft.below
        picture = draft.picture
        figure = draft.figure
        cells = draft.cells
        isWrapped = draft.isWrapped
        plain = draft.plain
        isFirst = draft.isFirst
        isLast = draft.isLast
        isBand = draft.isBand
        isDim = draft.isDim
    }

    /// 换掉几样，其余照旧。
    func with(_ change: (inout Plan) -> Void) -> LineLook {
        var draft = Plan(
            kind: kind, block: block, quote: quote, indent: indent, edge: edge, font: font, ink: ink, bullet: bullet,
            baseline: baseline, isFolded: isFolded,
            above: above, below: below, picture: picture, figure: figure, cells: cells, isWrapped: isWrapped, plain: plain, isFirst: isFirst, isLast: isLast, isBand: isBand, isDim: isDim
        )
        change(&draft)
        return LineLook(draft)
    }

    /// 画出来一样不一样。
    ///
    /// 不写成 `isEqual`：系统给每一种样子编号，内容相同就算同一种的话，几千行要两两比一遍，一百 KB 就得等二十秒。
    func isSame(as other: LineLook) -> Bool {
        kind == other.kind && block == other.block && quote == other.quote && indent == other.indent && edge == other.edge
            && font == other.font && ink == other.ink
            && bullet == other.bullet && baseline == other.baseline && isFolded == other.isFolded && above == other.above
            && below == other.below && picture == other.picture && figure == other.figure && cells == other.cells && isWrapped == other.isWrapped && plain == other.plain
            && isFirst == other.isFirst && isLast == other.isLast && isBand == other.isBand && isDim == other.isDim
    }
}
