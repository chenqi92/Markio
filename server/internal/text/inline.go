package text

import (
	"math"
	"slices"
	"strings"
	"unicode/utf8"
)

// 认一段内容里的强调、链接、代码和公式。先从头到尾扫一遍，把整段的（代码、公式、双链）记成 pieces，成对的（强调、链接）
// 记成 marks，剩下的空隙就是文字。最后按位置排成树。

// piece 是不能再分的一段。start 到 end 是它占的地方，from 到 to 是内容。
type piece struct {
	kind                 Kind
	start, end, from, to int
	link                 *Link
	name                 string
}

// mark 是有头有尾、里面还有东西的一段。
type mark struct {
	kind                 Kind
	start, from, to, end int
	link                 *Link
}

type entity struct {
	start, end int
	text       string
}

type inline struct {
	*builder
	s  string
	at int

	pieces   []piece
	marks    []mark
	entities []entity
	hasMail  bool

	brackets []bracket
	// deadBrackets 是外面这几个方括号里面已经有链接了，不能再当链接。
	deadBrackets int

	signs    []sign
	lastSign int

	// 找过一遍没有结尾的几种写法，后面不用再找。
	ticks    map[int]int
	unclosed map[byte]bool
}

func (b *builder) parseInline(content string) {
	content = strings.TrimRight(content, " \t\n\v\f\r")
	if content == "" {
		return
	}
	p := inline{builder: b, s: content, lastSign: -1}
	for {
		next := strings.IndexAny(content[p.at:], "\n\\&<*_~=$[]!:w@`%")
		if next < 0 {
			break
		}
		p.at += next
		p.step(content[p.at])
	}
	p.pairSigns(0)
	p.trailingBlockID()
	p.emit()
}

func (p *inline) step(c byte) {
	from := p.at
	switch c {
	case '\n':
		p.lineBreak()
	case '\\':
		p.backslash()
	case '`':
		if !p.code() {
			p.at = from + run(p.s, c, from)
		}
	case '%':
		if !p.comment() {
			p.at = from + 1
		}
	case '$':
		if !p.math() {
			p.at = max(p.at, from+1)
		}
	case '&':
		if text, length := scanEntity(p.s, p.at, len(p.s)); length > 0 {
			p.at += length
			p.entities = append(p.entities, entity{from, p.at, text})
		} else {
			p.at++
		}
	case '<':
		if !p.angle() {
			p.at = from + 1
		}
	case '*', '_', '~', '=':
		p.addSign(c)
	case '[':
		if at(p.s, p.at+1) != '[' || !p.wiki(false) {
			p.openBracket(false)
		}
	case '!':
		if at(p.s, p.at+1) != '[' || at(p.s, p.at+2) == '^' {
			p.at++
		} else if at(p.s, p.at+2) != '[' || !p.wiki(true) {
			p.openBracket(true)
		}
	case ']':
		p.closeBracket()
	case ':', 'w':
		if !p.bareAddress() {
			p.at = from + 1
		}
	default:
		p.hasMail = true
		p.at++
	}
}

// floor 是前一样东西到哪里为止，再往前就不能动了。
func (p *inline) floor() int {
	floor := 0
	if n := len(p.pieces); n > 0 {
		floor = p.pieces[n-1].end
	}
	if n := len(p.entities); n > 0 {
		floor = max(floor, p.entities[n-1].end)
	}
	return floor
}

func (p *inline) lineBreak() {
	floor, from, newline := p.floor(), p.at, p.at
	for from > floor && isSpace(p.s[from-1]) {
		from--
	}
	kind := SoftBreak
	if p.at > 1 && p.s[p.at-1] == ' ' && p.s[p.at-2] == ' ' {
		kind = HardBreak
	}
	p.at = skipBlanks(p.s, p.at+1, len(p.s))
	p.pieces = append(p.pieces, piece{kind: kind, start: from, end: p.at, from: newline, to: newline + 1})
}

func (p *inline) backslash() {
	from, next := p.at, at(p.s, p.at+1)
	switch {
	case next == '\n':
		p.at = skipBlanks(p.s, p.at+2, len(p.s))
		p.pieces = append(p.pieces, piece{kind: HardBreak, start: from, end: p.at})
	case isPunct(next):
		p.at += 2
		p.pieces = append(p.pieces, piece{kind: Text, start: from, end: p.at, from: from + 1, to: p.at})
	default:
		p.at++
	}
}

// closingTicks 从 from 起找一样长的一串反引号，返回它的开头，没有是 -1。
func (p *inline) closingTicks(length, from int) int {
	if p.ticks != nil {
		if last, known := p.ticks[length]; !known || last < from {
			return -1
		}
	}
	seen := map[int]int{}
	for tick := find(p.s, '`', from, len(p.s)); tick >= 0; {
		n := run(p.s, '`', tick)
		if n == length {
			return tick
		}
		seen[n] = tick
		tick = find(p.s, '`', tick+n, len(p.s))
	}
	if p.ticks == nil {
		p.ticks = seen
	}
	return -1
}

