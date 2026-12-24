package web

import (
	"net/http"
	"net/http/cookiejar"
	"net/url"
	"regexp"
	"strings"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/keys"
)

var home = map[string]string{
	"茶/水.md":       "# 泡茶的水\n\n绿茶水温八十五度正好。\n",
	"家事/体检.md":     "# 体检的结果\n\n绿茶水温先别管，血压偏高要复查。\n\n![单子](图/单子.svg)\n",
	"家事/图/单子.svg":  `<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>`,
	"合同/房子.md":     "# 房子的合同\n\n押金两个月。\n",
	"家事/README.md": "家里人看的。\n",
}

func (p *place) publishFew(folder string, docs ...string) {
	p.t.Helper()
	fields := []string{"folder", folder, "do", "publish", "few", "on"}
	for _, it := range docs {
		fields = append(fields, "doc", it)
	}
	if got := p.post(p.owner, "/desk/book", fields...); got.StatusCode != http.StatusSeeOther {
		p.t.Fatalf("公开不了：%d %s", got.StatusCode, got.body)
	}
}

// invite 请一个人，返回访问码和他的浏览器。
func (p *place) invite(name string, books ...string) (string, *http.Client) {
	p.t.Helper()
	fields := []string{"do", "add", "name", name}
	for _, it := range books {
		fields = append(fields, "book", it)
	}
	got := p.post(p.owner, "/desk/set/people", fields...)
	code := regexp.MustCompile(`访问码</dt><dd><code>([^<]+)</code>`).FindStringSubmatch(got.body)
	if code == nil {
		p.t.Fatalf("没有给出访问码：%d", got.StatusCode)
	}
	return code[1], p.someone()
}

