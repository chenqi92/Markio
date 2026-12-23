package text

import "strings"

// Plain 是去掉标记以后的纯文字，给搜索、标题、说明用。
type Plain struct {
	Nodes []Node
	// Anchor 是算锚点：图片的说明不算，GitHub 只看显示出来的字。
	Anchor bool
	// Instead 换掉一个节点里的字，返回换成什么、接着看哪一个。要整段照原样时返回 false。
	Instead func(i, stop int) (words string, next int, ok bool)

	out strings.Builder
	// isBroken 是刚过去一处软换行，还没定要不要补空格。
	isBroken bool
}

// PlainOf 是节点 i 里的文字。
func (d *Document) PlainOf(i int) string { return (&Plain{Nodes: d.Nodes}).Of(i) }

// Of 是节点 i 里的文字，不含脚注编号和 HTML 标签。
func (p *Plain) Of(i int) string { return p.Between(i, p.Nodes[i].Stop) }

// Between 是几个节点里的文字。
func (p *Plain) Between(from, stop int) string {
	p.out.Reset()
	p.isBroken = false
	for i := from; i < stop; {
		if p.Instead != nil {
			if words, next, ok := p.Instead(i, stop); ok {
				p.push(words)
				i = next
				continue
			}
		}
		i = p.write(i)
	}
	return p.out.String()
}

func (p *Plain) write(i int) int {
	switch node := &p.Nodes[i]; node.Kind {
	case Text, CodeSpan, MathSpan, DisplaySpan, Math, Code, Indented, Diagram:
		p.push(node.Text)
	case SoftBreak:
		p.isBroken = true
	case HardBreak:
		p.separate(' ')
	case HTMLSpan:
		if has(node.Text, "<br", 0) {
			p.separate(' ')
		}
	case HeadRow, Row:
		p.separate('\n')
	case Cell:
		p.separate('\t')
	case LinkSpan:
		switch kind := node.Link.Kind; {
		case p.Anchor && (kind == Image || kind == Embed):
			return node.Stop
		case kind == Wiki || kind == Embed:
			p.push(node.Link.Shown(node.Link.Target.Path))
			return node.Stop
		}
	}
	return i + 1
}

func (p *Plain) push(more string) {
	if more == "" {
		return
	}
	// 原文里为了好编辑折的行，中文之间接回去不能留空格，否则一个词被拆成两半，搜不到也读不顺。
	if p.isBroken && p.out.Len() > 0 {
		so := p.out.String()
		if !JoinsWithoutSpace(runeBefore(so, len(so))) || !JoinsWithoutSpace(runeAt(more, 0)) {
			p.out.WriteByte(' ')
		}
	}
	p.isBroken = false
	p.out.WriteString(more)
}

func (p *Plain) separate(mark byte) {
	p.isBroken = false
	so := p.out.String()
	// 第一行、每行第一格前面不用隔开。
	if so != "" && (mark != '\t' || so[len(so)-1] != '\n') {
		p.out.WriteByte(mark)
	}
}
