// Package render 把一篇文档变成网页。
//
// 每个标签都由这里写出：用户直接写的 HTML 先拆开，按名单重新拼。脚本、事件属性、style、iframe、javascript: 都出不来。
//
// 样式表和脚本可以依赖这些写法：
//
//	标题          <h2 id="锚点">
//	站内链接      <a class="mk-link" href>，嵌入的文档再加 mk-embed
//	站外链接      <a href rel="noopener noreferrer">
//	找不到、没权限 <span class="mk-missing" data-target>、mk-hidden；公开时一律 mk-unavailable，不带目标
//	不许点的地址  <span class="mk-blocked">
//	公式          <span class="mk-math" data-tex>，单独一行的加 mk-math-display，成块的是 <div>
//	图表          <div class="mk-diagram" data-diagram="mermaid" data-source>
//	代码          <pre data-title data-lines><code class="language-rust">
//	提示块        <div class="mk-callout" data-callout="tip">，能折叠的是 <details>
//	任务          <li class="mk-task"><input type="checkbox" disabled>
//	脚注          <sup class="mk-footnote-ref">，内容集中在末尾的 <section class="mk-footnotes">
//	账号块        <div class="mk-credential">，里面是空的；公开时什么都没有
package render

import (
	"slices"
	"strconv"
	"strings"

	"github.com/chenqi92/Markio/server/internal/text"
)

// Status 是站内的一个目标能不能去。
type Status int

const (
	Found Status = iota
	Missing
	Hidden
)

// Address 是站内的一个目标在网页上的地址。
type Address struct {
	Status Status
	URL    string
	// Title 是那一篇的题目，双链没写显示文字时用它。
	Title string
	// 图片的大小，知道就写上，免得图到了以后下面的字往下跳。
	Width, Height int
}

// Options 是怎么输出。
type Options struct {
	// Resolve 回答站内的目标在哪里。
	Resolve func(kind text.LinkKind, target, anchor string) Address
	// Public 是给访客看的：不透露内部的名字、账号块和任务的编号。
	Public bool
	// Scroll 给表格外面包一层，太宽时自己左右滚，不把整页撑宽。
	Scroll bool
	// Math 把 TeX 变成 MathML，不给就只放原文。
	Math func(tex string, display bool) (string, bool)
	// Code 给代码上色，返回写好的 HTML。
	Code func(language, source string) (string, bool)
}

// Page 是输出的一页。
type Page struct {
	HTML string
	// Headings 的锚点照公开时显示的字算。
	Headings []text.Heading
}

// frame 是还没走完的一个节点。
type frame struct {
	stop, closes int
	block, tight bool
	// opensBody 是走完以后打开提示块的正文。
	opensBody bool
}

type walker struct {
	doc      *text.Document
	options  Options
	out      writer
	headings []text.Heading
	index    *text.HeadingIndex
	// censored 是锚点里有内部名字、换过了的标题。
	censored map[string]*secret
	tasks    int
	// notes 是用到的脚注写在哪里，marks 是每一处记号。
	notes    []int
	marks    map[int]noteMark
	frames   []frame
	inHeader bool
	nodeIDs  map[int]string
	blockIDs map[string]bool
}

func newWalker(doc *text.Document, analysis *text.Analysis, options Options) *walker {
	w := &walker{doc: doc, options: options, headings: slices.Clone(analysis.Headings), censored: map[string]*secret{}, nodeIDs: map[int]string{}, blockIDs: map[string]bool{}}
	w.index = text.NewHeadingIndex(analysis.Headings)
	w.scanBlockIDs()
	if options.Public {
		w.publishAnchors(analysis.Headings)
	}
	return w
}

