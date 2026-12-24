import Foundation

/// 一个 TeX 公式。看不懂的写法整个不认，界面就照原文放着。
public struct Formula: Equatable, Sendable {
    public let root: MathNode
    /// 写在最右边的编号。
    public let tag: String?

    public init?(_ source: String) {
        guard source.utf16.count <= MathParser.most, source.contains(where: { !$0.isWhitespace }) else { return nil }
        var parser = MathParser(source)
        guard let rows = try? parser.rows(until: "") else { return nil }
        root = rows.count == 1 && rows[0].count == 1 ? rows[0][0] : .grid(rows, sides: [.trailing, .leading], isTight: false, isDisplay: true)
        tag = parser.tag
    }
}

/// 公式的语法树。字母已经换成数学字母区里的，照着画就好。
public indirect enum MathNode: Equatable, Sendable {
    /// 两样东西挨着时空多少，由它们各是什么定。
    public enum Role: Int, Sendable { case ordinary, large, binary, relation, opening, closing, punctuation, inner }

    public enum Style: Int, Sendable { case display, text, script, tiny }

    public enum Side: Sendable { case leading, center, trailing }

    public enum Voice: Sendable { case plain, bold, italic, sans, mono }

    case row([MathNode])
    case sign(String, Role)
    /// sin、lim 这些。
    case name(String, hasLimits: Bool)
    case words(String, Voice)
    /// 按字号算。
    case space(Double)
    case fraction(MathNode, MathNode, hasLine: Bool, style: Style?)
    case root(MathNode, index: MathNode?)
    /// `isLimits` 的写在正上正下，行里的公式除外。
    case scripts(MathNode, below: MathNode?, above: MathNode?, isLimits: Bool)
    /// 跟着里面长高的括号，中间也可以有几根。
    case fenced([MathNode], left: String, middles: [String], right: String)
    case sized(String, Double, Role)
    case accent(MathNode, String, isWide: Bool, isBelow: Bool)
    case arrow(String, above: MathNode, below: MathNode?)
    case grid([[MathNode]], sides: [Side], isTight: Bool, isDisplay: Bool)
    case styled(Style, MathNode)
    case roled(MathNode, Role)
    case phantom(MathNode), boxed(MathNode), cancelled(MathNode)

    static let empty = MathNode.row([])
}

struct MathParser {
    struct Unknown: Error {}

    static let most = 20_000
    /// 一层套一层最多这么深。别的线程只有 512 KB 的栈，所以一层层往里读的几个函数都写得小，不往里读的另放。
    static let deepest = 48
    private static let stops: Set<String> = ["&", "\\\\", "\\cr", "\\newline", "\\end", "\\right", "\\middle"]

    private let source: [Unicode.Scalar]
    private var at = 0, depth = 0, font = ""
    private(set) var tag: String?

    init(_ source: String, depth: Int = 0) { (self.source, self.depth) = (Array(source.unicodeScalars), depth) }

    // MARK: 一个一个记号

    private mutating func skip() {
        while at < source.count {
            if source[at].properties.isWhitespace { at += 1 } else if source[at] == "%" {
                while at < source.count, source[at] != "\n" { at += 1 }
            } else { return }
        }
    }

    /// 下一个记号，命令带着开头的反斜杠。
    private mutating func token() -> String {
        skip()
        guard at < source.count else { return "" }
        guard source[at] == "\\", at + 1 < source.count else { return String(source[at]) }
        var end = at + 1
        while end < source.count, source[end].isASCII, source[end].properties.isAlphabetic { end += 1 }
        return string(at, max(end, at + 2))
    }

    private func string(_ from: Int, _ to: Int) -> String { String(String.UnicodeScalarView(source[from..<to])) }

    private mutating func take(_ it: String) -> Bool {
        guard !it.isEmpty, token() == it else { return false }
        at += it.unicodeScalars.count
        return true
    }

    private mutating func next() -> String {
        let it = token()
        at += it.unicodeScalars.count
        return it
    }

