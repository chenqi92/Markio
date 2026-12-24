package web

import (
	"bytes"
	"encoding/json"
	"flag"
	"net/http"
	"net/url"
	"os"
	"reflect"
	"regexp"
	"strings"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/keys"
)

// 加上 -renew 就照现在的样子重写用例，写完要一条一条看过。
var renew = flag.Bool("renew", false, "照现在的样子重写接口用例")

type apiStep struct {
	Name        string          `json:"name"`
	Method      string          `json:"method"`
	Path        string          `json:"path"`
	Auth        string          `json:"auth,omitempty"`
	IfNoneMatch string          `json:"ifNoneMatch,omitempty"`
	IfMatch     string          `json:"ifMatch,omitempty"`
	ContentType string          `json:"contentType,omitempty"`
	Body        json.RawMessage `json:"body,omitempty"`
	Status      int             `json:"status"`
	Reply       json.RawMessage `json:"reply,omitempty"`
}

type apiCases struct {
	About   string            `json:"about"`
	Address string            `json:"address"`
	Name    string            `json:"name"`
	ID      string            `json:"id"`
	Time    string            `json:"time"`
	Docs    map[string]string `json:"docs"`
	Asked   string            `json:"asked"`
	Missed  string            `json:"missed"`
	Steps   []apiStep         `json:"steps"`
}

// device 加一台设备，返回它的密码。
func (p *place) device(name string) string {
	p.t.Helper()
	got := p.post(p.owner, "/desk/devices", "name", name)
	fresh := regexp.MustCompile(`密码</dt><dd><code>([^<]+)</code>`).FindStringSubmatch(got.body)
	if fresh == nil {
		p.t.Fatal("没有给出密码")
	}
	return fresh[1]
}

func Test接口照着用例(t *testing.T) {
	raw, err := os.ReadFile("testdata/api.json")
	if err != nil {
		t.Fatal(err)
	}
	var cases apiCases
	reader := json.NewDecoder(bytes.NewReader(raw))
	reader.DisallowUnknownFields()
	if err := reader.Decode(&cases); err != nil {
		t.Fatal(err)
	}
	p := open(t, cases.Docs)
	if err := p.server.change(func(it *Settings) { it.Name, it.Address = cases.Name, cases.Address }); err != nil {
		t.Fatal(err)
	}
	secret := p.device("测试")
	id := strings.TrimPrefix(p.post(p.guest, "/ask", "text", cases.Asked).Header.Get("Location"), "/q/")
	if err := p.server.talk.Miss(cases.Missed); err != nil {
		t.Fatal(err)
	}
	moment := regexp.MustCompile(`"20\d\d-\d\d-\d\dT[^"]+"`)
	tags := map[string]string{}
	for i, step := range cases.Steps {
		at := strings.ReplaceAll(step.Path, "{id}", id)
		// 回一句对的、给出的都是整个问题的编号。
		about := strings.TrimSuffix(at, "/messages")
		path, query, hasQuery := strings.Cut(at, "?")
		if hasQuery {
			name, value, _ := strings.Cut(query, "=")
			query = "?" + name + "=" + url.QueryEscape(value)
		}
		request, err := http.NewRequest(step.Method, p.http.URL+path+query, bytes.NewReader(step.Body))
		if err != nil {
			t.Fatal(err)
		}
		switch step.Auth {
		case "":
			request.SetBasicAuth("markio", secret)
		case "bearer":
			request.Header.Set("Authorization", "Bearer "+secret)
		case "wrong":
			request.SetBasicAuth("markio", password)
		case "none":
		default:
			t.Fatalf("%s：不认识 %q", step.Name, step.Auth)
		}
		if step.Body != nil {
			request.Header.Set("Content-Type", "application/json")
		}
		if step.ContentType != "" {
			request.Header.Set("Content-Type", step.ContentType)
		}
		for name, value := range map[string]string{"If-None-Match": step.IfNoneMatch, "If-Match": step.IfMatch} {
			switch value {
			case "":
			case "last":
				if tags[about] == "" {
					t.Fatalf("%s：这个地址还没给过编号", step.Name)
				}
				request.Header.Set(name, tags[about])
			case "old":
				request.Header.Set(name, `"00000000000000000000"`)
			default:
				t.Fatalf("%s：不认识 %q", step.Name, value)
			}
		}
		got := p.do(p.guest, request)
		if tag := got.Header.Get("ETag"); tag != "" {
			tags[about] = tag
		}
		body := moment.ReplaceAllString(strings.ReplaceAll(got.body, id, cases.ID), `"`+cases.Time+`"`)
		if got.StatusCode != step.Status {
			t.Errorf("%s：%d，应是 %d。%s", step.Name, got.StatusCode, step.Status, body)
			continue
		}
		if body != "" && got.Header.Get("Content-Type") != "application/json; charset=utf-8" {
			t.Errorf("%s：送回来的是 %s", step.Name, got.Header.Get("Content-Type"))
		}
		if !strings.HasPrefix(got.Header.Get("Cache-Control"), "private") {
			t.Errorf("%s：路上能留一份", step.Name)
		}
		if *renew {
			cases.Steps[i].Reply = nil
			if body != "" {
				cases.Steps[i].Reply = json.RawMessage(body)
			}
			continue
		}
		var so, want any
		if body != "" && json.Unmarshal([]byte(body), &so) != nil {
			t.Errorf("%s：不是 JSON", step.Name)
		}
		if step.Reply != nil {
			_ = json.Unmarshal(step.Reply, &want)
		}
		if !reflect.DeepEqual(so, want) {
			t.Errorf("%s：得到 %s\n应是 %s", step.Name, body, step.Reply)
		}
	}
	if got := p.get(p.guest, "/q/"+id); strings.Count(got.body, "八十五度") != 1 {
		t.Error("接口回的那一句，访客看到的不是一次")
	}
	if *renew {
		var out bytes.Buffer
		writer := json.NewEncoder(&out)
		writer.SetEscapeHTML(false)
		writer.SetIndent("", " ")
		if err := writer.Encode(cases); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile("testdata/api.json", out.Bytes(), 0o644); err != nil {
			t.Fatal(err)
		}
	}
}

