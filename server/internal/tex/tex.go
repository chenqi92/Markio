// Package tex 把 TeX 公式变成 MathML，浏览器自己就能排，不用脚本也不用字体文件。
package tex

import (
	"errors"
	"html"
	"strings"
	"unicode"
	"unicode/utf8"
)

const (
	most    = 20000
	deepest = 60
)

var errUnknown = errors.New("看不懂的公式")

// MathML 排好一个公式。有看不懂的写法时返回 false，由调用的人把原文放出来。
func MathML(source string, display bool) (string, bool) {
	if len(source) > most {
		return "", false
	}
	p := &parser{source: source}
	rows, err := p.rows("")
	if err != nil {
		return "", false
	}
	body := ""
	if len(rows) == 1 && len(rows[0]) == 1 {
		body = group(rows[0][0])
	} else {
		body = aligned(rows)
	}
	if p.tag != "" {
		body = `<mtable displaystyle="true" class="mk-tagged"><mtr><mtd>` + body + `</mtd><mtd><mtext>(` + html.EscapeString(p.tag) + `)</mtext></mtd></mtr></mtable>`
	}
	open := "<math>"
	if display {
		open = `<math display="block">`
	}
	return open + "<semantics>" + body + `<annotation encoding="application/x-tex">` + html.EscapeString(strings.TrimSpace(source)) + "</annotation></semantics></math>", true
}

// kind 决定两样东西挨着时空多少。运算和关系由浏览器自己空，这里只管函数名。
type kind int

const (
	ordinary kind = iota
	operator
	function
	opening
	closing
	blank
)

type atom struct {
	html string
	kind kind
	// over 是上下限写在正上正下。
	over bool
	// single 是能直接当底数的一个元素。
	single bool
}

type parser struct {
	source string
	at     int
	depth  int
	font   string
	tag    string
}

func (p *parser) skip() {
	for p.at < len(p.source) {
		switch c := p.source[p.at]; {
		case c == ' ' || c == '\n' || c == '\t' || c == '\r':
			p.at++
		case c == '%':
			if end := strings.IndexByte(p.source[p.at:], '\n'); end >= 0 {
				p.at += end + 1
			} else {
				p.at = len(p.source)
			}
		default:
			return
		}
	}
}

// token 是下一个记号，命令带着开头的反斜杠。
func (p *parser) token() string {
	p.skip()
	return p.bare()
}

func (p *parser) bare() string {
	if p.at >= len(p.source) {
		return ""
	}
	rest := p.source[p.at:]
	if rest[0] != '\\' {
		_, size := utf8.DecodeRuneInString(rest)
		return rest[:size]
	}
	end := 1
	for end < len(rest) && (rest[end] >= 'a' && rest[end] <= 'z' || rest[end] >= 'A' && rest[end] <= 'Z') {
		end++
	}
	if end == 1 && len(rest) > 1 {
		_, size := utf8.DecodeRuneInString(rest[1:])
		end += size
	}
	return rest[:end]
}

func (p *parser) take(it string) bool {
	if p.token() != it || it == "" {
		return false
	}
	p.at += len(it)
	return true
}

// raw 是花括号里照原样的字。
func (p *parser) raw() (string, error) {
	p.skip()
	if !p.take("{") {
		return "", errUnknown
	}
	from, depth := p.at, 1
	for p.at < len(p.source) {
		switch p.source[p.at] {
		case '\\':
			p.at++
		case '{':
			depth++
		case '}':
			if depth--; depth == 0 {
				p.at++
				return p.source[from : p.at-1], nil
			}
		}
		p.at++
	}
	return "", errUnknown
}

// optional 是方括号里的一段，没有就是空的。
func (p *parser) optional() (string, bool, error) {
	if !p.take("[") {
		return "", false, nil
	}
	atoms, err := p.list("]")
	if err != nil || !p.take("]") {
		return "", false, errUnknown
	}
	return row(atoms), true, nil
}

