// Package text 是 Markio 的 Markdown：和几个客户端同一套规则，用 dialect/ 里的用例保证结果一样。
package text

import (
	"strings"
	"unicode"
	"unicode/utf8"

	"golang.org/x/text/unicode/norm"
)

// 记号都是 ASCII，按字节看就行。越过末尾读到 0，不用处处先看长度。
func at(s string, i int) byte {
	if i < 0 || i >= len(s) {
		return 0
	}
	return s[i]
}

func isBlank(c byte) bool { return c == ' ' || c == '\t' }
func isSpace(c byte) bool { return c == ' ' || c >= '\t' && c <= '\r' }
func isDigit(c byte) bool { return c >= '0' && c <= '9' }
func isLetter(c byte) bool {
	c |= 0x20
	return c >= 'a' && c <= 'z'
}
func isAlnum(c byte) bool { return isLetter(c) || isDigit(c) }

// isPunct 是能用反斜杠转义的标点。
func isPunct(c byte) bool { return c > ' ' && c < 0x7f && !isAlnum(c) }

// run 数从 i 起连着几个 c。
func run(s string, c byte, i int) int {
	n := i
	for n < len(s) && s[n] == c {
		n++
	}
	return n - i
}

// find 找 [from, to) 里的第一个 c，没有是 -1。
func find(s string, c byte, from, to int) int {
	to = min(to, len(s))
	if from >= to {
		return -1
	}
	if i := strings.IndexByte(s[from:to], c); i >= 0 {
		return from + i
	}
	return -1
}

func skipBlanks(s string, i, end int) int {
	for i < end && isBlank(s[i]) {
		i++
	}
	return i
}

func skipSpaces(s string, i, end int) int {
	for i < end && isSpace(s[i]) {
		i++
	}
	return i
}

// trim 去掉两头 ASCII 的空白。
func trim(s string, from, to int) (int, int) {
	from = skipSpaces(s, from, to)
	for to > from && isSpace(s[to-1]) {
		to--
	}
	return from, to
}

func trimSpaces(s string) string {
	from, to := trim(s, 0, len(s))
	return s[from:to]
}

// has 看 s 从 i 起是不是 word，不分大小写。word 只能是小写的 ASCII。
func has(s, word string, i int) bool {
	return i >= 0 && i+len(word) <= len(s) && strings.EqualFold(s[i:i+len(word)], word)
}

func lineEnd(s string, i int) int {
	if n := strings.IndexAny(s[min(i, len(s)):], "\n\r"); n >= 0 {
		return i + n
	}
	return len(s)
}

// afterNewline 过了行尾的换行符。`\r\n` 是一个，单独的 `\r` 也算换行。
func afterNewline(s string, end int) int {
	switch {
	case end >= len(s):
		return end
	case s[end] == '\r' && at(s, end+1) == '\n':
		return end + 2
	}
	return end + 1
}

func runeAt(s string, i int) rune {
	r, _ := utf8.DecodeRuneInString(s[min(i, len(s)):])
	return r
}

func in(r rune, spans ...[2]rune) bool {
	for _, one := range spans {
		if r >= one[0] && r <= one[1] {
			return true
		}
	}
	return false
}

// IsHanOrKana 是汉字、假名、注音：写的时候词和词之间不加空格。
func IsHanOrKana(r rune) bool {
	return r >= 0x3005 && in(r, [2]rune{0x3005, 0x3007}, [2]rune{0x3021, 0x3029}, [2]rune{0x3040, 0x30FF}, [2]rune{0x3100, 0x312F},
		[2]rune{0x31A0, 0x31BF}, [2]rune{0x31F0, 0x31FF}, [2]rune{0x3400, 0x4DBF}, [2]rune{0x4E00, 0x9FFF}, [2]rune{0xF900, 0xFAFF},
		[2]rune{0xFF66, 0xFF9F}, [2]rune{0x20000, 0x3FFFD})
}

func isHangul(r rune) bool {
	return in(r, [2]rune{0x1100, 0x11FF}, [2]rune{0x3130, 0x318F}, [2]rune{0xAC00, 0xD7AF})
}

// IsCJKPunct 是中文标点，含全角符号和排版用的引号、破折号、省略号。
func IsCJKPunct(r rune) bool {
	return r >= 0x2014 && (r == 0x2014 || r == 0x2026 || in(r, [2]rune{0x2018, 0x201F}, [2]rune{0x3000, 0x3004}, [2]rune{0x3008, 0x3020},
		[2]rune{0x302A, 0x303F}, [2]rune{0xFF01, 0xFF0F}, [2]rune{0xFF1A, 0xFF20}, [2]rune{0xFF3B, 0xFF40}, [2]rune{0xFF5B, 0xFF65},
		[2]rune{0xFFE0, 0xFFE6}, [2]rune{0xFE30, 0xFE4F}))
}

// JoinsWithoutSpace 是两行接起来时中间不该有空格的字。韩文按词分写，不算。
func JoinsWithoutSpace(r rune) bool { return IsHanOrKana(r) || IsCJKPunct(r) }

func isFullwidthAlnum(r rune) bool {
	return in(r, [2]rune{0xFF10, 0xFF19}, [2]rune{0xFF21, 0xFF3A}, [2]rune{0xFF41, 0xFF5A})
}

// isWide 是中日韩的字和标点，挨着它们时强调的规则放宽。
func isWide(r rune) bool {
	return r >= 0x1100 && (r == 0x20A9 || r == 0x2329 || r == 0x232A || in(r, [2]rune{0x1100, 0x11FF}, [2]rune{0x2630, 0x2637},
		[2]rune{0x268A, 0x268F}, [2]rune{0x2E80, 0x303E}, [2]rune{0x3041, 0xA4C6}, [2]rune{0xA960, 0xA97C}, [2]rune{0xAC00, 0xD7FB},
		[2]rune{0xF900, 0xFAFF}, [2]rune{0xFE10, 0xFE19}, [2]rune{0xFE30, 0xFE6B}, [2]rune{0xFF01, 0xFFEE}, [2]rune{0x16FE0, 0x18DF2},
		[2]rune{0x1AFF0, 0x1B2FB}, [2]rune{0x1D300, 0x1D376}, [2]rune{0x1F200, 0x1F265}, [2]rune{0x20000, 0x3FFFD}))
}

func isAlphabet(r rune) bool {
	return unicode.IsLetter(r) || unicode.Is(unicode.Nl, r) || unicode.Is(unicode.Other_Alphabetic, r)
}

func isAlphabetOrNumber(r rune) bool { return isAlphabet(r) || unicode.IsNumber(r) }

func isSign(r rune) bool { return unicode.IsPunct(r) || unicode.IsSymbol(r) }

// Fold 是比较名字用的写法：不分大小写，不分重音是合着写还是拆开写。
func Fold(s string) string { return strings.ToLower(norm.NFC.String(s)) }

// key 是引用的名字：连着的空白算一个空格。
func key(s string) string { return Fold(strings.Join(strings.Fields(s), " ")) }

// Clean 把别处来的文字整理成能放心解析的：编码不对的字和空字符换成 U+FFFD。
func Clean(s string) string {
	return strings.ReplaceAll(strings.ToValidUTF8(s, "\uFFFD"), "\x00", "\uFFFD")
}