    /// 花括号里照原样的字。
    private mutating func raw() throws(Unknown) -> String {
        guard take("{") else { throw Unknown() }
        let from = at
        var depth = 1
        while at < source.count {
            switch source[at] {
            case "\\": at += 1
            case "{": depth += 1
            case "}":
                depth -= 1
                if depth == 0 {
                    at += 1
                    return string(from, at - 1)
                }
            default: break
            }
            at += 1
        }
        throw Unknown()
    }

    // MARK: 一串

    /// 方括号里的一段。
    private mutating func optional() throws(Unknown) -> MathNode? {
        guard take("[") else { return nil }
        let inside = try list(until: "]")
        guard take("]") else { throw Unknown() }
        return Self.row(inside)
    }

    /// 命令后面的一样东西：花括号里的一组，或者一个记号。
    private mutating func argument() throws(Unknown) -> MathNode {
        if token().isEmpty { throw Unknown() }
        // `\hat \hat \hat…` 不写花括号也是一层套一层。
        depth += 1
        defer { depth -= 1 }
        if depth > Self.deepest { throw Unknown() }
        guard take("{") else { return try atom() ?? .empty }
        let font = font
        let inside = try list(until: "}")
        self.font = font
        guard take("}") else { throw Unknown() }
        return Self.row(inside)
    }

    private static func row(_ nodes: [MathNode]) -> MathNode { nodes.count == 1 ? nodes[0] : .row(nodes) }

    /// 读到结束，`&` 分列，`\\` 分行。
    mutating func rows(until end: String) throws(Unknown) -> [[MathNode]] {
        var out: [[MathNode]] = [[]]
        while true {
            out[out.count - 1].append(Self.row(try list(until: end)))
            if take("&") { continue }
            if take("\\\\") || take("\\cr") || take("\\newline") {
                _ = try optional()
                out.append([])
                continue
            }
            guard token() == end else { throw Unknown() }
            if out.count > 1, out[out.count - 1] == [.empty] { out.removeLast() }
            return out
        }
    }

    private mutating func list(until end: String) throws(Unknown) -> [MathNode] {
        depth += 1
        defer { depth -= 1 }
        if depth > Self.deepest { throw Unknown() }
        var out: [MathNode] = []
        while true {
            let next = token()
            if next == end || Self.stops.contains(next) { return out }
            if next.isEmpty || next == "}" { throw Unknown() }
            // a \over b 这种把前后分开的。
            if next == "\\over" || next == "\\choose" || next == "\\atop" {
                at += next.unicodeScalars.count
                let body = MathNode.fraction(Self.row(out), Self.row(try list(until: end)), hasLine: next == "\\over", style: nil)
                return [next == "\\choose" ? .fenced([body], left: "(", middles: [], right: ")") : body]
            }
            if let it = try scripted() { out.append(it) }
        }
    }

    /// 一样东西连着它的上下标。
    private mutating func scripted() throws(Unknown) -> MathNode? {
        var base: MathNode?
        let next = token()
        if next != "^", next != "_", next != "'" {
            base = try atom()
            if base == nil { return nil }
        }
        var isLimits = base.map(Self.wantsLimits) ?? false
        while true {
            if take("\\limits") { isLimits = true } else if take("\\nolimits") { isLimits = false } else { break }
        }
        var (below, above, hasPrime) = (MathNode?.none, MathNode?.none, false)
        while true {
            switch token() {
            case "_":
                guard below == nil else { throw Unknown() }
                _ = take("_")
                below = try argument()
            case "^":
                guard above == nil || hasPrime else { throw Unknown() }
                _ = take("^")
                let it = try argument()
                above = above.map { Self.row([$0, it]) } ?? it
                hasPrime = false
            case "'":
                guard above == nil else { throw Unknown() }
                var primes = ""
                while take("'") { primes += "′" }
                (above, hasPrime) = (.sign(primes, .ordinary), true)
            default:
                if below == nil, above == nil { return base }
                return .scripts(base ?? .empty, below: below, above: above, isLimits: isLimits)
            }
        }
    }