// argument 是命令后面的一样东西：花括号里的一组，或者一个记号。
func (p *parser) argument() (string, error) {
	if p.token() == "" {
		return "", errUnknown
	}
	if p.take("{") {
		font := p.font
		atoms, err := p.list("}")
		p.font = font
		if err != nil || !p.take("}") {
			return "", errUnknown
		}
		return row(atoms), nil
	}
	// 不写花括号也能一层套一层，比如 \hat \hat \hat x。
	if p.depth++; p.depth > deepest {
		return "", errUnknown
	}
	defer func() { p.depth-- }()
	it, err := p.atom()
	return it.html, err
}

func (p *parser) styledArgument(font string) (string, error) {
	was := p.font
	p.font = font
	defer func() { p.font = was }()
	return p.argument()
}

// rows 读到结束，& 分列，\\ 分行。
func (p *parser) rows(end string) ([][]string, error) {
	out := [][]string{{}}
	for {
		atoms, err := p.list(end)
		if err != nil {
			return nil, err
		}
		last := len(out) - 1
		out[last] = append(out[last], spread(atoms))
		switch {
		case p.take("&"):
		case p.take(`\\`), p.take(`\cr`), p.take(`\newline`):
			if _, _, err := p.optional(); err != nil {
				return nil, err
			}
			out = append(out, nil)
		default:
			if p.token() != end {
				return nil, errUnknown
			}
			if last := len(out) - 1; last > 0 && len(out[last]) == 1 && out[last][0] == "" {
				out = out[:last]
			}
			return out, nil
		}
	}
}

// list 读到 end、& 或者 \\ 为止，不吃掉它们。
func (p *parser) list(end string) ([]atom, error) {
	if p.depth++; p.depth > deepest {
		return nil, errUnknown
	}
	defer func() { p.depth-- }()
	var out []atom
	for {
		next := p.token()
		if next == end || next == "&" || next == `\\` || next == `\cr` || next == `\newline` || next == `\end` || next == `\right` || next == `\middle` {
			return out, nil
		}
		if next == "" || next == "}" {
			return nil, errUnknown
		}
		// a \over b 这种把前后分开的。
		if next == `\over` || next == `\choose` || next == `\atop` {
			p.at += len(next)
			rest, err := p.list(end)
			if err != nil {
				return nil, err
			}
			return []atom{{html: fraction(row(out), row(rest), next == `\over`, next == `\choose`), single: true}}, nil
		}
		it, err := p.scripted()
		if err != nil {
			return nil, err
		}
		if it.html != "" {
			out = append(out, it)
		}
	}
}

// scripted 是一样东西连着它的上下标。
func (p *parser) scripted() (atom, error) {
	base := atom{}
	if next := p.token(); next != "^" && next != "_" && next != "'" {
		var err error
		if base, err = p.atom(); err != nil {
			return atom{}, err
		}
	}
	for {
		if p.take(`\limits`) {
			base.over = true
		} else if p.take(`\nolimits`) {
			base.over = false
		} else {
			break
		}
	}
	var under, above string
	for {
		var err error
		switch {
		case p.take("_"):
			if under != "" {
				return atom{}, errUnknown
			}
			if under, err = p.argument(); under == "" {
				under = "<mrow></mrow>"
			}
		case p.take("^"):
			var it string
			if it, err = p.argument(); above != "" && !strings.HasPrefix(above, "<mo>′") {
				return atom{}, errUnknown
			}
			above += it
			if above == "" {
				above = "<mrow></mrow>"
			}
		case p.token() == "'":
			primes := ""
			for p.take("'") {
				primes += "′"
			}
			if above != "" {
				return atom{}, errUnknown
			}
			above = "<mo>" + primes + "</mo>"
		default:
			if under == "" && above == "" {
				return base, nil
			}
			base.html = attach(base, wrapped(under), wrapped(above))
			base.single = true
			if base.kind == operator || base.kind == opening || base.kind == closing {
				base.kind = ordinary
			}
			return base, nil
		}
		if err != nil {
			return atom{}, err
		}
	}
}

