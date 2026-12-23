// Package hue 给代码上四种颜色：关键字、文字、数字和注释。认得常见的语言，不认得的不动。
package hue

import (
	"html"
	"slices"
	"strings"
	"unicode"
	"unicode/utf8"
)

type language struct {
	words []string
	// line 是到行尾的注释，block 是成对的注释。
	line  []string
	block [][2]string
	// quotes 是写文字的引号。能换行的写在 long 里，要排在短的前面看。
	quotes string
	long   []string
	// loose 是关键字不分大小写。
	loose bool
	// keys 是冒号或者等号前面的名字也上色，配置文件用。
	keys bool
	// marked 是只有在行首或者空白后面才算注释开头，像 shell 里的 #。
	marked bool
	// extra 是能写在名字里的别的字符。
	extra string
}

func words(list string) []string {
	out := strings.Fields(list)
	slices.Sort(out)
	return out
}

var slashes, stars = []string{"//"}, [][2]string{{"/*", "*/"}}

var known = map[string]*language{
	"go":     {words: words(`break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var nil true false iota`), line: slashes, block: stars, quotes: `"'`, long: []string{"`"}},
	"js":     {words: words(`abstract as async await break case catch class const continue debugger declare default delete do else enum export extends false finally for from function get if implements import in instanceof interface keyof let namespace new null of private protected public readonly return satisfies set static super switch this throw true try type typeof undefined var void while with yield`), line: slashes, block: stars, quotes: `"'`, long: []string{"`"}, extra: "$"},
	"python": {words: words(`and as assert async await break case class continue def del elif else except False finally for from global if import in is lambda match None nonlocal not or pass raise return self True try while with yield`), line: []string{"#"}, quotes: `"'`, long: []string{`"""`, `'''`}},
	"sh":     {words: words(`if then else elif fi for while until do done case esac in function select time return exit export local readonly declare unset set source alias echo cd sudo`), line: []string{"#"}, quotes: "", long: []string{`"`, `'`}, marked: true, extra: "-"},
	"swift":  {words: words(`actor any as associatedtype async await break case catch class continue convenience default defer deinit didSet do else enum extension fallthrough false fileprivate final for func get guard if import in indirect init inout internal is isolated lazy let mutating nil nonisolated nonmutating open operator override private protocol public repeat required rethrows return self Self set some static struct subscript super switch throw throws true try typealias unowned var weak where while willSet`), line: slashes, block: stars, quotes: `"`, long: []string{`"""`}, extra: "@"},
	"kotlin": {words: words(`abstract as break by class companion const constructor continue crossinline data do else enum false final finally for fun get if import in infix init inline inner interface internal is lateinit lazy null object open operator out override package private protected public reified return sealed set super suspend tailrec this throw true try typealias val var vararg when where while`), line: slashes, block: stars, quotes: `"'`, long: []string{`"""`}, extra: "@"},
	"java":   {words: words(`abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for if implements import instanceof int interface long native new null package permits private protected public record return sealed short static super switch synchronized this throw throws transient true try var void volatile while yield`), line: slashes, block: stars, quotes: `"'`, long: []string{`"""`}, extra: "@"},
	"c":      {words: words(`alignas alignof auto bool break case catch char class co_await co_return co_yield concept const constexpr continue decltype default define delete do double else endif enum explicit export extern false final float for friend goto if ifdef ifndef include inline int long mutable namespace new noexcept NULL nullptr operator override pragma private protected public register requires return short signed sizeof static static_cast struct switch template this throw true try typedef typename union unsigned using virtual void volatile while`), line: slashes, block: stars, quotes: `"'`},
	"csharp": {words: words(`abstract as async await base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get if implicit in init int interface internal is lock long namespace new null object operator out override params partial private protected public readonly record ref required return sbyte sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield`), line: slashes, block: stars, quotes: `"'`, long: []string{`"""`}},
	"rust":   {words: words(`as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type union unsafe use where while`), line: slashes, block: stars, long: []string{`"`}},
	"ruby":   {words: words(`alias and begin break case class def defined? do else elsif end ensure false for if in module next nil not or redo rescue retry return self super then true undef unless until when while yield require require_relative attr_accessor attr_reader`), line: []string{"#"}, quotes: `"'`, marked: true, extra: "@?"},
	"php":    {words: words(`abstract and array as break callable case catch class clone const continue declare default do echo else elseif empty enum extends false final finally fn for foreach function global if implements include instanceof interface isset list match namespace new null or print private protected public readonly require require_once return static switch throw trait true try unset use var while yield`), line: []string{"//", "#"}, block: stars, quotes: `"'`, extra: "$"},
	"lua":    {words: words(`and break do else elseif end false for function goto if in local nil not or repeat return then true until while`), line: []string{"--"}, block: [][2]string{{"--[[", "]]"}}, quotes: `"'`},
	"sql":    {words: words(`add all alter and any as asc begin between by cascade case check column commit constraint create cross database default delete desc distinct drop else end exists false foreign from full function grant group having if in index inner insert into is join key left like limit not null offset on or order outer partition primary references returning right rollback select set table then true truncate union unique update using values view when where with`), line: []string{"--"}, block: stars, quotes: `'"`, loose: true},
	"css":    {words: words(`important @media @import @font-face @supports @keyframes @layer @container @property @use @include @mixin`), block: stars, line: nil, quotes: `"'`, extra: "@-"},
	"json":   {words: words(`true false null`), line: slashes, block: stars, quotes: `"`, keys: true},
	"yaml":   {words: words(`true false null yes no on off`), line: []string{"#"}, quotes: `"'`, keys: true, marked: true, extra: "-."},
	"ini":    {words: words(`true false yes no on off`), line: []string{"#", ";"}, quotes: `"`, long: []string{`"""`, `'''`}, keys: true, marked: true, extra: "-."},
	"docker": {words: words(`ADD ARG CMD COPY ENTRYPOINT ENV EXPOSE FROM AS HEALTHCHECK LABEL ONBUILD RUN SHELL STOPSIGNAL USER VOLUME WORKDIR`), line: []string{"#"}, quotes: `"'`, marked: true, extra: "-"},
	"nginx":  {words: words(`server location listen server_name root index proxy_pass proxy_set_header return rewrite upstream include http events if set try_files ssl_certificate ssl_certificate_key client_max_body_size on off`), line: []string{"#"}, quotes: `"'`, marked: true, extra: "_"},
	"html":   {block: [][2]string{{"<!--", "-->"}}},
}