func (p *place) someone() *http.Client {
	jar, _ := cookiejar.New(nil)
	return &http.Client{Jar: jar, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
}

func Test只给几个人看的别人不知道有(t *testing.T) {
	p := open(t, home)
	p.publish("茶", "茶/水.md")
	p.publishFew("家事", "家事/体检.md", "家事/README.md")
	private := p.server.all().Book("家事")
	if private == nil {
		t.Fatal("没有公开")
	}
	page := private.Pages[0].URL
	picture := regexp.MustCompile(`src="(/files/[^"]+)"`).FindStringSubmatch(string(private.Pages[0].HTML))
	if picture == nil {
		t.Fatal("文章里没有图")
	}
	secrets := regexp.MustCompile(`家事|体检|血压|复查|家里人|单子`)
	look := func(who *http.Client, at string) answer {
		got := p.get(who, at)
		path, _ := url.PathUnescape(strings.SplitN(at, "?", 2)[0])
		got.body = strings.ReplaceAll(got.body, "to="+url.QueryEscape(path), "to=")
		return got
	}
	for _, at := range []string{"/", "/茶/", "/feed", "/sitemap.xml", "/robots.txt", "/ask?q=" + url.QueryEscape("绿茶水温"), "/ask?q=" + url.QueryEscape("血压 复查"), "/ask?suggest=" + url.QueryEscape("体检"), "/ask?suggest=" + url.QueryEscape("水温")} {
		got := look(p.guest, at)
		body := got.body
		for _, asked := range []string{"血压 复查", "体检"} {
			body = strings.ReplaceAll(strings.ReplaceAll(body, asked, ""), url.QueryEscape(asked), "")
		}
		if got.StatusCode != http.StatusOK || secrets.MatchString(body) {
			t.Errorf("%s 是 %d，露出了 %q", at, got.StatusCode, secrets.FindString(body))
		}
	}
	// 和真的没有的那一页一模一样，试不出有没有。
	missing := look(p.guest, "/没有的")
	for _, at := range []string{"/家事", "/家事/", page, picture[1]} {
		got := look(p.guest, at)
		if got.StatusCode != http.StatusNotFound || got.body != missing.body {
			t.Errorf("%s 和没有的不一样：%d", at, got.StatusCode)
		}
		for _, name := range []string{"Cache-Control", "X-Robots-Tag", "Content-Security-Policy", "Vary"} {
			if got.Header.Get(name) != missing.Header.Get(name) {
				t.Errorf("%s 的 %s 不一样：%q", at, name, got.Header.Get(name))
			}
		}
	}

	code, someone := p.invite("小明", "家事")
	if again := p.get(p.owner, "/desk/set/people"); strings.Contains(again.body, code) || !strings.Contains(again.body, "小明") {
		t.Error("访问码还能再看到，或者没有这个人")
	}
	got := p.get(someone, "/in/"+url.PathEscape(code))
	if got.StatusCode != http.StatusSeeOther || got.Header.Get("Location") != private.URL || got.Header.Get("Cache-Control") != "no-store" || got.Header.Get("Referrer-Policy") != "no-referrer" {
		t.Errorf("用链接进来：%d %v", got.StatusCode, got.Header)
	}
	if cookie := got.Header.Get("Set-Cookie"); !strings.Contains(cookie, "HttpOnly") || !strings.Contains(cookie, "SameSite=Lax") || strings.Contains(cookie, code) {
		t.Errorf("进门的条子：%s", cookie)
	}
	article := p.get(someone, page)
	if article.StatusCode != http.StatusOK || !strings.Contains(article.body, "血压偏高") || !strings.Contains(article.Header.Get("X-Robots-Tag"), "noindex") || !strings.Contains(article.body, `content="noindex"`) || !strings.HasPrefix(article.Header.Get("Cache-Control"), "private") {
		t.Errorf("请来的人看到的：%d %v", article.StatusCode, article.Header)
	}
	if got := p.get(someone, picture[1]); got.StatusCode != http.StatusOK || got.Header.Get("Cache-Control") != "private, no-cache" {
		t.Errorf("图是 %d %q", got.StatusCode, got.Header.Get("Cache-Control"))
	}
	if got := p.get(someone, "/ask?q="+url.QueryEscape("血压要复查吗")); !strings.Contains(got.body, "血压") || !strings.Contains(got.body, page) {
		t.Error("请来的人搜不到")
	}
	for _, at := range []string{"/", "/feed"} {
		if got := p.get(someone, at); !strings.Contains(got.body, "体检") && !strings.Contains(got.body, "家事") {
			t.Errorf("请来的人的 %s 里没有", at)
		}
	}
	if got := p.get(someone, "/sitemap.xml"); secrets.MatchString(got.body) {
		t.Error("给搜索引擎的名单里有")
	}
	// 收回以后马上看不到，原来的码也进不来。
	id := p.server.keys.Guests()[0].ID
	p.post(p.owner, "/desk/set/people", "do", "remove", "id", id)
	if got := p.get(someone, page); got.StatusCode != http.StatusNotFound {
		t.Errorf("收回以后是 %d", got.StatusCode)
	}
	if got := p.post(someone, "/in", "code", code); got.StatusCode != http.StatusForbidden {
		t.Errorf("收回以后还能进：%d", got.StatusCode)
	}
}

func Test各人只看各人的(t *testing.T) {
	p := open(t, home)
	p.publish("茶", "茶/水.md")
	p.publishFew("家事", "家事/体检.md")
	p.publishFew("合同", "合同/房子.md")
	code, family := p.invite("家里人", "家事")
	_, tenant := p.invite("租客", "合同")
	p.post(family, "/in", "code", strings.ToUpper(" "+code+" "))
	if got := p.get(family, "/家事/"); got.StatusCode != http.StatusOK {
		t.Errorf("访问码写法宽一点就进不来：%d", got.StatusCode)
	}
	if got := p.get(family, "/合同/"); got.StatusCode != http.StatusNotFound {
		t.Errorf("看到了别人的：%d", got.StatusCode)
	}
	if got := p.get(family, "/ask?q="+url.QueryEscape("押金几个月")); strings.Contains(got.body, "两个月") {
		t.Error("搜到了别人的")
	}
	// 改了能看哪几本，不用重新进。
	var family2 keys.Guest
	for _, it := range p.server.keys.Guests() {
		if it.Name == "家里人" {
			family2 = it
		}
	}
	p.post(p.owner, "/desk/set/people", "do", "books", "id", family2.ID, "book", "合同")
	if p.get(family, "/家事/").StatusCode != http.StatusNotFound || p.get(family, "/合同/").StatusCode != http.StatusOK {
		t.Error("改了能看哪几本，没有马上变")
	}
	// 换码以后开着的也退出来。
	p.post(p.owner, "/desk/set/people", "do", "renew", "id", family2.ID)
	if p.get(family, "/合同/").StatusCode != http.StatusNotFound || p.post(tenant, "/in", "code", code).StatusCode != http.StatusForbidden {
		t.Error("换了访问码，原来的还能用")
	}
	// 站主照着地址就能看，退出登录以后不能。
	if got := p.get(p.owner, "/家事/"); got.StatusCode != http.StatusNotFound {
		t.Errorf("还没从管理页打开过：%d", got.StatusCode)
	}
	if got := p.get(p.owner, "/desk/open?to="+url.QueryEscape("/家事/")); got.StatusCode != http.StatusSeeOther || !strings.EqualFold(got.Header.Get("Location"), "/%E5%AE%B6%E4%BA%8B/") {
		t.Errorf("站主打开：%d %s", got.StatusCode, got.Header.Get("Location"))
	}
	if p.get(p.owner, "/家事/").StatusCode != http.StatusOK || p.get(p.owner, "/合同/").StatusCode != http.StatusOK {
		t.Error("站主自己看不到")
	}
	p.post(p.owner, "/desk/out")
	if got := p.get(p.owner, "/家事/"); got.StatusCode != http.StatusNotFound {
		t.Errorf("退出登录以后还看得到：%d", got.StatusCode)
	}
	if got := p.get(p.guest, "/desk/open?to=/"); got.StatusCode != http.StatusSeeOther || !strings.HasPrefix(got.Header.Get("Location"), "/desk/in") {
		t.Errorf("没登录也能当站主：%d %s", got.StatusCode, got.Header.Get("Location"))
	}
}

func Test猜访问码会停一停(t *testing.T) {
	p := open(t, home)
	p.publishFew("家事", "家事/体检.md")
	code, someone := p.invite("小明", "家事")
	// 全都只给几个人看时，首页就是填访问码的地方，不说有什么。
	if got := p.get(p.guest, "/"); got.StatusCode != http.StatusOK || !strings.Contains(got.body, `name="code"`) || strings.Contains(got.body, "家事") {
		t.Errorf("首页是 %d", got.StatusCode)
	}
	last := 0
	for range 12 {
		last = p.post(p.guest, "/in", "code", "aaaa-bbbb-cccc").StatusCode
	}
	if last != http.StatusTooManyRequests {
		t.Errorf("一直能猜：%d", last)
	}
	// 停着的时候对的也不收，不然看得出猜中了；GET 的链接一样算。
	if got := p.get(someone, "/in/"+url.PathEscape(code)); got.StatusCode != http.StatusTooManyRequests {
		t.Errorf("停着的时候是 %d", got.StatusCode)
	}
	p.server.doors = keys.NewLimit(10, time.Minute)
	for to, want := range map[string]string{"//evil.example": "/家事/", "https://evil.example": "/家事/", "/茶/": "/茶/", `/\evil`: "/家事/"} {
		got, _ := url.PathUnescape(p.post(someone, "/in", "code", code, "to", to).Header.Get("Location"))
		if got != want {
			t.Errorf("%q 去了 %q", to, got)
		}
	}
	if got := p.post(someone, "/in", "do", "leave"); got.StatusCode != http.StatusSeeOther || p.get(someone, "/家事/").StatusCode != http.StatusNotFound {
		t.Error("在这台上退出以后还看得到")
	}
}

func Test回复里不漏只给几个人看的(t *testing.T) {
	p := open(t, home)
	p.publish("茶", "茶/水.md")
	p.publishFew("家事", "家事/体检.md")
	at := p.post(p.guest, "/ask", "text", "你最近还好吗").Header.Get("Location")
	p.post(p.owner, "/desk/questions/"+strings.TrimPrefix(at, "/q/"), "text", "挺好，见 [[体检的结果|这一篇]] 和 [[泡茶的水]]。")
	page := p.server.all().Book("家事").Pages[0].URL
	if got := p.get(p.guest, at); strings.Contains(got.body, page) || !strings.Contains(got.body, "这一篇") || !strings.Contains(got.body, `href="`+p.server.all().Book("茶").Pages[0].URL) {
		t.Error("回复里露出了他看不到的地址")
	}
	code, someone := p.invite("小明", "家事")
	p.post(someone, "/in", "code", code)
	if got := p.get(someone, at); !strings.Contains(got.body, page) {
		t.Error("请来的人点不开")
	}
}

func Test模型也只看这个人看得到的(t *testing.T) {
	p, o := answering(t, home, says("看过了[1]"))
	p.publish("茶", "茶/水.md")
	p.publishFew("家事", "家事/体检.md")
	p.ask("绿茶水温")
	if o.count() != 1 || strings.Contains(o.last(), "血压") || strings.Contains(o.last(), "体检") {
		t.Errorf("给没进来的人看了：%s", o.last())
	}
	code, someone := p.invite("小明", "家事")
	p.post(someone, "/in", "code", code)
	if got := p.post(someone, "/ask/answer", "q", "绿茶水温"); got.StatusCode != http.StatusOK || o.count() != 2 || !strings.Contains(o.last(), "血压") {
		t.Errorf("请来的人：%d，问了 %d 次", got.StatusCode, o.count())
	}
}

func Test公开的文章指到只给几个人看的(t *testing.T) {
	p := open(t, map[string]string{
		"茶/水.md":      "# 泡茶的水\n\n去看 [[体检的结果]]、[那一篇](../家事/体检.md) 和 ![[体检的结果]]，图 ![单子](../家事/图/单子.svg)。\n",
		"家事/体检.md":    "# 体检的结果\n\n血压偏高要复查。\n",
		"家事/图/单子.svg": `<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"/>`,
	})
	p.publishFew("家事", "家事/体检.md")
	p.publish("茶", "茶/水.md")
	page, private := p.server.all().Book("茶").Pages[0].URL, p.server.all().Book("家事").Pages[0].URL
	for _, at := range []string{page, "/ask?q=" + url.QueryEscape("泡茶的水"), "/feed"} {
		if got := p.get(p.guest, at); strings.Contains(got.body, "血压") || strings.Contains(got.body, private) || strings.Contains(got.body, "%E5%AE%B6%E4%BA%8B") || strings.Contains(got.body, "家事") {
			t.Errorf("%s 漏了：%s", at, got.body)
		}
	}
	// 和指到没公开的一样，看不出是哪一种。
	if got := p.get(p.guest, page); strings.Count(got.body, `class="mk-unavailable"`) != 3 {
		t.Error("去不了的链接没有变成文字")
	}
}