func (p *inline) comment() bool {
	if at(p.s, p.at+1) != '%' {
		return false
	}
	close := findPercentClose(p.s, p.at+2, len(p.s))
	if close < 0 {
		return false
	}
	start := p.at
	p.at = close + 2
	p.pieces = append(p.pieces, piece{kind: CommentSpan, start: start, end: p.at, from: start + 2, to: close})
	return true
}

func (p *inline) trailingBlockID() {
	end := len(p.s)
	floor := p.floor()
	for _, m := range p.marks {
		floor = max(floor, m.end)
	}
	i := end
	for i > floor && isBlockIDByte(p.s[i-1]) {
		i--
	}
	if i == end || i <= floor || p.s[i-1] != '^' {
		return
	}
	caret := i - 1
	name := p.s[caret+1 : end]
	if caret > floor && isSpace(p.s[caret-1]) {
		ws := caret - 1
		for ws > floor && isSpace(p.s[ws-1]) {
			ws--
		}
		if ws == 0 {
			return
		}
		p.pieces = append(p.pieces, piece{kind: BlockIDSpan, start: ws, end: end, from: caret + 1, to: end, name: name})
		return
	}
	if n := len(p.pieces); n > 0 {
		last := p.pieces[n-1]
		if (last.kind == SoftBreak || last.kind == HardBreak) && last.end == caret && last.start > 0 {
			p.pieces[n-1] = piece{kind: BlockIDSpan, start: last.start, end: end, from: caret + 1, to: end, name: name}
		}
	}
}

func (p *inline) code() bool {
	from, length := p.at, run(p.s, '`', p.at)
	shut := p.closingTicks(length, p.at+length)
	if shut < 0 {
		return false
	}
	p.at = shut + length
	start, end := p.inner(from+length, shut)
	p.pieces = append(p.pieces, piece{kind: CodeSpan, start: from, end: p.at, from: start, to: end})
	return true
}

// inner：两头各有一个空格的，那是为了隔开反引号，不算内容。
func (p *inline) inner(from, to int) (int, int) {
	isGap := func(c byte) bool { return c == ' ' || c == '\n' }
	if to-from > 1 && isGap(p.s[from]) && isGap(p.s[to-1]) && strings.Trim(p.s[from:to], " \n") != "" {
		return from + 1, to - 1
	}
	return from, to
}

func (p *inline) math() bool {
	from, length := p.at, run(p.s, '$', p.at)
	if length == 1 && at(p.s, p.at+1) == '`' {
		count := run(p.s, '`', p.at+1)
		open := p.at + 1 + count
		tick := p.closingTicks(count, open)
		if tick < 0 || at(p.s, tick+count) != '$' {
			return false
		}
		p.at = tick + count + 1
		start, end := p.inner(open, tick)
		p.pieces = append(p.pieces, piece{kind: MathSpan, start: from, end: p.at, from: start, to: end})
		return true
	}
	start, shut := p.at+length, -1
	if length <= 2 {
		shut = p.closingDollars(length, start)
	}
	if shut < 0 || length == 2 && trimSpaces(p.s[start:shut]) == "" || length == 1 && isProse(p.s[start:shut]) {
		// 只当前面这几个是文字，后面的可能是真公式的开头。
		p.at = start
		return false
	}
	p.at = shut + length
	kind := MathSpan
	if length == 2 {
		kind = DisplaySpan
	}
	p.pieces = append(p.pieces, piece{kind: kind, start: from, end: p.at, from: start, to: shut})
	return true
}

func (p *inline) closingDollars(length, from int) int {
	if length == 1 && isSpace(at(p.s, from)) {
		return -1
	}
	for sign := find(p.s, '$', from, len(p.s)); sign >= 0; {
		if length == 1 && isSpace(p.s[sign-1]) {
			return -1
		}
		slashes := sign
		for slashes > from && p.s[slashes-1] == '\\' {
			slashes--
		}
		next := sign + 1
		if (sign-slashes)%2 == 0 {
			n := min(length, run(p.s, '$', sign))
			// `$5 和 $10`：后面跟着数字的不是结尾。
			if length == 1 && isDigit(at(p.s, sign+1)) {
				return -1
			}
			if n == length {
				return sign
			}
			next = sign + n
		}
		sign = find(p.s, '$', next, len(p.s))
	}
	return -1
}

// isProse 看两个 `$` 之间的是不是一句普通的话：“$5，比 US$ 便宜”。有任何 TeX 记号就当公式；没有记号而夹着中文标点，或者
// 以数字开头又含汉字的，当普通文字。`$速度$`、`$10 km$` 这类拿不准的仍算公式。
func isProse(s string) bool {
	first, hasSign, hasWord := rune(0), false, false
	// `\$5` 写的就是钱，不是 TeX 命令。
	for _, r := range strings.ReplaceAll(s, `\$`, "") {
		if first == 0 {
			first = r
		}
		if strings.ContainsRune(`\^_={}<>`, r) {
			return false
		}
		hasSign = hasSign || IsCJKPunct(r)
		hasWord = hasWord || IsHanOrKana(r) || isHangul(r)
	}
	return hasSign || hasWord && first >= '0' && first <= '9'
}