var others = map[string]string{
	"golang": "go", "javascript": "js", "typescript": "js", "ts": "js", "jsx": "js", "tsx": "js", "mjs": "js", "cjs": "js", "vue": "html", "svelte": "html", "py": "python", "python3": "python",
	"bash": "sh", "shell": "sh", "zsh": "sh", "console": "sh", "fish": "sh", "kt": "kotlin", "kts": "kotlin", "cpp": "c", "c++": "c", "cc": "c", "h": "c", "hpp": "c", "objc": "c", "objective-c": "c", "cs": "csharp", "c#": "csharp", "rs": "rust", "rb": "ruby",
	"mysql": "sql", "postgresql": "sql", "postgres": "sql", "sqlite": "sql", "scss": "css", "less": "css", "jsonc": "json", "json5": "json", "yml": "yaml", "toml": "ini", "conf": "ini", "properties": "ini", "env": "ini", "dotenv": "ini",
	"dockerfile": "docker", "xml": "html", "svg": "html", "htm": "html", "caddyfile": "nginx", "groovy": "java", "gradle": "kotlin", "dart": "java", "scala": "kotlin",
}

type writer struct{ strings.Builder }

func (w *writer) plain(it string) { w.WriteString(html.EscapeString(it)) }

func (w *writer) mark(class, it string) {
	if it == "" {
		return
	}
	// 一段颜色不跨行，后面按行拆开时标签才不会断。
	for i, line := range strings.SplitAfter(it, "\n") {
		end := strings.TrimSuffix(line, "\n")
		if end != "" {
			w.WriteString(`<span class="syn-` + class + `">`)
			w.plain(end)
			w.WriteString("</span>")
		}
		if len(end) < len(line) || i < 0 {
			w.WriteString("\n")
		}
	}
}

// Paint 给一段代码上色，返回 HTML。不认得这种语言时返回 false。
func Paint(name, source string) (string, bool) {
	name = strings.ToLower(name)
	if other, found := others[name]; found {
		name = other
	}
	w := &writer{}
	switch it := known[name]; {
	case name == "diff" || name == "patch":
		diff(w, source)
	case it == nil:
		return "", false
	case name == "html":
		tags(w, source)
	default:
		it.paint(w, source)
	}
	return w.String(), true
}

func diff(w *writer, source string) {
	for _, line := range strings.SplitAfter(source, "\n") {
		switch {
		case strings.HasPrefix(line, "+++"), strings.HasPrefix(line, "---"), strings.HasPrefix(line, "diff "), strings.HasPrefix(line, "index "):
			w.mark("c", line)
		case strings.HasPrefix(line, "+"):
			w.mark("add", line)
		case strings.HasPrefix(line, "-"):
			w.mark("del", line)
		case strings.HasPrefix(line, "@@"):
			w.mark("k", line)
		default:
			w.plain(line)
		}
	}
}

