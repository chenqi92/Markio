package text

import (
	"html"
	"strings"
	"unicode/utf8"
)

// Target 是链接指到哪里。
type Target struct {
	// Path 是解过码的路径，不含 `#` 后面的部分。同一篇内的是空的。
	Path      string
	Anchor    string
	HasAnchor bool
	// External 是网址、邮箱这些站外地址。
	External bool
	// URL 是原来写的。
	URL string
}

// TargetOf 读普通链接里写的地址。
func TargetOf(url string) Target {
	place, rest := url, ""
	if !strings.EqualFold(schemeOf(url), "mailto") {
		place, rest, _ = strings.Cut(url, "#")
	}
	if hasScheme(url) {
		return Target{Path: place, Anchor: rest, HasAnchor: rest != "", External: true, URL: url}
	}
	path, _, _ := strings.Cut(place, "?")
	path = PercentDecode(path)
	// `a%3Ab.md` 解码以后像是有协议名，补上 `./` 才不会被当成站外地址。
	if hasScheme(path) {
		path = "./" + path
	}
	return Target{Path: path, Anchor: PercentDecode(rest), HasAnchor: rest != "", URL: url}
}

// targetNamed 是双链里写的名字，不解码。
func targetNamed(name, anchor string) Target {
	scheme := schemeOf(name)
	return Target{Path: name, Anchor: anchor, HasAnchor: anchor != "", External: scheme != "" && strings.HasPrefix(name[len(scheme):], "://"), URL: name}
}

// PercentDecode 换回 `%E8%8C%B6` 这样写的字，换出来不成字的原样留着。
func PercentDecode(s string) string {
	if !strings.Contains(s, "%") {
		return s
	}
	hex := func(c byte) int { return number(string(c), 16) }
	out := make([]byte, 0, len(s))
	for i := 0; i < len(s); i++ {
		if s[i] == '%' && i+2 < len(s) {
			if high, low := hex(s[i+1]), hex(s[i+2]); high >= 0 && low >= 0 {
				out = append(out, byte(high<<4|low))
				i += 2
				continue
			}
		}
		out = append(out, s[i])
	}
	if !utf8.Valid(out) {
		return s
	}
	return string(out)
}

func hasScheme(url string) bool { return strings.HasPrefix(url, "//") || schemeOf(url) != "" }

// schemeOf 是开头的协议名。一个字母的是 Windows 的盘符，不算。
func schemeOf(url string) string {
	colon := strings.IndexByte(url, ':')
	if colon < 2 || !isLetter(url[0]) {
		return ""
	}
	for i := 1; i < colon; i++ {
		if !isAlnum(url[i]) && url[i] != '+' && url[i] != '-' && url[i] != '.' {
			return ""
		}
	}
	return url[:colon]
}

// scanEntity 认从 i 开始的 `&…;`，返回它的意思和长度，不是就是 0。
func scanEntity(s string, i, end int) (string, int) {
	shut := find(s, ';', i+1, min(end, i+34))
	if shut <= i+1 {
		return "", 0
	}
	name, length := s[i+1:shut], shut+1-i
	if name[0] != '#' {
		for j := range len(name) {
			if !isAlnum(name[j]) {
				return "", 0
			}
		}
		// 标准库会认只写了前半截的名字，那种后面还剩着分号。
		text := html.UnescapeString(s[i : shut+1])
		if text == s[i:shut+1] || strings.HasSuffix(text, ";") && name != "semi" {
			return "", 0
		}
		return text, length
	}
	digits, base, most := name[1:], 10, 7
	if digits != "" && digits[0]|0x20 == 'x' {
		digits, base, most = digits[1:], 16, 6
	}
	code := number(digits, base)
	if code < 0 || len(digits) > most {
		return "", 0
	}
	if code == 0 || !utf8.ValidRune(rune(code)) {
		code = utf8.RuneError
	}
	return string(rune(code)), length
}

// number 读一个不带符号的数，读不成是 -1。
func number(digits string, base int) int {
	if digits == "" || len(digits) > 9 {
		return -1
	}
	value := 0
	for i := range len(digits) {
		c := digits[i]
		if c >= 'A' && c <= 'Z' {
			c |= 0x20
		}
		one := strings.IndexByte("0123456789abcdef", c)
		if one < 0 || one >= base {
			return -1
		}
		value = value*base + one
	}
	return value
}

// unescape 去掉反斜杠，换掉实体。
func unescape(s string) string {
	if !strings.ContainsAny(s, `&\`) {
		return s
	}
	var out strings.Builder
	for i := 0; i < len(s); {
		if s[i] == '\\' && isPunct(at(s, i+1)) {
			out.WriteByte(s[i+1])
			i += 2
			continue
		}
		if s[i] == '&' {
			if text, length := scanEntity(s, i, len(s)); length > 0 {
				out.WriteString(text)
				i += length
				continue
			}
		}
		out.WriteByte(s[i])
		i++
	}
	return out.String()
}

// DecodeEntities 只换掉实体，HTML 属性里的反斜杠就是反斜杠。
func DecodeEntities(s string) string {
	if !strings.Contains(s, "&") {
		return s
	}
	var out strings.Builder
	for i := 0; i < len(s); {
		if s[i] == '&' {
			if text, length := scanEntity(s, i, len(s)); length > 0 {
				out.WriteString(text)
				i += length
				continue
			}
		}
		out.WriteByte(s[i])
		i++
	}
	return out.String()
}
