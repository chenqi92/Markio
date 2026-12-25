package render

import (
	"slices"
	"strconv"
	"strings"
	"unicode"

	"github.com/chenqi92/Markio/server/internal/text"
)

// 链接和图片：站内的去问调用方，站外的只放行认得的协议。

var (
	linkSchemes  = []string{"http", "https", "mailto", "tel", "sms", "ftp"}
	imageSchemes = []string{"http", "https"}
	pictures     = []string{"png", "jpg", "jpeg", "gif", "webp", "svg", "avif", "bmp", "ico", "heic", "tif", "tiff"}
)

// unavailable 是写出来的字就是内部的名字时换成的话。
const unavailable = "未公开的内容"

// place 是一条链接去哪里。class 不是空的就是去不了，和原因。
type place struct {
	kind  placeKind
	url   string
	title string
	class string
	// 图片的大小。
	width, height int
}

type placeKind int

const (
	nowhere placeKind = iota
	outside
	inside
	here
)

// IsPicture 看一条链接是不是画成图片：图片，或者嵌进来的图片文件。
func IsPicture(kind text.LinkKind, path string) bool {
	if kind != text.Embed {
		return kind == text.Image
	}
	dot := strings.LastIndexByte(path, '.')
	return dot >= 0 && slices.Contains(pictures, strings.ToLower(path[dot+1:]))
}

func (w *walker) place(kind text.LinkKind, target text.Target) place {
	isImage := IsPicture(kind, target.Path)
	if target.External {
		return w.outside(target.URL, isImage)
	}
	if target.Path == "" {
		if isImage {
			return w.nowhere("mk-missing")
		}
		return w.here(kind, target)
	}
	switch it := w.options.Resolve(kind, target.Path, target.Anchor); it.Status {
	case Missing:
		return w.nowhere("mk-missing")
	case Hidden:
		return w.nowhere("mk-hidden")
	default:
		return place{kind: inside, url: withAnchor(it.URL, target), title: it.Title, width: it.Width, height: it.Height}
	}
}

func (w *walker) nowhere(reason string) place {
	if w.options.Public {
		reason = "mk-unavailable"
	}
	return place{class: reason}
}

func (w *walker) outside(url string, isImage bool) place {
	allowed := linkSchemes
	if isImage {
		allowed = imageSchemes
	}
	isKnown := strings.HasPrefix(url, "//") || slices.Contains(allowed, cleanScheme(url)) || isImage && isImageData(url)
	if !isKnown {
		return place{class: "mk-blocked"}
	}
	return place{kind: outside, url: url}
}

func (w *walker) here(kind text.LinkKind, target text.Target) place {
	if !target.HasAnchor {
		if target.URL == "#" {
			return place{kind: here}
		}
		return w.nowhere("mk-missing")
	}
	if at := w.index.Find(target.Anchor); at >= 0 {
		return place{kind: here, url: w.headings[at].Anchor}
	}
	if strings.HasPrefix(target.Anchor, "^") && w.blockIDs[target.Anchor] {
		return place{kind: here, url: target.Anchor}
	}
	// 不是标题，可能是自己写的 `<a id>`。双链只能指标题。
	if kind != text.Wiki && isID(target.Anchor) {
		return place{kind: here, url: target.Anchor}
	}
	return w.nowhere("mk-missing")
}

func isBlockAnchorID(s string) bool {
	if s == "" || len(s) > 200 {
		return false
	}
	for i := 0; i < len(s); i++ {
		c := s[i]
		if !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '-') {
			return false
		}
	}
	return true
}

func withAnchor(url string, target text.Target) string {
	if !target.HasAnchor || strings.Contains(url, "#") {
		return url
	}
	if strings.HasPrefix(target.Anchor, "^") {
		id := strings.TrimSpace(target.Anchor[1:])
		if isBlockAnchorID(id) {
			return url + "#^" + id
		}
		return url
	}
	last := target.Anchor[strings.LastIndexByte(target.Anchor, '#')+1:]
	if slug := text.Slug(strings.TrimSpace(last)); slug != "" {
		return url + "#" + slug
	}
	return url
}

// opening 是打开一条链接要用的。written 是作者写的目标。
type opening struct {
	written, title, id string
	byUser, isEmbed    bool
}

func (w *walker) openLink(to place, it opening) {
	user := ""
	if it.byUser {
		user = "a"
	}
	// 公开时去不了的链接，悬停说明也可能写着那篇的名字。
	if w.options.Public && to.kind == nowhere {
		it.title = ""
	}
	attributes := attrs("").maybe("id", it.id).maybe("title", it.title)
	hush := w.secret(it.written, to)
	switch to.kind {
	case outside:
		w.out.openLink("a", user, attributes.set("href", to.url).set("rel", "noopener noreferrer"), nil)
	case inside:
		name := "mk-link"
		if it.isEmbed {
			name = "mk-link mk-embed"
		}
		w.out.openLink("a", user, attributes.set("class", name).set("href", to.url), nil)
	case here:
		w.out.openLink("a", user, attributes.set("href", "#"+to.url), hush)
	default:
		attributes = attributes.set("class", to.class)
		if !w.options.Public && to.class != "mk-blocked" {
			attributes = attributes.set("data-target", it.written)
		}
		w.out.openLink("span", user, attributes, hush)
	}
}

func (w *walker) link(i int, link *text.Link) int {
	to := w.place(link.Kind, link.Target)
	isTextOnly := !w.mayNest(to)
	switch {
	case IsPicture(link.Kind, link.Target.Path):
		w.image(i, link, to)
	case link.Kind == text.Markdown || link.Kind == text.Auto:
		if !isTextOnly {
			w.openLink(to, opening{written: link.Target.Path, title: link.Title})
			w.enter(i, 1)
		}
		return i + 1
	default:
		name := w.name(link, to)
		if isTextOnly {
			w.out.text(name)
			break
		}
		w.openLink(to, opening{written: link.Target.Path, isEmbed: link.Kind == text.Embed})
		w.out.text(name)
		w.out.close()
	}
	return w.doc.Nodes[i].Stop
}