    private static func wantsLimits(_ node: MathNode) -> Bool {
        switch node {
        case let .sign(it, role): role == .large && !"∫∬∭∮∯∰".contains(it)
        case let .name(_, hasLimits): hasLimits
        case let .accent(_, mark, _, _): mark == "⏞" || mark == "⏟"
        case let .roled(_, role): role == .large
        default: false
        }
    }

    // MARK: 一样东西

    private func letter(_ it: Unicode.Scalar, isUpright: Bool = false) -> MathNode {
        if font == "rm" || isUpright && font.isEmpty { return .sign(String(it), .ordinary) }
        return .sign(String(MathSigns.dress(it, font.isEmpty ? "it" : font)), .ordinary)
    }

    /// 空的是换字体这种自己不占地方的。
    private mutating func atom() throws(Unknown) -> MathNode? {
        let it = next()
        if it == "{" {
            at -= 1
            return try argument()
        }
        guard it.hasPrefix("\\") else { return try plain(it) }
        guard it.unicodeScalars.count > 1 else { throw Unknown() }
        return try command(String(it.dropFirst()))
    }

    /// 字母、数字、标点、汉字。
    @inline(never)
    private mutating func plain(_ it: String) throws(Unknown) -> MathNode {
        guard let first = it.unicodeScalars.first else { throw Unknown() }
        let isNumber = { (scalar: Unicode.Scalar) in ("0"..."9").contains(scalar) }
        switch first {
        case _ where isNumber(first) || first == "." && at < source.count && isNumber(source[at]):
            var digits = it
            while at < source.count, isNumber(source[at]) || source[at] == "." && at + 1 < source.count && isNumber(source[at + 1]) {
                digits.unicodeScalars.append(source[at])
                at += 1
            }
            let own = font == "it" || font == "rm" ? "" : font
            return .sign(String(String.UnicodeScalarView(digits.unicodeScalars.map { own.isEmpty ? $0 : MathSigns.dress($0, own) })), .ordinary)
        case "a"..."z", "A"..."Z":
            // \mathrm{abc} 是一个词，不是三个字母。
            guard font == "rm" else { return letter(first) }
            var word = it
            while at < source.count, source[at].isASCII, source[at].properties.isAlphabetic {
                word.unicodeScalars.append(source[at])
                at += 1
            }
            return .sign(word, .ordinary)
        case "(", "[": return .sign(it, .opening)
        case ")", "]": return .sign(it, .closing)
        case "!", "?": return .sign(it, .closing)
        case "|", "/", ".": return .sign(it, .ordinary)
        case "-": return .sign("−", .binary)
        case "*": return .sign("∗", .binary)
        case "+": return .sign(it, .binary)
        case "=", "<", ">", ":": return .sign(it, .relation)
        case ",", ";": return .sign(it, .punctuation)
        case "~": return .space(0.25)
        case "$", "#", "\\", "^", "_", "&", "}": throw Unknown()
        case "Α"..."Ω": return letter(first, isUpright: true)
        case "α"..."ω": return letter(first)
        default: break
        }
        if first.properties.generalCategory == .mathSymbol {
            return .sign(it, MathSigns.joins.values.contains(it) ? .binary : MathSigns.relations.values.contains(it) ? .relation : .ordinary)
        }
        if first.value < 0x2600, first.properties.generalCategory == .otherSymbol { return .sign(it, .ordinary) }
        // 汉字和别的文字连着写在一起。
        var words = it
        while at < source.count, !source[at].isASCII, source[at].properties.generalCategory != .mathSymbol, !("Α"..."ω").contains(source[at]) {
            words.unicodeScalars.append(source[at])
            at += 1
        }
        return .words(words, .plain)
    }

    private mutating func command(_ name: String) throws(Unknown) -> MathNode? {
        if let it = symbol(name) { return it }
        if let read = Self.readers[name] { return try read(&self) }
        if let own = MathSigns.styled[name] { return try dressed(name, own) }
        if let cover = Self.cover(name) { return .accent(try argument(), cover.mark, isWide: cover.isWide, isBelow: cover.isBelow) }
        return try alone(name)
    }