func (w *walker) scanBlockIDs() {
	type box struct {
		idx, stop int
		kind      text.Kind
		tight     bool
	}
	var stack []box
	lastTarget := -1
	for i := range w.doc.Nodes {
		for len(stack) > 0 && stack[len(stack)-1].stop <= i {
			lastTarget = stack[len(stack)-1].idx
			stack = stack[:len(stack)-1]
		}
		node := &w.doc.Nodes[i]
		switch node.Kind {
		case text.List:
			stack = append(stack, box{i, node.Stop, node.Kind, node.Tight})
		case text.Quote, text.Callout:
			stack = append(stack, box{i, node.Stop, node.Kind, false})
		case text.Item, text.Task:
			tight := len(stack) > 0 && stack[len(stack)-1].kind == text.List && stack[len(stack)-1].tight
			stack = append(stack, box{i, node.Stop, node.Kind, tight})
		case text.Paragraph, text.HeadingBlock:
			stack = append(stack, box{i, node.Stop, node.Kind, false})
		case text.Table, text.Code, text.Indented, text.Math, text.Diagram:
			stack = append(stack, box{i, node.Stop, node.Kind, false})
		case text.BlockIDSpan:
			if node.Name == "" {
				continue
			}
			full := "^" + node.Name
			w.blockIDs[full] = true
			target := -1
			if n := len(stack); n > 0 {
				top := stack[n-1]
				if top.kind == text.Paragraph && n >= 2 && (stack[n-2].kind == text.Item || stack[n-2].kind == text.Task) && stack[n-2].tight {
					target = stack[n-2].idx
				} else if top.kind == text.Paragraph {
					target = top.idx
				}
			}
			if target >= 0 && w.nodeIDs[target] == "" {
				w.nodeIDs[target] = full
			}
		case text.BlockID:
			if node.Name == "" {
				continue
			}
			full := "^" + node.Name
			w.blockIDs[full] = true
			if lastTarget >= 0 && w.nodeIDs[lastTarget] == "" && w.doc.Nodes[lastTarget].Kind != text.HeadingBlock {
				w.nodeIDs[lastTarget] = full
			}
		}
	}
}

// Words 返回一个函数，说出一个节点在网页上显示成什么字，和 Render 一样不带出内部的名字。
func Words(doc *text.Document, analysis *text.Analysis, options Options) func(node int) string {
	w := newWalker(doc, analysis, options)
	return func(node int) string { return w.plain(node, false) }
}

// Render 输出一篇文档。
func Render(doc *text.Document, analysis *text.Analysis, options Options) Page {
	w := newWalker(doc, analysis, options)
	w.numberNotes()
	w.walk(0, len(doc.Nodes))
	w.footnotes()
	return Page{HTML: w.out.finish(), Headings: w.headings}
}

// publishAnchors：锚点是从标题里的字算出来的，标题里有内部的名字时，锚点也不能带着它。
func (w *walker) publishAnchors(original []text.Heading) {
	anchors := &text.Anchors{}
	for i := range w.headings {
		it := &w.headings[i]
		shown := w.plain(it.Node, true)
		anchor := anchors.Assign(shown)
		if shown != (&text.Plain{Nodes: w.doc.Nodes, Anchor: true}).Of(it.Node) {
			it.Text = w.plain(it.Node, false)
			w.censored[anchor] = headingSecret(original[i].Text, it.Text)
		}
		it.Anchor = anchor
	}
}

// plain 是节点里的字，公开时和页面上显示的一样，不带出内部的名字。
func (w *walker) plain(root int, isAnchor bool) string {
	p := text.Plain{Nodes: w.doc.Nodes, Anchor: isAnchor}
	if w.options.Public {
		p.Instead = func(i, stop int) (string, int, bool) {
			switch node := &w.doc.Nodes[i]; {
			// 要的就是这张图片的说明。
			case i == root:
			case node.Kind == text.LinkSpan:
				words, ok := w.linkText(i, isAnchor)
				return words, node.Stop, ok
			case node.Kind == text.HTMLSpan:
				return w.userLinkText(i, stop)
			}
			return "", 0, false
		}
	}
	return p.Of(root)
}

func (w *walker) linkText(i int, isAnchor bool) (string, bool) {
	link := w.doc.Nodes[i].Link
	to := w.place(link.Kind, link.Target)
	if isAnchor {
		// 锚点不跟着那篇的题目变，别处写好的 `#…` 才还对得上。
		to.title = ""
	}
	isPicture := IsPicture(link.Kind, link.Target.Path)
	switch {
	case isAnchor && (link.Kind == text.Image || link.Kind == text.Embed):
		return "", true
	// 看不到的图片，说明里也可能写着它的名字。
	case isPicture && to.kind == nowhere:
		return "", true
	case link.Kind == text.Image:
		return "", false
	case isPicture:
		return link.Label, true
	case link.Kind == text.Wiki || link.Kind == text.Embed:
		return w.name(link, to), true
	}
	return w.censor(link.Target, to, w.doc.PlainOf(i))
}