func Test接口只认设备密码(t *testing.T) {
	p := open(t, tea)
	p.publish("茶", "茶/水.md")
	secret := p.device("手机")
	call := func(method, at, secret string, cookies *http.Client) answer {
		request, _ := http.NewRequest(method, p.http.URL+at, nil)
		if secret != "" {
			request.SetBasicAuth("x", secret)
		}
		return p.do(cookies, request)
	}
	// 管理页的登录不能当接口的用，不然别的网页也能借着浏览器来。
	for _, at := range []string{"/api/v1/site", "/api/v1/books", "/api/v1/questions", "/api/v1/gaps", "/api/", "/api/v1/", "/api/v9/site"} {
		if got := call(http.MethodGet, at, "", p.owner); got.StatusCode != http.StatusUnauthorized || strings.Contains(got.body, "茶") {
			t.Errorf("%s 没给设备密码是 %d", at, got.StatusCode)
		}
	}
	if got := call(http.MethodDelete, "/api/v1/book?folder=茶", "", p.owner); got.StatusCode != http.StatusUnauthorized || len(p.server.shelf.Public()) != 1 {
		t.Errorf("没给设备密码就取消了公开：%d", got.StatusCode)
	}
	if got := call(http.MethodGet, "/api/v1/site", secret, p.guest); got.StatusCode != http.StatusOK || strings.Contains(got.body, secret) {
		t.Errorf("对的密码是 %d", got.StatusCode)
	}
	seen := p.server.keys.Devices()[0].Seen
	if seen.IsZero() {
		t.Error("用接口也算来过")
	}
	p.server.devices = keys.NewLimit(3, time.Minute)
	last := 0
	for range 5 {
		last = call(http.MethodGet, "/api/v1/site", "猜的", p.guest).StatusCode
	}
	if last != http.StatusTooManyRequests {
		t.Errorf("一直能猜：%d", last)
	}
	p.server.devices = keys.NewLimit(20, time.Minute)
	p.post(p.owner, "/desk/devices", "remove", p.server.keys.Devices()[0].ID)
	if got := call(http.MethodGet, "/api/v1/site", secret, p.guest); got.StatusCode != http.StatusUnauthorized {
		t.Errorf("收回以后是 %d", got.StatusCode)
	}
	// 叫 api 开头的文集不受影响。
	p.write("apiary/蜂.md", "# 蜂\n\n养蜂。\n")
	p.publish("apiary", "apiary/蜂.md")
	if got := p.get(p.guest, "/apiary/"); got.StatusCode != http.StatusOK {
		t.Errorf("文集是 %d", got.StatusCode)
	}
}

func Test接口给出的是全部文集(t *testing.T) {
	p := open(t, home)
	p.publishFew("家事", "家事/体检.md")
	secret := p.device("手机")
	request, _ := http.NewRequest(http.MethodGet, p.http.URL+"/api/v1/book?folder="+url.QueryEscape("家事"), nil)
	request.SetBasicAuth("x", secret)
	got := p.do(p.guest, request)
	var it struct {
		Few      bool
		URL      string
		Articles int
		Notes    []struct{ Path, URL, State string }
	}
	if err := json.Unmarshal([]byte(got.body), &it); err != nil || !it.Few || it.Articles != 1 || !strings.HasPrefix(it.URL, p.http.URL+"/") {
		t.Errorf("%v %s", err, got.body)
	}
}
