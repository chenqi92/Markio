package text

import "strings"

// 各种写法的链接。

type bracket struct {
	isImage     bool
	start, from int
	// signs 是开始时已经有几个强调记号。
	signs    int
	hasInner bool
}

func (p *inline) openBracket(isImage bool) {
	if n := len(p.brackets); n > 0 {
		p.brackets[n-1].hasInner = true
	}
	from := p.at
	p.at++
	if isImage {
		p.at++
	}
	p.brackets = append(p.brackets, bracket{isImage: isImage, start: from, from: p.at, signs: len(p.signs)})
}

func (p *inline) dropBracket() {
	p.brackets = p.brackets[:len(p.brackets)-1]
	p.deadBrackets = min(p.deadBrackets, len(p.brackets))
}

func (p *inline) closeBracket() {
	shut := p.at
	p.at++
	if len(p.brackets) == 0 {
		return
	}
	open := p.brackets[len(p.brackets)-1]
	// 链接里不能再套链接。
	if !open.isImage && len(p.brackets) <= p.deadBrackets {
		p.dropBracket()
		return
	}
	kind := Markdown
	if open.isImage {
		kind = Image
	}
	if url, title, stop, ok := p.destination(); ok {
		p.at = stop
		p.addLink(open, shut, &Link{Kind: kind, Target: TargetOf(url), Title: title})
		return
	}
	// `[文字][名字]`、`[名字][]`、`[名字]`。
	name, end := "", p.at
	if label := scanLabel(p.s, p.at); label >= 0 {
		name, end = key(p.s[p.at+1:label-1]), label
	}
	if name == "" && !open.hasInner {
		name = key(p.s[open.from:shut])
	}
	if it, known := p.links[name]; known && name != "" {
		p.at = end
		p.addLink(open, shut, &Link{Kind: kind, Target: it.target, Title: it.title})
		return
	}
	if !open.hasInner && !open.isImage && at(p.s, open.from) == '^' && shut > open.from+1 {
		p.addNote(open, shut)
	}
	p.dropBracket()
}

func (p *inline) addNote(open bracket, shut int) {
	name := p.s[open.from+1 : shut]
	if !p.notes[key(name)] {
		return
	}
	for n := len(p.pieces); n > 0 && p.pieces[n-1].start > open.start; n-- {
		p.pieces = p.pieces[:n-1]
	}
	for n := len(p.entities); n > 0 && p.entities[n-1].start > open.start; n-- {
		p.entities = p.entities[:n-1]
	}
	p.forgetSigns(open.signs)
	p.pieces = append(p.pieces, piece{kind: FootnoteMark, start: open.start, end: p.at, name: name})
}

// destination 认 `(目标 "标题")`。
func (p *inline) destination() (url, title string, stop int, ok bool) {
	if at(p.s, p.at) != '(' {
		return
	}
	from, to, end, ok := scanDestination(p.s, skipSpaces(p.s, p.at+1, len(p.s)))
	if !ok {
		return
	}
	next := skipSpaces(p.s, end, len(p.s))
	if next > end {
		if after := scanTitle(p.s, next); after >= 0 {
			title = unescape(p.s[next+1 : after-1])
			next = skipSpaces(p.s, after, len(p.s))
		}
	}
	if at(p.s, next) != ')' {
		return "", "", 0, false
	}
	return unescape(trimSpaces(p.s[from:to])), title, next + 1, true
}

func (p *inline) addLink(open bracket, shut int, link *Link) {
	p.marks = append(p.marks, mark{LinkSpan, open.start, open.from, shut, p.at, link})
	p.dropBracket()
	p.pairSigns(open.signs)
	p.forgetSigns(open.signs)
	if !open.isImage {
		p.deadBrackets = len(p.brackets)
	}
}

// addLeaf 放显示出来就是地址自己的链接，里面不再认别的。
func (p *inline) addLeaf(link *Link, start, from, to int) {
	p.pieces = append(p.pieces, piece{kind: LinkSpan, start: start, end: p.at, from: from, to: to, link: link})
}

// wiki 认 `[[目标#标题|显示]]`。跨行的、目标和标题都空着的，不是双链。
func (p *inline) wiki(isEmbed bool) bool {
	start, from := p.at, p.at+2
	if isEmbed {
		from++
	}
	end, bar := from, -1
scan:
	for ; end < len(p.s) && end-from <= 6000; end++ {
		switch c := p.s[end]; {
		case c == ']' || c == '[' || c == '\n':
			break scan
		case c == '|' && bar < 0:
			bar = end
		case c == '\\' && isPunct(at(p.s, end+1)):
			end++
			if p.s[end] == '|' && bar < 0 {
				bar = end
			}
		}
	}
	if at(p.s, end) != ']' || at(p.s, end+1) != ']' {
		return false
	}
	stop, label := end, ""
	if bar >= 0 {
		stop = bar
		if stop > from && p.s[stop-1] == '\\' {
			stop--
		}
		label = strings.ReplaceAll(strings.TrimSpace(p.s[bar+1:end]), `\|`, "|")
	}
	name, anchor, _ := strings.Cut(p.s[from:stop], "#")
	name, anchor = strings.TrimSpace(name), strings.TrimSpace(anchor)
	if name == "" && anchor == "" {
		return false
	}
	p.at = end + 2
	kind := Wiki
	if isEmbed {
		kind = Embed
	}
	p.addLeaf(&Link{Kind: kind, Target: targetNamed(name, anchor), Label: label}, start, 0, 0)
	p.deadBrackets = len(p.brackets)
	return true
}