// userLinkText 是自己写的 `<a href>`，到 `</a>`、下一个 `<a>` 或者 stop 为止。
func (w *walker) userLinkText(i, stop int) (string, int, bool) {
	tag, ok := anchorTag(&w.doc.Nodes[i])
	if !ok || tag.Closing {
		return "", 0, false
	}
	url, ok := tag.Attribute("href")
	if !ok {
		return "", 0, false
	}
	target, end := text.TargetOf(strings.TrimSpace(url)), i+1
	for end < stop {
		if _, isEnd := anchorTag(&w.doc.Nodes[end]); isEnd {
			break
		}
		end++
	}
	words, ok := w.censor(target, w.place(text.Markdown, target), (&text.Plain{Nodes: w.doc.Nodes}).Between(i+1, end))
	return words, end, ok
}

func anchorTag(node *text.Node) (found text.Tag, ok bool) {
	if node.Kind == text.HTMLSpan {
		text.Walk(node.Text, func(string) {}, func(tag text.Tag) {
			if !ok && tag.Name == "a" {
				found, ok = tag, true
			}
		})
	}
	return found, ok
}

func (w *walker) walk(from, to int) {
	bottom := len(w.frames)
	for i := from; i < to; {
		w.leave(i, bottom)
		i = w.visit(i)
	}
	w.leave(to, bottom)
}

func (w *walker) leave(i, bottom int) {
	for len(w.frames) > bottom {
		it := w.frames[len(w.frames)-1]
		if it.stop > i {
			return
		}
		w.frames = w.frames[:len(w.frames)-1]
		for range it.closes {
			w.out.close()
		}
		if it.opensBody {
			w.out.openBlock("div", class("mk-callout-body"))
		} else if it.block {
			w.out.freshLine()
		}
	}
}

func (w *walker) enter(i, closes int) {
	w.frames = append(w.frames, frame{stop: w.doc.Nodes[i].Stop, closes: closes})
}

func (w *walker) enterBlock(i, closes int, tight bool) {
	w.frames = append(w.frames, frame{stop: w.doc.Nodes[i].Stop, closes: closes, block: true, tight: tight})
}

func (w *walker) container(i int, tag string, attributes attrs, tight bool) {
	w.out.openBlock(tag, attributes)
	w.enterBlock(i, 1, tight)
}

func (w *walker) inline(i int, tag string) {
	w.out.open(tag, "")
	w.enter(i, 1)
}

func (w *walker) isTight() bool { return len(w.frames) > 0 && w.frames[len(w.frames)-1].tight }

