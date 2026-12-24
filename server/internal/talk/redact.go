package talk

import (
	"regexp"
	"strings"
)

// contacts 是能找到这个人的几种写法。
var contacts = []*regexp.Regexp{
	regexp.MustCompile(`[\w.+-]+@[\w-]+(\.[\w-]+)+`),
	regexp.MustCompile(`(\+?86[ -]?)?\b1[3-9]\d[ -]?\d{4}[ -]?\d{4}\b`),
	regexp.MustCompile(`\b0\d{2,3}[ -]\d{7,8}\b`),
	regexp.MustCompile(`\+\d{1,3}[ -]?\(?\d{2,4}\)?([ -]?\d{2,4}){2,3}\b`),
	// 微信、QQ 这类：写了冒号的、后面跟着带数字的号的、说了“加”的。
	regexp.MustCompile(`(?i)(\b(vx|wx|wechat|weixin|qq|telegram|tg|whatsapp|line id)|微信|飞书|钉钉)(号|群|id)?\s*[:：是为]\s*@?[a-z0-9][a-z0-9_-]{4,29}`),
	regexp.MustCompile(`(?i)(\b(vx|wx|wechat|weixin|qq|telegram|tg|whatsapp)|微信)(号|群)?\s*@?([0-9]{5,}|[a-z][a-z0-9_-]{2,}[0-9_][a-z0-9_-]*)`),
	regexp.MustCompile(`(?i)加(我|个|一下)?(微信|vx|wx|qq)\s*[a-z0-9][a-z0-9_-]{4,29}`),
}

// half 把全角的数字、字母和 @ 换成半角，换个写法也认得出来。
func half(words string) string {
	return strings.Map(func(r rune) rune {
		if r >= '０' && r <= '９' || r >= 'Ａ' && r <= 'Ｚ' || r >= 'ａ' && r <= 'ｚ' || r == '＠' || r == '＋' {
			return r - 0xFEE0
		}
		return r
	}, words)
}

// HasContact 看有没有留下联系方式。
func HasContact(words string) bool {
	words = half(words)
	for _, it := range contacts {
		if it.MatchString(words) {
			return true
		}
	}
	return false
}

var private = []*regexp.Regexp{
	// 身份证和银行卡。
	regexp.MustCompile(`\b\d{6}(19|20)\d{2}[01]\d[0-3]\d\d{3}[\dXx]\b`),
	regexp.MustCompile(`\b\d{4}([ -]?\d{4}){2,3}[ -]?\d{0,4}\b`),
	// 又长又乱的多半是密钥。
	regexp.MustCompile(`\b[A-Za-z0-9_-]*(\d[A-Za-z_-]+|[A-Za-z_-]+\d)[A-Za-z0-9_-]{14,}\b`),
}

// Redact 遮掉手机号、邮箱、微信号、证件号和密钥样子的字。
func Redact(words string) string {
	words = half(words)
	for _, list := range [][]*regexp.Regexp{contacts, private} {
		for _, it := range list {
			words = it.ReplaceAllString(words, "＊＊＊")
		}
	}
	return words
}
