package render

import (
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/text"
)

func show(s string) string {
	doc := text.Parse(s)
	analysis := doc.Analyze()
	Render(doc, analysis, Options{Resolve: resolve})
	return Render(doc, analysis, Options{Resolve: resolve, Public: true}).HTML
}

var dangerous = regexp.MustCompile(`(?i)<(script|iframe|style|svg|math|object|embed|form|base|meta|link)\b|<[^>]*\s(on\w+|style)=|<[^>]*\s(href|src)="\s*(javascript|vbscript|data:text)`)

// 什么样的文字都不能让它停下来，也不能放出脚本。
func Fuzz怎么写都不会坏(f *testing.F) {
	files, _ := filepath.Glob("../../../dialect/markdown/*.json")
	for _, file := range files {
		data, _ := os.ReadFile(file)
		for _, line := range strings.Split(string(data), "\n") {
			f.Add(strings.NewReplacer(`\n`, "\n", `\"`, `"`, `\\`, `\`).Replace(line))
		}
	}
	f.Fuzz(func(t *testing.T, s string) {
		html := show(s)
		if bad := dangerous.FindString(html); bad != "" {
			t.Errorf("放出了 %s：%s", bad, html)
		}
	})
}

// 越写越慢的写法，每一种都不许超过一秒。
func Test长文不慢(t *testing.T) {
	const many = 40_000
	for _, one := range []string{
		"[", "![", "[[", "*a ", "**a ", "_a", "`a``b```", "$a ", "<", "<a ", "<!--", "&", "[a](", "[a](<", "> ", "- a\n", "| a ", "|a|b|\n", "[^a]: ", "[a]: b\n",
		"~~a", "==a", "(((", "a@b", "http://a", "# a\n", "\\", "a\n", "\n", "<b>", "</b>", "***a** ", "1. a\n\n", "```\na\n", "$$\n", "[^1]", "<details>\n",
	} {
		// 机器忙的时候偶尔会卡一下，连着三次都慢才算慢。
		best := time.Hour
		for range 3 {
			start := time.Now()
			show(strings.Repeat(one, many/len(one)))
			show("| a |\n| - |\n" + strings.Repeat(one, many/len(one)))
			if best = min(best, time.Since(start)); best <= time.Second {
				break
			}
		}
		if best > time.Second {
			t.Errorf("%q 用了 %v", one, best)
		}
	}
}
