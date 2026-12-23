package dav

import (
	"fmt"
	"io/fs"
	"math/rand/v2"
	"net/url"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"
)

// binned 是回收站里的全部文件和内容，键是 `时间/原来的位置`。
func (c client) binned() map[string]string {
	c.t.Helper()
	out := map[string]string{}
	home := filepath.Join(c.folder, ".markio", "回收站")
	err := filepath.WalkDir(home, func(at string, entry fs.DirEntry, err error) error {
		if err != nil || entry.IsDir() {
			if at == home && err != nil {
				return fs.SkipAll
			}
			return err
		}
		data, err := os.ReadFile(at)
		name, _ := filepath.Rel(home, at)
		out[filepath.ToSlash(name)] = string(data)
		return err
	})
	if err != nil {
		c.t.Fatal(err)
	}
	return out
}

func (c client) expectBin(want map[string]string) {
	c.t.Helper()
	got := c.binned()
	for name, content := range want {
		if got[name] != content {
			c.t.Errorf("回收站里的 %s 是 %q，应为 %q", name, got[name], content)
		}
	}
	if len(got) != len(want) {
		c.t.Errorf("回收站里有 %v", got)
	}
}

func Test删掉的先进回收站(t *testing.T) {
	c := open(t)
	clock := time.Date(2026, 12, 23, 22, 5, 9, 0, time.FixedZone("北京", 8*3600))
	c.handler.now = func() time.Time { return clock }
	c.expect(201, "MKCOL", "书", "")
	c.expect(201, "MKCOL", "书/图", "")
	c.expect(201, "PUT", "书/甲.md", "一")
	c.expect(204, "DELETE", "书/甲.md", "")
	c.expect(404, "GET", "书/甲.md", "")
	// 时间按 UTC 写，客户端也是这样认的。
	want := map[string]string{"20261223-140509/书/甲.md": "一"}
	c.expectBin(want)

	// 同一秒里又删一次同一个名字的，往后挪一秒，两份都在。
	c.expect(201, "PUT", "书/甲.md", "二")
	c.expect(204, "DELETE", "书/甲.md", "")
	want["20261223-140510/书/甲.md"] = "二"
	c.expectBin(want)

	// 整个文件夹一起进去，空的文件夹不用留。
	c.expect(201, "PUT", "书/乙.md", "三")
	c.expect(201, "PUT", "书/图/a.png", "图")
	c.expect(201, "MKCOL", "书/空的", "")
	c.expect(204, "DELETE", "书/空的/", "")
	clock = clock.Add(time.Minute)
	c.expect(204, "DELETE", "书/", "")
	want["20261223-140609/书/乙.md"], want["20261223-140609/书/图/a.png"] = "三", "图"
	c.expectBin(want)

	// 原来是文件夹的位置后来成了文件，也放得进去。
	c.expect(201, "PUT", "书", "不是文件夹")
	for method, want := range map[string]int{"GET": 404, "DELETE": 404, "PROPFIND": 404, "MKCOL": 409, "PUT": 409} {
		c.expect(want, method, "书/里面/甲.md", "", "Depth", "0")
	}
	c.expect(204, "DELETE", "书", "")
	want["20261223-140610/书"] = "不是文件夹"
	c.expectBin(want)

	// 回收站里的再删就是真的删掉；没传完的草稿不留。
	c.expect(204, "DELETE", ".markio/回收站/20261223-140610", "")
	delete(want, "20261223-140610/书")
	c.expect(201, "PUT", drafts+"1", "半截")
	c.expect(204, "DELETE", drafts+"1", "")
	c.expect(412, "DELETE", ".markio", "", "If-Match", `"x"`)
	c.expectBin(want)
}