// tags 是 HTML 和 XML：标签名、属性值和注释。
func tags(w *writer, source string) {
	for source != "" {
		at := strings.IndexByte(source, '<')
		if at < 0 {
			w.plain(source)
			return
		}
		w.plain(source[:at])
		source = source[at:]
		if strings.HasPrefix(source, "<!--") {
			end := strings.Index(source, "-->")
			if end < 0 {
				end = len(source) - 3
			}
			w.mark("c", source[:end+3])
			source = source[end+3:]
			continue
		}
		name := 1
		for name < len(source) && !strings.ContainsRune(" \t\n>", rune(source[name])) {
			name++
		}
		if name == 1 {
			w.plain("<")
			source = source[1:]
			continue
		}
		w.mark("k", source[:name])
		source = source[name:]
		for source != "" && source[0] != '>' && source[0] != '<' {
			if quote := source[0]; quote == '"' || quote == '\'' {
				end := strings.IndexByte(source[1:], quote)
				if end < 0 {
					end = len(source) - 2
				}
				w.mark("s", source[:end+2])
				source = source[end+2:]
				continue
			}
			next := strings.IndexAny(source[1:], `"'<>`) + 1
			if next == 0 {
				next = len(source)
			}
			w.plain(source[:next])
			source = source[next:]
		}
		if strings.HasPrefix(source, ">") {
			w.mark("k", ">")
			source = source[1:]
		}
	}
}

func (l *language) paint(w *writer, source string) {
	from, at := 0, 0
	flush := func() { w.plain(source[from:at]) }
	take := func(class string, end int) {
		flush()
		w.mark(class, source[at:end])
		at, from = end, end
	}
	isBreak := func() bool {
		return !l.marked || at == 0 || strings.ContainsRune(" \t\n;(", rune(source[at-1]))
	}
scan:
	for at < len(source) {
		rest := source[at:]
		for _, it := range l.block {
			if strings.HasPrefix(rest, it[0]) {
				end := strings.Index(rest[len(it[0]):], it[1])
				if end < 0 {
					take("c", len(source))
				} else {
					take("c", at+len(it[0])+end+len(it[1]))
				}
				continue scan
			}
		}
		for _, it := range l.line {
			if strings.HasPrefix(rest, it) && isBreak() {
				take("c", at+lineEnd(rest))
				continue scan
			}
		}
		for _, it := range l.long {
			if strings.HasPrefix(rest, it) {
				take("s", at+closed(rest, it, true))
				continue scan
			}
		}
		c := rest[0]
		if strings.IndexByte(l.quotes, c) >= 0 {
			end := at + closed(rest, rest[:1], false)
			if l.keys && isKey(source[end:]) {
				take("k", end)
			} else {
				take("s", end)
			}
			continue
		}
		if c >= '0' && c <= '9' {
			end := 1
			for end < len(rest) && (isDigit(rest[end]) || rest[end] == '.' && end+1 < len(rest) && isDigit(rest[end+1])) {
				end++
			}
			take("n", at+end)
			continue
		}
		size := l.name(rest)
		if size == 0 {
			_, size = utf8.DecodeRuneInString(rest)
			at += size
			continue
		}
		word := rest[:size]
		if l.loose {
			word = strings.ToLower(word)
		}
		_, isWord := slices.BinarySearch(l.words, word)
		if l.keys && isKey(rest[size:]) && isLineStart(source[:at]) {
			isWord = true
		} else if l.keys && isWord && !isAlone(rest[size:]) {
			isWord = false
		}
		if isWord {
			take("k", at+size)
		} else {
			at += size
		}
	}
	flush()
}

func isDigit(c byte) bool {
	return c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F' || c == 'x' || c == '_'
}

func lineEnd(s string) int {
	if end := strings.IndexByte(s, '\n'); end >= 0 {
		return end
	}
	return len(s)
}

// closed 是引号里的一段到哪里结束。短引号没有配对时到行尾为止。
func closed(s, quote string, isLong bool) int {
	for i := len(quote); i < len(s); i++ {
		switch {
		case s[i] == '\\' && quote != "`" && i+1 < len(s) && s[i+1] != '\n':
			i++
		case s[i] == '\n' && !isLong:
			return i
		case strings.HasPrefix(s[i:], quote):
			return i + len(quote)
		}
	}
	return len(s)
}

// name 是开头这个名字有多长。
func (l *language) name(s string) int {
	for i, r := range s {
		if r != '_' && !unicode.IsLetter(r) && (i == 0 || !unicode.IsDigit(r)) && !strings.ContainsRune(l.extra, r) {
			return i
		}
	}
	return len(s)
}

func isKey(after string) bool {
	after = strings.TrimLeft(after, " \t")
	return strings.HasPrefix(after, ":") || strings.HasPrefix(after, "=")
}

func isLineStart(before string) bool {
	before = strings.TrimRight(before, " \t-")
	return before == "" || strings.ContainsRune("\n{,[", rune(before[len(before)-1]))
}

func isAlone(after string) bool {
	after = strings.TrimLeft(after, " \t\r")
	return after == "" || strings.ContainsRune("\n,]}#", rune(after[0]))
}
