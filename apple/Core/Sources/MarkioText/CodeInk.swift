import Foundation

/// 代码里的几个字是什么，界面照主题的五种颜色画。
public enum CodeInk: Equatable, Sendable {
    case keyword, string, name, number, comment
}

/// 一门语言怎么认。只分颜色，不求甚解：认不出来的照平常的字画。
struct CodeLanguage {
    var line: [String] = []
    var block: (String, String)?
    /// 引号，后面跟着的字能不能跨行。
    var quotes: [(String, spans: Bool)] = [("\"", false), ("'", false)]
    var keywords: Set<String> = []
    var isCaseBlind = false
    /// 大写开头的当成类型。
    var hasTypes = true
    /// 名字里还能有哪些字：样式表的横线、Ruby 的问号。
    var extra = ""
    /// 特别的写法另外认。
    var shape = Shape.plain

    enum Shape { case plain, markup, diff, data }
}

extension CodeLanguage {
    /// 照围栏后面写的名字找，不认识就是空的。
    static func named(_ name: String) -> CodeLanguage? { all[name.lowercased()] }

    private static func words(_ list: String) -> Set<String> { Set(list.split(whereSeparator: \.isWhitespace).map(String.init)) }

    private static let all: [String: CodeLanguage] = {
        let slashes = ["//"], stars = ("/*", "*/")
        let text: [(String, spans: Bool)] = [("\"\"\"", true), ("\"", false)]
        let common = "if else for while do switch case default break continue return true false null try catch finally throw new this super class interface enum import static public private protected final abstract void in as is"
        let swift = CodeLanguage(line: slashes, block: stars, quotes: text, keywords: words("""
            actor any as associatedtype async await borrowing break case catch class consuming continue convenience default defer deinit didSet do dynamic else enum extension
            fallthrough false fileprivate final for func get guard if import in indirect init inout internal is isolated lazy let mutating nil nonisolated nonmutating open operator optional
            override package precedencegroup private protocol public repeat required rethrows return self Self sending set some static struct subscript super switch throw throws true try
            typealias unowned var weak where while willSet yield
            """), extra: "@#")
        let kotlin = CodeLanguage(line: slashes, block: stars, quotes: text + [("'", false)], keywords: words(common + """
             fun val var when object companion data sealed inline infix operator override open internal lateinit by constructor init package suspend typealias vararg out reified crossinline noinline tailrec it
            """), extra: "@")
        let java = CodeLanguage(line: slashes, block: stars, quotes: text + [("'", false)], keywords: words(common + """
             package extends implements throws synchronized volatile transient native instanceof assert int long short byte char float double boolean var record sealed permits yield
            """), extra: "@")
        let script = CodeLanguage(line: slashes, block: stars, quotes: [("`", true), ("\"", false), ("'", false)], keywords: words(common + """
             function const let var async await yield typeof instanceof of from export extends delete undefined NaN get set type namespace declare readonly implements keyof infer satisfies string number boolean unknown never any debugger with
            """), extra: "$")
        let python = CodeLanguage(line: ["#"], quotes: [("\"\"\"", true), ("'''", true), ("\"", false), ("'", false)], keywords: words("""
            and as assert async await break class continue def del elif else except False finally for from global if import in is lambda match case None nonlocal not or pass raise return self True try while with yield
            """), extra: "@")
        let go = CodeLanguage(line: slashes, block: stars, quotes: [("`", true), ("\"", false), ("'", false)], keywords: words("""
            break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var true false nil iota
            string int int8 int16 int32 int64 uint uint8 uint16 uint32 uint64 byte rune float32 float64 bool error any
            """))
        let rust = CodeLanguage(line: slashes, block: stars, quotes: [("\"", true)], keywords: words("""
            as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type union unsafe use where while
            i8 i16 i32 i64 i128 isize u8 u16 u32 u64 u128 usize f32 f64 bool char str
            """), extra: "!")
        let c = CodeLanguage(line: slashes, block: stars, keywords: words(common + """
             auto char const double extern float goto inline int long register restrict short signed sizeof struct typedef union unsigned volatile bool nullptr using namespace template typename virtual override
            constexpr noexcept operator delete friend explicit mutable decltype concept requires co_await co_return co_yield nil self id instancetype NULL YES NO
            """), extra: "#@")
        let sharp = CodeLanguage(line: slashes, block: stars, quotes: [("\"\"\"", true), ("\"", false), ("'", false)], keywords: words(common + """
             async await base bool byte char const decimal delegate double event explicit extern fixed float foreach get goto implicit init int internal lock long namespace nameof object operator out override params
            partial readonly record ref required sbyte sealed set short sizeof stackalloc string struct typeof uint ulong unchecked unsafe ushort using var virtual volatile when where with yield
            """), extra: "#@")
        let dart = CodeLanguage(line: slashes, block: stars, quotes: [("'''", true), ("\"\"\"", true), ("'", false), ("\"", false)], keywords: words(common + """
             var const late required async await yield extends implements with mixin extension typedef get set factory external covariant dynamic int double num bool String on show hide library part export
            """), extra: "@")
        let php = CodeLanguage(line: ["//", "#"], block: stars, keywords: words(common + """
             function fn echo foreach endforeach endif elseif as use namespace extends implements trait const var global isset unset array string int float bool mixed match readonly require include require_once include_once yield from and or xor
            """), extra: "$")
        let ruby = CodeLanguage(line: ["#"], keywords: words("""
            alias and begin break case class def defined do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then true undef unless until when while yield require require_relative attr_accessor attr_reader puts
            """), extra: "@:?")
        let shell = CodeLanguage(line: ["#"], quotes: [("\"", true), ("'", true)], keywords: words("""
            if then else elif fi for while until do done case esac in function select return exit export local readonly declare unset set shift source alias echo cd sudo
            """), hasTypes: false, extra: "$-")
        let sql = CodeLanguage(line: ["--"], block: stars, keywords: words("""
            select from where and or not in is null as on join left right inner outer full cross group by order having limit offset insert into values update set delete create alter drop table view index unique primary key foreign
            references constraint default check cascade distinct union all exists between like ilike case when then else end asc desc begin commit rollback transaction with recursive returning if trigger function returns
            int integer bigint smallint text varchar char boolean date timestamp timestamptz numeric decimal real serial json jsonb uuid true false count sum avg min max coalesce
            """), isCaseBlind: true, hasTypes: false)
        let lua = CodeLanguage(line: ["--"], block: ("--[[", "]]"), keywords: words("and break do else elseif end false for function goto if in local nil not or repeat return then true until while"))
        let style = CodeLanguage(line: slashes, block: stars, keywords: words("important media supports keyframes import font-face layer container from to and not only"), hasTypes: false, extra: "-@$", shape: .data)
        let markup = CodeLanguage(block: ("<!--", "-->"), quotes: [("\"", true), ("'", true)], hasTypes: false, extra: "-:", shape: .markup)
        let json = CodeLanguage(line: slashes, block: stars, quotes: [("\"", false)], keywords: words("true false null"), hasTypes: false, shape: .data)
        let yaml = CodeLanguage(line: ["#"], keywords: words("true false null yes no on off"), hasTypes: false, extra: "-", shape: .data)
        let docker = CodeLanguage(line: ["#"], keywords: words("FROM RUN CMD LABEL EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL HEALTHCHECK SHELL AS"), hasTypes: false)
        let haskell = CodeLanguage(line: ["--"], block: ("{-", "-}"), quotes: [("\"", false)], keywords: words("case class data default deriving do else foreign if import in infix infixl infixr instance let module newtype of then type where"), extra: "'")
        let r = CodeLanguage(line: ["#"], keywords: words("if else repeat while function for next break TRUE FALSE NULL Inf NaN NA in library return"), extra: ".")
        let diff = CodeLanguage(quotes: [], shape: .diff)

        var all: [String: CodeLanguage] = [:]
        for (names, language) in [
            ("swift", swift), ("kotlin kt kts", kotlin), ("java groovy gradle scala", java), ("javascript js jsx mjs cjs typescript ts tsx vue svelte", script), ("python py python3", python),
            ("go golang", go), ("rust rs", rust), ("c h cpp c++ cc hpp objc objective-c objectivec m mm arduino glsl metal", c), ("csharp cs c# fsharp", sharp), ("dart", dart), ("php", php),
            ("ruby rb elixir ex", ruby), ("shell sh bash zsh console fish powershell ps1 makefile make", shell), ("sql mysql postgres postgresql sqlite plsql", sql), ("lua", lua), ("css scss sass less", style),
            ("html xml svg xhtml plist wxml", markup), ("json json5 jsonc", json), ("yaml yml toml ini conf properties env nginx", yaml), ("dockerfile docker", docker), ("haskell hs", haskell), ("r", r), ("diff patch", diff),
        ] { for name in names.split(separator: " ") { all[String(name)] = language } }
        return all
    }()
}

