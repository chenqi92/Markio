package shelf

import (
	"fmt"
	"os"
	"path/filepath"
	"sync"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/text"
)

func Test只要文件夹名时不读内容(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲", "茶/水.md": "# 水", "node_modules/a.md": "x", "图/a.png": "x", "散的.md": "x"})
	d.publish("书")
	if err := os.RemoveAll(filepath.Join(d.folder, "书")); err != nil {
		t.Fatal(err)
	}
	volumes, err := d.Volumes()
	if err != nil {
		t.Fatal(err)
	}
	want := []string{}
	for _, it := range volumes {
		if it.Folder != "" {
			want = append(want, it.Folder)
		}
	}
	before := d.library.reads.Load()
	got, err := d.Folders()
	if err != nil {
		t.Fatal(err)
	}
	check(t, "和文集页上的一样", got, want)
	check(t, "读了几次", d.library.reads.Load()-before, 0)
}

func Test没变就整趟跳过(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n\n![](图/a.svg)", "书/图/a.svg": "<svg/>", "别的/乙.md": "# 乙"})
	refresh := func() int64 {
		t.Helper()
		before := d.library.reads.Load()
		if err := d.Refresh(); err != nil {
			t.Fatal(err)
		}
		return d.library.reads.Load() - before
	}
	d.publish("书")
	check(t, "没有自动公开的，一次都不读", refresh(), 0)
	if err := d.Set("书", true, false); err != nil {
		t.Fatal(err)
	}
	check(t, "第一趟要看清楚", refresh() > 0, true)
	check(t, "没变就不读", refresh(), 0)
	d.write("书/丙.md", "# 丙")
	check(t, "多了一篇", refresh() > 0, true)
	check(t, "更新了", len(d.Book("书").Articles), 2)
	check(t, "更新完又不读了", refresh(), 0)

	// 大小和时间都没变的改动看不出来，自己按更新时照样全读。
	at := filepath.Join(d.folder, "书/丙.md")
	info, err := os.Stat(at)
	if err != nil {
		t.Fatal(err)
	}
	d.write("书/丙.md", "# 丁")
	if err := os.Chtimes(at, info.ModTime(), info.ModTime()); err != nil {
		t.Fatal(err)
	}
	check(t, "看不出来", refresh(), 0)
	check(t, "按更新时看得出来", d.states("书")["书/丙.md"], Changed)

	// 手上的计划是旧的，公开以后还要再看一趟，不能停在旧的那一版。
	plan, err := d.Plan("书")
	if err != nil {
		t.Fatal(err)
	}
	d.write("书/甲.md", "# 甲\n\n又写了几句")
	refresh()
	if err := d.Publish(plan); err != nil {
		t.Fatal(err)
	}
	refresh()
	check(t, "还是最新的", d.states("书")["书/甲.md"], Same)
}