    /// 一个命令就是一个字，或者一段空。
    @inline(never)
    private func symbol(_ name: String) -> MathNode? {
        if let it = MathSigns.letters[name] { return letter(it.unicodeScalars.first!) }
        if let it = MathSigns.signs[name] {
            return it.hasPrefix("…") || it == "⋯" || it == "⋱" ? .sign(it, .inner) : letter(it.unicodeScalars.first!, isUpright: true)
        }
        if let it = MathSigns.joins[name] { return .sign(it, .binary) }
        if let it = MathSigns.relations[name] { return .sign(it, .relation) }
        if let it = MathSigns.larges[name] { return .sign(it, .large) }
        if let hasLimits = MathSigns.functions[name] { return .name(MathSigns.spaced[name] ?? name, hasLimits: hasLimits) }
        if let it = MathSigns.opens[name] { return .sign(it, .opening) }
        if let it = MathSigns.closes[name] { return .sign(it, .closing) }
        return MathSigns.spaces[name].map(MathNode.space)
    }

    @inline(never)
    private static func cover(_ name: String) -> (mark: String, isWide: Bool, isBelow: Bool)? {
        if let mark = MathSigns.accents[name] { return (mark, false, false) }
        if let mark = MathSigns.wides[name] { return (mark, true, false) }
        return MathSigns.unders[name].map { ($0, true, true) }
    }

    private mutating func dressed(_ name: String, _ own: String) throws(Unknown) -> MathNode? {
        let was = font
        font = own
        // \bf 这种管到这一组结束，\mathbf 只管后面一样。
        if !name.hasPrefix("math"), !["boldsymbol", "bm", "symbf", "pmb"].contains(name) { return nil }
        defer { font = was }
        return try argument()
    }

    private mutating func delimiter() throws(Unknown) -> String {
        let it = next(), name = it.hasPrefix("\\") ? String(it.dropFirst()) : it
        if it == "." { return "" }
        if it == "\\|" { return "‖" }
        guard !it.isEmpty, let found = MathSigns.opens[name] ?? MathSigns.closes[name] ?? MathSigns.fences[name] else { throw Unknown() }
        return found
    }

    /// 里面还要再读一层的命令，各自怎么读。
    private typealias Reader = @Sendable (inout MathParser) throws(Unknown) -> MathNode

    private static let readers: [String: Reader] = {
        var out: [String: Reader] = [:]
        func add(_ names: String, _ read: @escaping Reader) { for name in names.split(separator: " ") { out[String(name)] = read } }
        func add(_ names: String, _ wrap: @escaping @Sendable (MathNode) -> MathNode) {
            add(names) { (parser: inout MathParser) throws(Unknown) -> MathNode in wrap(try parser.argument()) }
        }
        for (names, style) in [("frac binom", MathNode.Style?.none), ("dfrac cfrac dbinom", .display), ("tfrac tbinom", .text)] {
            for name in names.split(separator: " ") {
                let hasLine = name.hasSuffix("frac")
                add(String(name)) { (parser: inout MathParser) throws(Unknown) -> MathNode in try parser.fraction(hasLine: hasLine, style) }
            }
        }
        add("sqrt") { (parser: inout MathParser) throws(Unknown) -> MathNode in
            let index = try parser.optional()
            return .root(try parser.argument(), index: index)
        }
        for (name, mark) in MathSigns.arrows {
            add(name) { (parser: inout MathParser) throws(Unknown) -> MathNode in
                let below = try parser.optional()
                return .arrow(mark, above: try parser.argument(), below: below)
            }
        }
        add("left") { (parser: inout MathParser) throws(Unknown) -> MathNode in try parser.fenced() }
        add("begin") { (parser: inout MathParser) throws(Unknown) -> MathNode in try parser.environment() }
        add("substack") { (parser: inout MathParser) throws(Unknown) -> MathNode in try parser.stack() }
        for (name, isBelow, role) in [("overset", false, MathNode.Role?.none), ("stackrel", false, .relation), ("underset", true, nil)] {
            add(name) { (parser: inout MathParser) throws(Unknown) -> MathNode in
                let note = try parser.argument(), base = try parser.argument()
                let body = MathNode.scripts(base, below: isBelow ? note : nil, above: isBelow ? nil : note, isLimits: true)
                return role.map { .roled(body, $0) } ?? body
            }
        }
        // 管到这一组结束。
        for (name, style) in [("displaystyle", MathNode.Style.display), ("textstyle", .text), ("scriptstyle", .script), ("scriptscriptstyle", .tiny)] {
            add(name) { (parser: inout MathParser) throws(Unknown) -> MathNode in .styled(style, try parser.rest()) }
        }
        add("textcolor") { (parser: inout MathParser) throws(Unknown) -> MathNode in
            _ = try parser.raw()
            return try parser.argument()
        }
        add("pmod") { .row([.space(0.6), .sign("(", .opening), .name("mod", hasLimits: false), .space(0.33), $0, .sign(")", .closing)]) }
        add("pod") { .row([.space(0.6), .sign("(", .opening), $0, .sign(")", .closing)]) }
        add("phantom hphantom vphantom") { .phantom($0) }
        add("boxed fbox") { .boxed($0) }
        add("cancel bcancel xcancel") { .cancelled($0) }
        for (names, role) in [("mathop", MathNode.Role.large), ("mathbin", .binary), ("mathrel", .relation), ("mathopen", .opening), ("mathclose", .closing), ("mathpunct", .punctuation), ("mathord mathinner smash ensuremath", .ordinary)] {
            add(names) { .roled($0, role) }
        }
        return out
    }()

