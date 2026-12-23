package render

import (
	"slices"
	"strings"
)

// attrs 是写好的几个属性。值都在这里转义。
type attrs string

func class(name string) attrs { return attrs("").set("class", name) }

var attributeEscaper = strings.NewReplacer("&", "&amp;", "<", "&lt;", ">", "&gt;", `"`, "&quot;")
var textEscaper = strings.NewReplacer("&", "&amp;", "<", "&lt;", ">", "&gt;")

func (a attrs) set(name, value string) attrs {
	return a + attrs(" "+name+`="`+attributeEscaper.Replace(value)+`"`)
}

// maybe 在有值时才写。
func (a attrs) maybe(name, value string) attrs {
	if value == "" {
		return a
	}
	return a.set(name, value)
}

// element 是还没关上的一个标签。
type element struct {
	tag string
	// user 是用户自己写的标签的名字，我们写的是空的。
	user   string
	isLink bool
	start  int
	// secret 是这里面不许出现的字，关上时检查。
	secret *secret
}

const (
	maxDepth   = 100
	maxSecrets = 8
)

// writer 写出标签总是配对的 HTML：用户写的标签没关、关错，都影响不到我们的。
type writer struct {
	out     strings.Builder
	opens   []element
	links   int
	secrets int
}

func (w *writer) finish() string {
	for len(w.opens) > 0 {
		w.pop()
	}
	return w.out.String()
}

func (w *writer) raw(html string) { w.out.WriteString(html) }

func (w *writer) text(s string) { textEscaper.WriteString(&w.out, s) }

func (w *writer) freshLine() {
	if so := w.out.String(); so != "" && so[len(so)-1] != '\n' {
		w.out.WriteByte('\n')
	}
}

func (w *writer) void(tag string, attributes attrs) {
	w.out.WriteString("<" + tag + string(attributes) + ">")
}

func (w *writer) open(tag string, attributes attrs) { w.push(element{tag: tag}, attributes) }

func (w *writer) openBlock(tag string, attributes attrs) {
	w.endImplied(tag)
	w.freshLine()
	w.open(tag, attributes)
}

func (w *writer) openLink(tag, user string, attributes attrs, hush *secret) {
	w.push(element{tag: tag, user: user, isLink: true, secret: hush}, attributes)
}

// close 关上我们自己的一个标签，里面用户没关的先关上。
func (w *writer) close() {
	for len(w.opens) > 0 && w.opens[len(w.opens)-1].user != "" {
		w.pop()
	}
	w.pop()
}

func (w *writer) openUser(tag string, attributes attrs) {
	w.endImplied(tag)
	// 太深的直接不要，后面写的结尾标签找不到对应的，也会略过。
	if w.accepts(tag) && len(w.opens) < maxDepth {
		w.push(element{tag: tag, user: tag}, attributes)
	}
}

func (w *writer) closeUser(name string) {
	own := w.userElements()
	for i := len(own) - 1; i >= 0; i-- {
		if own[i].user == name {
			for range len(own) - i {
				w.pop()
			}
			return
		}
	}
}

func (w *writer) isInLink() bool { return w.links > 0 }

// userElements 是最里面这一段用户自己开的标签，再外面的是我们的，碰不到。
func (w *writer) userElements() []element {
	from := len(w.opens)
	for from > 0 && w.opens[from-1].user != "" {
		from--
	}
	return w.opens[from:]
}

func (w *writer) push(it element, attributes attrs) {
	if len(w.opens) >= maxDepth {
		it.tag = ""
	}
	if it.tag != "" {
		w.void(it.tag, attributes)
	}
	if it.isLink {
		w.links++
	}
	if it.secret != nil {
		w.secrets++
	}
	it.start = w.out.Len()
	w.opens = append(w.opens, it)
}

func (w *writer) pop() {
	if len(w.opens) == 0 {
		return
	}
	it := w.opens[len(w.opens)-1]
	w.opens = w.opens[:len(w.opens)-1]
	if it.isLink {
		w.links--
	}
	if it.secret != nil {
		if so := w.out.String(); w.secrets > maxSecrets || it.secret.showsInHTML(so[it.start:]) {
			w.out.Reset()
			w.out.WriteString(so[:it.start])
			w.text(it.secret.instead)
		}
		w.secrets--
	}
	if it.tag != "" {
		w.out.WriteString("</" + it.tag + ">")
	}
}

// endImplied：新的一格、一行、一项开始，用户没关的上一个就结束了。
func (w *writer) endImplied(tag string) {
	var ends, stops []string
	switch tag {
	case "a":
		ends, stops = []string{"a"}, []string{"td", "th", "caption"}
	case "li":
		ends, stops = []string{"li"}, []string{"ul", "ol"}
	case "dt", "dd":
		ends, stops = []string{"dt", "dd"}, []string{"dl"}
	case "td", "th":
		ends, stops = []string{"td", "th"}, []string{"tr", "table"}
	case "tr":
		ends, stops = []string{"tr"}, []string{"table"}
	case "thead", "tbody", "tfoot":
		ends, stops = []string{"thead", "tbody", "tfoot", "caption", "colgroup"}, []string{"table"}
	}
	own := w.userElements()
	last := func(names []string) int {
		for i := len(own) - 1; i >= 0; i-- {
			if slices.Contains(names, own[i].user) {
				return i + 1
			}
		}
		return 0
	}
	first := func(from int, names ...string) int {
		for i := from; i < len(own); i++ {
			if slices.Contains(names, own[i].user) {
				return i
			}
		}
		return len(own)
	}
	stop := first(last(stops), ends...)
	// 段落里放不下别的块。
	if blockTags[tag] {
		stop = min(stop, first(last([]string{"td", "th", "table"}), "p"))
	}
	for range len(own) - stop {
		w.pop()
	}
}

// accepts：表格的骨架里只能放表格自己的几样。
func (w *writer) accepts(tag string) bool {
	if len(w.opens) == 0 {
		return true
	}
	switch w.opens[len(w.opens)-1].user {
	case "table", "thead", "tbody", "tfoot", "tr", "colgroup":
		switch tag {
		case "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th":
			return true
		}
		return false
	}
	return true
}
