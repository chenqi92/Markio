package render

import (
	"slices"
	"strings"

	"github.com/chenqi92/Markio/server/internal/text"
)

// secret 是公开时不能说出来的名字。作者写的字照样显示，正好就是内部的名字时才换掉。
type secret struct {
	names []string
	// whole 是出现在一句话中间也算的：带文件夹的整个路径。
	whole   string
	instead string
}

func documentSecret(target, instead string) *secret {
	target = strings.TrimLeft(tidy(target), "./")
	bare := target
	if dot := strings.LastIndexByte(target, '.'); dot >= 0 {
		bare = target[:dot]
	}
	name := func(path string) string { return path[strings.LastIndexAny(path, `/\`)+1:] }
	it := &secret{names: []string{target, name(target), name(bare)}, instead: instead}
	if strings.ContainsAny(bare, `/\`) {
		it.whole = bare
	}
	return it
}

func headingSecret(heading, instead string) *secret {
	return &secret{names: []string{text.Slug(heading)}, whole: tidy(heading), instead: instead}
}

func (s *secret) showsIn(shown string) bool {
	shown = tidy(text.PercentDecode(shown))
	// 只有一张图片的链接没有字，不能算和空名字一样。
	return shown != "" && (slices.Contains(s.names, shown) || s.whole != "" && strings.Contains(shown, s.whole))
}

func (s *secret) showsInHTML(html string) bool {
	var words strings.Builder
	shows := false
	text.Walk(html, func(part string) { words.WriteString(text.DecodeEntities(part)) }, func(tag text.Tag) {
		for _, name := range []string{"alt", "title"} {
			if value, ok := tag.Attribute(name); ok && s.showsIn(value) {
				shows = true
			}
		}
	})
	return shows || s.showsIn(words.String())
}

func tidy(s string) string { return strings.Join(strings.Fields(text.Fold(s)), " ") }
