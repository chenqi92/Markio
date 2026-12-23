package text

import "strings"

// 原样写在 Markdown 里的 HTML：只认标签的边界和属性，不建树。

func set(words string) map[string]bool {
	out := map[string]bool{}
	for _, word := range strings.Fields(words) {
		out[word] = true
	}
	return out
}

var (
	blockTags = set(`address article aside base basefont blockquote body caption center col colgroup dd details dialog dir div dl dt
		fieldset figcaption figure footer form frame frameset h1 h2 h3 h4 h5 h6 head header hr html iframe legend li link
		main menu menuitem nav noframes ol optgroup option p param search section summary table tbody td tfoot th thead
		title tr track ul`)
	// 这些标签里面是别的语言，或者内容不该显示，连同内容一起略过。
	opaqueTags = set("script style textarea title xmp iframe noembed noframes noscript template plaintext svg math")
	// 断行的标签，取纯文字时换成空白，免得前后两个词连起来。
	breakingTags = set("br p div li tr td th h1 h2 h3 h4 h5 h6 blockquote summary section article table ul ol dl dt dd hr pre figcaption")
)

// htmlBlockStart 是 CommonMark 的七类 HTML 块。返回是第几类，0 是都不是。
func htmlBlockStart(s string, i, end int, inParagraph bool) byte {
	next := at(s, i+1)
	if next == '?' {
		return 3
	}
	if next == '!' {
		switch {
		case has(s, "--", i+2):
			return 2
		case has(s, "[cdata[", i+2):
			return 5
		case isLetter(at(s, i+2)):
			return 4
		}
		return 0
	}
	isClosing, from := next == '/', i+1
	if isClosing {
		from++
	}
	name, stop := tagName(s, from, end)
	if stop == from {
		return 0
	}
	after := byte('\n')
	if stop < end {
		after = s[stop]
	}
	isDone := isSpace(after) || after == '>'
	if !isClosing && isDone && (name == "script" || name == "pre" || name == "textarea" || name == "style") {
		return 1
	}
	if (isDone || after == '/' && at(s, stop+1) == '>') && blockTags[name] {
		return 6
	}
	// 别的标签要自己占一整行，而且不能打断一段。
	if shut := tagStop(s, i, end); !inParagraph && shut >= 0 && skipSpaces(s, shut, end) == end {
		return 7
	}
	return 0
}

// htmlCloses 看第 kind 类的块在这一行有没有结束。
func htmlCloses(kind byte, line string) bool {
	switch kind {
	case 1:
		line = strings.ToLower(line)
		return strings.Contains(line, "</script>") || strings.Contains(line, "</pre>") || strings.Contains(line, "</textarea>") || strings.Contains(line, "</style>")
	case 2:
		return strings.Contains(line, "-->")
	case 3:
		return strings.Contains(line, "?>")
	case 4:
		return strings.Contains(line, ">")
	case 5:
		return strings.Contains(line, "]]>")
	}
	return false
}

func tagName(s string, from, end int) (string, int) {
	if from >= end || !isLetter(s[from]) {
		return "", from
	}
	i := from
	for i < end && (isAlnum(s[i]) || s[i] == '-') {
		i++
	}
	return strings.ToLower(s[from:i]), i
}

// tagStop 认从 `<` 开始的一个完整的标签，返回 `>` 后面的位置，没写对是 -1。
func tagStop(s string, start, end int) int {
	isClosing, from := at(s, start+1) == '/', start+1
	if isClosing {
		from++
	}
	_, i := tagName(s, from, end)
	if i <= from {
		return -1
	}
	for {
		name := skipSpaces(s, i, end)
		if name >= end {
			return -1
		}
		if s[name] == '>' {
			return name + 1
		}
		if isClosing {
			return -1
		}
		if s[name] == '/' {
			if name+1 < end && s[name+1] == '>' {
				return name + 2
			}
			return -1
		}
		if name == i || !isLetter(s[name]) && s[name] != '_' && s[name] != ':' {
			return -1
		}
		i = name
		for i < end && (isAlnum(s[i]) || strings.IndexByte("_:.-", s[i]) >= 0) {
			i++
		}
		value := skipSpaces(s, i, end)
		if value >= end || s[value] != '=' {
			continue
		}
		if value = skipSpaces(s, value+1, end); value >= end {
			return -1
		}
		if s[value] == '"' || s[value] == '\'' {
			shut := find(s, s[value], value+1, end)
			if shut < 0 {
				return -1
			}
			i = shut + 1
			continue
		}
		i = value
		for i < end && !isSpace(s[i]) && strings.IndexByte("\"'=<>`", s[i]) < 0 {
			i++
		}
		if i == value {
			return -1
		}
	}
}

