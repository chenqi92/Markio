package text

import "strings"

// startBlock 从 line.head 起认一次。认出来了可能还能接着认：`> - # 标题`。
func (p *blockParser) startBlock(isLazy bool) bool {
	line := &p.line
	if line.blank {
		return false
	}
	if line.indent() >= 4 {
		// 段落的下一行缩进再多也还是那一段。
		if isLazy {
			return false
		}
		line.skipColumns(4)
		p.push(Code, line.offset, 0, 0, 0)
		return true
	}
	inParagraph := p.container() == Paragraph
	isStarted := false
	switch sign := line.sign(); sign {
	case '>':
		isStarted = p.startQuote()
	case '#':
		isStarted = p.startHeading()
	case '`', '~':
		isStarted = p.startFence()
	case '$':
		isStarted = p.startMath()
	case '<':
		if kind := htmlBlockStart(p.text, line.head, line.end, inParagraph); kind > 0 {
			p.push(HTML, line.head, 0, kind, 0)
			isStarted = true
		}
	case '%':
		isStarted = p.startComment()
	case '^':
		isStarted = !inParagraph && p.startBlockID()
	case '[':
		isStarted = p.startFootnote()
	case '=':
		isStarted = inParagraph && p.underline()
	case '-':
		isStarted = inParagraph && p.underline() || p.startRule() || p.startItem()
	case '*':
		isStarted = p.startRule() || p.startItem()
	case '_':
		isStarted = p.startRule()
	default:
		isStarted = (sign == '+' || isDigit(sign)) && p.startItem()
	}
	return isStarted || p.startTable()
}

func (p *blockParser) startQuote() bool {
	line := &p.line
	start := line.head
	header, ok := calloutHeader(p.text, start, line.end)
	if !ok {
		line.skipQuoteMark()
		p.push(Quote, start, 0, 0, 0)
		return true
	}
	node := p.push(Callout, start, 0, 0, 0)
	node.Name, node.Folds, node.Open = header.kind, header.folds, header.open
	if from, to := trim(p.text, header.title, line.end); to > from {
		p.addLeaf(CalloutTitle, from, from, to)
		// 只有标题的，下一行不写 `>` 也还能接着写。
		p.last().childEnd = -1
	}
	line.skipTo(line.end)
	return true
}

func (p *blockParser) startHeading() bool {
	line := &p.line
	start, level := line.head, run(p.text, '#', line.head)
	if level > 6 || start+level < line.end && !isBlank(p.text[start+level]) {
		return false
	}
	from, to := trim(p.text, start+level, line.end)
	// 结尾的一串 `#` 是装饰，前面要隔着空格。
	sign := to
	for sign > from && p.text[sign-1] == '#' {
		sign--
	}
	if sign < to && (sign == from || isBlank(p.text[sign-1])) {
		from, to = trim(p.text, from, sign)
	}
	p.addLeaf(HeadingBlock, start, from, to).Level = level
	return true
}

// underline 是段落下面的一行 `===` 或 `---`，上面那一段变成标题。
func (p *blockParser) underline() bool {
	line := &p.line
	mark := line.sign()
	if !line.blankFrom(line.head + run(p.text, mark, line.head)) {
		return false
	}
	index := p.opens[p.depth-1].node
	// 上面全是链接的定义，那这一行只是文字。
	if _, hasText := p.settleDefinitions(index); !hasText {
		return true
	}
	node := &p.nodes[index]
	node.Kind, node.Level, node.End = HeadingBlock, 2, line.end
	if mark == '=' {
		node.Level = 1
	}
	p.opens = p.opens[:len(p.opens)-1]
	p.depth--
	p.seal(index)
	line.skipTo(line.end)
	return true
}