func attach(base atom, under, above string) string {
	body, names := base.html, [3]string{"msub", "msup", "msubsup"}
	if body == "" {
		body = "<mrow></mrow>"
	} else if !base.single {
		body = "<mrow>" + body + "</mrow>"
	}
	if base.over {
		names = [3]string{"munder", "mover", "munderover"}
	}
	switch {
	case above == "":
		return "<" + names[0] + ">" + body + under + "</" + names[0] + ">"
	case under == "":
		return "<" + names[1] + ">" + body + above + "</" + names[1] + ">"
	}
	return "<" + names[2] + ">" + body + under + above + "</" + names[2] + ">"
}

// wrapped 把几个元素并成一个，上下标只认一个。
func wrapped(it string) string {
	if it == "" || strings.HasPrefix(it, "<mrow>") && isOne(it) || isOne(it) {
		return it
	}
	return "<mrow>" + it + "</mrow>"
}

// isOne 是正好一个元素。
func isOne(it string) bool {
	depth := 0
	for i := 0; i < len(it); i++ {
		if it[i] != '<' {
			continue
		}
		end := strings.IndexByte(it[i:], '>')
		if end < 0 {
			return false
		}
		tag := it[i : i+end+1]
		i += end
		if strings.HasPrefix(tag, "</") {
			depth--
		} else if !strings.HasSuffix(tag, "/>") {
			depth++
		}
		if depth == 0 {
			return i == len(it)-1
		}
	}
	return false
}

func group(it string) string { return "<mrow>" + it + "</mrow>" }

func row(atoms []atom) string { return wrapped(spread(atoms)) }

const thin = `<mspace width=".1667em"/>`

// spread 把一串连起来，函数名和旁边的字之间留一点空。
func spread(atoms []atom) string {
	var out strings.Builder
	for i, it := range atoms {
		if i > 0 {
			last := atoms[i-1].kind
			if it.kind == function && (last == ordinary || last == closing || last == function) || last == function && it.kind == ordinary {
				out.WriteString(thin)
			}
		}
		out.WriteString(it.html)
	}
	return out.String()
}

func fraction(top, bottom string, hasLine, hasFence bool) string {
	open := "<mfrac>"
	if !hasLine {
		open = `<mfrac linethickness="0">`
	}
	body := open + filled(top) + filled(bottom) + "</mfrac>"
	if hasFence {
		return `<mrow><mo>(</mo>` + body + `<mo>)</mo></mrow>`
	}
	return body
}

func filled(it string) string {
	if it == "" {
		return "<mrow></mrow>"
	}
	return wrapped(it)
}

func (p *parser) letter(it string, upright bool) atom {
	font := p.font
	if font == "rm" || upright && font == "" {
		return atom{html: `<mi mathvariant="normal">` + it + `</mi>`, single: true}
	}
	if font == "" {
		return atom{html: "<mi>" + it + "</mi>", single: true}
	}
	r, _ := utf8.DecodeRuneInString(it)
	changed := dress(r, font)
	if font == "it" {
		return atom{html: "<mi>" + it + "</mi>", single: true}
	}
	return atom{html: `<mi mathvariant="normal">` + string(changed) + "</mi>", single: true}
}

func sign(it string, more ...string) atom {
	return atom{html: "<mo" + strings.Join(more, "") + ">" + html.EscapeString(it) + "</mo>", kind: operator, single: true}
}

const still = ` stretchy="false"`

func fence(it string, as kind) atom {
	form := ` form="prefix"`
	if as == closing {
		form = ` form="postfix"`
	}
	out := sign(it, form, still)
	out.kind = as
	return out
}