// Tag 是一个标签。
type Tag struct {
	Name    string
	Closing bool
	source  string
}

// Walk 从头到尾看一遍 HTML，分别给出文字和标签。注释、声明、脚本的内容都不给。
func Walk(s string, words func(string), tag func(Tag)) {
	for i := 0; i < len(s); {
		if s[i] != '<' {
			next := find(s, '<', i, len(s))
			if next < 0 {
				next = len(s)
			}
			words(s[i:next])
			i = next
			continue
		}
		if has(s, "<!--", i) {
			i = commentEnd(s, i)
			continue
		}
		if c := at(s, i+1); c == '!' || c == '?' {
			if shut := find(s, '>', i, len(s)); shut >= 0 {
				i = shut + 1
				continue
			}
			return
		}
		it := Tag{Closing: at(s, i+1) == '/'}
		start := i + 1
		if it.Closing {
			start++
		}
		name, stop := tagName(s, start, len(s))
		if stop == start {
			words(s[i : i+1])
			i++
			continue
		}
		shut := tagEnd(s, stop)
		if shut < 0 {
			return
		}
		it.Name, it.source = name, s[stop:shut]
		tag(it)
		i = shut
		if !it.Closing && opaqueTags[name] {
			i = closingTag(name, s, shut)
		}
	}
}

func commentEnd(s string, i int) int {
	if at(s, i+4) == '>' {
		return i + 5
	}
	if has(s, "->", i+4) {
		return i + 6
	}
	if shut := strings.Index(s[i+4:], "-->"); shut >= 0 {
		return i + 4 + shut + 3
	}
	return len(s)
}

// tagEnd 是标签到哪个 `>` 为止，引号里的不算。没有就是 -1。
func tagEnd(s string, from int) int {
	quote, isValue := byte(0), false
	for i := from; i < len(s); i++ {
		c := s[i]
		switch {
		case quote != 0:
			if c == quote {
				quote = 0
			}
		case c == '>':
			return i + 1
		case isValue && (c == '"' || c == '\''):
			quote = c
		}
		isValue = c == '=' || isValue && isSpace(c)
	}
	return -1
}

func closingTag(name, s string, from int) int {
	for sign := find(s, '<', from, len(s)); sign >= 0; sign = find(s, '<', sign+1, len(s)) {
		if at(s, sign+1) == '/' {
			if found, _ := tagName(s, sign+2, len(s)); found == name {
				return sign
			}
		}
	}
	return len(s)
}

// Opaque 是连同内容一起略过的标签。
func Opaque(name string) bool { return opaqueTags[name] }

// Attribute 是属性的值，换好了实体。重复的以第一个为准。
func (t Tag) Attribute(name string) (string, bool) {
	s := t.source
	for i := 0; i < len(s); {
		if isSpace(s[i]) || s[i] == '/' || s[i] == '>' {
			i++
			continue
		}
		from := i
		for i++; i < len(s) && !isSpace(s[i]) && strings.IndexByte("=/>", s[i]) < 0; {
			i++
		}
		isFound := strings.EqualFold(s[from:i], name)
		value := skipSpaces(s, i, len(s))
		if at(s, value) != '=' {
			if isFound {
				return "", true
			}
			continue
		}
		value = skipSpaces(s, value+1, len(s))
		if c := at(s, value); c == '"' || c == '\'' {
			shut := find(s, c, value+1, len(s))
			if shut < 0 {
				shut = len(s)
			}
			if isFound {
				return DecodeEntities(s[value+1 : shut]), true
			}
			i = shut + 1
			continue
		}
		i = value
		for i < len(s) && !isSpace(s[i]) && s[i] != '>' {
			i++
		}
		if isFound {
			return DecodeEntities(s[value:i]), true
		}
	}
	return "", false
}

// visibleText 是去掉标签以后看得见的文字，给搜索用。
func visibleText(s string) string {
	var out strings.Builder
	Walk(s, func(words string) { out.WriteString(DecodeEntities(words)) }, func(tag Tag) {
		if breakingTags[tag.Name] {
			out.WriteByte(' ')
		}
	})
	return strings.Join(strings.Fields(out.String()), " ")
}

// htmlLinks 是直接写的 `<a href>` 和 `<img src>`。
func htmlLinks(s string, found func(LinkKind, Target, string)) {
	Walk(s, func(string) {}, func(tag Tag) {
		if tag.Closing || tag.Name != "a" && tag.Name != "img" {
			return
		}
		kind, name := Markdown, "href"
		if tag.Name == "img" {
			kind, name = Image, "src"
		}
		if url, _ := tag.Attribute(name); trimSpaces(url) != "" {
			label, _ := tag.Attribute("alt")
			found(kind, TargetOf(trimSpaces(url)), label)
		}
	})
}
