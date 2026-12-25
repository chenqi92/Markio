package text

import "strings"

const (
	// deepest 是列表和脚注最多套这么多层，再深的当普通文字。
	deepest = 100
	noNode  = -2
	outside = -1
)

// segment 是一块内容里的一行。
type segment struct {
	from, to, pad int
	// endsLine 是后面接着换行。表格里一格的几段不是。
	endsLine bool
}

// block 是还没认里面文字的一块。from 到 to 是它的几行在 sketch.segments 里的下标。
type block struct {
	Node
	from, to int
}

type fence struct {
	node, length int
	mark         byte
	info         string
	closed       bool
}

type definition struct {
	target Target
	title  string
}

// sketch 是认出来的块结构。
type sketch struct {
	nodes    []block
	segments []segment
	fences   []fence
	links    map[string]definition
	notes    map[string]bool
}

func (s *sketch) define(name string, it definition) {
	if s.links == nil {
		s.links = map[string]definition{}
	}
	if _, known := s.links[name]; !known {
		s.links[name] = it
	}
}

// openBlock 是还没结束的一块。
type openBlock struct {
	node int
	kind Kind
	// line 是从哪一行开始的。
	line int
	// width：列表项是后面的行要缩进多少，围栏是它自己缩进了多少。
	width int
	// mark 是列表符号、围栏字符；HTML 块是第几类。
	mark byte
	// length 是围栏长度，0 是缩进出来的代码。
	length int
	// childEnd 是里面最后一块到哪里，-1 是里面还没有东西。
	childEnd int
	// tried 是试过不是表格，后面的行不用再试。
	tried bool
}

// blockParser 按行认出块的结构。
type blockParser struct {
	*sketch
	text string
	line cursor
	// opens 是还没结束的块，从外到里；新的块放在前 depth 层里面。
	opens  []openBlock
	depth  int
	aligns []Align
	// last 是上一行的开头和结尾。
	lastStart, lastEnd int
	// `- - - x` 每一层都想当分隔线，扫过一次不成就不再扫。
	noRuleBefore int
	// 在 unclosedNode 这一层里面，到 unclosedEnd 为止都没有能配上的 `$$`。
	unclosedNode, unclosedEnd int
	openers                   []stray
}

func (p *blockParser) last() *openBlock { return &p.opens[len(p.opens)-1] }

func (p *blockParser) parse() {
	p.lastStart = -1
	for p.line.next < len(p.text) {
		p.line.read()
		p.readLine()
		if it, ok := credentialOpener(p.text, p.line.start, p.line.end); ok {
			p.openers = append(p.openers, it)
		}
		p.lastStart, p.lastEnd = p.line.start, p.line.end
	}
	p.closeTo(0)
}

func (p *blockParser) readLine() {
	matched, ok := p.match(len(p.opens), false)
	if !ok {
		return
	}
	p.depth, p.noRuleBefore = matched, 0
	isAll := matched == len(p.opens)
	wasParagraph, wasCallout := false, false
	if len(p.opens) > 0 {
		last := p.last()
		wasParagraph = last.kind == Paragraph
		// `> [!note]` 下一行直接写字，也算提示块里的。
		wasCallout = last.kind == Callout && last.childEnd < 0 && last.line == p.lastStart
	}
	mayBeLazy := !isAll && !p.line.blank && (wasParagraph || wasCallout)
	isNew := false
	for {
		if kind := p.container(); kind == Code || kind == Math || kind == HTML || kind == Comment {
			break
		}
		if !p.startBlock(!isNew && (wasParagraph || mayBeLazy)) {
			break
		}
		isNew = true
		if p.container() == Paragraph {
			break
		}
	}
	if mayBeLazy && !isNew {
		// 省掉了 `>` 或缩进的下一行，还算上面那一段。
		p.depth = len(p.opens)
		if wasCallout {
			p.push(Paragraph, p.line.head, 0, 0, 0)
		}
	} else {
		p.closeTo(p.depth)
	}
	p.fill()
}

func (p *blockParser) container() Kind {
	if p.depth == 0 {
		return None
	}
	return p.opens[p.depth-1].kind
}

