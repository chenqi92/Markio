package hue

import (
	"html"
	"regexp"
	"strings"
	"testing"
	"time"
)

var tag = regexp.MustCompile(`</?span[^>]*>`)

func Test上色(t *testing.T) {
	for _, it := range []struct{ language, source, want string }{
		{"go", "return \"a // b\" // 完", `<k>return</k> <s>&#34;a // b&#34;</s> <c>// 完</c>`},
		{"python", "k, room = 0.06, 22", `k, room = <n>0.06</n>, <n>22</n>`},
		{"py", "\"\"\"一\n二\"\"\"\nx", "<s>&#34;&#34;&#34;一</s>\n<s>二&#34;&#34;&#34;</s>\nx"},
		{"bash", "echo a#b # 注", `<k>echo</k> a#b <c># 注</c>`},
		{"json", `{"a": "b", "c": true}`, `{<k>&#34;a&#34;</k>: <s>&#34;b&#34;</s>, <k>&#34;c&#34;</k>: <k>true</k>}`},
		{"yaml", "name: on the road\n  - ok: yes # 注", "<k>name</k>: on the road\n  - <k>ok</k>: <k>yes</k> <c># 注</c>"},
		{"SQL", "SELECT a FROM b -- 完", `<k>SELECT</k> a <k>FROM</k> b <c>-- 完</c>`},
		{"html", `<a href="x">字</a><!-- 完 -->`, `<k>&lt;a</k> href=<s>&#34;x&#34;</s><k>&gt;</k>字<k>&lt;/a</k><k>&gt;</k><c>&lt;!-- 完 --&gt;</c>`},
		{"rust", "fn f<'a>(x: &'a str) {}", `<k>fn</k> f&lt;&#39;a&gt;(x: &amp;&#39;a str) {}`},
		{"js", "const re = `a\n${b}`", "<k>const</k> re = <s>`a</s>\n<s>${b}`</s>"},
		{"diff", "@@ 1 @@\n-旧\n+新\n", "<k>@@ 1 @@</k>\n<del>-旧</del>\n<add>+新</add>\n"},
		{"c", "a1b2 = 0xFF;", `a1b2 = <n>0xFF</n>;`},
	} {
		got, ok := Paint(it.language, it.source)
		short := regexp.MustCompile(`<span class="syn-(\w+)">([^<]*)</span>`).ReplaceAllString(got, "<$1>$2</$1>")
		if !ok || short != it.want {
			t.Errorf("%s\n得到 %s\n应是 %s", it.language, short, it.want)
		}
	}
	if _, ok := Paint("没有这种", "x"); ok {
		t.Error("不认得的也上色了")
	}
}

// 不管写成什么样，去掉颜色以后和原文一个字不差。
func Fuzz上色(f *testing.F) {
	for name := range known {
		f.Add(name, "a \"b\\\" // # c\n'''<!-- `x` -- */ /* 1.2.3 <a b='c'")
	}
	f.Add("diff", "+a\n")
	f.Fuzz(func(t *testing.T, name, source string) {
		got, ok := Paint(name, source)
		if ok && html.UnescapeString(tag.ReplaceAllString(got, "")) != html.UnescapeString(html.EscapeString(source)) {
			t.Errorf("%s 改了原文：%q 变成 %q", name, source, got)
		}
	})
}

func Test长代码不慢(t *testing.T) {
	for name := range known {
		for _, one := range []string{`"`, `'`, "`", "<", "/*", "a ", "\\", `"""`, "<!--", "a:", "\n- "} {
			start := time.Now()
			Paint(name, strings.Repeat(one, 200000/len(one)))
			if spent := time.Since(start); spent > time.Second {
				t.Errorf("%s 的 %q 重复很多遍用了 %v", name, one, spent)
			}
		}
	}
}
