package shelf

import (
	"regexp"
	"strings"

	"golang.org/x/text/collate"
	"golang.org/x/text/language"
)

// 书里各篇的先后：先看 `order` 属性，再看名字。名字里的数字按大小比，“第十章”在“第九章”后面；汉字按拼音。

var numerals = regexp.MustCompile(`第?[零〇一二三四五六七八九十百]+[章节回篇卷部讲课集、.．，]|第[零〇一二三四五六七八九十百]+`)

func sortKey(name string) string {
	return numerals.ReplaceAllStringFunc(name, func(it string) string {
		value, section, digits := 0, 0, false
		for _, r := range it {
			if digit := strings.Index("零一二三四五六七八九", string(r)); digit >= 0 {
				section, digits = digit/3, true
			} else if r == '十' || r == '百' {
				unit := 10
				if r == '百' {
					unit = 100
				}
				value += max(section, 1) * unit
				section, digits = 0, true
			}
		}
		if !digits {
			return it
		}
		var out strings.Builder
		for n := value + section; ; n /= 10 {
			out.WriteByte(byte('0' + n%10))
			if n < 10 {
				break
			}
		}
		number := []byte(out.String())
		for i, j := 0, len(number)-1; i < j; i, j = i+1, j-1 {
			number[i], number[j] = number[j], number[i]
		}
		return string(number) + " "
	})
}

// byName 返回比较名字的函数。它不能几处同时用，每次排序要一个新的。
func byName() func(a, b string) int {
	order := collate.New(language.Chinese, collate.Numeric, collate.IgnoreCase)
	return func(a, b string) int {
		if by := order.CompareString(sortKey(a), sortKey(b)); by != 0 {
			return by
		}
		return strings.Compare(a, b)
	}
}
