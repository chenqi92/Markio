package text

// Kind 是语法树里的一个节点是什么。
type Kind byte

const (
	None Kind = iota

	Paragraph
	HeadingBlock
	Quote
	Callout
	CalloutTitle
	List
	Item
	Task
	Table
	HeadRow
	Row
	Cell
	Code
	Indented
	Diagram
	Math
	HTML
	Rule
	Credential
	Footnote
	Comment
	BlockID

	Text
	SoftBreak
	HardBreak
	CodeSpan
	MathSpan
	DisplaySpan
	HTMLSpan
	CommentSpan
	BlockIDSpan
	Strong
	Emphasis
	Strike
	Highlight
	LinkSpan
	FootnoteMark
)

// holdsBlocks 是里面可以再放段落、列表这些的。
func (k Kind) holdsBlocks() bool {
	return k == Quote || k == Callout || k == Item || k == Task || k == Footnote
}

// isLeaf 是里面直接放文字的块。
func (k Kind) isLeaf() bool {
	switch k {
	case Paragraph, HeadingBlock, CalloutTitle, Table, Code, Indented, Diagram, Math, HTML, Credential, Comment, BlockID:
		return true
	}
	return false
}

// Align 是表格的一列怎么对齐。
type Align byte

const (
	AlignNone Align = iota
	AlignLeft
	AlignCenter
	AlignRight
)

// Node 是语法树的一个节点。整棵树按出现的先后排成一列，嵌套再深也不用递归。
type Node struct {
	Kind Kind
	// Start、End 是块在原文里的位置，行内的节点没有。
	Start, End int
	// Stop 是后代到哪个下标为止，不含。
	Stop int

	// Text 是文字、代码、公式、图表、HTML 的内容。
	Text string
	// Name 是提示块的类型、脚注的名字、代码块的语言、图表的画法。
	Name string
	// Info 是代码围栏后面写的全部。
	Info string
	// Level 是标题几级；列表从几编号，-1 是不编号。
	Level int
	Align Align
	// Done 是任务勾上了。
	Done bool
	// Tight 是列表的各项之间没有空行。
	Tight bool
	// Folds 是提示块能折叠，Open 是默认展开。
	Folds, Open bool
	Link        *Link
}

// LinkKind 是链接的写法。
type LinkKind string

const (
	Wiki     LinkKind = "wiki"
	Embed    LinkKind = "embed"
	Markdown LinkKind = "markdown"
	Image    LinkKind = "image"
	Auto     LinkKind = "auto"
)

// Link 是一条链接。普通链接的显示文字在子节点里，Label 是双链里写明的显示文字。
type Link struct {
	Kind   LinkKind
	Target Target
	Label  string
	Title  string
}

// Shown 是双链显示成什么字，name 是目标的名字。
func (l *Link) Shown(name string) string {
	switch {
	case l.Label != "":
		return l.Label
	case !l.Target.HasAnchor:
		return name
	case name == "":
		return l.Target.Anchor
	}
	return name + " > " + l.Target.Anchor
}

// Document 是解析好的一篇。
type Document struct {
	Source string
	Nodes  []Node
	Front  *Front
}

// Parse 解析一篇文档。账号块只留下位置，内容不会出现在结果的任何地方。
func Parse(source string) *Document {
	source = Clean(source)
	doc := &Document{Source: source, Front: readFront(source)}
	parser := blockParser{sketch: &sketch{}, line: cursor{text: source}, text: source, unclosedNode: noNode}
	if doc.Front != nil {
		parser.line.next = doc.Front.body
	}
	parser.parse()
	doc.Nodes = build(source, parser.sketch, hidden(source, parser.openers, parser.sketch))
	return doc
}
