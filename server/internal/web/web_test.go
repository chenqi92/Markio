package web

import (
	"compress/gzip"
	"fmt"
	"io"
	"net/http"
	"net/http/cookiejar"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/keys"
	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/skin"
)

const password = "一串足够长的登录密码"

type place struct {
	t      *testing.T
	docs   string
	server *Server
	http   *httptest.Server
	// owner 登录了，guest 没有。
	owner, guest *http.Client
}

func open(t *testing.T, docs map[string]string) *place {
	t.Helper()
	folder := t.TempDir()
	p := &place{t: t, docs: filepath.Join(folder, "docs")}
	for name, content := range docs {
		p.write(name, content)
	}
	library, err := shelf.OpenLibrary(p.docs)
	if err != nil {
		t.Fatal(err)
	}
	if p.server, err = Open(library, filepath.Join(folder, "data")); err != nil {
		t.Fatal(err)
	}
	p.http = httptest.NewServer(p.server.Handler())
	t.Cleanup(p.http.Close)
	jar, _ := cookiejar.New(nil)
	stay := func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }
	p.owner, p.guest = &http.Client{Jar: jar, CheckRedirect: stay}, &http.Client{CheckRedirect: stay}
	if got := p.post(p.owner, "/desk/in", "code", p.server.SetupCode(), "password", password); got.StatusCode != http.StatusSeeOther {
		t.Fatalf("设不上密码：%d", got.StatusCode)
	}
	return p
}

func (p *place) write(name, content string) {
	p.t.Helper()
	at := filepath.Join(p.docs, filepath.FromSlash(name))
	if err := os.MkdirAll(filepath.Dir(at), 0o755); err != nil {
		p.t.Fatal(err)
	}
	if err := os.WriteFile(at, []byte(content), 0o600); err != nil {
		p.t.Fatal(err)
	}
}

type answer struct {
	*http.Response
	body string
}

func (p *place) do(who *http.Client, request *http.Request) answer {
	p.t.Helper()
	got, err := who.Do(request)
	if err != nil {
		p.t.Fatal(err)
	}
	defer got.Body.Close()
	body, err := io.ReadAll(got.Body)
	if err != nil {
		p.t.Fatal(err)
	}
	return answer{got, string(body)}
}

func (p *place) get(who *http.Client, path string) answer {
	p.t.Helper()
	request, err := http.NewRequest(http.MethodGet, p.http.URL+path, nil)
	if err != nil {
		p.t.Fatal(err)
	}
	return p.do(who, request)
}

func (p *place) post(who *http.Client, path string, fields ...string) answer {
	p.t.Helper()
	form := url.Values{}
	for i := 0; i < len(fields); i += 2 {
		form.Add(fields[i], fields[i+1])
	}
	request, err := http.NewRequest(http.MethodPost, p.http.URL+path, strings.NewReader(form.Encode()))
	if err != nil {
		p.t.Fatal(err)
	}
	request.Header.Set("Content-Type", "application/x-www-form-urlencoded")
	return p.do(who, request)
}

func (p *place) publish(folder string, docs ...string) {
	p.t.Helper()
	fields := []string{"folder", folder, "do", "publish"}
	for _, it := range docs {
		fields = append(fields, "doc", it)
	}
	if got := p.post(p.owner, "/desk/book", fields...); got.StatusCode != http.StatusSeeOther {
		p.t.Fatalf("公开不了：%d %s", got.StatusCode, got.body)
	}
}

var library = map[string]string{
	"茶/水.md":      "# 泡茶的水\n\n水温八十五度正好。见 [[私房话]]。\n\n![图](图/a.svg)\n",
	"茶/私房话.md":    "# 私房话\n\n这句不给别人看。\n",
	"茶/图/a.svg":   `<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>`,
	"茶/图/没用到.svg": `<svg xmlns="http://www.w3.org/2000/svg"/>`,
	"日记/今天.md":    "# 今天\n\n日记里的话。\n",
}