func (p *blockParser) startRule() bool {
	line := &p.line
	if p.noRuleBefore > line.head {
		return false
	}
	mark, i, count := line.sign(), line.head, 0
	for ; i < line.end && (p.text[i] == mark || isBlank(p.text[i])); i++ {
		if p.text[i] == mark {
			count++
		}
	}
	if i < line.end || count < 3 {
		p.noRuleBefore = i
		return false
	}
	p.addLeaf(Rule, line.head, 0, 0)
	return true
}

func (p *blockParser) startFence() bool {
	line := &p.line
	start, width, mark := line.head, line.indent(), line.sign()
	length := run(p.text, mark, start)
	if length < 3 || mark == '`' && find(p.text, mark, start+length, line.end) >= 0 {
		return false
	}
	p.push(Code, start, width, mark, length)
	p.fences = append(p.fences, fence{node: len(p.nodes) - 1, mark: mark, length: length, info: trimSpaces(p.text[start+length : line.end])})
	line.skipTo(line.end)
	return true
}

func (p *blockParser) startMath() bool {
	if !p.line.isMathFence() || !p.mathCloses() {
		return false
	}
	p.push(Math, p.line.head, p.line.indent(), 0, 0)
	p.line.skipTo(p.line.end)
	return true
}

// mathCloses 先看看有没有结尾：没有结尾的 `$$` 会把后面整篇都吞进公式。
func (p *blockParser) mathCloses() bool {
	// 段落、表格、列表会为它让开，要在它们外面找。
	outer := p.depth
	for outer > 0 && !p.opens[outer-1].kind.holdsBlocks() {
		outer--
	}
	owner := outside
	if outer > 0 {
		owner = p.opens[outer-1].node
	}
	if p.unclosedNode == owner && p.line.start < p.unclosedEnd {
		return false
	}
	here := p.line
	isClosed := p.findMathEnd(outer, owner)
	p.line = here
	return isClosed
}

func (p *blockParser) findMathEnd(outer, owner int) bool {
	line := &p.line
	for line.next < len(p.text) {
		if outer == 0 {
			// 外面没有别的，直接找下一个记号，不用一行行地认。
			start := find(p.text, '$', line.next, len(p.text))
			if start < 0 {
				break
			}
			for start > line.next && p.text[start-1] != '\n' && p.text[start-1] != '\r' {
				start--
			}
			line.next = start
		}
		line.read()
		if matched, ok := p.match(outer, true); !ok || matched != outer {
			p.unclosedNode, p.unclosedEnd = owner, line.start
			return false
		}
		if line.isMathFence() {
			return true
		}
	}
	p.unclosedNode, p.unclosedEnd = owner, len(p.text)+1
	return false
}

func isBlockIDByte(c byte) bool {
	return c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-'
}

func findPercentClose(s string, from, end int) int {
	for i := from; i+1 < end; i++ {
		if s[i] == '\\' {
			i++
			continue
		}
		if s[i] == '%' && s[i+1] == '%' {
			return i
		}
	}
	return -1
}

func (p *blockParser) startComment() bool {
	line := &p.line
	if at(p.text, line.head+1) != '%' {
		return false
	}
	close := findPercentClose(p.text, line.head+2, line.end)
	if close >= 0 {
		if skipBlanks(p.text, close+2, line.end) != line.end {
			return false
		}
		p.addLeaf(Comment, line.head, 0, 0)
		return true
	}
	p.push(Comment, line.head, 0, 0, 0)
	line.skipTo(line.end)
	return true
}

func (p *blockParser) startBlockID() bool {
	line := &p.line
	from := line.head + 1
	to := from
	for to < line.end && isBlockIDByte(p.text[to]) {
		to++
	}
	if to == from || skipBlanks(p.text, to, line.end) != line.end {
		return false
	}
	p.addLeaf(BlockID, line.head, 0, 0).Name = p.text[from:to]
	return true
}