// match 看这一行还在前 limit 层的哪几层里面。false 是整行都用完了。
func (p *blockParser) match(limit int, looksAhead bool) (int, bool) {
	line := &p.line
	for i := 0; i < limit; i++ {
		open := &p.opens[i]
		switch open.kind {
		case Quote, Callout:
			if !line.skipQuoteMark() {
				return i, true
			}
		case Item:
			if line.indent() >= open.width {
				line.skipColumns(open.width)
			} else if line.blank && (open.childEnd >= 0 || len(p.opens) > i+1 || looksAhead) {
				line.skipTo(line.head)
			} else {
				return i, true
			}
		case Footnote:
			if line.indent() >= 4 {
				line.skipColumns(4)
			} else if !line.blank {
				return i, true
			}
		case Code, Math:
			if open.kind == Code && open.length == 0 {
				if line.indent() >= 4 {
					line.skipColumns(4)
				} else if line.blank {
					line.skipTo(line.head)
				} else {
					return i, true
				}
				break
			}
			if p.closes(open) {
				p.closeFence()
				return 0, false
			}
			for left := open.width; left > 0; left-- {
				line.skipBlank()
			}
		case Paragraph:
			if line.blank {
				return i, true
			}
		case Table:
			if line.blank || line.sign() == '|' && line.blankFrom(line.head+1) {
				return i, true
			}
		case HTML:
			if line.blank && open.mark >= 6 {
				return i, true
			}
		}
	}
	return limit, true
}

func (p *blockParser) closes(open *openBlock) bool {
	line := &p.line
	if open.kind == Math {
		return line.isMathFence()
	}
	if line.indent() >= 4 || line.sign() != open.mark {
		return false
	}
	length := run(p.text, open.mark, line.head)
	return length >= open.length && line.blankFrom(line.head+length)
}

func (p *blockParser) closeFence() {
	open := p.last()
	if open.kind == Code {
		p.fences[len(p.fences)-1].closed = true
	}
	p.nodes[open.node].End = p.line.end
	p.closeTo(len(p.opens) - 1)
}

// fill 把这一行剩下的字放进最里面那一块。
func (p *blockParser) fill() {
	kind := None
	if len(p.opens) > 0 {
		kind = p.last().kind
	}
	line := &p.line
	switch kind {
	case Code, Math:
		// 围栏那一行自己不是内容。
		if p.last().line == line.start && (kind == Math || p.last().length > 0) {
			return
		}
		p.addLiteral()
	case HTML:
		p.addLiteral()
		if htmlCloses(p.last().mark, p.text[line.head:line.end]) {
			p.closeTo(len(p.opens) - 1)
		}
	case Comment:
		p.nodes[p.last().node].End = line.end
		if p.last().line != line.start && findPercentClose(p.text, line.head, line.end) >= 0 {
			p.closeTo(len(p.opens) - 1)
		}
	case Paragraph:
		if !line.blank {
			p.addText()
		}
	default:
		if !line.blank {
			p.push(Paragraph, line.head, 0, 0, 0)
			p.addText()
		}
	}
}

func (p *blockParser) addText() { p.add(segment{from: p.line.head, to: p.line.end, endsLine: true}) }

// addLiteral 放代码这些，缩进也是内容。
func (p *blockParser) addLiteral() {
	from := p.line.offset
	if p.line.pad > 0 {
		from++
	}
	p.add(segment{from: from, to: p.line.end, pad: p.line.pad, endsLine: true})
}

func (p *blockParser) add(it segment) {
	node := &p.nodes[p.last().node]
	// 前面几行都是链接的定义，正文从这里才开始。
	if node.Kind == Paragraph && node.from == len(p.segments) {
		node.Start = it.from
	}
	p.segments = append(p.segments, it)
	node.to = len(p.segments)
	if !p.line.blank {
		node.End = p.line.end
	}
}

// push 在第 depth 层里面开始一块。前面放不下它的都先结束。
func (p *blockParser) push(kind Kind, start, width int, mark byte, length int) *block {
	p.prepare(kind)
	node := p.append(kind, start, p.line.end)
	p.opens = append(p.opens, openBlock{node: len(p.nodes) - 1, kind: kind, line: p.line.start, width: width, mark: mark, length: length, childEnd: -1})
	p.depth++
	return node
}

