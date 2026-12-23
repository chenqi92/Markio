package render

import (
	"slices"
	"strings"

	"github.com/chenqi92/Markio/server/internal/text"
)

// 用户直接写在 Markdown 里的 HTML。

func set(words string) map[string]bool {
	out := map[string]bool{}
	for _, word := range strings.Fields(words) {
		out[word] = true
	}
	return out
}

var (
	inlineTags = set(`a abbr b bdi bdo br cite code del dfn em font i img ins kbd mark q rp rt ruby s samp small span strike strong sub
		sup time tt u var wbr`)
	// 能写在块里的标签。
	blockTags = set(`address article aside blockquote caption center col colgroup dd details div dl dt figcaption figure footer h1 h2 h3 h4
		h5 h6 header hr li main ol p pre section summary table tbody td tfoot th thead tr ul`)
	voidTags    = set("br col hr wbr")
	alignedTags = []string{"caption", "col", "colgroup", "div", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "img", "p", "table", "tbody", "td", "tfoot", "th", "thead", "tr"}
)

func isWord(s string) bool {
	return len(s) >= 1 && len(s) <= 20 && !strings.ContainsFunc(s, func(r rune) bool {
		return !(r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r >= '0' && r <= '9' || r == '-')
	})
}

func anything(string) bool { return true }

// rule 是一个能留下的属性：写在哪些标签上，值要像样。
type rule struct {
	name string
	tags []string
	fits func(string) bool
}

var rules = []rule{
	{"title", nil, anything},
	{"lang", nil, isWord},
	{"dir", nil, func(s string) bool { return s == "ltr" || s == "rtl" || s == "auto" }},
	{"align", alignedTags, isWord},
	{"valign", []string{"td", "th", "tr"}, isWord},
	{"width", []string{"col", "hr", "table", "td", "th"}, isSize},
	{"height", []string{"table", "td", "th"}, isSize},
	{"colspan", []string{"td", "th"}, isCount},
	{"rowspan", []string{"td", "th"}, isCount},
	{"span", []string{"col", "colgroup"}, isCount},
	{"start", []string{"ol"}, isCount},
	{"value", []string{"li"}, isCount},
	{"type", []string{"ol", "ul"}, isWord},
	{"datetime", []string{"del", "ins", "time"}, func(s string) bool { return len(s) <= 40 }},
	{"color", []string{"font"}, func(s string) bool { return isWord(strings.TrimLeft(s, "#")) }},
	{"reversed", []string{"ol"}, anything},
	{"open", []string{"details"}, anything},
}

func (w *walker) html(source string, isInline bool) {
	text.Walk(source, func(words string) { w.out.text(text.DecodeEntities(words)) }, func(tag text.Tag) { w.tag(tag, isInline) })
}

func (w *walker) tag(tag text.Tag, isInline bool) {
	name := tag.Name
	if !inlineTags[name] && (isInline || !blockTags[name]) {
		return
	}
	switch {
	case tag.Closing:
		w.out.closeUser(name)
	case name == "a":
		w.userLink(tag)
	case name == "img":
		w.userImage(tag)
	case voidTags[name]:
		w.out.void(name, attributesOf(tag))
	default:
		w.out.openUser(name, attributesOf(tag).maybe("id", userID(tag)))
	}
}

func attributesOf(tag text.Tag) attrs {
	out := attrs("")
	for _, it := range rules {
		if it.tags != nil && !slices.Contains(it.tags, tag.Name) {
			continue
		}
		if value, ok := tag.Attribute(it.name); ok && it.fits(value) {
			out = out.set(it.name, value)
		}
	}
	return out
}

func userID(tag text.Tag) string {
	id, ok := tag.Attribute("id")
	if !ok && tag.Name == "a" {
		id, _ = tag.Attribute("name")
	}
	if !isID(id) {
		return ""
	}
	return id
}

func (w *walker) userLink(tag text.Tag) {
	// `<a>` 里不能再有 `<a>`，新的开始，上一个就结束了。
	w.out.endImplied("a")
	id := userID(tag)
	url, ok := tag.Attribute("href")
	if !ok {
		if w.out.isInLink() {
			w.out.openLink("span", "a", attrs("").maybe("id", id), nil)
		} else {
			w.out.openUser("a", attrs("").maybe("id", id))
		}
		return
	}
	target := text.TargetOf(strings.TrimSpace(url))
	to := w.place(text.Markdown, target)
	if !w.mayNest(to) {
		w.out.openLink("span", "a", attrs("").maybe("id", id), nil)
		return
	}
	title, _ := tag.Attribute("title")
	w.openLink(to, opening{written: target.Path, title: title, id: id, byUser: true})
}

func (w *walker) userImage(tag text.Tag) {
	url, ok := tag.Attribute("src")
	if !ok {
		return
	}
	value := func(name string, fits func(string) bool) string {
		if value, _ := tag.Attribute(name); fits(value) {
			return value
		}
		return ""
	}
	target := text.TargetOf(strings.TrimSpace(url))
	w.picture(w.place(text.Image, target), target, picture{
		alt: value("alt", anything), title: value("title", anything), width: value("width", isSize), height: value("height", isSize), align: value("align", isWord),
	})
}