func Test盖掉的先留一份(t *testing.T) {
	c := open(t)
	clock := time.Date(2026, 12, 23, 1, 2, 3, 0, time.UTC)
	c.handler.now = func() time.Time { clock = clock.Add(time.Second); return clock }
	to := func(name string) string { return c.base + (&url.URL{Path: name}).EscapedPath() }
	contents := func() []string {
		out := []string{}
		for name, content := range c.binned() {
			_, place, _ := strings.Cut(name, "/")
			out = append(out, place+"："+content)
		}
		slices.Sort(out)
		return out
	}
	expect := func(want ...string) {
		t.Helper()
		if got := contents(); !slices.Equal(got, want) {
			t.Errorf("回收站里有 %v，应为 %v", got, want)
		}
	}
	// 客户端存一篇就是这样：先写到旁边，再搬过来盖上。
	c.expect(201, "PUT", "甲.md", "一")
	c.expect(201, "PUT", drafts+"1", "二")
	c.expect(204, "MOVE", drafts+"1", "", "Destination", to("甲.md"), "Overwrite", "T")
	expect("甲.md：一")
	if _, body := c.expect(200, "GET", "甲.md", ""); body != "二" {
		t.Error(body)
	}
	// 直接写上去的也一样。
	c.expect(204, "PUT", "甲.md", "三")
	expect("甲.md：一", "甲.md：二")
	// 没盖成的不留。
	c.expect(412, "PUT", "甲.md", "四", "If-Match", `"x"`)
	c.expect(201, "PUT", "乙.md", "乙")
	c.expect(412, "MOVE", "乙.md", "", "Destination", to("甲.md"), "Overwrite", "F")
	// 只是换个名字，没有盖掉谁。空的没什么可留。
	c.expect(201, "MOVE", "乙.md", "", "Destination", to("丙.md"))
	c.expect(201, "PUT", "空.md", "")
	c.expect(204, "PUT", "空.md", "有了")
	expect("甲.md：一", "甲.md：二")
	// 盖掉整个文件夹。
	c.expect(201, "MKCOL", "夹", "")
	c.expect(201, "PUT", "夹/丁.md", "丁")
	c.expect(204, "MOVE", "丙.md", "", "Destination", to("夹"), "Overwrite", "T")
	expect("夹/丁.md：丁", "甲.md：一", "甲.md：二")
	if _, body := c.expect(200, "GET", "夹", ""); body != "乙" {
		t.Error(body)
	}
	// 搬到自己上面那一级会把自己也盖掉，不许。
	c.expect(201, "MKCOL", "外", "")
	c.expect(201, "PUT", "外/里.md", "里")
	c.expect(403, "MOVE", "外/里.md", "", "Destination", to("外"), "Overwrite", "T")
	if _, body := c.expect(200, "GET", "外/里.md", ""); body != "里" {
		t.Error(body)
	}
}

// 客户端隔几秒存一次，说得出盖的是哪一版，十分钟里只留最早的那一份。
func Test连着存只留一份(t *testing.T) {
	c := open(t)
	clock := time.Date(2026, 12, 23, 1, 0, 0, 0, time.UTC)
	c.handler.now = func() time.Time { return clock }
	expect := func(want map[string]string) {
		t.Helper()
		c.expectBin(want)
	}
	c.expect(201, "PUT", "甲.md", "零")
	for step := range 5 {
		clock = clock.Add(time.Minute)
		c.expect(204, "PUT", "甲.md", fmt.Sprint(step), "If-Match", c.tag("甲.md"))
	}
	expect(map[string]string{"20261223-010100/甲.md": "零"})
	// 先写到旁边再搬过来的也一样。
	c.expect(201, "PUT", drafts+"1", "五")
	to := c.base + (&url.URL{Path: "甲.md"}).EscapedPath()
	c.expect(204, "MOVE", drafts+"1", "", "Destination", to, "Overwrite", "T", "If", "<"+to+"> (["+c.tag("甲.md")+"])")
	expect(map[string]string{"20261223-010100/甲.md": "零"})
	// 说不出是哪一版的，每次都留。
	c.expect(204, "PUT", "甲.md", "别的软件写的")
	expect(map[string]string{"20261223-010100/甲.md": "零", "20261223-010500/甲.md": "五"})
	clock = clock.Add(pause)
	c.expect(204, "PUT", "甲.md", "六", "If-Match", c.tag("甲.md"))
	expect(map[string]string{"20261223-010100/甲.md": "零", "20261223-010500/甲.md": "五", "20261223-011500/甲.md": "别的软件写的"})
	// 删掉的不管隔了多久都留。
	c.expect(204, "DELETE", "甲.md", "")
	if got := len(c.binned()); got != 4 {
		t.Errorf("回收站里有 %d 份", got)
	}
}

func Test没传完的草稿过一天清掉(t *testing.T) {
	c := open(t)
	c.expect(201, "MKCOL", "书", "")
	c.expect(201, "PUT", "书/甲.md", "一")
	for name, age := range map[string]time.Duration{"书/" + drafts + "旧": 25 * time.Hour, "书/" + drafts + "新": time.Hour, "书/旧文档.md": 1000 * time.Hour} {
		at := filepath.Join(c.folder, name)
		if err := os.WriteFile(at, []byte("一半"), 0o600); err != nil {
			t.Fatal(err)
		}
		if err := os.Chtimes(at, time.Time{}, time.Now().Add(-age)); err != nil {
			t.Fatal(err)
		}
	}
	if err := c.handler.Sweep(); err != nil {
		t.Fatal(err)
	}
	left, _ := filepath.Glob(filepath.Join(c.folder, "书", "*"))
	hidden, _ := filepath.Glob(filepath.Join(c.folder, "书", ".*"))
	if len(left) != 3 || len(hidden) != 1 || !strings.HasSuffix(hidden[0], "新") {
		t.Errorf("剩下 %v %v", left, hidden)
	}
}