extension CodeLanguage {
    struct Token: Equatable {
        var range: Range<Int>
        var ink: CodeInk
    }

    /// 从头到尾认一遍，位置从 `text` 的开头数起。
    func tokens(of text: Units) -> [Token] {
        if shape == .diff { return Self.changes(in: text) }
        let base = text.base, total = text.count
        var out: [Token] = [], at = 0
        // 标记语言里在不在尖括号里面，括号后面第一个字是标签名。
        var isInside = false, isTag = false
        let quotes = quotes.map { (sign: Array($0.0.utf16), spans: $0.spans) }, lines = line.map { Array($0.utf16) }
        let block = block.map { (Array($0.0.utf16), Array($0.1.utf16)) }
        let extraUnits = Array(extra.utf16)
        func isExtra(_ unit: UInt16) -> Bool {
            if extraUnits.isEmpty { return false }
            for e in extraUnits where e == unit { return true }
            return false
        }
        func has(_ sign: [UInt16], _ pos: Int) -> Bool {
            let n = sign.count
            guard pos + n <= total else { return false }
            if n == 1 { return base[pos] == sign[0] }
            if n == 2 { return base[pos] == sign[0] && base[pos + 1] == sign[1] }
            for i in 0..<n where base[pos + i] != sign[i] { return false }
            return true
        }
        func put(_ end: Int, _ ink: CodeInk) {
            out.append(Token(range: at..<end, ink: ink))
            at = end
        }
        let checkQuotes = shape != .markup
        while at < total {
            let unit = base[at]
            if isSpace(unit) || isNewline(unit) { at += 1; continue }
            if let block, has(block.0, at) {
                var end = at + block.0.count
                while end < total, !has(block.1, end) { end += 1 }
                put(min(total, end + block.1.count), .comment)
                continue
            }
            // `#` 开头的注释前面要空着，不然网址、颜色里的也算进去了。
            if !lines.isEmpty {
                var matchedLine: [UInt16]?
                for s in lines where has(s, at) { matchedLine = s; break }
                if let sign = matchedLine,
                   (sign.count > 1 && (at == 0 || base[at - 1] != 0x3A)) || (sign.count == 1 && (at == 0 || isSpace(base[at - 1]) || isNewline(base[at - 1]))) {
                    var end = at
                    while end < total, !isNewline(base[end]) { end += 1 }
                    put(end, .comment)
                    continue
                }
            }
            if checkQuotes || isInside {
                var matchedQuote: (sign: [UInt16], spans: Bool)?
                for q in quotes where has(q.sign, at) { matchedQuote = q; break }
                if let quote = matchedQuote {
                    let end = close(quote.sign, quote.spans, at, in: text)
                    // 冒号前面的是键，不是值。
                    var next = end
                    while next < total, isBlank(base[next]) { next += 1 }
                    put(end, shape == .data && next < total && base[next] == 0x3A ? .name : .string)
                    continue
                }
            }
            if shape == .markup {
                if unit == 0x3C {
                    (isInside, isTag) = (true, true)
                    at += at + 1 < total && base[at + 1] == 0x2F ? 2 : 1
                    continue
                }
                if unit == 0x3E { isInside = false }
                if !isInside { at += 1; continue }
            }
            if isDigit(unit) {
                var end = at + 1
                while end < total {
                    let c = base[end]
                    if isDigit(c) || isWord(c) || (c == 0x2E && end + 1 < total && isDigit(base[end + 1])) {
                        end += 1
                    } else {
                        break
                    }
                }
                put(end, .number)
                continue
            }
            if isWord(unit) || isExtra(unit) {
                var end = at + 1
                while end < total {
                    let c = base[end]
                    if isWord(c) || isDigit(c) || isExtra(c) { end += 1 } else { break }
                }
                if let ink = ink(of: text.string(at, end), upTo: end, in: text, isTag: isTag) { put(end, ink) } else { at = end }
                isTag = false
                continue
            }
            at += 1
        }
        return out
    }

