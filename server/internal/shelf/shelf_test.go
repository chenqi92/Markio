package shelf

import (
	"bytes"
	"encoding/json"
	"errors"
	"image"
	"image/jpeg"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"

	"github.com/chenqi92/Markio/server/internal/render"
	"github.com/chenqi92/Markio/server/internal/text"
)

type desk struct {
	*Shelf
	t      *testing.T
	folder string
}

func open(t *testing.T, files map[string]string) desk {
	t.Helper()
	folder := t.TempDir()
	library, err := OpenLibrary(filepath.Join(folder, "docs"))
	if err != nil {
		t.Fatal(err)
	}
	shelf, err := Open(library, filepath.Join(folder, "data"))
	if err != nil {
		t.Fatal(err)
	}
	d := desk{shelf, t, filepath.Join(folder, "docs")}
	for name, content := range files {
		d.write(name, content)
	}
	return d
}

func (d desk) write(name, content string) {
	d.t.Helper()
	path := filepath.Join(d.folder, name)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		d.t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		d.t.Fatal(err)
	}
}

func (d desk) publish(folder string, held ...string) *Plan {
	d.t.Helper()
	plan, err := d.PlanWith(folder, held)
	if err != nil {
		d.t.Fatal(err)
	}
	if err := d.Publish(plan); err != nil {
		d.t.Fatal(err)
	}
	return plan
}

func (d desk) states(folder string) map[string]State {
	d.t.Helper()
	plan, err := d.Plan(folder)
	if err != nil {
		d.t.Fatal(err)
	}
	out := map[string]State{}
	for _, it := range plan.Items {
		out[it.Path] = it.State
	}
	return out
}

func check[T any](t *testing.T, name string, got, want T) {
	t.Helper()
	one, _ := json.Marshal(got)
	two, _ := json.Marshal(want)
	if !bytes.Equal(one, two) {
		t.Errorf("%s\n得到 %s\n应为 %s", name, one, two)
	}
}

func Test公开的只有选中的(t *testing.T) {
	d := open(t, map[string]string{
		"手册/开始.md":     "---\ntitle: 从这里开始\nslug: start\npassword: 不该出去\n---\n# 开始\n\n见 [[同步]]、[[内部计划]]、[表](../数据/表.csv)。\n\n```server\npassword: s3cr3t\n```\n\n![图](图/a.png)\n",
		"手册/同步.md":     "# 同步\n",
		"手册/没写完.md":    "---\ndraft: true\n---\n# 草稿\n",
		"手册/留着.md":     "# 留着\n",
		"手册/图/a.png":   "不是真的图",
		"手册/图/没用到.png": "x",
		"手册/同步（冲突 iPhone 2026-12-22 1405）.md": "# 冲突\n",
		"手册/.markio/回收站/旧.md":                 "# 旧\n",
		".markio/回收站/20261222-1/手册/删了.md":     "# 删了\n",
		"数据/表.csv":   "a,b\n",
		"内部/内部计划.md": "# 计划\n",
		"散的.md":      "散着的一篇",
	})
	plan := d.publish("手册", "手册/留着.md")
	check(t, "每篇怎么样", func() map[string]State {
		out := map[string]State{}
		for _, it := range plan.Items {
			out[it.Path] = it.State
		}
		return out
	}(), map[string]State{"手册/开始.md": Fresh, "手册/同步.md": Fresh, "手册/没写完.md": Draft, "手册/留着.md": Held})
	check(t, "没公开的链接", plan.Lost, []Lost{{"从这里开始", 1}})
	check(t, "图片", len(plan.Pictures()), 1)
	check(t, "附件", plan.Attachments()[0].Path, "数据/表.csv")

	book := d.Public()[0]
	slugs := []string{}
	for _, it := range book.Articles {
		slugs = append(slugs, it.Slug)
		if it.Slug == "start" {
			source, err := d.Text(it.Hash)
			if err != nil {
				t.Fatal(err)
			}
			for _, secret := range []string{"s3cr3t", "不该出去", "slug", "```"} {
				if strings.Contains(source, secret) {
					t.Errorf("抄出去的里面有 %s：%s", secret, source)
				}
			}
			check(t, "链接", it.Links, map[string]string{"同步": "手册/同步.md", "内部计划": "内部/内部计划.md", "../数据/表.csv": "数据/表.csv", "图/a.png": "手册/图/a.png"})
		}
	}
	slices.Sort(slugs)
	check(t, "地址", slugs, []string{"start", "同步"})
}