    private mutating func fraction(hasLine: Bool, _ style: MathNode.Style?) throws(Unknown) -> MathNode {
        let top = try argument(), bottom = try argument()
        let body = MathNode.fraction(top, bottom, hasLine: hasLine, style: style)
        return hasLine ? body : .fenced([body], left: "(", middles: [], right: ")")
    }

    private mutating func stack() throws(Unknown) -> MathNode {
        guard take("{") else { throw Unknown() }
        let rows = try rows(until: "}")
        guard take("}") else { throw Unknown() }
        return .grid(rows, sides: [.center], isTight: true, isDisplay: false)
    }

    /// 里面不会再套着别的。空的是不占地方的。
    @inline(never)
    private mutating func alone(_ name: String) throws(Unknown) -> MathNode? {
        for (end, role) in [("l", MathNode.Role.opening), ("r", .closing), ("m", .relation), ("", .ordinary)] where name.hasSuffix(end) {
            if let size = MathSigns.sizes[String(name.dropLast(end.count))] { return .sized(try delimiter(), size, role) }
        }
        switch name {
        case "text", "textrm", "textbf", "textit", "textsf", "texttt", "mbox", "hbox", "textnormal":
            let voice: MathNode.Voice = switch name {
            case "textbf": .bold
            case "textit": .italic
            case "textsf": .sans
            case "texttt": .mono
            default: .plain
            }
            return words(try raw(), voice)
        case "operatorname", "operatornamewithlimits":
            let isOver = take("*") || name != "operatorname"
            var words = try raw()
            for (from, to) in [("\\,", " "), ("\\ ", " "), ("\\-", "-"), ("{", ""), ("}", "")] { words = words.replacingOccurrences(of: from, with: to) }
            if words.contains("\\") { throw Unknown() }
            return .name(words, hasLimits: isOver)
        case "|", "Vert": return .sign("‖", .ordinary)
        case "vert": return .sign("|", .ordinary)
        case "backslash": return .sign("\\", .ordinary)
        case "%", "$", "#", "&", "_": return .sign(name, .ordinary)
        case "not":
            let it = next(), plain = it.hasPrefix("\\") ? MathSigns.relations[String(it.dropFirst())] : "=<>".contains(it) ? it : nil
            guard let plain, !plain.isEmpty else { throw Unknown() }
            return .sign(MathSigns.crossed[plain] ?? plain + "\u{338}", .relation)
        case "bmod", "mod": return .roled(.name("mod", hasLimits: false), .binary)
        case "tag":
            _ = take("*")
            let words = try raw()
            if words.contains("\\") { throw Unknown() }
            tag = words
            return nil
        case "color", "label", "hspace", "vspace", "mspace", "hskip", "kern", "mkern":
            _ = try raw()
            return nil
        case "nonumber", "notag", "allowbreak", "nobreak", "hline", "/", "-", "relax", "bigskip": return nil
        default: throw Unknown()
        }
    }

