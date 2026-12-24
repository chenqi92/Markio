// Package find 从已公开的文章里找能回答一个问题的段落。几百篇文章全放内存里，重启就重建。
package find

import (
	"slices"
	"strings"
	"unicode"
)

// 只说明这是一句问话，不说明问的是什么。先长后短，去掉时才不会剩半截。
var asking = []string{
	"能不能够", "可不可以", "请问一下", "什么时候", "是不是", "能不能", "会不会", "有没有", "要不要", "为什么", "怎么样", "怎么办", "请问", "你好", "您好", "怎么", "如何",
	"哪一个", "哪个", "哪些", "怎样", "可以", "可否", "能否", "是否", "为何", "什么", "哪里", "哪儿", "多久", "多少", "谢谢", "麻烦", "一下", "这个", "那个", "我想", "想要", "想问",
	"how do i", "how to", "can i", "is there", "does it", "please",
}

// 到处都有的虚字，带着它的两字组没有意义。
const empty = "的了是在和与就都也还又很把被让给到吗呢吧啊呀么之其而且或但则因所以于这那我你他她它们个会能要有没不"

// solid 是带着虚字、却有实在意思的词。没有它们，“会议”“功能”一个都找不到。
var solid = set(`
	会议 开会 例会 周会 晨会 早会 晚会 年会 大会 聚会 会员 会计 会话 会诊 社会 协会 机会 约会 体会 领会
	能力 功能 性能 智能 技能 节能 能源 能量 职能 产能 要求 要点 要素 重要 主要 摘要 纪要 提要 有限 有效
	所有 拥有 有关 有氧 持有 个人 个性 个税 都市 成都 首都 在线 存在 所在 和平 总和 饱和 到期 到达 报到
	签到 到账 还款 归还 还原 还贷 供给 给水 补给 不同 不足 不锈 不良 是非 因素 原因 基因 被子 被告 棉被
	让步 转让 就业 成就 就诊 目的 的士 了解 没收 沉没 规则 原则 把手 把关 所得 场所 厕所`)

func set(words string) map[string]bool {
	out := map[string]bool{}
	for _, word := range strings.Fields(words) {
		out[word] = true
	}
	return out
}

// little 是英文里的虚词。
var little = map[string]bool{
	"a": true, "an": true, "the": true, "to": true, "of": true, "in": true, "on": true, "is": true, "are": true, "be": true, "it": true, "i": true, "my": true, "do": true,
	"and": true, "or": true, "for": true, "with": true, "can": true, "how": true, "what": true, "why": true, "when": true, "where": true, "this": true, "that": true,
}

// Terms 把一句话拆成可以比较的小块：汉字取相邻两个字，西文取整个词，数字连同它的单位，“15 分钟”和“15 篇”不是一回事。
func Terms(text string) []string {
	plain := fold(text)
	for _, word := range asking {
		plain = strings.ReplaceAll(plain, word, " ")
	}
	var out []string
	for _, it := range split([]rune(plain)) {
		out = append(out, it.word)
	}
	slices.Sort(out)
	return slices.Compact(out)
}

// term 是一个小块，和它在 fold 以后的文字里的位置。
type term struct {
	word     string
	from, to int
}

type kind int

const (
	other kind = iota
	han
	letter
	digit
)

func kindOf(r rune) kind {
	switch {
	case r >= '0' && r <= '9':
		return digit
	case r >= 0x3400 && r <= 0x9FFF, r >= 0xF900 && r <= 0xFAFF, r >= 0x20000 && r <= 0x3FFFF, r >= 0x3040 && r <= 0x30FF, r >= 0xAC00 && r <= 0xD7AF:
		return han
	case unicode.IsLetter(r) || unicode.IsNumber(r):
		return letter
	}
	return other
}

func split(chars []rune) []term {
	var out []term
	for i := 0; i < len(chars); {
		this, end := kindOf(chars[i]), i+1
		for end < len(chars) && (kindOf(chars[end]) == this || joins(chars, end, this)) {
			end++
		}
		switch this {
		case han:
			for at := i; at+1 < end; at++ {
				pair := string(chars[at : at+2])
				if solid[pair] || !strings.ContainsRune(empty, chars[at]) && !strings.ContainsRune(empty, chars[at+1]) {
					out = append(out, term{pair, at, at + 2})
				}
			}
			if end-i == 1 && !strings.ContainsRune(empty, chars[i]) {
				out = append(out, term{string(chars[i]), i, end})
			}
		case letter:
			if word := string(chars[i:end]); !little[word] {
				out = append(out, term{stem(word), i, end})
			}
		case digit:
			out = append(out, term{string(chars[i:end]) + unit(chars[end:]), i, end})
		}
		i = end
	}
	return out
}

// joins：小数点、版本号里的点，连字符连着的词，算在一起。
func joins(chars []rune, at int, this kind) bool {
	next := other
	if at+1 < len(chars) {
		next = kindOf(chars[at+1])
	}
	switch this {
	case digit:
		return (chars[at] == '.' || chars[at] == ',') && next == digit
	case letter:
		return kindOf(chars[at]) == digit || chars[at] == '-' && next == letter
	}
	return false
}

// fold 全角变半角，大写变小写。一个字还是一个字，位置对得回原文。
func fold(text string) string {
	return strings.Map(func(r rune) rune {
		switch {
		case r >= 0xFF01 && r <= 0xFF5E:
			r -= 0xFEE0
		case r == 0x3000:
			r = ' '
		}
		return unicode.ToLower(r)
	}, text)
}

// unit 是数字后面的单位：一两个汉字，或者一个西文词，或者百分号、度。
func unit(rest []rune) string {
	if len(rest) > 0 && rest[0] == ' ' {
		rest = rest[1:]
	}
	if len(rest) == 0 {
		return ""
	}
	switch kindOf(rest[0]) {
	case han:
		if len(rest) > 1 {
			if two := string(rest[:2]); two == "分钟" || two == "小时" || two == "个月" {
				return two
			}
		}
		return string(rest[0])
	case letter:
		end := 1
		for end < len(rest) && kindOf(rest[end]) == letter {
			end++
		}
		return string(rest[:end])
	}
	if strings.ContainsRune("%℃°", rest[0]) {
		return string(rest[0])
	}
	return ""
}

// stem：英文的单复数、过去式当一个词。只去掉常见的结尾，两边用同一种去法就行，不必是真的词。
func stem(word string) string {
	if len(word) < 4 || strings.ContainsFunc(word, func(r rune) bool { return r < 'a' || r > 'z' }) {
		return word
	}
	if !strings.HasSuffix(word, "ss") {
		word = strings.TrimSuffix(word, "s")
	}
	for _, tail := range []string{"ing", "ed"} {
		if short, found := strings.CutSuffix(word, tail); found && len(short) > 3 {
			word = short
			break
		}
	}
	if len(word) > 4 {
		word = strings.TrimSuffix(word, "e")
	}
	return word
}

// Alike 是两个问题有多像，0 到 1。按字面比，不懂“迁移”和“导入”是一回事。
func Alike(a, b string) float64 {
	one, two := Terms(a), Terms(b)
	if len(one) == 0 || len(two) == 0 {
		return 0
	}
	shared := 0
	for _, word := range one {
		if _, found := slices.BinarySearch(two, word); found {
			shared++
		}
	}
	// 长短差很多时，短的几乎都在长的里面也算像，但打个折。
	short, all := min(len(one), len(two)), len(one)+len(two)-shared
	return 0.5*float64(shared)/float64(short) + 0.5*float64(shared)/float64(all)
}