func (p *blockParser) startFootnote() bool {
	line := &p.line
	start := line.head
	if at(p.text, start+1) != '^' || p.depth >= deepest {
		return false
	}
	i := start + 2
	for i < line.end && p.text[i] != ']' && !isBlank(p.text[i]) {
		i++
	}
	if i == start+2 || i >= line.end || p.text[i] != ']' || at(p.text, i+1) != ':' {
		return false
	}
	line.skipTo(i + 2)
	line.skipTo(line.head)
	name := p.text[start+2 : i]
	p.push(Footnote, start, 0, 0, 0).Name = name
	if p.notes == nil {
		p.notes = map[string]bool{}
	}
	p.notes[key(name)] = true
	return true
}

func (p *blockParser) startItem() bool {
	length, mark, ok := p.itemMark()
	if p.depth >= deepest || !ok {
		return false
	}
	line := &p.line
	start, margin := line.head, line.indent()
	line.skipTo(start + length)
	// 记号后面空一到四格都算记号的，再多就是缩进的代码，只算一格。
	after := *line
	for line.column-after.column <= 5 && line.offset < line.end && isBlank(p.text[line.offset]) {
		line.skipBlank()
	}
	gap := line.column - after.column
	if gap < 1 || gap > 4 || line.offset >= line.end {
		*line = after
		if gap > 0 {
			line.skipBlank()
		}
		gap = 1
	}
	if p.container() != List || p.opens[p.depth-1].mark != mark {
		list := p.push(List, start, 0, mark, 0)
		list.Level = -1
		if isDigit(p.text[start]) {
			list.Level = number(p.text[start:start+length-1], 10)
		}
	}
	p.push(Item, start, margin+length+gap, 0, 0)
	return true
}

// itemMark 返回列表记号有多长，是哪一种。
func (p *blockParser) itemMark() (int, byte, bool) {
	line := &p.line
	start, i := line.head, line.head
	for i < line.end && i-start < 9 && isDigit(p.text[i]) {
		i++
	}
	digits := i - start
	var mark byte
	if i < line.end {
		mark = p.text[i]
	}
	if digits > 0 && mark != '.' && mark != ')' {
		return 0, 0, false
	}
	i++
	if i < line.end && !isBlank(p.text[i]) {
		return 0, 0, false
	}
	// 空着的一项、不从 1 开始的，不能打断一段。
	if p.container() == Paragraph && (line.blankFrom(min(i, line.end)) || digits > 0 && number(p.text[start:start+digits], 10) != 1) {
		return 0, 0, false
	}
	return i - start, mark, true
}

func (p *blockParser) startTable() bool {
	line := &p.line
	if p.container() == Table {
		p.addRow(line.head, line.end, false)
		line.skipTo(line.end)
		return true
	}
	if p.container() != Paragraph || p.opens[p.depth-1].tried {
		return false
	}
	aligns := tableAligns(p.text[line.head:line.end])
	if aligns == nil {
		return false
	}
	index := p.opens[p.depth-1].node
	first, head := p.nodes[index].from, p.segments[len(p.segments)-1]
	if len(tableCells(p.text, head.from, head.to)) != len(aligns) {
		p.opens[p.depth-1].tried = true
		return false
	}
	// 表头是段落的最后一行，再上面的还是一段。
	p.segments = p.segments[:len(p.segments)-1]
	if len(p.segments) > first {
		p.nodes[index].End = p.segments[len(p.segments)-1].to
		p.seal(index)
	} else {
		p.nodes = p.nodes[:len(p.nodes)-1]
	}
	p.opens = p.opens[:len(p.opens)-1]
	p.append(Table, head.from, line.end)
	p.opens = append(p.opens, openBlock{node: len(p.nodes) - 1, kind: Table, line: line.start, childEnd: -1})
	p.aligns = aligns
	p.addRow(head.from, head.to, true)
	line.skipTo(line.end)
	return true
}

