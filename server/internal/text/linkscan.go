package text

import (
	"strings"
	"unicode"
	"unicode/utf8"
)

// 链接写法里的几个部分，规则和 CommonMark 一样。

// scanLabel 认方括号里的名字，返回 `]` 后面的位置，没写完是 -1。里面不能再有方括号。
func scanLabel(s string, i int) int {
	if at(s, i) != '[' {
		return -1
	}
	for end := i + 1; end < len(s) && end-i <= 3000; end++ {
		switch s[end] {
		case ']':
			return end + 1
		case '[':
			return -1
		case '\\':
			if isPunct(at(s, end+1)) {
				end++
			}
		}
	}
	return -1
}

// scanDestination 返回地址从哪里到哪里，不含尖括号；end 是整个写法的结尾。
func scanDestination(s string, i int) (from, to, end int, ok bool) {
	if i >= len(s) {
		return
	}
	if s[i] == '<' {
		for end = i + 1; end < len(s); end++ {
			switch s[end] {
			case '>':
				return i + 1, end, end + 1, true
			case '<', '\n':
				return 0, 0, 0, false
			case '\\':
				end++
			}
		}
		return 0, 0, 0, false
	}
	depth := 0
scan:
	for end = i; end < len(s); end++ {
		switch c := s[end]; {
		case c == '\\' && isPunct(at(s, end+1)):
			end++
		case c == '(':
			if depth++; depth > 32 {
				return 0, 0, 0, false
			}
		case c == ')':
			if depth == 0 {
				break scan
			}
			depth--
		case c <= ' ' || c == 0x7f:
			if end == i {
				return 0, 0, 0, false
			}
			break scan
		}
	}
	return i, end, end, depth == 0
}

// scanTitle 认引号里的标题，返回后面的位置，不是就是 -1。
func scanTitle(s string, i int) int {
	open := at(s, i)
	if open != '"' && open != '\'' && open != '(' {
		return -1
	}
	shut := open
	if open == '(' {
		shut = ')'
	}
	for end := i + 1; end < len(s); end++ {
		switch c := s[end]; {
		case c == '\\' && isPunct(at(s, end+1)):
			end++
		case c == shut:
			return end + 1
		case c == '(' && open == '(':
			return -1
		}
	}
	return -1
}

// scanDefinition 认 `[名字]: 目标 '标题'`。next 是整个定义的结尾（换行符后面）。
func scanDefinition(s string, i int) (name string, it definition, next int, ok bool) {
	label := scanLabel(s, i)
	if label < 0 || at(s, label) != ':' {
		return
	}
	name = key(s[i+1 : label-1])
	from, to, stop, found := scanDestination(s, skipLine(s, label+1))
	if name == "" || !found {
		return
	}
	end := skipBlanks(s, stop, len(s))
	if start := skipLine(s, stop); start > stop {
		if after := scanTitle(s, start); after >= 0 {
			if rest := skipBlanks(s, after, len(s)); rest >= len(s) || s[rest] == '\n' {
				end, it.title = rest, unescape(s[start+1:after-1])
			}
		}
	}
	if end < len(s) && s[end] != '\n' {
		return
	}
	it.target = TargetOf(unescape(s[from:to]))
	return name, it, min(end+1, len(s)), true
}

// skipLine 过了空白，中间最多换一行。
func skipLine(s string, i int) int {
	end := skipBlanks(s, i, len(s))
	if at(s, end) == '\n' {
		return skipBlanks(s, end+1, len(s))
	}
	return end
}

// bareLength 是裸网址从开头算起的长度，一个字都不剩时是 0。遇到汉字、假名、韩文或中文标点就结束：网址本来只有 ASCII，中文后面
// 又不打空格，不停下来会把整句话都算进去。只有域名本身就是中文时例外，那时到中文标点才结束。
func bareLength(s string, start int) int {
	head := 0
	for _, it := range []string{"https://", "http://", "ftp://", "www."} {
		if has(s, it, start) {
			head = len(it)
			break
		}
	}
	if head == 0 {
		return 0
	}
	isNative := func(r rune) bool { return IsHanOrKana(r) || isHangul(r) || isFullwidthAlnum(r) }
	end := start + head
	isNativeHost := isNative(runeAt(s, end))
	for end < len(s) {
		r, width := utf8.DecodeRuneInString(s[end:])
		if unicode.IsSpace(r) || r == '<' || r >= 128 && (IsCJKPunct(r) || !isNativeHost && isNative(r)) {
			break
		}
		end += width
	}
	end = trimTail(s, start, end)
	if end <= start+head {
		return 0
	}
	return end - start
}

func trimTail(s string, start, end int) int {
	extra := strings.Count(s[start:end], ")") - strings.Count(s[start:end], "(")
	for end > start {
		switch c := s[end-1]; {
		case strings.IndexByte(`?!.,:*_~'"`, c) >= 0:
			end--
		case c == ')' && extra > 0:
			extra--
			end--
		case c == ';':
			name := end - 1
			for name > start && isAlnum(s[name-1]) {
				name--
			}
			if name < end-1 && name > start && s[name-1] == '&' {
				end = name - 1
			} else {
				end--
			}
		default:
			return end
		}
	}
	return end
}

// hasHost 看网址里有没有像样的域名。
func hasHost(s string) bool {
	isWWW := s[0]|0x20 == 'w'
	i := 4
	if !isWWW {
		colon := strings.IndexByte(s, ':')
		if colon < 0 {
			return false
		}
		i = colon + 3
	}
	if i >= len(s) || isSign(runeAt(s, i)) {
		return false
	}
	dots, bars, lastBars := 0, 0, 0
	for _, r := range s[i:] {
		if r == '.' {
			lastBars, bars, dots = bars, 0, dots+1
		} else if r == '_' {
			bars++
		} else if r != '-' && isSign(r) {
			break
		}
	}
	return dots > 10 || bars == 0 && lastBars == 0 && (dots > 0 || !isWWW)
}

// bareMail 找 `@` 两边的邮箱。
func bareMail(s string, sign, from, to int) (start, end int, ok bool) {
	start, end = sign, sign+1
	for start > from && (isAlnum(s[start-1]) || strings.IndexByte(".+-_", s[start-1]) >= 0) {
		start--
	}
	if start == sign || end >= to || !isAlnum(s[end]) {
		return 0, 0, false
	}
	if head := start - 7; head >= from && has(s, "mailto:", head) && (head == 0 || !isAlnum(s[head-1])) {
		start = head
	}
	dots := 0
	for ; end < to; end++ {
		c := s[end]
		if c == '@' {
			return 0, 0, false
		}
		if c == '.' && end+1 < to && isAlnum(s[end+1]) {
			dots++
		} else if !isAlnum(c) && c != '-' && c != '_' {
			break
		}
	}
	return start, end, dots > 0 && isLetter(s[end-1])
}