func Test回收站留九十天(t *testing.T) {
	c := open(t)
	now := time.Date(2026, 12, 23, 12, 0, 0, 0, time.UTC)
	c.handler.now = func() time.Time { return now }
	put := func(day, name, content string) {
		t.Helper()
		at := filepath.Join(c.folder, ".markio", "回收站", day, name)
		if err := os.MkdirAll(filepath.Dir(at), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(at, []byte(content), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	put("20260924-115959", "书/甲.md", "过了九十天")
	put("20260924-120001", "书/甲.md", "还差两秒")
	put("别的", "书/甲.md", "不是我们放的")
	// 一直在写的那一篇，一天里会盖掉很多次，没到日子的一份都不动。
	put("20261221-080000", "书/乙.md", "刚开头")
	put("20261221-090000", "书/乙.md", "写了很长的一段")
	put("20261221-100000", "书/乙.md", "误删了一大半")
	if err := c.handler.Sweep(); err != nil {
		t.Fatal(err)
	}
	c.expectBin(map[string]string{
		"20260924-120001/书/甲.md": "还差两秒", "别的/书/甲.md": "不是我们放的",
		"20261221-080000/书/乙.md": "刚开头", "20261221-090000/书/乙.md": "写了很长的一段", "20261221-100000/书/乙.md": "误删了一大半",
	})
	// 过了日子的连文件夹一起清掉。
	left, _ := os.ReadDir(filepath.Join(c.folder, ".markio", "回收站"))
	if len(left) != 5 {
		t.Errorf("剩下 %d 个", len(left))
	}
	// 还没有回收站的时候也不出错。
	if err := open(t).handler.Sweep(); err != nil {
		t.Error(err)
	}
}

// 有的文件夹是另挂上来的一块盘，改名搬不过去，要连里面的一起抄。
func Test抄过去的一样(t *testing.T) {
	c := open(t)
	c.expect(201, "MKCOL", "书", "")
	c.expect(201, "MKCOL", "书/图", "")
	c.expect(201, "PUT", "书/甲.md", "一")
	c.expect(201, "PUT", "书/图/a.png", "图")
	tag := c.tag("书/甲.md")
	if err := c.handler.copy("书", "抄的"); err != nil {
		t.Fatal(err)
	}
	if _, body := c.expect(200, "GET", "抄的/图/a.png", ""); body != "图" {
		t.Error(body)
	}
	if got := c.tag("抄的/甲.md"); got != tag {
		t.Error("时间要照旧", got, tag)
	}
}

// 几台设备同时写、搬、删，写进去过的每一份最后都找得到：不在原处就在回收站里。
func Test写进去过的都找得到(t *testing.T) {
	c := open(t)
	for _, folder := range []string{"甲", "乙", "甲/内 层"} {
		c.expect(201, "MKCOL", folder, "")
	}
	names := []string{"甲/a.md", "甲/内 层/b 🍵.md", "乙/a.md", "乙/c.md", "甲/内 层", "丙.md", "甲", "丙"}
	var mu sync.Mutex
	stored := map[string]bool{}
	var all sync.WaitGroup
	for worker := range 8 {
		all.Go(func() {
			dice := rand.New(rand.NewPCG(7, uint64(worker)))
			pick := func() string { return names[dice.IntN(len(names))] }
			for step := range 150 {
				body := fmt.Sprintf("设备 %d 第 %d 次", worker, step)
				keep := func(status int) {
					if status >= 500 {
						t.Errorf("得到 %d", status)
					}
					if status == 201 || status == 204 {
						mu.Lock()
						stored[body] = true
						mu.Unlock()
					}
				}
				to := func(name string) string { return c.base + (&url.URL{Path: name}).EscapedPath() }
				switch dice.IntN(8) {
				case 0, 1:
					status, _, _ := c.send("PUT", pick(), body)
					keep(status)
				case 2, 3:
					// 客户端的写法：先写到旁边，再换上去。
					draft := fmt.Sprintf("%s%d-%d", drafts, worker, step)
					c.send("PUT", draft, body)
					status, _, _ := c.send("MOVE", draft, "", "Destination", to(pick()), "Overwrite", "T")
					keep(status)
					c.send("DELETE", draft, "")
				case 4, 5:
					if status, _, _ := c.send("MOVE", pick(), "", "Destination", to(pick()), "Overwrite", "T"); status >= 500 {
						t.Errorf("搬的时候得到 %d", status)
					}
				case 6:
					if status, _, _ := c.send("DELETE", pick(), ""); status >= 500 {
						t.Errorf("删的时候得到 %d", status)
					}
				case 7:
					c.send("MKCOL", pick(), "")
				}
			}
		})
	}
	all.Wait()
	found := map[string]bool{}
	err := filepath.WalkDir(c.folder, func(at string, entry fs.DirEntry, err error) error {
		if err != nil || entry.IsDir() {
			return err
		}
		if strings.HasPrefix(entry.Name(), drafts) && !strings.Contains(at, private) {
			t.Errorf("剩下了草稿 %s", at)
		}
		data, err := os.ReadFile(at)
		found[string(data)] = true
		return err
	})
	if err != nil {
		t.Fatal(err)
	}
	for body := range stored {
		if !found[body] {
			t.Errorf("%s 哪里都没有了", body)
		}
	}
	if len(stored) < 100 {
		t.Errorf("只写成了 %d 份，试不出什么", len(stored))
	}
}