func Test没公开的谁都看不到(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	secrets := regexp.MustCompile(`私房话|不给别人看|日记|今天的话|没用到`)
	if got := p.get(p.guest, "/茶/水"); got.StatusCode != http.StatusOK && got.StatusCode != http.StatusMovedPermanently {
		t.Fatalf("公开了的打不开：%d", got.StatusCode)
	}
	page := p.server.all().Volumes[0].Pages[0]
	for _, at := range []string{"/", "/茶/", page.URL, "/feed", "/sitemap.xml", "/robots.txt", "/ask?q=私房", "/ask?q=日记里的话", "/ask?suggest=私"} {
		got := p.get(p.guest, at)
		// 问的字会照样写回框里，不算。
		body := got.body
		if _, asked, found := strings.Cut(at, "="); found {
			body = strings.ReplaceAll(body, asked, "")
		}
		if got.StatusCode != http.StatusOK {
			t.Errorf("%s 是 %d", at, got.StatusCode)
		}
		if at != page.URL && secrets.MatchString(body) {
			t.Errorf("%s 露出了没公开的：%s", at, secrets.FindString(body))
		}
	}
	// 文章里写着的字自然看得到，但是不能有地址。
	if got := p.get(p.guest, page.URL); strings.Contains(got.body, "不给别人看") || strings.Contains(got.body, `私房话</a>`) {
		t.Error("指到没公开的文章的链接还在")
	}
	for _, at := range []string{"/日记/", "/茶/私房话", "/desk/try/", "/files/../data/keys.json", "/files/0123/keys.json", "/茶/水.md", "/茶/图/a.svg"} {
		if got := p.get(p.guest, at); got.StatusCode == http.StatusOK || secrets.MatchString(strings.ReplaceAll(got.body, at, "")) {
			t.Errorf("%s 不该打得开：%d", at, got.StatusCode)
		}
	}
	// 收回以后马上打不开。
	if got := p.post(p.owner, "/desk/book", "folder", "茶", "do", "withdraw"); got.StatusCode != http.StatusSeeOther {
		t.Fatal(got.StatusCode)
	}
	if got := p.get(p.guest, page.URL); got.StatusCode != http.StatusNotFound {
		t.Errorf("收回以后还是 %d", got.StatusCode)
	}
}

func Test后来写的不跟着公开(t *testing.T) {
	p := open(t, library)
	// 表单打开以后别的设备又同步来一篇，表上没有它。
	p.write("茶/刚写的.md", "# 刚写的\n\n还没想好。\n")
	if got := p.post(p.owner, "/desk/book", "folder", "茶", "do", "publish", "listed", "茶/水.md", "listed", "茶/私房话.md", "doc", "茶/水.md"); got.StatusCode != http.StatusSeeOther {
		t.Fatal(got.StatusCode)
	}
	if pages := p.server.all().Volumes[0].Pages; len(pages) != 1 || pages[0].Title != "泡茶的水" {
		t.Errorf("公开了 %d 篇", len(pages))
	}
}

func Test管理的地方要登录(t *testing.T) {
	p := open(t, library)
	for _, at := range []string{"/desk", "/desk/", "/desk/questions", "/desk/gaps", "/desk/books", "/desk/book?folder=茶", "/desk/look", "/desk/devices", "/desk/try/", "/desk/try/茶/", "/desk/set", "/desk/set/answers", "/desk/set/alerts", "/desk/set/people", "/desk/set/backup", "/desk/set/state", "/desk/open"} {
		got := p.get(p.guest, at)
		if got.StatusCode != http.StatusSeeOther || !strings.HasPrefix(got.Header.Get("Location"), "/desk/in") {
			t.Errorf("没登录 %s 是 %d %s", at, got.StatusCode, got.Header.Get("Location"))
		}
		if got := p.get(p.owner, at); got.StatusCode >= 400 {
			t.Errorf("登录了 %s 是 %d", at, got.StatusCode)
		}
	}
	for _, at := range []string{"/desk/book", "/desk/look", "/desk/devices", "/desk/password", "/desk/gaps", "/desk/questions/x", "/desk/out", "/desk/set/answers", "/desk/set/alerts", "/desk/set/people", "/desk/set/backup", "/desk/set/backup/download"} {
		if got := p.post(p.guest, at, "do", "publish", "folder", "茶"); got.StatusCode != http.StatusUnauthorized {
			t.Errorf("没登录也能按 %s：%d", at, got.StatusCode)
		}
	}
	if len(p.server.shelf.Public()) != 0 {
		t.Error("没登录也公开了")
	}
	// 码只能用一次。
	if got := p.post(p.guest, "/desk/in", "code", "whatever", "password", "另一串密码哦哦"); got.StatusCode != http.StatusForbidden {
		t.Errorf("设过密码还能再设：%d", got.StatusCode)
	}
	got := p.post(p.owner, "/desk/in", "password", password)
	cookie := got.Header.Get("Set-Cookie")
	if !strings.Contains(cookie, "HttpOnly") || !strings.Contains(cookie, "SameSite=Lax") || !strings.Contains(cookie, "Path=/desk") {
		t.Errorf("登录的凭据：%s", cookie)
	}
	p.post(p.owner, "/desk/out")
	if got := p.get(p.owner, "/desk/books"); got.StatusCode != http.StatusSeeOther {
		t.Errorf("退出以后还是 %d", got.StatusCode)
	}
}