// visit 输出一个节点，返回接着看哪一个。
func (w *walker) visit(i int) int {
	node := &w.doc.Nodes[i]
	switch node.Kind {
	case text.Paragraph:
		if tex, ok := w.doc.Formula(i); ok {
			w.formula(i, tex)
			return node.Stop
		}
		if w.isTight() {
			w.enter(i, 0)
		} else {
			w.container(i, "p", attrs("").maybe("id", w.nodeIDs[i]), false)
		}
	case text.HeadingBlock:
		var id attrs
		if at := slices.IndexFunc(w.headings, func(it text.Heading) bool { return it.Node == i }); at >= 0 {
			id = id.set("id", w.headings[at].Anchor)
		}
		w.container(i, "h"+strconv.Itoa(node.Level), id, false)
	case text.Quote:
		w.container(i, "blockquote", attrs("").maybe("id", w.nodeIDs[i]), false)
	case text.Callout:
		w.callout(i, node)
	case text.CalloutTitle:
		w.openCalloutTitle(w.doc.Nodes[i-1].Folds)
		w.enter(i, 1)
		w.frames[len(w.frames)-1].opensBody = true
	case text.List:
		tag, start := "ul", attrs("").maybe("id", w.nodeIDs[i])
		if node.Level >= 0 {
			tag = "ol"
			if node.Level != 1 {
				start = start.set("start", strconv.Itoa(node.Level))
			}
		}
		w.container(i, tag, start, node.Tight)
	case text.Item:
		w.container(i, "li", attrs("").maybe("id", w.nodeIDs[i]), w.isTight())
	case text.Task:
		w.task(i, node.Done)
	case text.Table:
		closes := 1
		if w.options.Scroll {
			w.out.openBlock("div", class("mk-table"))
			closes++
		}
		w.out.openBlock("table", attrs("").maybe("id", w.nodeIDs[i]))
		w.enterBlock(i, closes, false)
	case text.HeadRow, text.Row:
		w.row(i, node.Kind == text.HeadRow)
	case text.Cell:
		tag, align := "td", attrs("")
		if w.inHeader {
			tag = "th"
		}
		if node.Align != text.AlignNone {
			align = align.set("align", [...]string{"", "left", "center", "right"}[node.Align])
		}
		w.container(i, tag, align, false)
	case text.Code, text.Indented:
		w.code(i, node)
	case text.Math:
		w.formula(i, node.Text)
	case text.Diagram:
		w.out.openBlock("div", class("mk-diagram").maybe("id", w.nodeIDs[i]).set("data-diagram", node.Name).set("data-source", node.Text))
		w.out.open("pre", "")
		w.out.text(node.Text)
		w.out.close()
		w.out.close()
		w.out.freshLine()
	case text.HTML:
		w.out.freshLine()
		w.html(strings.TrimRight(node.Text, "\r\n"), false)
	case text.Credential:
		if !w.options.Public {
			w.out.openBlock("div", class("mk-credential"))
			w.out.close()
			w.out.freshLine()
		}
	case text.Comment, text.BlockID:
		return node.Stop
	case text.Footnote:
		// 脚注集中放到末尾。
		return node.Stop
	case text.Rule:
		w.out.freshLine()
		w.out.void("hr", "")
		w.out.freshLine()
	case text.Text:
		w.out.text(node.Text)
	case text.SoftBreak:
		if !w.joins(i) {
			w.out.freshLine()
		}
	case text.HardBreak:
		w.out.void("br", "")
		w.out.freshLine()
	case text.CodeSpan:
		w.out.open("code", "")
		w.out.text(node.Text)
		w.out.close()
	case text.HTMLSpan:
		return w.inlineHTML(i, node.Text)
	case text.Emphasis:
		w.inline(i, "em")
	case text.Strong:
		w.inline(i, "strong")
	case text.Strike:
		w.inline(i, "del")
	case text.Highlight:
		w.inline(i, "mark")
	case text.LinkSpan:
		return w.link(i, node.Link)
	case text.FootnoteMark:
		w.footnoteMark(i)
	case text.MathSpan, text.DisplaySpan:
		w.math("span", "", node.Text, node.Kind == text.DisplaySpan)
	case text.CommentSpan, text.BlockIDSpan:
	}
	return i + 1
}

func (w *walker) math(tag, id, tex string, display bool) {
	name := "mk-math"
	if display {
		name += " mk-math-display"
	}
	shown, ok := "", false
	if w.options.Math != nil {
		shown, ok = w.options.Math(tex, display)
	}
	if ok {
		// 画出来了就不用再带着原文，MathML 里有一份给读屏和复制用。
		w.out.open(tag, class(name).maybe("id", id))
		w.out.raw(shown)
	} else {
		w.out.open(tag, class(name).maybe("id", id).set("data-tex", tex))
		w.out.text(tex)
	}
	w.out.close()
}

func (w *walker) formula(i int, tex string) {
	w.out.endImplied("div")
	w.out.freshLine()
	w.math("div", w.nodeIDs[i], tex, true)
	w.out.freshLine()
}

func (w *walker) callout(i int, node *text.Node) {
	attributes := class("mk-callout").maybe("id", w.nodeIDs[i]).set("data-callout", node.Name)
	if node.Folds {
		if node.Open {
			attributes = attributes.set("open", "")
		}
		w.out.openBlock("details", attributes)
	} else {
		w.out.openBlock("div", attributes)
	}
	// 外框和正文，两层。
	w.enterBlock(i, 2, false)
	if i+1 < node.Stop && w.doc.Nodes[i+1].Kind == text.CalloutTitle {
		return
	}
	w.openCalloutTitle(node.Folds)
	w.out.text(calloutTitle(node.Name))
	w.out.close()
	w.out.openBlock("div", class("mk-callout-body"))
}

