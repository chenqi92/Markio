package web

import (
	"net/http"
	"net/http/cookiejar"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// browser 像浏览器那样按按钮。用 http 明文打开局域网地址时没有 Sec-Fetch-Site，来处照页面上写的规矩带。
type browser struct {
	t       *testing.T
	handler http.Handler
	origin  string
	jar     http.CookieJar
	// at 是正开着的那一页，policy 是它写的规矩。
	at, policy, body string
	status           int
}

func (p *place) browse(origin string) *browser {
	jar, _ := cookiejar.New(nil)
	return &browser{t: p.t, handler: p.server.Handler(), origin: origin, jar: jar}
}

var policy = regexp.MustCompile(`<meta name="referrer" content="([^"]+)">`)

func (b *browser) send(method, at string, form url.Values) {
	b.t.Helper()
	r := httptest.NewRequest(method, b.origin+at, strings.NewReader(form.Encode()))
	here, err := url.Parse(b.origin + at)
	if err != nil {
		b.t.Fatal(err)
	}
	for _, it := range b.jar.Cookies(here) {
		r.AddCookie(it)
	}
	if b.at != "" && b.policy != "no-referrer" {
		r.Header.Set("Referer", b.origin+b.at)
	}
	if method == http.MethodPost {
		r.Header.Set("Content-Type", "application/x-www-form-urlencoded")
		r.Header.Set("Origin", b.origin)
		if b.policy == "no-referrer" {
			r.Header.Set("Origin", "null")
		}
	}
	w := httptest.NewRecorder()
	b.handler.ServeHTTP(w, r)
	got := w.Result()
	b.jar.SetCookies(here, got.Cookies())
	if to := got.Header.Get("Location"); got.StatusCode == http.StatusSeeOther {
		b.send(http.MethodGet, to, nil)
		return
	}
	b.status, b.body, b.at, b.policy = got.StatusCode, w.Body.String(), at, got.Header.Get("Referrer-Policy")
	if found := policy.FindStringSubmatch(b.body); found != nil {
		b.policy = found[1]
	}
}

func (b *browser) open(at string) {
	b.t.Helper()
	if b.send(http.MethodGet, at, nil); b.status != http.StatusOK {
		b.t.Fatalf("%s 是 %d", at, b.status)
	}
}

func (b *browser) press(at string, fields ...string) {
	b.t.Helper()
	form := url.Values{}
	for i := 0; i < len(fields); i += 2 {
		form.Add(fields[i], fields[i+1])
	}
	if b.send(http.MethodPost, at, form); b.status != http.StatusOK {
		b.t.Fatalf("在 %s 按下去是 %d：%s", at, b.status, b.body)
	}
}

func Test局域网明文地址下每个按钮都能按(t *testing.T) {
	p := open(t, library)
	const lan = "http://192.168.1.5:7420"
	owner, guest := p.browse(lan), p.browse(lan)
	owner.open("/desk/in")
	owner.press("/desk/in", "password", password)
	owner.open("/desk/book?folder=" + url.QueryEscape("茶"))
	owner.press("/desk/book", "folder", "茶", "do", "publish", "doc", "茶/水.md")
	owner.open("/desk/look")
	owner.press("/desk/look", "name", "茶馆", "loose", "散页", "skin", "", "open", "on")

	guest.open("/ask")
	guest.press("/ask", "text", "墨水屏能用吗")
	thread := guest.at
	if !strings.HasPrefix(thread, "/q/") {
		t.Fatal(thread)
	}
	guest.press(thread, "text", "我的是大屏的")
	desk := "/desk/questions/" + strings.TrimPrefix(thread, "/q/")
	owner.open(desk)
	owner.press(desk, "text", "能用")
	guest.open(thread)
	if !strings.Contains(guest.body, "能用") {
		t.Error("访客看不到回复")
	}
	guest.press(thread, "do", "solved")
	owner.press("/desk/out")
}

func Test没搜到的从哪一页搜都记(t *testing.T) {
	p := open(t, library)
	p.publish("茶", "茶/水.md")
	questions := func() (out []string) {
		for _, it := range p.server.talk.Gaps() {
			out = append(out, it.Question)
		}
		return out
	}
	guest := p.browse("http://192.168.1.5:7420")
	guest.open("/")
	guest.open("/ask?q=" + url.QueryEscape("怎么洗紫砂壶"))
	// 结果页上换个说法再搜。
	guest.open("/ask?q=" + url.QueryEscape("支持指纹解锁吗"))
	if got := strings.Join(questions(), "，"); !strings.Contains(got, "紫砂壶") || !strings.Contains(got, "指纹") {
		t.Errorf("只记下了 %s", got)
	}
	ask := func(question string, headers ...string) answer {
		request, _ := http.NewRequest(http.MethodGet, p.http.URL+"/ask?q="+url.QueryEscape(question), nil)
		for i := 0; i < len(headers); i += 2 {
			request.Header.Set(headers[i], headers[i+1])
		}
		return p.do(p.guest, request)
	}
	// 有这个头的听它的，反向代理少转了什么也不要紧。
	ask("能导入印象笔记吗", "Sec-Fetch-Site", "same-origin")
	ask("外面的链接带来的", "Sec-Fetch-Site", "cross-site", "Referer", p.http.URL+"/")
	ask("收藏夹里打开的", "Sec-Fetch-Site", "none")
	ask("别的网站带来的", "Referer", "https://evil.example/")
	if got := strings.Join(questions(), "，"); !strings.Contains(got, "印象笔记") || strings.Contains(got, "外面") || strings.Contains(got, "收藏夹") || strings.Contains(got, "别的网站") {
		t.Errorf("记下了 %s", got)
	}
	// 存不进去的时候，页面照样给。
	at := filepath.Join(p.server.folder, "gaps.json")
	if err := os.Remove(at); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(at, "占着"), 0o755); err != nil {
		t.Fatal(err)
	}
	if got := ask("坐飞机能用吗", "Sec-Fetch-Site", "same-origin"); got.StatusCode != http.StatusOK || !strings.Contains(got.body, "</html>") {
		t.Errorf("存不进去就给了 %d：%q", got.StatusCode, got.body)
	}
}

func Test拦下来的时候说中文(t *testing.T) {
	p := open(t, library)
	for path, back := range map[string]string{"/desk/book": "/desk/", "/desk/in": "/desk/", "/ask": "/ask", "/q/abc": "/q/abc", "//evil.example/x": "/", "/茶/": "/"} {
		w := httptest.NewRecorder()
		r := httptest.NewRequest(http.MethodPost, "/", strings.NewReader("do=publish"))
		r.URL.Path = path
		r.Header.Set("Origin", "null")
		p.server.Handler().ServeHTTP(w, r)
		body := w.Body.String()
		if w.Code != http.StatusForbidden || !strings.Contains(body, `data-skin="`) || !strings.Contains(body, "没有收下") || strings.Contains(body, "cross-origin") {
			t.Errorf("%s 是 %d：%s", path, w.Code, body)
		}
		if !strings.Contains(body, `<a class="btn ghost" href="`+back+`">`) {
			t.Errorf("%s 回不到 %s：%s", path, back, body)
		}
	}
}