func (p *parser) atom() (atom, error) {
	it := p.token()
	if it == "" {
		return atom{}, errUnknown
	}
	p.at += len(it)
	r, _ := utf8.DecodeRuneInString(it)
	if it[0] == '\\' && len(it) > 1 {
		return p.command(it[1:])
	}
	switch {
	case it == "{":
		p.at--
		inside, err := p.argument()
		if inside == "" {
			inside = "<mrow></mrow>"
		}
		return atom{html: inside, single: true}, err
	case r >= '0' && r <= '9' || r == '.' && p.at < len(p.source) && p.source[p.at] >= '0' && p.source[p.at] <= '9':
		return p.number(p.at - 1), nil
	case r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z':
		// \mathrm{abc} 是一个词，不是三个字母。
		if p.font == "rm" {
			from := p.at - 1
			for p.at < len(p.source) && (p.source[p.at]|0x20) >= 'a' && (p.source[p.at]|0x20) <= 'z' {
				p.at++
			}
			if p.at-from > 1 {
				return atom{html: "<mi>" + p.source[from:p.at] + "</mi>", single: true}, nil
			}
		}
		return p.letter(it, false), nil
	}
	switch it {
	case "(", "[":
		return fence(it, opening), nil
	case ")", "]":
		return fence(it, closing), nil
	case "|":
		return p.bar("|"), nil
	case "-":
		return sign("−"), nil
	case "*":
		return sign("∗"), nil
	case "/":
		return sign("/", ` lspace="0" rspace="0"`, still), nil
	case ":":
		return sign(":"), nil
	case "~":
		return atom{html: `<mspace width=".25em"/>`, kind: blank, single: true}, nil
	case "+", "=", "<", ">", ",", ";", "!", "?", ".":
		return sign(it), nil
	case "$", "#", "\\":
		return atom{}, errUnknown
	}
	switch {
	case unicode.Is(unicode.Greek, r):
		return p.letter(it, unicode.IsUpper(r)), nil
	case unicode.Is(unicode.Sm, r), unicode.Is(unicode.So, r) && r < 0x2600:
		return sign(it), nil
	}
	// 汉字和别的文字连着写在一起。
	from := p.at - len(it)
	for p.at < len(p.source) {
		r, size := utf8.DecodeRuneInString(p.source[p.at:])
		if r < 0x80 || unicode.Is(unicode.Sm, r) || unicode.Is(unicode.Greek, r) {
			break
		}
		p.at += size
	}
	return atom{html: "<mtext>" + html.EscapeString(p.source[from:p.at]) + "</mtext>", single: true}, nil
}

// bar 是竖线，左边那根靠着后面，右边那根靠着前面。看前面一样东西猜是哪根。
func (p *parser) bar(it string) atom {
	out := sign(it, ` lspace="0" rspace="0"`, still)
	out.kind = ordinary
	return out
}

func (p *parser) number(from int) atom {
	for p.at < len(p.source) {
		c := p.source[p.at]
		isPoint := c == '.' && p.at+1 < len(p.source) && p.source[p.at+1] >= '0' && p.source[p.at+1] <= '9'
		if (c < '0' || c > '9') && !isPoint {
			break
		}
		p.at++
	}
	digits := p.source[from:p.at]
	if p.font != "" && p.font != "rm" && p.font != "it" {
		digits = strings.Map(func(r rune) rune { return dress(r, p.font) }, digits)
	}
	return atom{html: "<mn>" + digits + "</mn>", single: true}
}