func (w *walker) mayNest(to place) bool { return !w.out.isInLink() || to.kind == nowhere }

// name 是双链显示的字。
func (w *walker) name(link *text.Link, to place) string {
	name := link.Target.Path
	switch {
	// 目标和标题都不能公开。
	case w.options.Public && to.kind == nowhere && link.Label == "":
		return unavailable
	case to.kind == inside && to.title != "":
		name = to.title
	// 文件夹的名字不公开。
	case to.kind == inside && w.options.Public:
		name = text.Stem(strings.ReplaceAll(name, `\`, "/"))
	}
	shown := link.Shown(name)
	if instead, ok := w.censor(link.Target, to, shown); ok {
		return instead
	}
	return shown
}

func (w *walker) secret(target string, to place) *secret {
	if w.options.Public && to.kind == nowhere {
		return documentSecret(target, unavailable)
	}
	if to.kind == here {
		return w.censored[to.url]
	}
	return nil
}

// censor 看显示的字是不是内部的名字，是就换掉。
func (w *walker) censor(target text.Target, to place, shown string) (string, bool) {
	if it := w.secret(target.Path, to); it != nil && it.showsIn(shown) {
		return it.instead, true
	}
	return "", false
}

// picture 是一张图片显示出来的样子。
type picture struct{ alt, title, width, height, align string }

func (w *walker) image(i int, link *text.Link, to place) {
	label := link.Label
	if link.Kind != text.Embed {
		label = w.plain(i, false)
	}
	var it picture
	it.alt, it.width, it.height = splitSize(label)
	var wide string
	if it.title, wide = splitWidth(link.Title); it.width == "" {
		it.width = wide
	}
	w.picture(to, link.Target, it)
}

func (w *walker) picture(to place, target text.Target, it picture) {
	if to.kind == outside || to.kind == inside {
		if it.width == "" && it.height == "" && to.width > 0 {
			it.width, it.height = strconv.Itoa(to.width), strconv.Itoa(to.height)
		}
		w.out.void("img", attrs("").maybe("title", it.title).set("src", to.url).set("alt", it.alt).
			maybe("width", it.width).maybe("height", it.height).maybe("align", it.align))
		return
	}
	name, attributes := to.class, attrs("")
	if to.kind == here {
		name = "mk-missing"
	}
	var hush *secret
	shown := it.alt
	if w.options.Public {
		hush = documentSecret(target.Path, "")
	} else {
		attributes = attributes.maybe("title", it.title)
	}
	attributes = attributes.set("class", name)
	if !w.options.Public && name != "mk-blocked" {
		attributes = attributes.set("data-target", target.Path)
	}
	if shown == "" && !w.options.Public && !target.External {
		shown = target.Path
	}
	w.out.push(element{tag: "span", secret: hush}, attributes)
	w.out.text(shown)
	w.out.close()
}

// cleanScheme 是浏览器会认成的协议：它会忽略开头的控制字符和中间的换行。
func cleanScheme(url string) string {
	url = strings.TrimLeftFunc(url, func(r rune) bool { return r <= ' ' })
	url = strings.NewReplacer("\t", "", "\n", "", "\r", "").Replace(url)
	name, _, found := strings.Cut(url, ":")
	if !found {
		return ""
	}
	return strings.ToLower(name)
}

// isImageData 只放行位图。
func isImageData(url string) bool {
	rest, found := strings.CutPrefix(strings.ToLower(url[:min(len(url), 40)]), "data:image/")
	if !found {
		return false
	}
	if end := strings.IndexAny(rest, ";,"); end >= 0 {
		rest = rest[:end]
	}
	return slices.Contains([]string{"png", "jpeg", "jpg", "gif", "webp", "avif", "bmp"}, rest)
}

// splitSize 从 `说明|300x200` 里分出大小。
func splitSize(label string) (alt, width, height string) {
	before, last := "", label
	if bar := strings.LastIndexByte(label, '|'); bar >= 0 {
		before, last = label[:bar], label[bar+1:]
	}
	last = strings.ToLower(strings.TrimSpace(last))
	width, height, hasHeight := strings.Cut(last, "x")
	if isCount(width) && (!hasHeight || isCount(height)) {
		return strings.TrimSpace(before), width, height
	}
	return strings.TrimSpace(label), "", ""
}

// splitWidth 从图片的标题里分出 `width=300`。
func splitWidth(title string) (rest, width string) {
	var words []string
	for _, word := range strings.Fields(title) {
		name, value, _ := strings.Cut(word, "=")
		if slices.Contains([]string{"width", "w", "scale", "zoom"}, name) && isSize(value) {
			if width == "" {
				width = strings.TrimSuffix(value, "px")
			}
			continue
		}
		words = append(words, word)
	}
	if width == "" {
		return title, ""
	}
	return strings.Join(words, " "), width
}

func isCount(s string) bool { return len(s) >= 1 && len(s) <= 4 && strings.Trim(s, "0123456789") == "" }

func isSize(s string) bool {
	return isCount(strings.TrimSuffix(strings.TrimSuffix(s, "%"), "px"))
}

func isID(s string) bool {
	return s != "" && len(s) <= 200 && !strings.ContainsFunc(s, func(r rune) bool { return !unicode.IsLetter(r) && !unicode.IsNumber(r) && r != '-' && r != '_' })
}
