import Foundation

/// 语法树的一个节点。整棵树按出现的先后排成一列，嵌套再深也不用递归。
struct Node: Equatable {
    var kind: Kind
    /// 内容不是照抄原文的（解过实体、去过缩进），`from` 到 `to` 指的是块里 `pool` 的一段。
    var isPooled = false
    /// 原文里的位置，从这一块的开头数起。
    var start: Int32
    var end: Int32
    /// 后代到哪个下标为止，不含。
    var stop: Int32 = 0
    /// 文字内容在哪里。链接、脚注、提示块是 `links`、`names` 里的下标。
    var from: Int32 = 0
    var to: Int32 = 0

    init(_ kind: Kind, _ start: Int, _ end: Int, from: Int = 0, to: Int = 0) {
        (self.kind, self.start, self.end, self.from, self.to) = (kind, Int32(start), Int32(end), Int32(from), Int32(to))
    }
}

enum Kind: Equatable {
    case paragraph, heading(level: UInt8)
    /// `from` 是 `names` 里的类型名。
    case quote, callout, calloutTitle
    /// 任务的 `from` 是方括号里那个字的位置。
    case list, item, task(isDone: Bool)
    case table, row(isHead: Bool), cell(PaintCell.Align)
    /// `indented` 是缩进出来的代码，没有围栏。
    case code, indented, diagram, math, html, rule, credential
    /// `from` 是 `names` 里的名字。
    case footnote
    /// 引用式链接的定义，不画也不进搜索。
    case definition
    /// `%%…%%` 注释块与单独成行的 `^块编号`（`from` 是 `names` 里的编号）。
    case comment, blockId

    case text, softBreak, hardBreak, escape
    case codeSpan, mathSpan(isDisplay: Bool), htmlSpan
    case commentSpan, blockIdSpan
    case strong, emphasis, strike, highlight
    /// `from` 是 `links` 里的下标。
    case link
    case footnoteMark

    /// 里面可以再放段落、列表这些。
    var holdsBlocks: Bool {
        switch self {
        case .quote, .callout, .item, .task, .footnote: true
        default: false
        }
    }

    /// 里面直接放文字的块。
    var isLeaf: Bool {
        switch self {
        case .paragraph, .heading, .calloutTitle, .table, .code, .indented, .diagram, .math, .html, .credential, .comment, .blockId: true
        default: false
        }
    }
}

struct LinkNode: Equatable {
    var kind: Link.Kind
    var target: Target
    /// 双链里写明的显示文字。普通链接的显示文字在子节点里。
    var label: String?
    /// 目标在原文里的位置，从这一块的开头数起。
    var place = 0..<0
    /// 引用式链接用的名字，目标写在定义那里。
    var definition: String?
}

/// 一条引用式链接的定义。
struct Definition: Equatable {
    var name: String
    var target: Target
    /// 从这一块的开头数起。
    var place: Range<Int>
}

/// 顶层的一块，连同后面的空行。位置都从自己的开头数起，前面增减了字也不用动它。
///
/// 每一块从头解析都是同一个结果，和前面写了什么无关：改一个字只要重算碰到的那一两块。
/// 例外只有三样，都记在这里：没有结尾的 `$$`、引用的名字、混在别处的账号块。
final class Chunk {
    var nodes: [Node] = []
    var links: [LinkNode] = []
    var names: [String] = []
    var pool: [UInt16] = []

    var length = 0
    /// 这里有一个 `$$` 到文末也没有结尾，后面补上了结尾就要重算。
    var hasOpenMath = false
    var definitions: [Definition] = []
    /// 脚注的名字。
    var notes: [String] = []
    /// 查过哪些名字，脚注的前面带 `^`。
    var asked: Set<String> = []
    /// 没写对的账号块从哪里开始。
    var strays: [Stray] = []
    var front: Front?

    private var painted: Look?
    /// 算过样子没有。
    var isPainted: Bool { painted != nil }

    /// 这一块画出来的样子，用到时才算。`source` 是这一块自己的原文。
    func look(in source: Units) -> Look {
        if let painted { return painted }
        var builder = LookBuilder(self, source)
        let look = builder.build()
        painted = look
        return look
    }

    /// 直接的子节点，挨个给出下标。
    func forChildren(of parent: Int, _ body: (Int) -> Void) {
        var at = parent + 1
        while at < Int(nodes[parent].stop) {
            body(at)
            at = Int(nodes[at].stop)
        }
    }

    /// 节点的文字内容，`source` 从这一块的开头数起。
    func read<T>(_ node: Node, in source: Units, _ body: (Units) -> T) -> T {
        let from = Int(node.from), count = Int(node.to) - from
        guard node.isPooled else { return body(Units(source.base + from, count: count)) }
        return pool.withUnsafeBufferPointer { body(Units($0.baseAddress! + from, count: count)) }
    }
}

/// 看起来是账号块开头的一行。
struct Stray: Equatable {
    /// 围栏的位置、字符和长度。
    var at: Int
    var mark: UInt16
    var length: Int
}