func Test登录以后只去自己的页面(t *testing.T) {
	p := open(t, nil)
	for to, want := range map[string]string{
		"/desk/books": "/desk/books", "/desk/book?folder=a": "/desk/book?folder=a", "//evil.example": "/desk/", "https://evil.example/": "/desk/",
		`/desk/\evil`: "/desk/", "/desk/in?to=x": "/desk/", "": "/desk/", "/desk/\r\nSet-Cookie: a=b": "/desk/",
	} {
		if got := p.post(p.guest, "/desk/in", "password", password, "to", to); got.Header.Get("Location") != want {
			t.Errorf("%q 去了 %q", to, got.Header.Get("Location"))
		}
		p.server.logins = keys.NewLimit(8, time.Minute)
	}
}

func Test别的网站按不了按钮(t *testing.T) {
	p := open(t, library)
	for _, headers := range []map[string]string{{"Sec-Fetch-Site": "cross-site"}, {"Sec-Fetch-Site": "same-site"}, {"Origin": "https://evil.example"}} {
		request, _ := http.NewRequest(http.MethodPost, p.http.URL+"/desk/book", strings.NewReader("folder=茶&do=publish&doc=茶/水.md"))
		request.Header.Set("Content-Type", "application/x-www-form-urlencoded")
		for name, value := range headers {
			request.Header.Set(name, value)
		}
		if got := p.do(p.owner, request); got.StatusCode != http.StatusForbidden {
			t.Errorf("%v 是 %d", headers, got.StatusCode)
		}
	}
	if len(p.server.shelf.Public()) != 0 {
		t.Error("还是公开了")
	}
}

func Test提问和回复(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	got := p.post(p.guest, "/ask", "text", "<b>墨水屏</b>能用吗？")
	at := got.Header.Get("Location")
	if got.StatusCode != http.StatusSeeOther || !regexp.MustCompile(`^/q/[0-9a-z]{24}$`).MatchString(at) {
		t.Fatalf("%d %q", got.StatusCode, at)
	}
	page := p.get(p.guest, at)
	if !strings.Contains(page.body, "&lt;b&gt;墨水屏") || strings.Contains(page.body, "<b>墨水屏") {
		t.Error("访客写的标签没有当成普通的字")
	}
	if !strings.Contains(page.body, `content="noindex"`) || !strings.Contains(page.body, `name="referrer" content="same-origin"`) {
		t.Error("私人的地址可能传出去")
	}
	desk := "/desk/questions/" + strings.TrimPrefix(at, "/q/")
	if got := p.get(p.owner, desk); !strings.Contains(got.body, "墨水屏") {
		t.Error("站主看不到")
	}
	p.post(p.owner, desk, "text", "能用，见 [[泡茶的水]] 和 [[私房话]]。<script>alert(1)</script>")
	page = p.get(p.guest, at)
	book := p.server.all().Volumes[0]
	if !strings.Contains(page.body, `href="`+book.Pages[0].URL+`"`) {
		t.Error("回复里的链接不对")
	}
	if strings.Contains(page.body, "<script>alert") {
		t.Error("回复里能写脚本")
	}
	if got := p.get(p.guest, "/q/"+strings.Repeat("a", 24)); got.StatusCode != http.StatusNotFound {
		t.Errorf("猜的地址是 %d", got.StatusCode)
	}
	// 写成文章：是草稿，不会自己公开。
	if got := p.post(p.owner, desk, "do", "write", "folder", "茶"); got.StatusCode != http.StatusSeeOther {
		t.Fatal(got.StatusCode)
	}
	names, _ := filepath.Glob(filepath.Join(p.docs, "茶", "*墨水屏*.md"))
	if len(names) != 1 {
		t.Fatalf("写成了 %v", names)
	}
	if data, _ := os.ReadFile(names[0]); !strings.HasPrefix(string(data), "---\ndraft: true\n---\n") || !strings.Contains(string(data), "能用") {
		t.Errorf("草稿是 %s", data)
	}
	// 只认库里有的文件夹。
	if got := p.post(p.owner, "/desk/gaps", "do", "write", "folder", "../外面", "question", "随便"); got.StatusCode != http.StatusSeeOther {
		t.Fatal(got.StatusCode)
	}
	if _, err := os.Stat(filepath.Join(p.docs, "随便.md")); err != nil {
		t.Error("没有写在库的最外面：", err)
	}
	p.post(p.owner, desk, "do", "remove")
	if got := p.get(p.guest, at); got.StatusCode != http.StatusNotFound {
		t.Errorf("删掉以后是 %d", got.StatusCode)
	}
}