// addLeaf 放只有一行、马上就结束的块。
func (p *blockParser) addLeaf(kind Kind, start, from, to int) *block {
	p.prepare(kind)
	p.append(kind, start, p.line.end)
	if to > from {
		p.segments = append(p.segments, segment{from: from, to: to, endsLine: true})
	}
	index := len(p.nodes) - 1
	p.seal(index)
	p.line.skipTo(p.line.end)
	return &p.nodes[index]
}

func (p *blockParser) prepare(kind Kind) {
	p.closeTo(p.depth)
	for len(p.opens) > 0 {
		outer := p.last().kind
		if outer == List && kind == Item || outer != List && outer.holdsBlocks() {
			break
		}
		p.closeTo(len(p.opens) - 1)
	}
	p.depth = len(p.opens)
}

func (p *blockParser) append(kind Kind, start, end int) *block {
	p.nodes = append(p.nodes, block{Node: Node{Kind: kind, Start: start, End: end}, from: len(p.segments), to: len(p.segments)})
	return &p.nodes[len(p.nodes)-1]
}

// seal 是这一块后面不会再有内容了。
func (p *blockParser) seal(index int) {
	node := &p.nodes[index]
	node.Stop, node.to = len(p.nodes), len(p.segments)
	if len(p.opens) > 0 {
		p.last().childEnd = node.End
	}
}

// closeTo 只留外面 count 层，里面的都结束。
func (p *blockParser) closeTo(count int) {
	for len(p.opens) > count {
		open := *p.last()
		p.opens = p.opens[:len(p.opens)-1]
		node := &p.nodes[open.node]
		switch open.kind {
		case List, Item, Footnote:
			if open.childEnd >= 0 {
				node.End = open.childEnd
			}
		case Quote, Callout:
			node.End = max(p.lastEnd, node.Start)
		case Paragraph:
			if stop, hasText := p.settleDefinitions(open.node); !hasText {
				p.nodes = p.nodes[:len(p.nodes)-1]
				if len(p.opens) > 0 {
					p.last().childEnd = stop
				}
				continue
			}
		}
		node.Stop = len(p.nodes)
		if len(p.opens) > 0 {
			p.last().childEnd = node.End
		}
	}
}

// join 把几行接成一段，行和行之间是换行。
func join(text string, segments []segment) string {
	if len(segments) == 0 {
		return ""
	}
	isPlain := segments[0].pad == 0
	for i := 1; i < len(segments) && isPlain; i++ {
		before := segments[i-1]
		isPlain = segments[i].pad == 0 && before.endsLine && before.to+1 == segments[i].from && text[before.to] == '\n'
	}
	if isPlain {
		return text[segments[0].from:segments[len(segments)-1].to]
	}
	var out strings.Builder
	for i, it := range segments {
		if i > 0 && segments[i-1].endsLine {
			out.WriteByte('\n')
		}
		for range it.pad {
			out.WriteByte(' ')
		}
		out.WriteString(text[it.from:it.to])
	}
	return out.String()
}

// settleDefinitions 把段落开头的链接定义拿出来，剩下的才是正文。返回还有没有正文，end 是定义到哪里为止。
func (p *blockParser) settleDefinitions(index int) (end int, hasText bool) {
	node := &p.nodes[index]
	first := node.from
	if first >= len(p.segments) || p.text[p.segments[first].from] != '[' {
		return 0, true
	}
	// `[[双链]]`、`[ ] 任务` 打头的段落多得多，先看一眼就能放过。
	head := p.segments[first]
	look := head.from + 1
	for look < head.to && p.text[look] != ']' && p.text[look] != '[' {
		if p.text[look] == '\\' {
			look++
		}
		look++
	}
	if look < head.to && (p.text[look] == '[' || at(p.text, look+1) != ':') {
		return 0, true
	}
	content := join(p.text, p.segments[first:]) + "\n"
	lines := 0
	for from := 0; from < len(content) && content[from] == '['; {
		name, it, next, ok := scanDefinition(content, from)
		if !ok {
			break
		}
		lines += strings.Count(content[from:next], "\n")
		end = p.segments[first+lines-1].to
		p.define(name, it)
		from = next
	}
	if lines == 0 {
		return 0, true
	}
	node.from += lines
	if first+lines >= len(p.segments) {
		return end, false
	}
	node.Start = p.segments[first+lines].from
	return end, true
}