// emit 把扫出来的几样按位置排成树。
func (p *inline) emit() {
	slices.SortStableFunc(p.marks, func(a, b mark) int {
		if a.start != b.start {
			return a.start - b.start
		}
		return b.end - a.end
	})
	type level struct {
		mark mark
		node int
	}
	var opens []level
	cursor, piece, mark, links := 0, 0, 0, 0
	for {
		stop, nextPiece, nextMark := len(p.s), math.MaxInt, math.MaxInt
		if len(opens) > 0 {
			stop = opens[len(opens)-1].mark.to
		}
		if piece < len(p.pieces) {
			nextPiece = p.pieces[piece].start
		}
		if mark < len(p.marks) {
			nextMark = p.marks[mark].start
		}
		next := min(stop, nextPiece, nextMark)
		p.addWords(cursor, next, links > 0)
		switch {
		case next == nextMark && nextMark < stop:
			it := p.marks[mark]
			mark++
			opens = append(opens, level{it, len(p.out)})
			p.out = append(p.out, Node{Kind: it.kind, Link: it.link})
			if it.kind == LinkSpan {
				links++
			}
			cursor = it.from
		case next == nextPiece && nextPiece < stop:
			p.addPiece(&p.pieces[piece])
			cursor = p.pieces[piece].end
			piece++
		case len(opens) > 0:
			it := opens[len(opens)-1]
			opens = opens[:len(opens)-1]
			p.out[it.node].Stop = len(p.out)
			if it.mark.kind == LinkSpan {
				links--
			}
			cursor = it.mark.end
		default:
			return
		}
	}
}

func (p *inline) leaf(node Node) {
	node.Stop = len(p.out) + 1
	p.out = append(p.out, node)
}

func (p *inline) addPiece(it *piece) {
	node := Node{Kind: it.kind, Name: it.name, Link: it.link}
	switch it.kind {
	case LinkSpan:
		node.Stop = len(p.out) + 1
		if it.from < it.to {
			node.Stop++
		}
		p.out = append(p.out, node)
		if it.from < it.to {
			p.leaf(Node{Kind: Text, Text: p.s[it.from:it.to]})
		}
		return
	case CodeSpan:
		node.Text = strings.ReplaceAll(p.s[it.from:it.to], "\n", " ")
	case Text, MathSpan, DisplaySpan, HTMLSpan:
		node.Text = p.s[it.from:it.to]
	}
	p.leaf(node)
}

// addWords 放两样东西中间的文字，里面可能有裸写的邮箱。
func (p *inline) addWords(from, to int, isLinked bool) {
	if from >= to {
		return
	}
	sign := -1
	if p.hasMail && !isLinked {
		sign = find(p.s, '@', from, to)
	}
	for sign >= 0 {
		next := sign + 1
		if start, end, ok := bareMail(p.s, sign, from, to); ok && !p.hasEntity(start, end) {
			p.addPlain(from, start)
			url := p.s[start:end]
			if !has(url, "mailto:", 0) {
				url = "mailto:" + url
			}
			p.out = append(p.out, Node{Kind: LinkSpan, Link: &Link{Kind: Auto, Target: TargetOf(url)}, Stop: len(p.out) + 2})
			p.leaf(Node{Kind: Text, Text: p.s[start:end]})
			from, next = end, end
		}
		sign = find(p.s, '@', next, to)
	}
	p.addPlain(from, to)
}

func (p *inline) hasEntity(start, end int) bool {
	return slices.ContainsFunc(p.entities, func(it entity) bool { return it.start < end && it.end > start })
}

// addPlain 放没有别的写法的文字，里面的实体换成真正的字。
func (p *inline) addPlain(from, to int) {
	if from >= to {
		return
	}
	first, _ := slices.BinarySearchFunc(p.entities, from, func(it entity, from int) int { return it.start - from })
	if first >= len(p.entities) || p.entities[first].start >= to {
		p.leaf(Node{Kind: Text, Text: p.s[from:to]})
		return
	}
	var out strings.Builder
	for _, it := range p.entities[first:] {
		if it.start >= to {
			break
		}
		out.WriteString(p.s[from:it.start])
		out.WriteString(it.text)
		from = it.end
	}
	out.WriteString(p.s[from:to])
	p.leaf(Node{Kind: Text, Text: out.String()})
}

// runeBefore 是到 i 为止的一个字，i 要大于 0。
func runeBefore(s string, i int) rune {
	r, _ := utf8.DecodeLastRuneInString(s[:i])
	return r
}
