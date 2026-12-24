package web

import (
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"testing"

	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/talk"
)

func Test不让搜索引擎去的只有那几处(t *testing.T) {
	p := open(t, nil)
	rules := []string{}
	for _, line := range strings.Split(p.get(p.guest, "/robots.txt").body, "\n") {
		if rule, found := strings.CutPrefix(line, "Disallow: "); found {
			rules = append(rules, rule)
		}
	}
	// 按 RFC 9309 的规矩比：从头对起，末尾的 $ 是到此为止。
	isBlocked := func(path string) bool {
		return slices.ContainsFunc(rules, func(rule string) bool {
			if whole, found := strings.CutSuffix(rule, "$"); found {
				return path == whole
			}
			return strings.HasPrefix(path, rule)
		})
	}
	for _, path := range []string{"/ask", "/ask?q=1", "/q/abc", "/desk", "/desk/", "/desk/books", "/dav", "/dav/", "/dav/a.md", "/in", "/in?to=x", "/in/abcd-efgh", "/api/v1/site"} {
		if !isBlocked(path) {
			t.Errorf("%s 不该收", path)
		}
	}
	for _, path := range []string{"/", "/davinci/", "/desk-setup/", "/desktop/a", "/asking/", "/ask-me/", "/quotes/", "/files/a.png", "/ink/", "/in-depth/a", "/apiary/"} {
		if isBlocked(path) {
			t.Errorf("%s 被误伤了", path)
		}
	}
}

