package model

import (
	"regexp"
	"strings"

	"github.com/chenqi92/Markio/server/internal/text"
)

// Cleaned 是洗过、能发出去的字。只有 Clean 造得出来。
type Cleaned struct{ words string }

func (c Cleaned) String() string { return c.words }

const (
	noAccount = "［这里有一段账号信息，没有发送］"
	noSecret  = "［像是密钥，没有发送］"
)

// patterns 是像密钥的几种样子。换掉的是名叫 it 的那一组，没有就换整个。
var patterns = []*regexp.Regexp{
	regexp.MustCompile(`-----BEGIN [A-Z ]*PRIVATE KEY-----(?s:.*?)(?:-----END [A-Z ]*PRIVATE KEY-----|\z)`),
	regexp.MustCompile(`[A-Za-z][A-Za-z0-9+.-]*://[^\s/:@]+:(?P<it>[^\s/@［]+)@`),
	regexp.MustCompile(`\b(?:sk-[A-Za-z0-9_-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_-]{16,}|AKIA[0-9A-Z]{16}|xox[a-z]-[A-Za-z0-9-]{10,}|AIza[A-Za-z0-9_-]{30,})`),
	// 冒号后面是汉字的多半是在说话，不是密码。
	regexp.MustCompile(`(?i)(?:password|passwd|pwd|secret|token|api[_-]?key|密码|口令|密钥)[ \t]*[:=：][ \t]*(?P<it>"[^"\n]*"|'[^'\n]*'|[!-Z\x5c^-~]*[A-Za-z0-9][^\s［，。？！；、]*)`),
}

// Clean 把账号块和像密钥的字换掉，返回能发的字和换掉了几处。
func Clean(words string) (Cleaned, int) {
	words, count := withoutAccounts(words)
	for _, it := range patterns {
		group := max(0, it.SubexpIndex("it"))
		var out strings.Builder
		from := 0
		for _, at := range it.FindAllStringSubmatchIndex(words, -1) {
			out.WriteString(words[from:at[2*group]])
			out.WriteString(noSecret)
			from = at[2*group+1]
			count++
		}
		out.WriteString(words[from:])
		words = out.String()
	}
	return Cleaned{words}, count
}

func withoutAccounts(words string) (string, int) {
	var out strings.Builder
	from, count := 0, 0
	for _, it := range text.Parse(words).Nodes {
		if it.Kind != text.Credential || it.Start < from {
			continue
		}
		end := min(it.End, len(words))
		block := words[it.Start:end]
		out.WriteString(words[from:it.Start])
		out.WriteString(noAccount)
		// 块后面的换行留着，没写结尾的一直藏到文末。
		if tail := strings.TrimRight(block, "\r\n"); isClosed(tail) {
			out.WriteString(block[len(tail):])
		} else if strings.Trim(words[end:], "\r\n") == "" {
			end = len(words)
		}
		from = end
		count++
	}
	out.WriteString(words[from:])
	return out.String(), count
}

func isClosed(block string) bool {
	_, last, found := strings.Cut(block, "\n")
	if !found {
		return false
	}
	last = strings.TrimSpace(last[strings.LastIndexByte(last, '\n')+1:])
	return len(last) >= 3 && (strings.Trim(last, "`") == "" || strings.Trim(last, "~") == "")
}