func Test坏了少了也建得起来(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n\n![](图/a.svg)", "书/乙.md": "# 乙", "书/丙.md": "# 丙\n\n见 [[甲]]", "书/图/a.svg": "<svg/>"})
	plan := d.publish("书")
	articles := map[string]Article{}
	for _, it := range plan.Next.Articles {
		articles[it.Path] = it
	}
	if err := os.Remove(d.blob(articles["书/甲.md"].Hash)); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(d.blob(articles["书/乙.md"].Hash), []byte("半截"), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Remove(d.blob(plan.Next.Assets[0].Hash)); err != nil {
		t.Fatal(err)
	}
	site := d.site()
	pages := []string{}
	for _, it := range site.Volumes[0].Pages {
		pages = append(pages, it.Title)
	}
	check(t, "好的那篇还在", pages, []string{"丙"})
	torn := []string{}
	for _, it := range site.Torn {
		torn = append(torn, it.Folder+"："+it.Path)
	}
	check(t, "说得出是哪几份", torn, []string{"书：书/甲.md", "书：书/乙.md", "书：书/图/a.svg"})
	check(t, "文集页上要更新", d.states("书"), map[string]State{"书/甲.md": Torn, "书/乙.md": Torn, "书/丙.md": Same})
	d.publish("书")
	site = d.site()
	check(t, "更新一次就好了", []int{len(site.Volumes[0].Pages), len(site.Torn)}, []int{3, 0})

	// 打开了自动公开的自己会好。
	if err := os.Remove(d.blob(articles["书/甲.md"].Hash)); err != nil {
		t.Fatal(err)
	}
	if err := d.Set("书", true, false); err != nil {
		t.Fatal(err)
	}
	check(t, "又坏了", len(d.site().Torn), 1)
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	check(t, "自己好了", len(d.site().Torn), 0)
}

func Test同时公开不互相踩(t *testing.T) {
	files := map[string]string{}
	for book := range 6 {
		for i := range 5 {
			files[fmt.Sprintf("书%d/%d.md", book, i)] = fmt.Sprintf("# 第 %d 本的 %d", book, i)
		}
	}
	d := open(t, files)
	d.OnChange(func() {
		if site := d.Build(d.Public(), nil, Options{}); len(site.Torn) > 0 {
			t.Error("有几份被清掉了", site.Torn)
		}
	})
	var all sync.WaitGroup
	for book := range 6 {
		all.Go(func() {
			folder := fmt.Sprintf("书%d", book)
			for round := range 6 {
				d.write(folder+"/0.md", fmt.Sprintf("# 改了 %d 次", round))
				plan, err := d.Plan(folder)
				if err != nil {
					t.Error(err)
					return
				}
				plan.Next.Auto = true
				if err := d.Publish(plan); err != nil {
					t.Error(err)
				}
				if err := d.Refresh(); err != nil {
					t.Error(err)
				}
			}
			// 收回以后，正在跑的自动更新不能又把它放出去。
			if book == 0 {
				if err := d.Withdraw(folder); err != nil {
					t.Error(err)
				}
			}
		})
	}
	all.Wait()
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	check(t, "收回的没有回来", d.Book("书0") == nil, true)
	for _, book := range d.Public() {
		for _, it := range book.Articles {
			source, err := d.Text(it.Hash)
			if err != nil || !text.IsDoc(it.Path) || source == "" {
				t.Errorf("%s 的内容没了：%v", it.Path, err)
			}
		}
	}
}

// 什么都没写的也是一篇，预览里不能少。
func Test预览里有空的那篇(t *testing.T) {
	d := open(t, map[string]string{"书/空.md": "", "书/甲.md": "# 甲"})
	plan, err := d.Plan("书")
	if err != nil {
		t.Fatal(err)
	}
	site := d.Build([]*Book{plan.Next}, plan, Options{})
	check(t, "几篇", []int{len(site.Volumes[0].Pages), len(site.Torn)}, []int{2, 0})
}

// 两本还没公开过的名字变成网址以后一样，同时公开也要分开。
func Test同时公开的地址不撞(t *testing.T) {
	d := open(t, map[string]string{"茶/水.md": "# 水", "茶!/火.md": "# 火"})
	one, err := d.Plan("茶")
	if err != nil {
		t.Fatal(err)
	}
	two, err := d.Plan("茶!")
	if err != nil {
		t.Fatal(err)
	}
	if err := d.Publish(one); err != nil {
		t.Fatal(err)
	}
	if err := d.Publish(two); err != nil {
		t.Fatal(err)
	}
	check(t, "地址", []string{d.Book("茶").Slug, d.Book("茶!").Slug}, []string{"茶", "茶-2"})
}

// 磁盘满了的时候名单存不下来，手上的也不能先变，不然以后看着没有改动，网页就一直停在旧的。
func Test名单没存成就还是原来的(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲", "茶/水.md": "# 水"})
	d.publish("书")
	d.publish("茶")
	if err := d.Set("书", true, false); err != nil {
		t.Fatal(err)
	}
	called := 0
	d.OnChange(func() { called++ })
	was := d.Public()
	// 名单的位置上放一个文件夹，换不上去。
	aside := d.file() + ".原来的"
	if err := os.Rename(d.file(), aside); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(d.file(), "占着"), 0o755); err != nil {
		t.Fatal(err)
	}
	d.write("书/乙.md", "# 乙")
	if err := d.Refresh(); err == nil {
		t.Fatal("没存成要说")
	}
	if err := d.Withdraw("茶"); err == nil {
		t.Fatal("没收回要说")
	}
	check(t, "还是原来的", d.Public(), was)
	check(t, "网页没有动", called, 0)
	if err := os.RemoveAll(d.file()); err != nil {
		t.Fatal(err)
	}
	if err := os.Rename(aside, d.file()); err != nil {
		t.Fatal(err)
	}
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	check(t, "地方空出来以后自己补上", []int{len(d.Book("书").Articles), called}, []int{2, 1})
}

