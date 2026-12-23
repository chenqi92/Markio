package text

import "strings"

// 旧版放账号密码的块。只留下位置，内容不进任何输出。

// stray 是看起来像账号块开头的一行，at 是围栏的位置。
type stray struct {
	at, length int
	mark       byte
}

func isCredential(info string) bool {
	info = strings.TrimLeft(info, " \t")
	end := 0
	for end < len(info) && (isAlnum(info[end]) || info[end] == '-' || info[end] == '_') {
		end++
	}
	switch strings.ToLower(info[:end]) {
	case "server", "conn", "connection", "credential", "credentials", "cred", "secret":
		return true
	}
	return false
}

func credentialOpener(text string, from, end int) (stray, bool) {
	it, ok := fenceIn(text, from, end)
	if !ok {
		return it, false
	}
	info := text[it.at+it.length : end]
	// 反引号后面还有反引号的是一行之内的代码，不是围栏。
	return it, (it.mark != '`' || !strings.Contains(info, "`")) && isCredential(info)
}

// fenceIn 找一行里的围栏，前面可以有引用和列表的记号。
func fenceIn(text string, from, end int) (stray, bool) {
	for i := from; i < end; i++ {
		c := text[i]
		if strings.IndexByte(" \t>-*+.)", c) >= 0 || isDigit(c) {
			continue
		}
		if c != '`' && c != '~' {
			break
		}
		length := run(text, c, i)
		return stray{at: i, length: length, mark: c}, length >= 3
	}
	return stray{}, false
}

// hidden 是没写对的账号块占了哪几段：上一个代码块忘了结尾、夹在 HTML 里。从开头藏到能配上的结尾，没有就藏到文末。
func hidden(text string, openers []stray, s *sketch) [][2]int {
	var spans [][2]int
	next := 0
	add := func(it stray) {
		if len(spans) == 0 || it.at >= spans[len(spans)-1][1] {
			spans = append(spans, [2]int{it.at, credentialEnd(text, it)})
		}
	}
	for i := range s.nodes {
		node := &s.nodes[i]
		if !node.Kind.isLeaf() {
			continue
		}
		for ; next < len(openers) && openers[next].at < node.End; next++ {
			if !isWritten(openers[next], i, node, s) {
				add(openers[next])
			}
		}
	}
	for _, it := range openers[next:] {
		add(it)
	}
	return spans
}

// isWritten 看这一行是不是真的账号块，或者只是写在一个好好的代码块里的例子。
func isWritten(it stray, index int, node *block, s *sketch) bool {
	for _, one := range s.fences {
		if one.node == index {
			return it.at == node.Start || it.at > node.Start && one.closed && (one.mark != it.mark || one.length > it.length)
		}
	}
	return false
}

func credentialEnd(text string, it stray) int {
	line := cursor{text: text, next: it.at}
	line.read()
	for line.next < len(text) {
		line.read()
		if one, ok := fenceIn(text, line.start, line.end); ok && one.mark == it.mark && one.length >= it.length && line.blankFrom(one.at+one.length) {
			return line.end
		}
	}
	return len(text) + 1
}