func (w *walker) openCalloutTitle(folds bool) {
	tag := "div"
	if folds {
		tag = "summary"
	}
	w.out.openBlock(tag, class("mk-callout-title"))
}

// calloutTitle 是没写标题时显示的字。认不出的类型显示它自己的名字。
func calloutTitle(kind string) string {
	known := map[string]string{
		"note": "备注", "info": "信息", "todo": "待办", "tip": "提示", "important": "重要", "success": "成功", "question": "问题", "warning": "警告",
		"caution": "注意", "failure": "失败", "danger": "危险", "bug": "缺陷", "example": "示例", "quote": "引用", "abstract": "摘要",
	}
	if title, ok := known[kind]; ok {
		return title
	}
	return kind
}

func (w *walker) task(i int, done bool) {
	w.container(i, "li", class("mk-task").maybe("id", w.nodeIDs[i]), w.isTight())
	box := attrs("").set("type", "checkbox")
	if !w.options.Public {
		box = box.set("data-task", strconv.Itoa(w.tasks))
	}
	w.tasks++
	if done {
		box = box.set("checked", "")
	}
	w.out.void("input", box.set("disabled", ""))
	w.out.text(" ")
}

func (w *walker) row(i int, isHead bool) {
	// 表体等到第一行才打开，只有表头的表就没有空的表体。
	if isHead {
		w.out.openBlock("thead", "")
	} else if w.inHeader {
		w.out.openBlock("tbody", "")
		w.frames[len(w.frames)-1].closes++
	}
	w.inHeader = isHead
	w.out.openBlock("tr", "")
	closes := 1
	if isHead {
		closes = 2
	}
	w.enterBlock(i, closes, false)
}

func (w *walker) code(i int, node *text.Node) {
	info := codeInfo(node.Info)
	var frame, language attrs
	frame = frame.maybe("id", w.nodeIDs[i])
	if info.title != "" {
		frame = frame.set("data-title", info.title)
	}
	if info.lines != "" {
		frame = frame.set("data-lines", info.lines)
	}
	isKnown := node.Name != "" && !strings.ContainsFunc(node.Name, func(r rune) bool { return r <= ' ' || strings.ContainsRune(`"'<>&=`, r) })
	if isKnown {
		language = class("language-" + node.Name)
	}
	w.out.openBlock("pre", frame)
	w.out.open("code", language)
	shown, ok := "", false
	if w.options.Code != nil && isKnown {
		shown, ok = w.options.Code(node.Name, node.Text)
	}
	if ok {
		w.out.raw(shown)
	} else {
		w.out.text(node.Text)
	}
	w.out.text("\n")
	w.out.close()
	w.out.close()
	w.out.freshLine()
}

type fenceInfo struct{ title, lines string }

// codeInfo 读围栏后面的 `title="…"` 和 `{2,4-5}`。
func codeInfo(info string) fenceInfo {
	var out fenceInfo
	for _, name := range []string{"title", "filename", "file"} {
		at := strings.Index(" "+strings.ReplaceAll(info, "\t", " "), " "+name+"=")
		if at < 0 || out.title != "" {
			continue
		}
		value := info[at+len(name)+1:]
		if value != "" && (value[0] == '"' || value[0] == '\'') {
			value, _, _ = strings.Cut(value[1:], value[:1])
		} else if end := strings.IndexAny(value, " \t{"); end >= 0 {
			value = value[:end]
		}
		out.title = value
	}
	if _, rest, found := strings.Cut(info, "{"); found {
		if lines, _, found := strings.Cut(rest, "}"); found && strings.Trim(lines, "0123456789,- ") == "" {
			out.lines = strings.ReplaceAll(lines, " ", "")
		}
	}
	return out
}