func Test改了以后要更新才出去(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n一", "书/乙.md": "# 乙", "书/丙.md": "# 丙"})
	called := 0
	d.OnChange(func() { called++ })
	d.publish("书")
	first := d.Public()[0]
	check(t, "公开以后没有改动", d.states("书"), map[string]State{"书/甲.md": Same, "书/乙.md": Same, "书/丙.md": Same})

	d.write("书/甲.md", "# 甲\n二")
	if err := os.Rename(filepath.Join(d.folder, "书/乙.md"), filepath.Join(d.folder, "书/新乙.md")); err != nil {
		t.Fatal(err)
	}
	if err := os.Remove(filepath.Join(d.folder, "书/丙.md")); err != nil {
		t.Fatal(err)
	}
	d.write("书/丁.md", "# 丁")
	check(t, "改动", d.states("书"), map[string]State{"书/甲.md": Changed, "书/新乙.md": Changed, "书/丁.md": Fresh, "书/丙.md": Gone})
	check(t, "没更新前还是原来的", d.Public()[0], first)

	d.publish("书")
	names := map[string]string{}
	for _, it := range d.Public()[0].Articles {
		names[it.Path] = it.Slug
	}
	check(t, "改名以后地址不变", names, map[string]string{"书/甲.md": "甲", "书/新乙.md": "乙", "书/丁.md": "丁"})
	blobs, _ := filepath.Glob(filepath.Join(d.Shelf.folder, "public", "*", "*"))
	check(t, "没用的清掉了", len(blobs), 3)

	again, err := Open(d.Library(), d.Shelf.folder)
	if err != nil {
		t.Fatal(err)
	}
	check(t, "重开还在", again.Public(), d.Public())
	if err := d.Withdraw("书"); err != nil {
		t.Fatal(err)
	}
	blobs, _ = filepath.Glob(filepath.Join(d.Shelf.folder, "public", "*", "*"))
	check(t, "撤下就都没有了", len(blobs)+len(d.Public()), 0)
	check(t, "每次都叫了", called, 3)
}

func Test自动公开(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲", "别的/乙.md": "# 乙"})
	d.publish("书")
	d.publish("别的")
	if err := d.Set("书", true, false); err != nil {
		t.Fatal(err)
	}
	d.write("书/丙.md", "# 丙")
	d.write("别的/丁.md", "# 丁")
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	counts := map[string]int{}
	for _, it := range d.Public() {
		counts[it.Folder] = len(it.Articles)
	}
	check(t, "只有打开的那本跟着变", counts, map[string]int{"书": 2, "别的": 1})
	// 磁盘没挂上时整个文件夹是空的，网页不能跟着空。
	if err := os.RemoveAll(filepath.Join(d.folder, "书")); err != nil {
		t.Fatal(err)
	}
	if err := d.Refresh(); err != nil {
		t.Fatal(err)
	}
	check(t, "还在", len(d.Book("书").Articles), 2)
}

