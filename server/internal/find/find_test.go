package find

import (
	"strings"
	"testing"
)

var passages = []Passage{
	{"用坚果云同步", "检查的次数", "免费版每 30 分钟最多请求 600 次，所以 Markio 隔 15 分钟才检查一次。想马上看到改动，点一下同步。"},
	{"用坚果云同步", "填哪个密码", "不是登录密码。到坚果云网页版的安全选项里新建一个应用密码，把它填进来。"},
	{"导出成 PDF", "", "打开文档，在分享里选 PDF。图片和公式都会放进去。"},
	{"Keyboard shortcuts", "", "Press Command K to open the search box. Shortcuts can be changed in Settings."},
}

func Test问题找得到段落(t *testing.T) {
	finder := New(passages)
	for question, want := range map[string]int{
		"坚果云多久检查一次":              0,
		"坚果云要填什么密码？":             1,
		"怎么导出 PDF":               2,
		"how to change shortcut": 3,
	} {
		found := finder.Find(question, 3)
		if len(found) == 0 || found[0].Passage != want {
			t.Errorf("%s 找到 %v，应为 %d", question, found, want)
		} else if Judge(found) != Clear {
			t.Errorf("%s 应该算答案：%v", question, found)
		}
	}
	for _, question := range []string{"支持指纹解锁吗", "", "？？", "怎么"} {
		if found := finder.Find(question, 3); Judge(found) != Nothing {
			t.Errorf("%q 不该有答案：%v", question, found)
		}
	}
}

func Test引用标出问到的字(t *testing.T) {
	show := func(parts []Part) string {
		var out strings.Builder
		for _, it := range parts {
			if it.IsHit {
				out.WriteString("[" + it.Text + "]")
			} else {
				out.WriteString(it.Text)
			}
		}
		return out.String()
	}
	if got := show(Quote(passages[2].Text, "怎么导出 PDF", 100)); got != "打开文档，在分享里选 [PDF]。图片和公式都会放进去。" {
		t.Error(got)
	}
	long := strings.Repeat("这一句说的是别的事情。", 20) + "想马上看到改动，点一下同步。" + strings.Repeat("后面也是别的。", 20)
	got := show(Quote(long, "怎么马上同步", 40))
	if !strings.HasPrefix(got, "…想[马上]看到改动，点一下[同步]。") {
		t.Error(got)
	}
}

func Test像不像(t *testing.T) {
	if it := Alike("坚果云专业版会多检查几次吗", "请问坚果云专业版检查次数会多一些吗"); it < .5 {
		t.Errorf("应该像：%v", it)
	}
	if it := Alike("怎么导出 PDF", "坚果云怎么填密码"); it > .1 {
		t.Errorf("不该像：%v", it)
	}
}