func Test问得太快会停一停(t *testing.T) {
	p := open(t, nil)
	last := 0
	for range 14 {
		last = p.post(p.guest, "/ask", "text", "又来问").StatusCode
	}
	if last != http.StatusTooManyRequests {
		t.Errorf("一直能问：%d", last)
	}
	for range 10 {
		last = p.post(p.guest, "/desk/in", "password", "猜一个密码看看").StatusCode
	}
	if last != http.StatusTooManyRequests {
		t.Errorf("一直能猜密码：%d", last)
	}
	if got := p.post(p.guest, "/ask", "text", "机器", "url", "http://spam.example"); got.Header.Get("Location") != "/" {
		t.Error("机器填的也收了")
	}
	if err := p.server.change(func(it *Settings) { it.Closed = true }); err != nil {
		t.Fatal(err)
	}
	if got := p.post(p.guest, "/ask", "text", "关了还能问吗"); got.StatusCode != http.StatusNotFound {
		t.Errorf("关了以后是 %d", got.StatusCode)
	}
	if got := p.get(p.guest, "/ask"); strings.Contains(got.body, "<textarea") {
		t.Error("关了以后还有提问的框")
	}
}

func Test缺口只记自己网页上问的(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	p.get(p.guest, "/ask?q=爬虫带来的词")
	request, _ := http.NewRequest(http.MethodGet, p.http.URL+"/ask?q="+url.QueryEscape("怎么洗紫砂壶"), nil)
	request.Header.Set("Referer", p.http.URL+"/")
	p.do(p.guest, request)
	if gaps := p.server.talk.Gaps(); len(gaps) != 1 || gaps[0].Question != "怎么洗紫砂壶" {
		t.Errorf("记下了 %v", gaps)
	}
}

func Test先看看只有站主能看(t *testing.T) {
	p := open(t, library)
	got := p.post(p.owner, "/desk/book", "folder", "茶", "do", "try", "doc", "茶/水.md")
	at := got.Header.Get("Location")
	if !strings.HasPrefix(at, "/desk/try/") {
		t.Fatal(at)
	}
	if got := p.get(p.owner, at); got.StatusCode != http.StatusOK || !strings.Contains(got.body, "泡茶的水") || strings.Contains(got.body, "私房话") {
		t.Errorf("预览不对：%d", got.StatusCode)
	}
	picture := regexp.MustCompile(`src="(/desk/try/files/[^"]+)"`)
	page := p.get(p.owner, p.server.preview.site.Volumes[0].Pages[0].URL)
	found := picture.FindStringSubmatch(page.body)
	if found == nil {
		t.Fatal("预览里没有图")
	}
	if got := p.get(p.owner, found[1]); got.StatusCode != http.StatusOK || got.Header.Get("Cache-Control") != "no-store" {
		t.Errorf("预览的图是 %d %s", got.StatusCode, got.Header.Get("Cache-Control"))
	}
	if got := p.get(p.owner, "/desk/try/ask?q=水温"); !strings.Contains(got.body, "八十五度") || strings.Contains(got.body, "<textarea") {
		t.Error("预览里搜不到，或者能提问")
	}
	if got := p.get(p.guest, "/"); strings.Contains(got.body, "泡茶") {
		t.Error("预览就公开了")
	}
	if got := p.get(p.guest, found[1]); got.StatusCode == http.StatusOK {
		t.Error("访客看得到预览的图")
	}
}

