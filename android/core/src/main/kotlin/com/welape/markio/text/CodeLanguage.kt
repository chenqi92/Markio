package com.welape.markio.text

/** 代码里的几个字是什么，界面照主题的五种颜色画。 */
enum class CodeInk { KEYWORD, STRING, NAME, NUMBER, COMMENT }

/** 一门语言怎么认。只分颜色，不求甚解：认不出来的照平常的字画。 */
internal class CodeLanguage(
    val line: List<String> = emptyList(),
    val block: Pair<String, String>? = null,
    private val quotes: List<Quote> = plainQuotes,
    keywords: String = "",
    private val isCaseBlind: Boolean = false,
    /** 大写开头的当成类型。 */
    private val hasTypes: Boolean = true,
    /** 名字里还能有哪些字：样式表的横线、Ruby 的问号。 */
    private val extra: String = "",
    /** 特别的写法另外认。 */
    private val shape: Shape = Shape.PLAIN,
) {
    /** 引号，和后面跟着的字能不能跨行。 */
    class Quote(val sign: String, val spans: Boolean)

    enum class Shape { PLAIN, MARKUP, DIFF, DATA }

    class Token(val range: Span, val ink: CodeInk)

    private val keywords = keywords.split(' ').filterTo(HashSet()) { it.isNotEmpty() }

    /** 从头到尾认一遍，位置从 `text` 的开头数起。 */
    fun tokens(text: Units): List<Token> {
        if (shape == Shape.DIFF) return changes(text)
        val out = ArrayList<Token>()
        var at = 0
        // 标记语言里在不在尖括号里面，括号后面第一个字是标签名。
        var isInside = false
        var isTag = false
        fun has(sign: String, at: Int) = text[at] == sign[0] && at + sign.length <= text.count && text.isSame(at, at + sign.length, sign)
        fun put(end: Int, ink: CodeInk) {
            out.add(Token(Span(at, end), ink))
            at = end
        }
        while (at < text.count) {
            val unit = text[at]
            if (unit.isSpace) {
                at++
                continue
            }
            if (block != null && has(block.first, at)) {
                var end = at + block.first.length
                while (end < text.count && !has(block.second, end)) end++
                put(minOf(text.count, end + block.second.length), CodeInk.COMMENT)
                continue
            }
            // `#` 开头的注释前面要空着，不然网址、颜色里的也算进去了。
            val sign = line.firstOrNull { has(it, at) }
            if (sign != null && (at == 0 || if (sign.length > 1) text[at - 1] != ':' else text[at - 1].isSpace)) {
                put(text.lineEnd(at), CodeInk.COMMENT)
                continue
            }
            val quote = if (shape != Shape.MARKUP || isInside) quotes.firstOrNull { has(it.sign, at) } else null
            if (quote != null) {
                val end = close(quote, at, text)
                // 冒号前面的是键，不是值。
                put(end, if (shape == Shape.DATA && text[text.skipBlanks(end, text.count)] == ':') CodeInk.NAME else CodeInk.STRING)
                continue
            }
            if (shape == Shape.MARKUP) {
                if (unit == '<') {
                    isInside = true
                    isTag = true
                    at += if (text[at + 1] == '/') 2 else 1
                    continue
                }
                if (unit == '>') isInside = false
                if (!isInside) {
                    at++
                    continue
                }
            }
            if (unit.isAsciiDigit) {
                var end = at
                while (end < text.count && (text[end].isAsciiDigit || isWord(text[end]) || text[end] == '.' && text[end + 1].isAsciiDigit)) end++
                put(end, CodeInk.NUMBER)
                continue
            }
            if (isWord(unit) || unit in extra) {
                var end = at + 1
                while (end < text.count && (isWord(text[end]) || text[end].isAsciiDigit || text[end] in extra)) end++
                val ink = ink(text.string(at, end), end, text, isTag)
                if (ink != null) put(end, ink) else at = end
                isTag = false
                continue
            }
            at++
        }
        return out
    }

    private fun ink(word: String, end: Int, text: Units, isTag: Boolean): CodeInk? {
        if (shape == Shape.MARKUP) return if (isTag) CodeInk.KEYWORD else CodeInk.NAME
        if ((if (isCaseBlind) word.lowered() else word) in keywords) return CodeInk.KEYWORD
        val first = word[0]
        if (first == '@' || (first == '#' || first == '$') && word.length > 1) return CodeInk.NAME
        val next = text.skipBlanks(end, text.count)
        if (shape == Shape.DATA) return if (text[next] == ':' || text[next] == '=') CodeInk.NAME else null
        if (next == end && text[next] == '(') return CodeInk.NAME
        return if (hasTypes && first in 'A'..'Z' && word.length > 1) CodeInk.NAME else null
    }

    /** 引号到哪里收。没收的到行尾为止，能跨行的到最后。 */
    private fun close(quote: Quote, start: Int, text: Units): Int {
        var at = start + quote.sign.length
        while (at < text.count) {
            if (text[at] == '\\') {
                at += 2
                continue
            }
            if (!quote.spans && text[at].isNewline) return at
            if (at + quote.sign.length <= text.count && text.isSame(at, at + quote.sign.length, quote.sign)) return at + quote.sign.length
            at++
        }
        return text.count
    }

    /** 改动对照：加的一行、减的一行、说明在哪里的一行。 */
    private fun changes(text: Units): List<Token> {
        val out = ArrayList<Token>()
        var at = 0
        while (at < text.count) {
            val end = text.lineEnd(at)
            val ink = when (text[at]) {
                '+' -> CodeInk.STRING
                '-' -> CodeInk.KEYWORD
                '@' -> CodeInk.NAME
                else -> null
            }
            if (ink != null) out.add(Token(Span(at, end), ink))
            at = end + 1
        }
        return out
    }

    private fun isWord(unit: Char): Boolean = unit.isAsciiLetter || unit == '_' || unit > '\u007F'

    companion object {
        /** 照围栏后面写的名字找，不认识就是空的。 */
        fun named(name: String): CodeLanguage? = all[name.lowered()]

        private val plainQuotes = listOf(Quote("\"", false), Quote("'", false))
        private val slashes = listOf("//")
        private val stars = "/*" to "*/"
        private const val COMMON = "if else for while do switch case default break continue return true false null try catch finally throw new this super class interface enum import static " +
            "public private protected final abstract void in as is"

        private val all: Map<String, CodeLanguage> by lazy {
            val single = Quote("'", false)
            val double = Quote("\"", false)
            val text = listOf(Quote("\"\"\"", true), double)
            val ticks = listOf(Quote("`", true), double, single)
            val hash = listOf("#")
            val dashes = listOf("--")
            listOf(
                "swift" to CodeLanguage(
                    slashes, stars, text, "actor any as associatedtype async await borrowing break case catch class consuming continue convenience default defer deinit didSet do dynamic else " +
                        "enum extension fallthrough false fileprivate final for func get guard if import in indirect init inout internal is isolated lazy let mutating nil nonisolated " +
                        "nonmutating open operator optional override package precedencegroup private protocol public repeat required rethrows return self Self sending set some static struct " +
                        "subscript super switch throw throws true try typealias unowned var weak where while willSet yield", extra = "@#",
                ),
                "kotlin kt kts" to CodeLanguage(
                    slashes, stars, text + single, "$COMMON fun val var when object companion data sealed inline infix operator override open internal lateinit by constructor init package " +
                        "suspend typealias vararg out reified crossinline noinline tailrec it", extra = "@",
                ),
                "java groovy gradle scala" to CodeLanguage(
                    slashes, stars, text + single, "$COMMON package extends implements throws synchronized volatile transient native instanceof assert int long short byte char float double " +
                        "boolean var record sealed permits yield", extra = "@",
                ),
                "javascript js jsx mjs cjs typescript ts tsx vue svelte" to CodeLanguage(
                    slashes, stars, ticks, "$COMMON function const let var async await yield typeof instanceof of from export extends delete undefined NaN get set type namespace declare " +
                        "readonly implements keyof infer satisfies string number boolean unknown never any debugger with", extra = "$",
                ),
                "python py python3" to CodeLanguage(
                    hash, null, listOf(Quote("\"\"\"", true), Quote("'''", true), double, single), "and as assert async await break class continue def del elif else except False finally for " +
                        "from global if import in is lambda match case None nonlocal not or pass raise return self True try while with yield", extra = "@",
                ),
                "go golang" to CodeLanguage(
                    slashes, stars, ticks, "break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch " +
                        "type var true false nil iota string int int8 int16 int32 int64 uint uint8 uint16 uint32 uint64 byte rune float32 float64 bool error any",
                ),
                "rust rs" to CodeLanguage(
                    slashes, stars, listOf(Quote("\"", true)), "as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref " +
                        "return self Self static struct super trait true type union unsafe use where while i8 i16 i32 i64 i128 isize u8 u16 u32 u64 u128 usize f32 f64 bool char str", extra = "!",
                ),
                "c h cpp c++ cc hpp objc objective-c objectivec m mm arduino glsl metal" to CodeLanguage(
                    slashes, stars, keywords = "$COMMON auto char const double extern float goto inline int long register restrict short signed sizeof struct typedef union unsigned volatile " +
                        "bool nullptr using namespace template typename virtual override constexpr noexcept operator delete friend explicit mutable decltype concept requires co_await " +
                        "co_return co_yield nil self id instancetype NULL YES NO", extra = "#@",
                ),
                "csharp cs c# fsharp" to CodeLanguage(
                    slashes, stars, text + single, "$COMMON async await base bool byte char const decimal delegate double event explicit extern fixed float foreach get goto implicit init " +
                        "int internal lock long namespace nameof object operator out override params partial readonly record ref required sbyte sealed set short sizeof stackalloc string " +
                        "struct typeof uint ulong unchecked unsafe ushort using var virtual volatile when where with yield", extra = "#@",
                ),
                "dart" to CodeLanguage(
                    slashes, stars, listOf(Quote("'''", true), Quote("\"\"\"", true), single, double), "$COMMON var const late required async await yield extends implements with mixin " +
                        "extension typedef get set factory external covariant dynamic int double num bool String on show hide library part export", extra = "@",
                ),
                "php" to CodeLanguage(
                    listOf("//", "#"), stars, keywords = "$COMMON function fn echo foreach endforeach endif elseif as use namespace extends implements trait const var global isset unset " +
                        "array string int float bool mixed match readonly require include require_once include_once yield from and or xor", extra = "$",
                ),
                "ruby rb elixir ex" to CodeLanguage(
                    hash, keywords = "alias and begin break case class def defined do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then " +
                        "true undef unless until when while yield require require_relative attr_accessor attr_reader puts", extra = "@:?",
                ),
                "shell sh bash zsh console fish powershell ps1 makefile make" to CodeLanguage(
                    hash, null, listOf(Quote("\"", true), Quote("'", true)), "if then else elif fi for while until do done case esac in function select return exit export local readonly " +
                        "declare unset set shift source alias echo cd sudo", hasTypes = false, extra = "$-",
                ),
                "sql mysql postgres postgresql sqlite plsql" to CodeLanguage(
                    dashes, stars, keywords = "select from where and or not in is null as on join left right inner outer full cross group by order having limit offset insert into values " +
                        "update set delete create alter drop table view index unique primary key foreign references constraint default check cascade distinct union all exists between like " +
                        "ilike case when then else end asc desc begin commit rollback transaction with recursive returning if trigger function returns int integer bigint smallint text " +
                        "varchar char boolean date timestamp timestamptz numeric decimal real serial json jsonb uuid true false count sum avg min max coalesce", isCaseBlind = true, hasTypes = false,
                ),
                "lua" to CodeLanguage(
                    dashes, "--[[" to "]]", keywords = "and break do else elseif end false for function goto if in local nil not or repeat return then true until while",
                ),
                "css scss sass less" to CodeLanguage(
                    slashes, stars, keywords = "important media supports keyframes import font-face layer container from to and not only", hasTypes = false, extra = "-@$", shape = Shape.DATA,
                ),
                "html xml svg xhtml plist wxml" to CodeLanguage(
                    block = "<!--" to "-->", quotes = listOf(Quote("\"", true), Quote("'", true)), hasTypes = false, extra = "-:", shape = Shape.MARKUP,
                ),
                "json json5 jsonc" to CodeLanguage(slashes, stars, listOf(double), "true false null", hasTypes = false, shape = Shape.DATA),
                "yaml yml toml ini conf properties env nginx" to CodeLanguage(
                    hash, keywords = "true false null yes no on off", hasTypes = false, extra = "-", shape = Shape.DATA,
                ),
                "dockerfile docker" to CodeLanguage(
                    hash, keywords = "FROM RUN CMD LABEL EXPOSE ENV ADD COPY ENTRYPOINT VOLUME USER WORKDIR ARG ONBUILD STOPSIGNAL HEALTHCHECK SHELL AS", hasTypes = false,
                ),
                "haskell hs" to CodeLanguage(
                    dashes, "{-" to "-}", listOf(double), "case class data default deriving do else foreign if import in infix infixl infixr instance let module newtype of then type where",
                    extra = "'",
                ),
                "r" to CodeLanguage(hash, keywords = "if else repeat while function for next break TRUE FALSE NULL Inf NaN NA in library return", extra = "."),
                "diff patch" to CodeLanguage(quotes = emptyList(), shape = Shape.DIFF),
            ).flatMap { (names, language) -> names.split(' ').map { it to language } }.toMap()
        }
    }
}