func Test坏了几份照样起得来(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md", "茶/私房话.md")
	p.publish("日记", "日记/今天.md")
	p.post(p.guest, "/ask", "text", "在吗")
	data := p.server.folder
	hash := ""
	for _, it := range p.server.shelf.Book("茶").Articles {
		if it.Path == "茶/水.md" {
			hash = it.Hash
		}
	}
	if err := os.Remove(filepath.Join(data, "public", hash[:2], hash)); err != nil {
		t.Fatal(err)
	}
	for name, content := range map[string]string{"talk/half.json": `{"id":"h`, "gaps.json": `[`, "settings.json": `{`} {
		if err := os.WriteFile(filepath.Join(data, name), []byte(content), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	reopen := func() {
		t.Helper()
		library, err := shelf.OpenLibrary(p.docs)
		if err != nil {
			t.Fatal(err)
		}
		if p.server, err = Open(library, data); err != nil {
			t.Fatal("起不来：", err)
		}
		p.http.Config.Handler = p.server.Handler()
	}
	reopen()
	if got := p.get(p.guest, "/"+url.PathEscape("茶")+"/"); !strings.Contains(got.body, "私房话") || strings.Contains(got.body, "泡茶的水") {
		t.Errorf("好的那几篇要在：%d", got.StatusCode)
	}
	if got := p.get(p.guest, "/"); strings.Contains(got.body, "坏了") || strings.Contains(got.body, "half.json") {
		t.Error("访客不该看到这些")
	}
	for _, page := range []string{"/desk/questions", "/desk/books"} {
		body := p.get(p.owner, page).body
		for _, want := range []string{"“水”", "/desk/book?folder=" + url.QueryEscape("茶"), "talk/half.json", "gaps.json.坏了-", "settings.json.坏了-"} {
			if !strings.Contains(body, want) {
				t.Errorf("%s 上没有写 %s", page, want)
			}
		}
	}
	// 更新一次那一篇就回来了，也不再提。
	p.publish("茶", "茶/水.md", "茶/私房话.md")
	if got := p.get(p.owner, "/desk/books"); strings.Contains(got.body, "“水”") {
		t.Error("好了还在说")
	}
	if got := p.get(p.guest, "/"+url.PathEscape("茶")+"/"); !strings.Contains(got.body, "泡茶的水") {
		t.Error("那一篇没有回来")
	}

	// 公开的名单整个坏了也起得来，原来的留着。
	if err := os.WriteFile(filepath.Join(data, "shelf.json"), []byte(`{"books":`), 0o600); err != nil {
		t.Fatal(err)
	}
	reopen()
	if got := p.get(p.owner, "/desk/books"); got.StatusCode != http.StatusOK || !strings.Contains(got.body, "shelf.json.坏了-") {
		t.Errorf("没有说名单坏了：%d", got.StatusCode)
	}
}

func Test标成垃圾的(t *testing.T) {
	p := open(t, nil)
	at := p.post(p.guest, "/ask", "text", "加我微信").Header.Get("Location")
	id := strings.TrimPrefix(at, "/q/")
	desk := "/desk/questions/" + id
	if got := p.get(p.owner, desk); !strings.Contains(got.body, `name="do" value="spam"`) {
		t.Fatal("没有地方标")
	}
	if got := p.post(p.owner, desk, "do", "spam"); got.Header.Get("Location") != "/desk/questions" {
		t.Errorf("标完去了 %q", got.Header.Get("Location"))
	}
	if got := p.get(p.owner, desk); !strings.Contains(got.body, "<small>垃圾，") || strings.Contains(got.body, `value="spam"`) {
		t.Error("看不出是垃圾")
	}
	// 对方看不出来，也改不回去。
	if got := p.get(p.guest, at); got.StatusCode != http.StatusOK || strings.Contains(got.body, "垃圾") {
		t.Errorf("对方看出来了：%d", got.StatusCode)
	}
	p.post(p.guest, at, "do", "solved")
	p.post(p.guest, at, "text", "在吗")
	if it := p.server.talk.Find(id); it.State != talk.Spam || p.server.talk.Waiting() != 0 {
		t.Errorf("成了 %s", it.State)
	}
	p.post(p.owner, desk, "do", "open")
	if it := p.server.talk.Find(id); it.State != talk.Waiting {
		t.Errorf("改回来是 %s", it.State)
	}
}

func Test回收站里的谁都看不到(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md", "茶/私房话.md")
	p.post(p.owner, "/desk/book", "folder", "茶", "do", "publish", "auto", "on", "doc", "茶/水.md", "doc", "茶/私房话.md")
	fresh := regexp.MustCompile(`密码</dt><dd><code>([^<]+)</code>`).FindStringSubmatch(p.post(p.owner, "/desk/devices", "name", "手机").body)
	if fresh == nil {
		t.Fatal("没有给出密码")
	}
	request, _ := http.NewRequest(http.MethodDelete, p.http.URL+"/dav/"+url.PathEscape("茶")+"/"+url.PathEscape("私房话.md"), nil)
	request.SetBasicAuth("markio", fresh[1])
	if got := p.do(p.guest, request); got.StatusCode != http.StatusNoContent {
		t.Fatalf("删不掉：%d", got.StatusCode)
	}
	kept, _ := filepath.Glob(filepath.Join(p.docs, ".markio", "回收站", "*", "茶", "私房话.md"))
	if len(kept) != 1 {
		t.Fatalf("回收站里有 %v", kept)
	}
	if err := p.server.shelf.Refresh(); err != nil {
		t.Fatal(err)
	}
	day := filepath.Base(filepath.Dir(filepath.Dir(kept[0])))
	for _, at := range []string{"/", "/茶/", "/茶/私房话", "/feed", "/sitemap.xml", "/ask?q=不给别人看", "/ask?suggest=私房", "/.markio/", "/.markio/回收站/" + day + "/茶/私房话.md", "/files/" + day + "/私房话.md"} {
		got := p.get(p.guest, at)
		body := got.body
		if _, asked, found := strings.Cut(at, "="); found {
			body = strings.ReplaceAll(body, asked, "")
		}
		if strings.Contains(body, "不给别人看") || strings.Contains(body, "私房话</") || strings.Contains(body, "回收站") {
			t.Errorf("%s 露出来了：%s", at, body)
		}
	}
	for _, at := range []string{"/desk/books", "/desk/book?folder=" + url.QueryEscape("茶"), "/desk/questions"} {
		if got := p.get(p.owner, at); strings.Contains(got.body, "回收站") {
			t.Errorf("%s 里列了回收站", at)
		}
	}
}

// 留着不公开的那一篇，按更新的时候正好不在，回来以后也不能跟着自动公开出去。
func Test留着的更新以后还是留着(t *testing.T) {
	p := open(t, library)
	secret := filepath.Join(p.docs, "茶", "私房话.md")
	content, err := os.ReadFile(secret)
	if err != nil {
		t.Fatal(err)
	}
	p.publish("茶", "茶/水.md")
	if err := os.Remove(secret); err != nil {
		t.Fatal(err)
	}
	p.post(p.owner, "/desk/book", "folder", "茶", "do", "publish", "auto", "on", "listed", "茶/水.md", "doc", "茶/水.md")
	if !p.server.shelf.Book("茶").Auto {
		t.Fatal("没有打开自动公开")
	}
	p.write("茶/私房话.md", string(content))
	if err := p.server.shelf.Refresh(); err != nil {
		t.Fatal(err)
	}
	if got := p.get(p.guest, "/"+url.PathEscape("茶")+"/"); strings.Contains(got.body, "私房话") {
		t.Error("放出去了")
	}
}

// 没发出去的话还在框里，不用重写一遍。
func Test没发出去的话还在(t *testing.T) {
	p := open(t, nil)
	at := p.post(p.guest, "/ask", "text", "在吗").Header.Get("Location")
	desk := "/desk/questions/" + strings.TrimPrefix(at, "/q/")
	const words = "写了很长的一段 <b>"
	holds := func(name string, got answer, status int, why string) {
		t.Helper()
		if got.StatusCode != status || !strings.Contains(got.body, ">写了很长的一段 &lt;b&gt;</textarea>") || !strings.Contains(got.body, why) {
			t.Errorf("%s 是 %d：%s", name, got.StatusCode, got.body)
		}
	}
	// 存问题的地方写不进去了。
	folder := filepath.Join(p.server.folder, "talk")
	if err := os.Rename(folder, folder+"-挪走的"); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(folder, nil, 0o600); err != nil {
		t.Fatal(err)
	}
	holds("访客那边存不下", p.post(p.guest, at, "text", words), http.StatusBadRequest, "没有存下来")
	holds("站主这边存不下", p.post(p.owner, desk, "text", words), http.StatusBadRequest, "没有存下来")
	for range 12 {
		p.server.asks.Take("127.0.0.1")
	}
	holds("问得太快", p.post(p.guest, at, "text", words), http.StatusTooManyRequests, "太快了")
	// 登录过期了要说一声，不能是一张白页。
	if got := p.post(p.guest, desk, "text", words); got.StatusCode != http.StatusUnauthorized || !strings.Contains(got.body, `name="password"`) {
		t.Errorf("没登录按下去是 %d：%q", got.StatusCode, got.body)
	}
}