func Test同步要用设备密码(t *testing.T) {
	p := open(t, library)
	got := p.post(p.owner, "/desk/devices", "name", "我的手机")
	fresh := regexp.MustCompile(`密码</dt><dd><code>([^<]+)</code>`).FindStringSubmatch(got.body)
	if fresh == nil {
		t.Fatal("没有给出密码")
	}
	if got := p.get(p.owner, "/desk/devices"); strings.Contains(got.body, fresh[1]) {
		t.Error("密码还能再看到")
	}
	try := func(method, at, secret, body string) answer {
		request, _ := http.NewRequest(method, p.http.URL+at, strings.NewReader(body))
		request.Header.Set("Depth", "1")
		if secret != "" {
			request.SetBasicAuth("随便什么名字", secret)
		}
		return p.do(p.guest, request)
	}
	if got := try("PROPFIND", "/dav/", "", ""); got.StatusCode != http.StatusUnauthorized || !strings.HasPrefix(got.Header.Get("WWW-Authenticate"), "Basic") {
		t.Errorf("没给密码是 %d", got.StatusCode)
	}
	for _, wrong := range []string{"猜的", password} {
		if got := try("PROPFIND", "/dav/", wrong, ""); got.StatusCode != http.StatusUnauthorized {
			t.Errorf("用 %q 进去了：%d", wrong, got.StatusCode)
		}
	}
	if got := try("PROPFIND", "/dav/", fresh[1], ""); got.StatusCode != http.StatusMultiStatus {
		t.Errorf("设备密码是 %d", got.StatusCode)
	}
	if got := try(http.MethodPut, "/dav/茶/新来的.md", fresh[1], "# 新来的\n"); got.StatusCode != http.StatusCreated {
		t.Errorf("放不进去：%d", got.StatusCode)
	}
	if data, _ := os.ReadFile(filepath.Join(p.docs, "茶", "新来的.md")); string(data) != "# 新来的\n" {
		t.Error("库里没有新来的")
	}
	select {
	case <-p.server.stirred:
	default:
		t.Error("库变了没有人知道")
	}
	// 收回以后马上进不去。
	device := p.server.keys.Devices()[0]
	p.post(p.owner, "/desk/devices", "remove", device.ID)
	if got := try("PROPFIND", "/dav/", fresh[1], ""); got.StatusCode != http.StatusUnauthorized {
		t.Errorf("收回以后是 %d", got.StatusCode)
	}
}

func Test每套主题的每一页(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	p.publish("日记", "日记/今天.md")
	at := p.post(p.guest, "/ask", "text", "在吗").Header.Get("Location")
	// 页面上不许有写在标签里的样式和脚本，浏览器会照着规矩拦下来。
	inline := regexp.MustCompile(`(?i)<style|\sstyle\s*=|<script>|\son[a-z]+\s*=\s*"|javascript:`)
	for _, one := range skin.All() {
		if got := p.post(p.owner, "/desk/look", "name", "茶馆", "loose", "散页", "skin", one.ID, "open", "on"); got.StatusCode != http.StatusSeeOther {
			t.Fatal(got.StatusCode)
		}
		for _, path := range []string{"/", "/茶/", p.server.all().Volumes[0].Pages[0].URL, "/ask?q=水温", at, "/没有这一页", "/desk/questions", "/desk/gaps", "/desk/books", "/desk/book?folder=茶", "/desk/look", "/desk/devices", "/desk/in", "/in", "/desk/set/answers", "/desk/set/alerts", "/desk/set/people", "/desk/set/backup", "/desk/set/state"} {
			got := p.get(p.owner, path)
			if got.StatusCode != http.StatusOK && path != "/没有这一页" {
				t.Errorf("%s 的 %s 是 %d", one.ID, path, got.StatusCode)
			}
			if !strings.Contains(got.body, `data-skin="`+one.ID+`"`) || !strings.HasSuffix(strings.TrimSpace(got.body), "</html>") {
				t.Errorf("%s 的 %s 不完整", one.ID, path)
			}
			if bad := inline.FindString(got.body); bad != "" {
				t.Errorf("%s 的 %s 里有 %q", one.ID, path, bad)
			}
			if rule := got.Header.Get("Content-Security-Policy"); !strings.Contains(rule, "default-src 'none'") || strings.Contains(rule, "unsafe-inline") {
				t.Errorf("%s 的规矩是 %q", path, rule)
			}
		}
	}
	// 样式的地址跟着内容变，可以一直留着。
	home := p.get(p.guest, "/")
	style := regexp.MustCompile(`href="(/look/[0-9a-f]+\.css)"`).FindStringSubmatch(home.body)
	if style == nil {
		t.Fatal("没有样式")
	}
	request, _ := http.NewRequest(http.MethodGet, p.http.URL+style[1], nil)
	request.Header.Set("Accept-Encoding", "gzip")
	got := p.do(&http.Client{Transport: &http.Transport{DisableCompression: true}}, request)
	if got.Header.Get("Content-Encoding") != "gzip" || !strings.Contains(got.Header.Get("Cache-Control"), "immutable") {
		t.Errorf("样式：%v", got.Header)
	}
	unzipped, err := gzip.NewReader(strings.NewReader(got.body))
	if err != nil {
		t.Fatal(err)
	}
	css, _ := io.ReadAll(unzipped)
	for _, font := range regexp.MustCompile(`url\((/look/[^)]+)\)`).FindAllStringSubmatch(string(css), -1) {
		if got := p.get(p.guest, font[1]); got.StatusCode != http.StatusOK || got.Header.Get("Content-Type") != "font/woff2" {
			t.Errorf("字体 %s 是 %d", font[1], got.StatusCode)
		}
	}
}

