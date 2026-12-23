package talk

import "regexp"

var private = []*regexp.Regexp{
	regexp.MustCompile(`[\w.+-]+@[\w-]+(\.[\w-]+)+`),
	// 身份证、银行卡、手机号、座机。
	regexp.MustCompile(`\b\d{6}(19|20)\d{2}[01]\d[0-3]\d\d{3}[\dXx]\b`),
	regexp.MustCompile(`\b\d{4}([ -]?\d{4}){2,3}[ -]?\d{0,4}\b`),
	regexp.MustCompile(`(\+?86[ -]?)?\b1[3-9]\d[ -]?\d{4}[ -]?\d{4}\b`),
	regexp.MustCompile(`\b0\d{2,3}[ -]\d{7,8}\b`),
	// 又长又乱的多半是密钥。
	regexp.MustCompile(`\b[A-Za-z0-9_-]*(\d[A-Za-z_-]+|[A-Za-z_-]+\d)[A-Za-z0-9_-]{14,}\b`),
}

// Redact 遮掉手机号、邮箱、证件号和密钥样子的字。
func Redact(words string) string {
	for _, it := range private {
		words = it.ReplaceAllString(words, "＊＊＊")
	}
	return words
}