// 读不到不等于删了：硬盘一时不听使唤，已经公开的那几篇不能跟着没有，地址也不能换。
func Test读不到的先照旧(t *testing.T) {
	d := open(t, map[string]string{"书/旧名.md": "# 甲\n\n![](图/a.svg) ![](图/b.svg)", "书/乙.md": "# 乙\n\n见 [[甲]]", "书/图/a.svg": "<svg/>", "书/图/b.svg": "<svg></svg>"})
	d.publish("书")
	if err := os.Rename(filepath.Join(d.folder, "书/旧名.md"), filepath.Join(d.folder, "书/甲.md")); err != nil {
		t.Fatal(err)
	}
	d.publish("书")
	if err := d.Set("书", true, false); err != nil {
		t.Fatal(err)
	}
	was := map[string]Article{}
	for _, it := range d.Book("书").Articles {
		was[it.Path] = it
	}
	at := filepath.Join(d.folder, "书/甲.md")
	if err := os.Chmod(at, 0); err != nil {
		t.Fatal(err)
	}
	if _, err := os.ReadFile(at); err == nil {
		t.Skip("什么都读得到的人试不出来")
	}
	for _, name := range []string{"a", "b"} {
		if err := os.Chmod(filepath.Join(d.folder, "书/图", name+".svg"), 0); err != nil {
			t.Fatal(err)
		}
	}
	d.write("书/丙.md", "# 丙")
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	book := d.Book("书")
	now := map[string]Article{}
	for _, it := range book.Articles {
		now[it.Path] = it
	}
	check(t, "几篇", len(now), 3)
	check(t, "读不到的那篇照旧", now["书/甲.md"], was["书/甲.md"])
	check(t, "它的图也在", len(book.Assets), 2)
	check(t, "网页上没有坏的", len(d.site().Torn), 0)
	// 自己取消勾选的，读不到也要拿下来。
	plan, err := d.PlanWith("书", []string{"书/甲.md"})
	if err != nil {
		t.Fatal(err)
	}
	check(t, "不公开的", len(plan.Next.Articles), 2)
	if err := os.Chmod(at, 0o644); err != nil {
		t.Fatal(err)
	}
	d.write("书/甲.md", "# 甲改了")
	if err := os.Chtimes(at, time.Time{}, time.Now().Add(time.Second)); err != nil {
		t.Fatal(err)
	}
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	check(t, "读得到了就跟上", d.states("书")["书/甲.md"], Same)
}

// 留着不公开的，一时读不到、不在，回来以后也还是留着的。自动公开时少记一次就放出去了。
func Test留着的回来还是留着(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲", "书/私房话.md": "# 私房话", "书/日记.md": "# 日记"})
	d.publish("书", "书/私房话.md", "书/日记.md")
	if err := d.Set("书", true, false); err != nil {
		t.Fatal(err)
	}
	refresh := func() {
		t.Helper()
		if err := d.Refresh(); err != nil {
			t.Fatal(err)
		}
	}
	unreadable, moved := filepath.Join(d.folder, "书/私房话.md"), filepath.Join(d.folder, "书/日记.md")
	if err := os.Chmod(unreadable, 0); err != nil {
		t.Fatal(err)
	}
	if err := os.Remove(moved); err != nil {
		t.Fatal(err)
	}
	d.write("书/乙.md", "# 乙")
	refresh()
	if err := os.Chmod(unreadable, 0o644); err != nil {
		t.Fatal(err)
	}
	d.write("书/日记.md", "# 日记")
	refresh()
	refresh()
	pages := []string{}
	for _, it := range d.Book("书").Articles {
		pages = append(pages, it.Path)
	}
	check(t, "公开的", pages, []string{"书/甲.md", "书/乙.md"})
	check(t, "还是留着的", d.states("书")["书/私房话.md"], Held)
}