    /// 读完这一组剩下的。
    private mutating func rest() throws(Unknown) -> MathNode {
        depth += 1
        defer { depth -= 1 }
        if depth > Self.deepest { throw Unknown() }
        var out: [MathNode] = []
        while true {
            let next = token()
            if next.isEmpty || next == "}" || next == "]" || Self.stops.contains(next) { return Self.row(out) }
            if let it = try scripted() { out.append(it) }
        }
    }

    /// 公式里的一段话，里面还能再写 `$…$`。
    private func words(_ text: String, _ voice: MathNode.Voice) -> MathNode {
        var out: [MathNode] = []
        for (index, part) in text.components(separatedBy: "$").enumerated() where !part.isEmpty {
            if index % 2 == 1 {
                var inner = MathParser(part, depth: depth + 1)
                if let nodes = try? inner.list(until: "") {
                    out.append(Self.row(nodes))
                    continue
                }
            }
            var plain = part
            for (from, to) in [("\\ ", " "), ("\\,", " "), ("\\{", "{"), ("\\}", "}"), ("\\%", "%"), ("\\_", "_"), ("\\&", "&"), ("\\#", "#"), ("~", " ")] {
                plain = plain.replacingOccurrences(of: from, with: to)
            }
            out.append(.words(plain, voice))
        }
        return Self.row(out)
    }

    private mutating func fenced() throws(Unknown) -> MathNode {
        let left = try delimiter(), font = font
        var parts: [MathNode] = [], middles: [String] = []
        while true {
            parts.append(Self.row(try list(until: "\\right")))
            if take("\\middle") {
                middles.append(try delimiter())
                continue
            }
            guard take("\\right") else { throw Unknown() }
            self.font = font
            return .fenced(parts, left: left, middles: middles, right: try delimiter())
        }
    }

    private mutating func environment() throws(Unknown) -> MathNode {
        let name = try raw(), plain = name.hasSuffix("*") ? String(name.dropLast()) : name
        var sides: [MathNode.Side] = []
        if plain == "array" {
            for letter in try raw() {
                switch letter {
                case "l": sides.append(.leading)
                case "c": sides.append(.center)
                case "r": sides.append(.trailing)
                default: break
                }
            }
        }
        if plain == "alignat" || plain == "alignedat" { _ = try raw() }
        let font = font
        depth += 1
        if depth > Self.deepest { throw Unknown() }
        let rows = try rows(until: "\\end")
        depth -= 1
        self.font = font
        guard take("\\end"), try raw() == name else { throw Unknown() }
        func grid(_ sides: [MathNode.Side], isTight: Bool = false, isDisplay: Bool = false) -> MathNode {
            .grid(rows, sides: sides.isEmpty ? [.center] : sides, isTight: isTight, isDisplay: isDisplay)
        }
        func wrap(_ left: String, _ right: String, _ sides: [MathNode.Side] = []) -> MathNode { .fenced([grid(sides)], left: left, middles: [], right: right) }
        switch plain {
        case "matrix", "array": return grid(sides)
        case "smallmatrix": return grid([], isTight: true)
        case "pmatrix": return wrap("(", ")")
        case "bmatrix": return wrap("[", "]")
        case "Bmatrix": return wrap("{", "}")
        case "vmatrix": return wrap("|", "|")
        case "Vmatrix": return wrap("‖", "‖")
        case "cases", "dcases": return wrap("{", "", [.leading])
        case "rcases": return wrap("", "}", [.leading])
        case "align", "aligned", "split", "alignat", "alignedat", "eqnarray", "flalign": return grid([.trailing, .leading], isDisplay: true)
        case "gather", "gathered", "equation", "multline": return grid([], isDisplay: true)
        default: throw Unknown()
        }
    }
}
