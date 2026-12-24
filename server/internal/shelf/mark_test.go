package shelf

import (
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

const secret = "# 私房话\n\n今年的账不要给别人看，一共欠了三笔。\n\n第一笔是春天借的，说好了秋天还。\n\n第二笔还没有写借条，要补上。\n"

func (d desk) move(from, to string) {
	d.t.Helper()
	target := filepath.Join(d.folder, to)
	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		d.t.Fatal(err)
	}
	if err := os.Rename(filepath.Join(d.folder, from), target); err != nil {
		d.t.Fatal(err)
	}
}

func (d desk) refresh() {
	d.t.Helper()
	if err := d.Refresh(); err != nil {
		d.t.Fatal(err)
	}
}

func (d desk) auto(folder string) {
	d.t.Helper()
	if err := d.Set(folder, true, false); err != nil {
		d.t.Fatal(err)
	}
	d.refresh()
}

func (d desk) pages(folder string) []string {
	out := []string{}
	for _, it := range d.Book(folder).Articles {
		out = append(out, it.Path)
	}
	slices.Sort(out)
	return out
}

func Test留着的改了名还是留着(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n\n一篇平常的。", "书/私房话.md": secret})
	d.publish("书", "书/私房话.md")
	d.auto("书")
	d.move("书/私房话.md", "书/私房话 2.md")
	d.refresh()
	d.refresh()
	check(t, "只改名", d.pages("书"), []string{"书/甲.md"})
	check(t, "名单换成新名字", d.Book("书").Held, []string{"书/私房话 2.md"})

	// 改名的同时标题也改了，还多写了一句。
	d.move("书/私房话 2.md", "书/账/旧账.md")
	d.write("书/账/旧账.md", strings.Replace(secret, "私房话", "旧账", 1)+"\n第三笔不急。\n")
	d.refresh()
	d.refresh()
	check(t, "改名又改了字", d.pages("书"), []string{"书/甲.md"})

	// 先写了几天，再改名。
	d.write("书/账/旧账.md", secret+strings.Repeat("\n后来又添了一些新的记录，每天都有一点。\n", 1)+"\n春天那笔已经还清，借条也撕掉了，剩下两笔年底前要办完。\n")
	d.refresh()
	d.move("书/账/旧账.md", "书/还清了.md")
	d.refresh()
	check(t, "指纹跟着新写的走", d.pages("书"), []string{"书/甲.md"})
	check(t, "名单里只有现在的", d.Book("书").Held, []string{"书/还清了.md"})
}

func Test留着的挪到别的文集还是留着(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲", "书/私房话.md": secret, "册/乙.md": "# 乙"})
	d.publish("书", "书/私房话.md")
	d.publish("册")
	d.auto("书")
	d.auto("册")
	d.move("书/私房话.md", "册/私房话.md")
	d.refresh()
	d.refresh()
	check(t, "两边都没有", append(d.pages("书"), d.pages("册")...), []string{"书/甲.md", "册/乙.md"})
	check(t, "在新的那边留着", d.states("册")["册/私房话.md"], Held)
	// 自己勾上的照样能公开，下一趟也不会又收回去。
	d.publish("册")
	d.refresh()
	check(t, "勾上以后", d.pages("册"), []string{"册/乙.md", "册/私房话.md"})
}

func Test不像的照样自动公开(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲", "书/私房话.md": secret})
	d.publish("书", "书/私房话.md")
	d.auto("书")
	if err := os.Remove(filepath.Join(d.folder, "书/私房话.md")); err != nil {
		t.Fatal(err)
	}
	d.write("书/游记.md", "# 游记\n\n早上六点出门，山路上全是雾，走到一半才看见太阳。\n")
	d.refresh()
	check(t, "公开的", d.pages("书"), []string{"书/游记.md", "书/甲.md"})
}
