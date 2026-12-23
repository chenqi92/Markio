import Foundation

/// 公式写成 MathML，浏览器自己排。
extension Formula {
    func web(_ source: String, isDisplay: Bool) -> String {
        var body = "<mrow>\(root.web(isDisplay ? .display : .text))</mrow>"
        if let tag { body = "<mtable displaystyle=\"true\" class=\"mk-tagged\"><mtr><mtd>\(body)</mtd><mtd><mtext>(\(tag.webSafe))</mtext></mtd></mtr></mtable>" }
        let note = "<annotation encoding=\"application/x-tex\">\(source.trimmed.webSafe)</annotation>"
        return "<math\(isDisplay ? " display=\"block\"" : "")><semantics>\(body)\(note)</semantics></math>"
    }
}

extension MathNode {
    /// 正好一个元素，能当底数、分子。
    private func one(_ style: Style) -> String { "<mrow>\(web(style))</mrow>" }

    fileprivate func web(_ now: Style) -> String {
        // 分子分母、根号里面，不比外面大。
        let inner = now == .display ? .text : now
        switch self {
        case .row(let nodes): return Self.spread(nodes, now)
        case .sign(let text, let role): return Self.sign(text, role, now)
        case .name(let text, _): return "<mi mathvariant=\"normal\">\(text.webSafe)</mi>"
        case .words(let text, let voice):
            let name = switch voice {
            case .plain: ""
            case .bold: " class=\"mk-b\""
            case .italic: " class=\"mk-i\""
            case .sans: " class=\"mk-sf\""
            case .mono: " class=\"mk-tt\""
            }
            // 两头的空格浏览器会吃掉，换成不会断的。
            return "<mtext\(name)>\(text.webSafe.replacingOccurrences(of: " ", with: "\u{A0}"))</mtext>"
        case .space(let width): return "<mspace width=\"\(Self.em(width))\"/>"
        case .fraction(let top, let bottom, let hasLine, let style):
            let body = "<mfrac\(hasLine ? "" : " linethickness=\"0\"")>\(top.one(inner))\(bottom.one(inner))</mfrac>"
            return style.map { Self.styled($0, body) } ?? body
        case .root(let node, let index):
            return index.map { "<mroot>\(node.one(inner))\($0.one(.tiny))</mroot>" } ?? "<msqrt>\(node.web(inner))</msqrt>"
        case .scripts(let base, let below, let above, let isLimits): return Self.scripts(base, below, above, isOver: isLimits && now == .display, now)
        case .fenced(let parts, let left, let middles, let right):
            var out = "<mrow>" + Self.fence(left, "prefix")
            for (at, part) in parts.enumerated() { out += (at > 0 ? Self.fence(middles[at - 1], "infix") : "") + part.web(now) }
            return out + Self.fence(right, "postfix") + "</mrow>"
        case .sized(let text, let size, let role):
            let form = role == .opening ? "prefix" : role == .closing ? "postfix" : "infix"
            return "<mo form=\"\(form)\" stretchy=\"true\" symmetric=\"true\" lspace=\"0\" rspace=\"0\" minsize=\"\(Self.em(size))\" maxsize=\"\(Self.em(size))\">\(text.webSafe)</mo>"
        case .accent(let node, let mark, let isWide, let isBelow):
            let sign = "<mo stretchy=\"\(isWide)\">\(mark.webSafe)</mo>"
            return isBelow ? "<munder accentunder=\"true\">\(node.one(now))\(sign)</munder>" : "<mover accent=\"true\">\(node.one(now))\(sign)</mover>"
        case .arrow(let sign, let above, let below):
            let pad = { (node: MathNode) in "<mpadded width=\"+1em\" lspace=\".5em\">\(node.one(.script))</mpadded>" }
            let arrow = "<mo stretchy=\"true\" minsize=\"1.6em\">\(sign.webSafe)</mo>"
            return below.map { "<munderover>\(arrow)\(pad($0))\(pad(above))</munderover>" } ?? "<mover>\(arrow)\(pad(above))</mover>"
        case .grid(let rows, let sides, let isTight, let isDisplay): return Self.grid(rows, sides, isTight, isDisplay)
        case .styled(let style, let node): return Self.styled(style, node.web(style))
        case .roled(let node, _): return node.one(now)
        case .phantom(let node): return "<mphantom>\(node.web(now))</mphantom>"
        case .boxed(let node): return "<mrow class=\"mk-boxed\">\(node.web(now))</mrow>"
        case .cancelled(let node): return "<mrow class=\"mk-cancel\">\(node.web(now))</mrow>"
        }
    }

    private static func em(_ width: Double) -> String { "\((width * 1000).rounded() / 1000)em" }

    /// 算式里的运算、关系浏览器自己会空开，函数名两边要自己空。
    private static func spread(_ nodes: [MathNode], _ now: Style) -> String {
        var out = "", last: MathNode?
        for node in nodes {
            if let last, last.isName && node.isWordy || node.isName && (last.isWordy || last.isClosing) { out += "<mspace width=\"0.167em\"/>" }
            // 打头的、跟在别的运算后面的减号是负号，挨着后面的字。
            if case .sign(let text, .binary) = node, last?.wantsMore ?? true { out += sign(text, .ordinary, now) } else { out += node.web(now) }
            last = node
        }
        return out
    }

    private var isName: Bool {
        switch self {
        case .name: true
        case .scripts(let base, _, _, _): base.isName
        default: false
        }
    }

    /// 后面还等着东西，这时候来的减号不是在相减。
    private var wantsMore: Bool {
        switch self {
        case .sign(_, let role): [.binary, .relation, .opening, .punctuation, .large].contains(role)
        case .arrow: true
        default: false
        }
    }

    private var isClosing: Bool { if case .sign(_, .closing) = self { true } else { false } }

    /// 字母、数字、分式这些实在的东西。
    private var isWordy: Bool {
        switch self {
        case .sign(_, let role): role == .ordinary
        case .space, .row: false
        case .scripts(let base, _, _, _): base.isWordy || base.isName
        default: true
        }
    }

    private static func sign(_ text: String, _ role: Role, _ now: Style) -> String {
        let safe = text.webSafe
        switch role {
        case .ordinary, .inner:
            if text.allSatisfy({ $0.isNumber || $0 == "." }) { return "<mn>\(safe)</mn>" }
            // 负号、撇号这些当普通的字，不让浏览器照运算空开。
            return "<mi mathvariant=\"normal\">\(safe)</mi>"
        case .opening: return "<mo form=\"prefix\" stretchy=\"false\">\(safe)</mo>"
        case .closing: return "<mo form=\"postfix\" stretchy=\"false\">\(safe)</mo>"
        case .binary, .relation: return "<mo form=\"infix\" stretchy=\"false\"\(now == .script || now == .tiny ? " lspace=\"0\" rspace=\"0\"" : "")>\(safe)</mo>"
        case .punctuation: return "<mo separator=\"true\">\(safe)</mo>"
        case .large: return "<mo movablelimits=\"false\">\(safe)</mo>"
        }
    }

    private static func fence(_ text: String, _ form: String) -> String {
        text.isEmpty || text == "." ? "" : "<mo form=\"\(form)\" fence=\"true\" stretchy=\"true\" symmetric=\"true\">\(text.webSafe)</mo>"
    }

    private static func styled(_ style: Style, _ body: String) -> String {
        "<mstyle displaystyle=\"\(style == .display)\" scriptlevel=\"\(max(0, style.rawValue - 1))\">\(body)</mstyle>"
    }

    private static func scripts(_ base: MathNode, _ below: MathNode?, _ above: MathNode?, isOver: Bool, _ now: Style) -> String {
        let (name, body) = (isOver ? ("munder", "mover") : ("msub", "msup"), base.one(now))
        switch (below, above) {
        case let (below?, above?): return isOver ? "<munderover>\(body)\(below.one(.script))\(above.one(.script))</munderover>" : "<msubsup>\(body)\(below.one(.script))\(above.one(.script))</msubsup>"
        case let (below?, nil): return "<\(name.0)>\(body)\(below.one(.script))</\(name.0)>"
        case let (nil, above?): return "<\(name.1)>\(body)\(above.one(.script))</\(name.1)>"
        case (nil, nil): return body
        }
    }

    private static func grid(_ rows: [[MathNode]], _ sides: [Side], _ isTight: Bool, _ isDisplay: Bool) -> String {
        let isAligned = isDisplay && sides.count == 2 && sides[0] == .trailing
        let name = isAligned ? " class=\"mk-aligned\"" : isTight ? " class=\"mk-tight\"" : ""
        var out = "<mtable\(isDisplay ? " displaystyle=\"true\"" : "")\(name)>"
        for cells in rows {
            out += "<mtr>"
            for (at, cell) in cells.enumerated() {
                let body = cell.web(isDisplay ? .display : .text)
                switch sides.isEmpty ? .center : sides[at % sides.count] {
                case .leading:
                    // 等号写在一列的开头时，前面补一个空的，浏览器才照中间的样子空开。
                    out += "<mtd class=\"mk-l\">\(at > 0 && body.hasPrefix("<mo") ? "<mrow></mrow>" : "")\(body)</mtd>"
                case .trailing: out += "<mtd class=\"mk-r\">\(body)</mtd>"
                case .center: out += "<mtd>\(body)</mtd>"
                }
            }
            out += "</mtr>"
        }
        return out + "</mtable>"
    }
}