func Test地址(t *testing.T) {
	d := open(t, map[string]string{
		"desk/Hello World!.md": "x", "desk/a/安装.md": "x", "desk/b/安装.md": "x", "desk/c/安装.md": "---\nslug: Set Up/2\n---\nx", "desk/🍵.md": "x",
	})
	d.publish("desk")
	book := d.Public()[0]
	check(t, "不和网站自己的撞", book.Slug, "desk-2")
	slugs := map[string]string{}
	for _, it := range book.Articles {
		slugs[it.Path] = it.Slug
	}
	check(t, "每篇", slugs, map[string]string{"desk/Hello World!.md": "hello-world", "desk/a/安装.md": "安装", "desk/b/安装.md": "b-安装", "desk/c/安装.md": "set-up-2", "desk/🍵.md": "p"})

	d.write("desk/Hello World!.md", "---\nslug: hi\n---\nx")
	d.publish("desk")
	for _, it := range d.Public()[0].Articles {
		if it.Path == "desk/Hello World!.md" {
			check(t, "换了地址", []any{it.Slug, it.Former}, []any{"hi", []string{"hello-world"}})
		}
	}
}

func Test先后(t *testing.T) {
	names := []string{"第十章", "第二章", "第一章", "第二十一章", "10 附录", "9 索引", "阿", "八", "b", "A"}
	slices.SortFunc(names, byName())
	check(t, "先后", names, []string{"第一章", "第二章", "9 索引", "第十章", "10 附录", "第二十一章", "A", "b", "阿", "八"})
}