    private func ink(of word: String, upTo end: Int, in text: Units, isTag: Bool) -> CodeInk? {
        if shape == .markup { return isTag ? .keyword : .name }
        if keywords.contains(isCaseBlind ? word.lowercased() : word) { return .keyword }
        let first = word.utf16.first ?? 0
        if first == u("@") || first == u("#") && word.utf16.count > 1 || first == u("$") && word.utf16.count > 1 { return .name }
        var next = end
        while next < text.count, isBlank(text.base[next]) { next += 1 }
        if shape == .data { return next < text.count && (text.base[next] == u(":") || text.base[next] == u("=")) ? .name : nil }
        if next == end, next < text.count, text.base[next] == u("(") { return .name }
        return hasTypes && (0x41...0x5A).contains(first) && word.utf16.count > 1 ? .name : nil
    }

    /// 引号到哪里收。没收的到行尾为止，能跨行的到最后。
    private func close(_ sign: [UInt16], _ spans: Bool, _ start: Int, in text: Units) -> Int {
        let base = text.base, total = text.count, n = sign.count
        var at = start + n
        if n == 1 {
            let q = sign[0]
            while at < total {
                let c = base[at]
                if c == 0x5C { at += 2; continue }
                if !spans && (c == 0x0A || c == 0x0D) { return at }
                if c == q { return at + 1 }
                at += 1
            }
            return total
        }
        while at < total {
            let c = base[at]
            if c == 0x5C { at += 2; continue }
            if !spans, isNewline(c) { return at }
            if at + n <= total {
                var ok = true
                for i in 0..<n where base[at + i] != sign[i] { ok = false; break }
                if ok { return at + n }
            }
            at += 1
        }
        return total
    }

    /// 改动对照：加的一行、减的一行、说明在哪里的一行。
    private static func changes(in text: Units) -> [Token] {
        var out: [Token] = [], at = 0
        while at < text.count {
            var end = at
            while end < text.count, !isNewline(text.base[end]) { end += 1 }
            if end > at {
                switch text.base[at] {
                case u("+"): out.append(Token(range: at..<end, ink: .string))
                case u("-"): out.append(Token(range: at..<end, ink: .keyword))
                case u("@"): out.append(Token(range: at..<end, ink: .name))
                default: break
                }
            }
            at = end + 1
        }
        return out
    }
}

private func isWord(_ unit: UInt16) -> Bool {
    (0x61...0x7A).contains(unit) || (0x41...0x5A).contains(unit) || unit == 0x5F || unit > 0x7F
}