func Test从哪里来(t *testing.T) {
	for _, it := range []struct{ remote, forwarded, want string }{
		{"203.0.113.9:1000", "198.51.100.1", "203.0.113.9"}, {"127.0.0.1:1000", "198.51.100.1", "198.51.100.1"}, {"10.0.0.2:1", "1.1.1.1, 198.51.100.7", "198.51.100.7"},
		{"127.0.0.1:1000", "", "127.0.0.1"}, {"127.0.0.1:1000", "乱写的", "127.0.0.1"},
		// 一家人拿到的是一整段地址，换个尾巴还是同一家。
		{"[::1]:9", "2001:db8::1", "2001:db8::/64"}, {"[::1]:9", "2001:db8::ffff:1", "2001:db8::/64"}, {"[2001:db8:0:1::5]:9", "", "2001:db8:0:1::/64"},
		{"[fe80::1%eth0]:9", "", "fe80::/64"}, {"[::ffff:203.0.113.9]:9", "198.51.100.1", "203.0.113.9"}, {"127.0.0.1:1", "::ffff:198.51.100.7", "198.51.100.7"},
	} {
		r := &http.Request{RemoteAddr: it.remote, Header: http.Header{}}
		r.Header.Set("X-Forwarded-For", it.forwarded)
		if got := visitor(r); got != it.want {
			t.Errorf("%s 转来 %q：%s，应是 %s", it.remote, it.forwarded, got, it.want)
		}
	}
}

func Test重新打开还在(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	at := p.post(p.guest, "/ask", "text", "在吗").Header.Get("Location")
	library, err := shelf.OpenLibrary(p.docs)
	if err != nil {
		t.Fatal(err)
	}
	again, err := Open(library, p.server.folder)
	if err != nil {
		t.Fatal(err)
	}
	if again.SetupCode() != "" {
		t.Error("又要设一次密码")
	}
	w := httptest.NewRecorder()
	again.Handler().ServeHTTP(w, httptest.NewRequest(http.MethodGet, at, nil))
	if w.Code != http.StatusOK || !strings.Contains(w.Body.String(), "在吗") {
		t.Errorf("问过的是 %d", w.Code)
	}
	if len(again.all().Volumes) != 1 {
		t.Error("公开的没了")
	}
}

func Test大小和日子(t *testing.T) {
	now := time.Now()
	for _, it := range []struct{ got, want string }{
		{sizeOf(12), "12 字节"}, {sizeOf(12345), "12 KB"}, {sizeOf(12345678), "12.3 MB"}, {ago(now, now), "刚刚"}, {ago(now.Add(-3*time.Hour), now), "3 小时前"},
	} {
		if it.got != it.want {
			t.Errorf("得到 %s，应是 %s", it.got, it.want)
		}
	}
	if itoa(120) != "99+" {
		t.Error(fmt.Sprint(itoa(120)))
	}
}