func (p *blockParser) addRow(from, to int, isHead bool) {
	row, kind := len(p.nodes), Row
	if isHead {
		kind = HeadRow
	}
	p.append(kind, from, to)
	cells := tableCells(p.text, from, to)
	for i := 0; i < max(len(cells), len(p.aligns)) && len(p.nodes) < 200_000; i++ {
		// 少写的几格补成空的，多出来的不要。
		if i >= len(p.aligns) {
			break
		}
		cell := [2]int{to, to}
		if i < len(cells) {
			cell = cells[i]
		}
		p.append(Cell, cell[0], cell[1]).Align = p.aligns[i]
		if i < len(cells) {
			p.addCellText(cell)
		}
		p.seal(len(p.nodes) - 1)
	}
	p.seal(row)
	p.nodes[p.last().node].End = p.line.end
}

// addCellText：格子里的 `\|` 是一条普通的竖线，写在代码里也一样。
func (p *blockParser) addCellText(cell [2]int) {
	from := skipBlanks(p.text, cell[0], cell[1])
	for i := from; i < cell[1]; i++ {
		if p.text[i] != '\\' {
			continue
		}
		if i+1 < cell[1] && p.text[i+1] == '|' {
			p.segments = append(p.segments, segment{from: from, to: i})
			from = i + 1
		}
		i++
	}
	p.segments = append(p.segments, segment{from: from, to: cell[1]})
}

func tableCells(text string, from, end int) [][2]int {
	_, end = trim(text, from, end)
	var cells [][2]int
	i := from
	if from < end && text[from] == '|' {
		i++
	}
	for ; i < end; i++ {
		start := i
		for i < end && text[i] != '|' {
			if text[i] == '\\' {
				i++
			}
			i++
		}
		i = min(i, end)
		cells = append(cells, [2]int{start, i})
	}
	return cells
}

func tableAligns(line string) []Align {
	if strings.Trim(line, "-|: \t") != "" || strings.ContainsFunc(line, func(r rune) bool { return !strings.ContainsRune("-|: \t", r) }) {
		return nil
	}
	var aligns []Align
	for _, cell := range tableCells(line, 0, len(line)) {
		it := trimSpaces(line[cell[0]:cell[1]])
		if it == "" {
			return nil
		}
		left, right := it[0] == ':', it[len(it)-1] == ':'
		dashes := strings.TrimSuffix(strings.TrimPrefix(it, ":"), ":")
		if dashes == "" || strings.Trim(dashes, "-") != "" {
			return nil
		}
		align := AlignNone
		switch {
		case left && right:
			align = AlignCenter
		case left:
			align = AlignLeft
		case right:
			align = AlignRight
		}
		aligns = append(aligns, align)
	}
	return aligns
}

type calloutHead struct {
	kind        string
	title       int
	folds, open bool
}

func calloutHeader(text string, quote, end int) (calloutHead, bool) {
	open := quote + 1
	if at(text, open) == ' ' {
		open++
	}
	if open+2 >= end || text[open] != '[' || text[open+1] != '!' {
		return calloutHead{}, false
	}
	shut := find(text, ']', open+2, end)
	if shut <= open+2 {
		return calloutHead{}, false
	}
	head := calloutHead{title: shut + 1}
	if head.title < end && (text[head.title] == '+' || text[head.title] == '-') {
		head.folds, head.open = true, text[head.title] == '+'
		head.title++
	}
	if head.title < end && !isBlank(text[head.title]) && runeAt(text, head.title) != '\u3000' {
		return calloutHead{}, false
	}
	name, _, _ := strings.Cut(text[open+2:shut], "|")
	head.kind = calloutKind(name)
	return head, true
}

// calloutKind 把同义的类型合成一种。
func calloutKind(name string) string {
	name = strings.Join(strings.Fields(Fold(name)), "-")
	switch name {
	case "hint":
		return "tip"
	case "check", "done":
		return "success"
	case "help", "faq":
		return "question"
	case "attention":
		return "warning"
	case "fail", "missing":
		return "failure"
	case "error":
		return "danger"
	case "cite":
		return "quote"
	case "summary", "tldr":
		return "abstract"
	}
	return name
}
