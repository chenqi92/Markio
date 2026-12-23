package shelf

import (
	"strings"
	"testing"

	"github.com/chenqi92/Markio/server/internal/find"
)

func (d desk) site() *Site {
	d.t.Helper()
	site, err := d.Build(d.Public(), nil, Options{Loose: "随手记"})
	if err != nil {
		d.t.Fatal(err)
	}
	return site
}

func Test网站(t *testing.T) {
	d := open(t, map[string]string{
		"手册/README.md": "# 手册\n\n先看 [[安装]]。",
		"手册/1 安装.md":   "# 安装\n\n下载以后双击打开。见 [[同步#密码]]、[[工资表]]、[内部安排](../内部/工资表.md)。\n\n![](图/a.svg)",
		"手册/进阶/同步.md":  "正文没有题目。\n\n## 密码\n\n坚果云要填应用密码，不是登录密码。",
		"手册/进阶/人.md":   "# 关于 [[工资表]]\n\n<p><a href=\"../../内部/工资表.md\">工资表</a></p>",
		"手册/图/a.svg":   `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 30 20"></svg>`,
		"内部/工资表.md":    "# 工资表\n\n一个月多少钱",
		"笔记.md":        "散着的",
	})
	d.publish("手册")
	d.publish("")
	site := d.site()
	names := []string{}
	for _, it := range site.Volumes {
		names = append(names, it.Name+" "+it.URL)
	}
	check(t, "文集", names, []string{"随手记 /notes/", "手册 /%E6%89%8B%E5%86%8C/"})
	book := site.Book("手册")
	check(t, "开头的话", book.Intro.Title, "手册")
	groups := []string{}
	for _, it := range book.Groups {
		for _, page := range it.Pages {
			groups = append(groups, it.Name+"/"+page.Title)
		}
	}
	check(t, "目录", groups, []string{"/安装", "进阶/关于 未公开的内容", "进阶/同步"})
	page, _ := book.Page("1-安装")
	for _, want := range []string{`href="/%E6%89%8B%E5%86%8C/%E5%90%8C%E6%AD%A5#密码"`, `width="30" height="20"`, `<span class="mk-unavailable">内部安排</span>`} {
		if !strings.Contains(string(page.HTML), want) {
			t.Errorf("没有 %s：%s", want, page.HTML)
		}
	}
	check(t, "下一篇", page.Next.Title, "关于 未公开的内容")
	sync, _ := book.Page("同步")
	check(t, "自己没有题目", []any{sync.HasTitle, sync.Title, sync.Contents[0].Text}, []any{false, "同步", "密码"})

	answer := site.Ask("坚果云填哪个密码")
	check(t, "答得上", answer.Match, find.Clear)
	check(t, "在哪里", []string{answer.Quotes[0].Page.Title, answer.Quotes[0].Section}, []string{"同步", "密码"})
	check(t, "没写到", site.Ask("能不能指纹解锁").Match, find.Nothing)
	check(t, "边打边找", site.Suggest("安", 5)[0].Title, "安装")

	// 不管从哪里看，都看不到没公开的名字。
	for _, book := range site.Volumes {
		for _, page := range book.all() {
			if shown := page.Title + page.Summary + string(page.HTML); strings.Contains(shown, "工资") {
				t.Errorf("%s 里有没公开的名字：%s", page.Path, shown)
			}
		}
	}
	for _, it := range site.passages {
		if strings.Contains(it.it.Text+it.it.Title+it.it.Section, "工资") {
			t.Errorf("段落里有没公开的名字：%v", it.it)
		}
	}
}