func (p *parser) command(name string) (atom, error) {
	if it, found := letters[name]; found {
		return p.letter(it, false), nil
	}
	if it, found := signs[name]; found {
		return p.letter(it, true), nil
	}
	if it, found := joins[name]; found {
		return sign(it), nil
	}
	if it, found := relations[name]; found {
		return sign(it, still), nil
	}
	if it, found := larges[name]; found {
		out := sign(it)
		out.over, out.kind = !sides[name], blank
		return out, nil
	}
	if over, found := functions[name]; found {
		label := name
		if it, isSpaced := spacedNames[name]; isSpaced {
			label = it
		}
		if over {
			return atom{html: `<mo movablelimits="true" lspace="0" rspace="0" form="prefix">` + label + "</mo>", kind: function, over: true, single: true}, nil
		}
		return atom{html: "<mi>" + label + "</mi>", kind: function, single: true}, nil
	}
	if it, found := opens[name]; found {
		return fence(it, opening), nil
	}
	if it, found := closes[name]; found {
		return fence(it, closing), nil
	}
	if width, found := spaces[name]; found {
		return atom{html: `<mspace width="` + width + `"/>`, kind: blank, single: true}, nil
	}
	if it, found := accents[name]; found {
		inside, err := p.argument()
		return atom{html: `<mover accent="true">` + filled(inside) + "<mo" + still + ">" + it + "</mo></mover>", single: true}, err
	}
	if it, found := wides[name]; found {
		inside, err := p.argument()
		return atom{html: `<mover accent="true">` + filled(inside) + `<mo stretchy="true">` + it + "</mo></mover>", over: name == "overbrace", single: true}, err
	}
	if it, found := unders[name]; found {
		inside, err := p.argument()
		return atom{html: `<munder accentunder="true">` + filled(inside) + `<mo stretchy="true">` + it + "</mo></munder>", over: name == "underbrace", single: true}, err
	}
	if it, found := arrows[name]; found {
		under, _, err := p.optional()
		if err != nil {
			return atom{}, err
		}
		above, err := p.argument()
		pad := func(it string) string {
			return `<mpadded lspace=".4em" width="+.8em"><mrow>` + it + "</mrow></mpadded>"
		}
		return atom{html: "<munderover><mo stretchy=\"true\">" + it + "</mo>" + pad(under) + pad(above) + "</munderover>", kind: operator, single: true}, err
	}
	if font, found := styled[name]; found {
		// \bf 这种管到这一组结束，\mathbf 只管后面一样。
		if !strings.HasPrefix(name, "math") && name != "boldsymbol" && name != "bm" && name != "symbf" && name != "pmb" {
			p.font = font
			return atom{}, nil
		}
		inside, err := p.styledArgument(font)
		return atom{html: inside, single: isOne(inside)}, err
	}
	for _, side := range []struct {
		end string
		as  kind
	}{{"l", opening}, {"r", closing}, {"m", operator}, {"", ordinary}} {
		if size, found := sizes[strings.TrimSuffix(name, side.end)]; found && strings.HasSuffix(name, side.end) {
			it, err := p.delimiter()
			if err != nil {
				return atom{}, err
			}
			return atom{html: `<mo stretchy="true" symmetric="true" lspace="0" rspace="0" minsize="` + size + `" maxsize="` + size + `">` + html.EscapeString(it) + "</mo>", kind: side.as, single: true}, nil
		}
	}
	return p.structure(name)
}