// angle 认 `<https://…>`、`<a@b.com>`、HTML 标签和注释。
func (p *inline) angle() bool {
	start := p.at
	if shut, isMail, ok := address(p.s, start+1); ok {
		p.at = shut + 1
		url := unescape(p.s[start+1 : shut])
		if isMail {
			url = "mailto:" + url
		}
		p.addLeaf(&Link{Kind: Auto, Target: TargetOf(url)}, start, start+1, shut)
		return true
	}
	end := p.markup(start)
	if end < 0 {
		return false
	}
	p.at = end
	p.pieces = append(p.pieces, piece{kind: HTMLSpan, start: start, end: end, from: start, to: end})
	return true
}

func address(s string, from int) (shut int, isMail, ok bool) {
	if c := at(s, from); !isAlnum(c) && !isPunct(c) {
		return
	}
	end := from
	for end < len(s) && s[end] > ' ' && s[end] != '<' && s[end] != '>' {
		end++
	}
	if at(s, end) != '>' {
		return
	}
	if colon := find(s, ':', from, min(end, from+33)); colon-from >= 2 && schemeOf(s[from:end]) != "" {
		return end, false, true
	}
	name, host, found := strings.Cut(s[from:end], "@")
	if !found || name == "" || strings.ContainsFunc(name, func(r rune) bool {
		return !strings.ContainsRune("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz.!#$%&'*+/=?^_`{|}~-", r)
	}) {
		return
	}
	for _, part := range strings.Split(host, ".") {
		if len(part) == 0 || len(part) > 63 || part[0] == '-' || part[len(part)-1] == '-' ||
			strings.ContainsFunc(part, func(r rune) bool { return r > 0x7f || !isAlnum(byte(r)) && r != '-' }) {
			return
		}
	}
	return end, true, true
}

// markup 返回标签或注释到哪里为止，不是就是 -1。
func (p *inline) markup(start int) int {
	s := p.s
	if at(s, start+1) == '?' {
		return p.closing("?>", start+2, '?')
	}
	if at(s, start+1) != '!' {
		return tagStop(s, start, len(s))
	}
	if has(s, "--", start+2) {
		if at(s, start+4) == '>' {
			return start + 5
		}
		if has(s, "->", start+4) {
			return start + 6
		}
		return p.closing("-->", start+4, '-')
	}
	if has(s, "[cdata[", start+2) {
		return p.closing("]]>", start+9, '[')
	}
	if isLetter(at(s, start+2)) {
		return p.closing(">", start+3, '!')
	}
	return -1
}

// closing：没有结尾的只找一次，一长串没写完的注释不会越来越慢。
func (p *inline) closing(shut string, from int, kind byte) int {
	if p.unclosed[kind] || from > len(p.s) {
		return -1
	}
	if i := strings.Index(p.s[from:], shut); i >= 0 {
		return from + i + len(shut)
	}
	if p.unclosed == nil {
		p.unclosed = map[byte]bool{}
	}
	p.unclosed[kind] = true
	return -1
}

// bareAddress 停在 `:` 或 `w` 上，看看是不是网址。
func (p *inline) bareAddress() bool {
	if len(p.brackets) > 0 {
		return false
	}
	start := p.at
	if p.s[p.at] == ':' {
		if at(p.s, p.at+1) != '/' || at(p.s, p.at+2) != '/' {
			return false
		}
		floor := p.floor()
		for start > floor && p.at-start < 6 && isLetter(p.s[start-1]) {
			start--
		}
	} else if !has(p.s, "www.", p.at) || p.at > 0 && !isSpace(p.s[p.at-1]) && strings.IndexByte("*_~([", p.s[p.at-1]) < 0 {
		return false
	}
	length := bareLength(p.s, start)
	if length > 2 && p.s[start+length-1] == '=' && p.s[start+length-2] == '=' && p.isInHighlight() {
		length -= 2
	}
	if length == 0 || !hasHost(p.s[start:start+length]) {
		return false
	}
	p.at = start + length
	url := p.s[start:p.at]
	if p.s[start]|0x20 == 'w' {
		url = "http://" + url
	}
	p.addLeaf(&Link{Kind: Auto, Target: TargetOf(url)}, start, start, p.at)
	return true
}

// isInHighlight：`==见 https://a.com==`，结尾的等号是高亮的，不是网址的。
func (p *inline) isInHighlight() bool {
	i := p.lastSign
	for i >= 0 && p.signs[i].c != '=' {
		i = p.signs[i].before
	}
	return i >= 0 && p.signs[i].canOpen
}
