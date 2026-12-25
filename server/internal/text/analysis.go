package text

import "strings"

// Analysis 是一篇文档里除了排版以外，别处要用到的：题目、标题、链接，和一块块的文字。
type Analysis struct {
	// Title 是属性里的 title，没有就取第一个一级标题，再没有是空的。
	Title    string
	Headings []Heading
	Links    []FoundLink
	// Blocks 按出现顺序排好。搜索和引用出处都以块为单位。
	Blocks []Block
}

// FoundLink 是文档里写的一条链接，直接写的 HTML 也算。
type FoundLink struct {
	Kind   LinkKind
	Target Target
	Label  string
}

// BlockKind 是一块内容算哪一类。
type BlockKind string

// Block 是一块内容的纯文字。
type Block struct {
	Kind BlockKind
	Text string
	// Section 是所在小节：Headings 里的下标。第一个标题之前是 -1。
	Section int
	Node    int
	ID      string
}

func (d *Document) blockIDIn(i int) string {
	for k := i + 1; k < d.Nodes[i].Stop; k++ {
		if d.Nodes[k].Kind == BlockIDSpan && d.Nodes[k].Name != "" {
			return d.Nodes[k].Name
		}
	}
	return ""
}

// Analyze 从一篇文档里取出标题、链接和内容块。
func (d *Document) Analyze() *Analysis {
	out := &Analysis{}
	if d.Front != nil {
		out.Title = d.Front.Title()
	}
	plain, anchor, anchors := &Plain{Nodes: d.Nodes}, &Plain{Nodes: d.Nodes, Anchor: true}, &Anchors{}
	// 离得最近的容器决定段落算哪一类。进容器之前的状态，出来时还原。
	type frame struct {
		stop, section int
		container     BlockKind
	}
	var frames []frame
	section, container := -1, BlockKind("")
	block := func(kind BlockKind, words string, node int, id string) {
		out.Blocks = append(out.Blocks, Block{kind, words, section, node, id})
	}
	html := func(s string) {
		htmlLinks(s, func(kind LinkKind, target Target, label string) {
			out.Links = append(out.Links, FoundLink{kind, target, label})
		})
	}
	imageStop := 0
	for i := range d.Nodes {
		for len(frames) > 0 && frames[len(frames)-1].stop <= i {
			last := frames[len(frames)-1]
			section, container, frames = last.section, last.container, frames[:len(frames)-1]
		}
		node := &d.Nodes[i]
		enter := func(kind BlockKind) {
			frames = append(frames, frame{node.Stop, section, container})
			container = kind
		}
		switch node.Kind {
		case Quote:
			enter("quote")
		case Callout:
			enter("callout")
		case Footnote:
			enter("footnote")
		case Item, Task:
			enter("list_item")
		case HeadingBlock:
			words := plain.Of(i)
			// 引用、列表里的标题不是这篇的结构，不拿来当题目。
			if name := strings.TrimSpace(words); node.Level == 1 && len(frames) == 0 && out.Title == "" && name != "" {
				out.Title = name
			}
			section = len(out.Headings)
			out.Headings = append(out.Headings, Heading{node.Level, words, anchors.Assign(anchor.Of(i)), i})
			block("heading", words, i, d.blockIDIn(i))
		case LinkSpan:
			label := node.Link.Label
			switch node.Link.Kind {
			case Markdown:
				label = plain.Of(i)
			case Image:
				// 图片说明里再套的图不会显示。
				if i >= imageStop {
					label = plain.Of(i)
				}
				imageStop = max(imageStop, node.Stop)
			}
			out.Links = append(out.Links, FoundLink{node.Link.Kind, node.Link.Target, strings.TrimSpace(label)})
		case HTMLSpan:
			html(node.Text)
		case HTML:
			block("html", visibleText(node.Text), i, "")
			html(node.Text)
		case Table:
			block("table", plain.Of(i), i, "")
		case Code, Indented:
			block("code", plain.Of(i), i, "")
		case Math:
			block("math", plain.Of(i), i, "")
		case Diagram:
			block("diagram", plain.Of(i), i, "")
		case Credential:
			block("credential", "", i, "")
		case BlockID:
			if len(out.Blocks) > 0 && out.Blocks[len(out.Blocks)-1].ID == "" {
				out.Blocks[len(out.Blocks)-1].ID = node.Name
			}
		case Paragraph, CalloutTitle:
			switch {
			case d.isFormula(i):
				block("math", strings.TrimSpace(plain.Of(i)), i, "")
			case container != "":
				block(container, plain.Of(i), i, d.blockIDIn(i))
			default:
				block("paragraph", plain.Of(i), i, d.blockIDIn(i))
			}
		}
	}
	return out
}

// isFormula 是整段只有一个 `$$…$$`。
func (d *Document) isFormula(i int) bool {
	return d.Nodes[i].Kind == Paragraph && d.Nodes[i].Stop == i+2 && d.Nodes[i+1].Kind == DisplaySpan
}

// Formula 是整段只有一个公式时的公式。
func (d *Document) Formula(i int) (string, bool) {
	if !d.isFormula(i) {
		return "", false
	}
	return trimSpaces(d.Nodes[i+1].Text), true
}