func (p *parser) delimiter() (string, error) {
	it := p.token()
	p.at += len(it)
	name := strings.TrimPrefix(it, `\`)
	if it == "." {
		return "", nil
	}
	if it == `\|` {
		return "‖", nil
	}
	for _, list := range []map[string]string{opens, closes, fences} {
		if found, ok := list[name]; ok && it != "" {
			return found, nil
		}
	}
	return "", errUnknown
}

func (p *parser) structure(name string) (atom, error) {
	one := func(html string, err error) (atom, error) { return atom{html: html, single: true}, err }
	two := func() (string, string, error) {
		first, err := p.argument()
		if err != nil {
			return "", "", err
		}
		second, err := p.argument()
		return filled(first), filled(second), err
	}
	switch name {
	case "frac", "dfrac", "tfrac", "cfrac", "binom", "dbinom", "tbinom":
		top, bottom, err := two()
		body := fraction(top, bottom, strings.HasSuffix(name, "frac"), strings.HasSuffix(name, "binom"))
		switch name[0] {
		case 'd', 'c':
			body = `<mstyle displaystyle="true">` + body + "</mstyle>"
		case 't':
			body = `<mstyle displaystyle="false">` + body + "</mstyle>"
		}
		return one(body, err)
	case "sqrt":
		index, hasIndex, err := p.optional()
		if err != nil {
			return atom{}, err
		}
		inside, err := p.argument()
		if hasIndex {
			return one("<mroot>"+filled(inside)+filled(index)+"</mroot>", err)
		}
		return one("<msqrt>"+inside+"</msqrt>", err)
	case "text", "textrm", "textbf", "textit", "textsf", "texttt", "mbox", "hbox", "textnormal":
		words, err := p.raw()
		return one(p.words(words, name), err)
	case "operatorname", "operatornamewithlimits":
		over := name != "operatorname"
		if p.token() == "*" {
			p.at++
			over = true
		}
		words, err := p.raw()
		words = strings.NewReplacer(`\,`, " ", `\ `, " ", `\-`, "-", "{", "", "}", "").Replace(words)
		if strings.Contains(words, `\`) {
			return atom{}, errUnknown
		}
		return atom{html: `<mo movablelimits="true" lspace="0" rspace="0" form="prefix">` + html.EscapeString(words) + "</mo>", kind: function, over: over, single: true}, err
	case "left":
		return p.fenced()
	case "begin":
		return p.environment()
	case "|":
		return p.bar("‖"), nil
	case "vert", "Vert":
		return p.bar(fences[name]), nil
	case "backslash":
		return p.letter(`\`, true), nil
	case "%", "$", "#", "&", "_":
		return atom{html: "<mi mathvariant=\"normal\">" + html.EscapeString(name) + "</mi>", single: true}, nil
	case "overset", "stackrel", "underset":
		note, base, err := two()
		if name == "underset" {
			return one("<munder>"+base+note+"</munder>", err)
		}
		out, err := one("<mover>"+base+note+"</mover>", err)
		if name == "stackrel" {
			out.kind = operator
		}
		return out, err
	case "not":
		it := p.token()
		p.at += len(it)
		found := relations[strings.TrimPrefix(it, `\`)]
		if len(it) == 1 && strings.Contains("=<>", it) {
			found = it
		}
		if found == "" {
			return atom{}, errUnknown
		}
		return sign(crossed(found), still), nil
	case "pmod", "pod":
		inside, err := p.argument()
		word := "<mi>mod</mi>" + thin + thin
		if name == "pod" {
			word = ""
		}
		return one(`<mrow><mspace width=".6em"/><mo stretchy="false">(</mo>`+word+inside+`<mo stretchy="false">)</mo></mrow>`, err)
	case "bmod", "mod":
		return atom{html: `<mo lspace=".2222em" rspace=".2222em">mod</mo>`, kind: operator, single: true}, nil
	case "displaystyle", "textstyle", "scriptstyle", "scriptscriptstyle":
		// 管到这一组结束。外面再套一层，不影响别的。
		return p.rest(`displaystyle="` + map[bool]string{true: "true", false: "false"}[name == "displaystyle"] + `"`)
	case "phantom", "hphantom", "vphantom":
		inside, err := p.argument()
		return one("<mphantom>"+inside+"</mphantom>", err)
	case "boxed", "fbox":
		inside, err := p.argument()
		return one(`<mrow class="mk-boxed">`+inside+"</mrow>", err)
	case "cancel", "bcancel", "xcancel":
		inside, err := p.argument()
		return one(`<mrow class="mk-cancel">`+inside+"</mrow>", err)
	case "color":
		if _, err := p.raw(); err != nil {
			return atom{}, err
		}
		return atom{}, nil
	case "textcolor":
		if _, err := p.raw(); err != nil {
			return atom{}, err
		}
		return one(p.argument())
	case "mathop":
		inside, err := p.argument()
		return atom{html: inside, kind: function, over: true, single: isOne(inside)}, err
	case "mathbin", "mathrel":
		inside, err := p.argument()
		return atom{html: `<mspace width=".2222em"/>` + inside + `<mspace width=".2222em"/>`, kind: operator}, err
	case "mathord", "mathinner", "mathopen", "mathclose", "mathpunct", "smash", "ensuremath":
		return one(p.argument())
	case "substack":
		if !p.take("{") {
			return atom{}, errUnknown
		}
		rows, err := p.rows("}")
		if err != nil || !p.take("}") {
			return atom{}, errUnknown
		}
		return one(grid(rows, `class="mk-tight"`, nil), nil)
	case "tag":
		if p.token() == "*" {
			p.at++
		}
		words, err := p.raw()
		if strings.Contains(words, `\`) {
			return atom{}, errUnknown
		}
		p.tag = words
		return atom{}, err
	case "label", "hspace", "vspace", "mspace", "hskip", "kern", "mkern":
		if p.token() != "{" {
			return atom{}, errUnknown
		}
		_, err := p.raw()
		return atom{}, err
	case "nonumber", "notag", "allowbreak", "nobreak", "hline", "rm@", "/", "-", "relax", "bigskip", "limits":
		return atom{}, nil
	}
	return atom{}, errUnknown
}

// rest 读完这一组剩下的，包在一层里。
func (p *parser) rest(attribute string) (atom, error) {
	var atoms []atom
	for {
		next := p.token()
		if next == "" || next == "}" || next == "&" || next == `\\` || next == `\end` || next == `\right` || next == `\middle` || next == "]" {
			return atom{html: "<mstyle " + attribute + ">" + spread(atoms) + "</mstyle>", single: true}, nil
		}
		it, err := p.scripted()
		if err != nil {
			return atom{}, err
		}
		if it.html != "" {
			atoms = append(atoms, it)
		}
	}
}

func crossed(it string) string {
	for plain, cut := range map[string]string{"=": "≠", "∈": "∉", "≡": "≢", "⊂": "⊄", "⊃": "⊅", "⊆": "⊈", "⊇": "⊉", "∼": "≁", "≈": "≉", "≅": "≇", "<": "≮", ">": "≯", "≤": "≰", "≥": "≱", "∣": "∤", "∥": "∦", "→": "↛", "⇒": "⇏", "⇔": "⇎", "∋": "∌"} {
		if plain == it {
			return cut
		}
	}
	return it + "\u0338"
}

// words 是公式里的一段话，里面还能再写 $…$。
func (p *parser) words(words, name string) string {
	var out strings.Builder
	for i, part := range strings.Split(words, "$") {
		if part == "" {
			continue
		}
		if i%2 == 1 {
			inner := &parser{source: part, depth: p.depth + 1}
			if atoms, err := inner.list(""); err == nil {
				out.WriteString(row(atoms))
				continue
			}
		}
		part = strings.NewReplacer(`\ `, " ", `\,`, " ", `\{`, "{", `\}`, "}", `\%`, "%", `\_`, "_", `\&`, "&", `\#`, "#", "~", " ").Replace(part)
		class := map[string]string{"textbf": ` class="mk-b"`, "textit": ` class="mk-i"`, "textsf": ` class="mk-sf"`, "texttt": ` class="mk-tt"`}[name]
		// 首尾的空格浏览器会丢掉，换成不断开的。
		if trimmed := strings.TrimLeft(part, " \n"); trimmed != part {
			part = "\u00a0" + trimmed
		}
		if trimmed := strings.TrimRight(part, " \n"); trimmed != part && trimmed != "" {
			part = trimmed + "\u00a0"
		}
		out.WriteString("<mtext" + class + ">" + html.EscapeString(part) + "</mtext>")
	}
	return wrapped(out.String())
}