// joins：原文里为了好编辑折的行，中文之间接回去不留空格。
func (w *walker) joins(i int) bool {
	nodes := w.doc.Nodes
	if i == 0 || nodes[i-1].Kind != text.Text {
		return false
	}
	next := i + 1
	for next < len(nodes) && (nodes[next].Kind == text.Emphasis || nodes[next].Kind == text.Strong || nodes[next].Kind == text.Strike || nodes[next].Kind == text.Highlight) {
		next++
	}
	if next >= len(nodes) || nodes[next].Kind != text.Text {
		return false
	}
	before, after := []rune(nodes[i-1].Text), []rune(nodes[next].Text)
	return len(before) > 0 && len(after) > 0 && text.JoinsWithoutSpace(before[len(before)-1]) && text.JoinsWithoutSpace(after[0])
}

func (w *walker) inlineHTML(i int, source string) int {
	opaque := ""
	text.Walk(source, func(string) {}, func(tag text.Tag) {
		if !tag.Closing && text.Opaque(tag.Name) {
			opaque = tag.Name
		}
	})
	if opaque == "" {
		w.html(source, true)
		return i + 1
	}
	// `<script>` 和它的内容是分开的节点，一直略过到结尾的标签。
	end := len(w.doc.Nodes)
	if len(w.frames) > 0 {
		end = w.frames[len(w.frames)-1].stop
	}
	for next := i + 1; next < end; next++ {
		isClosed := false
		if w.doc.Nodes[next].Kind == text.HTMLSpan {
			text.Walk(w.doc.Nodes[next].Text, func(string) {}, func(tag text.Tag) { isClosed = isClosed || tag.Closing && tag.Name == opaque })
		}
		if isClosed {
			return next + 1
		}
	}
	return end
}

// noteMark 是一处脚注记号：第几条脚注，这是第几次引用它。
type noteMark struct{ number, nth int }

// numberNotes 给脚注编号，按第一次引用的先后。
func (w *walker) numberNotes() {
	places, counts, numbers := map[string]int{}, map[string]int{}, map[string]int{}
	for i := range w.doc.Nodes {
		if it := &w.doc.Nodes[i]; it.Kind == text.Footnote {
			if _, known := places[text.Fold(it.Name)]; !known {
				places[text.Fold(it.Name)] = i
			}
		}
	}
	w.marks = map[int]noteMark{}
	for i := range w.doc.Nodes {
		if it := &w.doc.Nodes[i]; it.Kind == text.FootnoteMark {
			name := text.Fold(it.Name)
			if counts[name]++; counts[name] == 1 {
				w.notes = append(w.notes, places[name])
				numbers[name] = len(w.notes)
			}
			w.marks[i] = noteMark{numbers[name], counts[name]}
		}
	}
}

func (w *walker) footnoteMark(i int) {
	it := w.marks[i]
	number := strconv.Itoa(it.number)
	w.out.open("sup", class("mk-footnote-ref"))
	closes := 1
	if !w.out.isInLink() {
		id := "fnref:" + number
		if it.nth > 1 {
			id += ":" + strconv.Itoa(it.nth)
		}
		w.out.openLink("a", "", attrs("").set("href", "#fn:"+number).set("id", id), nil)
		closes++
	}
	w.out.text(number)
	for range closes {
		w.out.close()
	}
}

func (w *walker) footnotes() {
	if len(w.notes) == 0 {
		return
	}
	w.out.openBlock("section", class("mk-footnotes"))
	w.out.openBlock("ol", "")
	for i, at := range w.notes {
		number, stop := strconv.Itoa(i+1), w.doc.Nodes[at].Stop
		w.out.openBlock("li", attrs("").set("id", "fn:"+number))
		// 只有一段时，返回的箭头接在文字后面。
		isLone := at+1 < stop && w.doc.Nodes[at+1].Stop == stop
		w.frames = append(w.frames, frame{stop: stop, tight: isLone})
		w.walk(at+1, stop)
		w.frames = w.frames[:len(w.frames)-1]
		w.out.text(" ")
		w.out.openLink("a", "", class("mk-footnote-back").set("href", "#fnref:"+number), nil)
		// 不加后面这个字，手机上会显示成彩色表情。
		w.out.text("\u21A9\uFE0E")
		w.out.close()
		w.out.close()
	}
	w.out.close()
	w.out.close()
	w.out.freshLine()
}