func Test照片里的地点去掉(t *testing.T) {
	var picture bytes.Buffer
	if err := jpeg.Encode(&picture, image.NewGray(image.Rect(0, 0, 40, 20)), nil); err != nil {
		t.Fatal(err)
	}
	plain := picture.Bytes()
	// 方向是 6，后面跟着一段假的地点。
	extra := exifWith(6)
	extra = append(extra, "GPS 31.2304N 121.4737E"...)
	extra[2], extra[3] = byte((len(extra)-2)>>8), byte(len(extra)-2)
	photo := slices.Concat(plain[:2], extra, []byte("\xFF\xFE\x00\x07Apple"), plain[2:])
	cleaned := cleanPicture(photo)
	if bytes.Contains(cleaned, []byte("GPS")) || bytes.Contains(cleaned, []byte("Apple")) {
		t.Error("地点还在")
	}
	check(t, "方向还在", orientation(cleaned), 6)
	width, height := pictureSize(cleaned)
	check(t, "转过来的大小", []int{width, height}, []int{20, 40})
	if _, err := jpeg.Decode(bytes.NewReader(cleaned)); err != nil {
		t.Error(err)
	}
	check(t, "没有附带信息的不变", cleanPicture(plain), plain)
	width, height = pictureSize([]byte(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 -12.5 640 480.4" width="640">`))
	check(t, "手写的大小", []int{width, height}, []int{640, 480})
}

// 去掉属性和账号块以后，网页上看到的要和去掉之前一样。
func Test去掉的只有不公开的(t *testing.T) {
	files, _ := filepath.Glob("../../../dialect/markdown/*.json")
	for _, file := range files {
		data, err := os.ReadFile(file)
		if err != nil {
			t.Fatal(err)
		}
		var suite struct {
			Cases []struct{ Name, Text string }
		}
		if err := json.Unmarshal(data, &suite); err != nil {
			t.Fatal(err)
		}
		options := render.Options{Public: true, Resolve: func(_ text.LinkKind, target, _ string) render.Address { return render.Address{URL: "/" + target} }}
		show := func(source string) string {
			doc := text.Parse(source)
			return render.Render(doc, doc.Analyze(), options).HTML
		}
		for _, it := range suite.Cases {
			if got, want := show(cleanDoc(text.Parse(it.Text))), show(it.Text); strings.TrimSpace(got) != strings.TrimSpace(want) {
				t.Errorf("%s：%s\n得到 %s\n应为 %s", filepath.Base(file), it.Name, got, want)
			}
		}
	}
}

func Test只公开一篇别的不动(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n\n甲的第一版。\n", "书/乙.md": "# 乙\n\n乙的第一版。\n", "书/丙.md": "# 丙\n\n还没写完。\n"})
	note := func(path string, isPublic bool) {
		t.Helper()
		plan, err := d.PlanNote(path, isPublic)
		if err == nil {
			err = d.Publish(plan)
		}
		if err != nil {
			t.Fatal(path, err)
		}
	}
	shown := func() string {
		var out []string
		for _, book := range d.Build(d.Public(), nil, Options{}).Volumes {
			for _, page := range book.Pages {
				out = append(out, string(page.HTML))
			}
		}
		return strings.Join(out, "")
	}
	note("书/甲.md", true)
	if got := d.Book("书"); len(got.Articles) != 1 || len(got.Held) != 2 || len(got.Marks) != 2 {
		t.Fatalf("公开一篇以后是 %+v", got)
	}
	note("书/乙.md", true)
	// 改了两篇，只更新一篇。
	d.write("书/甲.md", "# 甲\n\n甲的第二版。\n")
	d.write("书/乙.md", "# 乙\n\n乙的第二版。\n")
	note("书/乙.md", true)
	if got := shown(); !strings.Contains(got, "甲的第一版") || !strings.Contains(got, "乙的第二版") || strings.Contains(got, "还没写完") {
		t.Errorf("公开的是 %s", got)
	}
	// 新写的不会被当成留着的，也不会跟着出去。
	d.write("书/丁.md", "# 丁\n\n刚写的。\n")
	note("书/甲.md", false)
	if got := shown(); strings.Contains(got, "甲的") || strings.Contains(got, "刚写的") || !strings.Contains(got, "乙的第二版") {
		t.Errorf("收回一篇以后是 %s", got)
	}
	if got := d.Book("书"); !slices.Equal(slices.Sorted(slices.Values(got.Held)), []string{"书/丙.md", "书/甲.md"}) {
		t.Errorf("留着的是 %v", got.Held)
	}
	for _, path := range []string{"书/没有.md", "没有/甲.md"} {
		if _, err := d.PlanNote(path, true); !errors.Is(err, ErrNoDoc) {
			t.Errorf("%s：%v", path, err)
		}
	}
	d.write("书/戊.md", "---\ndraft: true\n---\n# 戊\n")
	if _, err := d.PlanNote("书/戊.md", true); !errors.Is(err, ErrNoDoc) {
		t.Errorf("写着不公开的：%v", err)
	}
}

func Test抄走的时候不清旧的(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n\n第一版。\n"})
	publish := func() {
		t.Helper()
		plan, err := d.Plan("书")
		if err == nil {
			err = d.Publish(plan)
		}
		if err != nil {
			t.Fatal(err)
		}
	}
	publish()
	old := d.Book("书").Articles[0].Hash
	release := d.Pin()
	d.write("书/甲.md", "# 甲\n\n第二版。\n")
	publish()
	if _, err := d.Text(old); err != nil {
		t.Error("还在抄就清掉了：", err)
	}
	release()
	release()
	if _, err := d.Text(old); err == nil {
		t.Error("抄完了没有清")
	}
}

func Test没变的不重新读一遍(t *testing.T) {
	d := open(t, map[string]string{"书/甲.md": "# 甲\n\n第一版。\n"})
	plan, err := d.Plan("书")
	if err == nil {
		err = d.Publish(plan)
	}
	if err != nil {
		t.Fatal(err)
	}
	changes := func() int {
		t.Helper()
		out, err := d.Volumes()
		if err != nil || len(out) != 1 {
			t.Fatal(out, err)
		}
		return out[0].Changes
	}
	changes()
	before := d.Library().reads.Load()
	if changes() != 0 || d.Library().reads.Load() != before {
		t.Error("什么都没变，又读了一遍")
	}
	d.write("书/甲.md", "# 甲\n\n第二版，长一些。\n")
	if changes() != 1 {
		t.Error("改过了没看出来")
	}
	if err := d.Set("书", false, true); err != nil {
		t.Fatal(err)
	}
	if out, _ := d.Volumes(); !out[0].Book.Few {
		t.Error("给谁看改了，名单还是旧的")
	}
}