func (p *parser) fenced() (atom, error) {
	left, err := p.delimiter()
	if err != nil {
		return atom{}, err
	}
	var out strings.Builder
	edge := func(it, form string) {
		if it != "" {
			out.WriteString(`<mo form="` + form + `" stretchy="true">` + html.EscapeString(it) + "</mo>")
		}
	}
	out.WriteString("<mrow>")
	edge(left, "prefix")
	font := p.font
	for {
		atoms, err := p.list(`\right`)
		if err != nil {
			return atom{}, err
		}
		out.WriteString(row(atoms))
		isMiddle := p.take(`\middle`)
		if !isMiddle && !p.take(`\right`) {
			return atom{}, errUnknown
		}
		it, err := p.delimiter()
		if err != nil {
			return atom{}, err
		}
		if !isMiddle {
			edge(it, "postfix")
			break
		}
		out.WriteString(`<mo stretchy="true" lspace=".15em" rspace=".15em">` + html.EscapeString(it) + "</mo>")
	}
	p.font = font
	out.WriteString("</mrow>")
	return atom{html: out.String(), single: true}, nil
}

func (p *parser) environment() (atom, error) {
	name, err := p.raw()
	if err != nil {
		return atom{}, err
	}
	plain := strings.TrimSuffix(name, "*")
	var sides []string
	if plain == "array" {
		wanted, err := p.raw()
		if err != nil {
			return atom{}, err
		}
		for _, r := range wanted {
			if strings.ContainsRune("lcr", r) {
				sides = append(sides, string(r))
			}
		}
	}
	if plain == "alignat" || plain == "alignedat" {
		if _, err := p.raw(); err != nil {
			return atom{}, err
		}
	}
	if p.depth++; p.depth > deepest {
		return atom{}, errUnknown
	}
	font := p.font
	rows, err := p.rows(`\end`)
	p.depth--
	p.font = font
	if err != nil || !p.take(`\end`) {
		return atom{}, errUnknown
	}
	if end, err := p.raw(); err != nil || end != name {
		return atom{}, errUnknown
	}
	wrap := func(left, right string) string {
		out := "<mrow>"
		if left != "" {
			out += `<mo form="prefix" stretchy="true">` + left + "</mo>"
		}
		out += grid(rows, "", sides)
		if right != "" {
			out += `<mo form="postfix" stretchy="true">` + right + "</mo>"
		}
		return out + "</mrow>"
	}
	body := ""
	switch plain {
	case "matrix", "array":
		body = wrap("", "")
	case "smallmatrix":
		body = grid(rows, `class="mk-tight"`, nil)
	case "pmatrix":
		body = wrap("(", ")")
	case "bmatrix":
		body = wrap("[", "]")
	case "Bmatrix":
		body = wrap("{", "}")
	case "vmatrix":
		body = wrap("|", "|")
	case "Vmatrix":
		body = wrap("‖", "‖")
	case "cases", "dcases":
		sides = []string{"l", "l"}
		body = wrap("{", "")
	case "rcases":
		sides = []string{"l", "l"}
		body = wrap("", "}")
	case "align", "aligned", "split", "alignat", "alignedat", "eqnarray", "flalign":
		body = aligned(rows)
	case "gather", "gathered", "equation", "multline":
		body = grid(rows, `displaystyle="true"`, nil)
	default:
		return atom{}, errUnknown
	}
	return atom{html: body, single: true}, nil
}

// aligned 是在等号那里对齐的几行，一列靠右一列靠左。
func aligned(rows [][]string) string {
	return grid(rows, `displaystyle="true" class="mk-aligned"`, []string{"r", "l"})
}

func grid(rows [][]string, attributes string, sides []string) string {
	var out strings.Builder
	out.WriteString("<mtable")
	if attributes != "" {
		out.WriteString(" " + attributes)
	}
	out.WriteString(">")
	for _, cells := range rows {
		out.WriteString("<mtr>")
		for i, cell := range cells {
			side := ""
			if len(sides) > 0 {
				side = sides[i%len(sides)]
			}
			switch side {
			case "l", "r":
				out.WriteString(`<mtd class="mk-` + side + `">`)
			default:
				out.WriteString("<mtd>")
			}
			// 等号写在一列的开头时，前面补一个空的，浏览器才照中间的样子空开。
			if side == "l" && i > 0 && strings.HasPrefix(cell, "<mo") {
				out.WriteString("<mrow></mrow>")
			}
			out.WriteString(cell + "</mtd>")
		}
		out.WriteString("</mtr>")
	}
	out.WriteString("</mtable>")
	return out.String()
}
