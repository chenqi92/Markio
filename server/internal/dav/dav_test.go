package dav

import (
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
)

type client struct {
	t       *testing.T
	base    string
	folder  string
	handler *Handler
}

func open(t *testing.T) client {
	t.Helper()
	folder := t.TempDir()
	root, err := os.OpenRoot(folder)
	if err != nil {
		t.Fatal(err)
	}
	handler := &Handler{Root: root, Prefix: "/dav"}
	server := httptest.NewServer(handler)
	t.Cleanup(server.Close)
	return client{t, server.URL + "/dav/", folder, handler}
}

func (c client) send(method, name, body string, headers ...string) (int, http.Header, string) {
	c.t.Helper()
	r, err := http.NewRequest(method, c.base+(&url.URL{Path: name}).EscapedPath(), strings.NewReader(body))
	if err != nil {
		c.t.Fatal(err)
	}
	for i := 0; i < len(headers); i += 2 {
		r.Header.Set(headers[i], headers[i+1])
	}
	answer, err := http.DefaultClient.Do(r)
	if err != nil {
		c.t.Fatal(err)
	}
	defer answer.Body.Close()
	data, _ := io.ReadAll(answer.Body)
	return answer.StatusCode, answer.Header, string(data)
}

func (c client) expect(want int, method, name, body string, headers ...string) (http.Header, string) {
	c.t.Helper()
	status, header, data := c.send(method, name, body, headers...)
	if status != want {
		c.t.Errorf("%s %s %v 得到 %d，应为 %d", method, name, headers, status, want)
	}
	return header, data
}

// tag 是目录里给的标记。
func (c client) tag(name string) string {
	c.t.Helper()
	_, list := c.expect(207, "PROPFIND", name, "", "Depth", "0")
	_, rest, _ := strings.Cut(list, "<D:getetag>")
	it, _, _ := strings.Cut(rest, "</D:getetag>")
	return strings.ReplaceAll(it, "&#34;", `"`)
}

func Test读写(t *testing.T) {
	c := open(t)
	c.expect(409, "PUT", "书/甲.md", "一")
	c.expect(201, "MKCOL", "书", "")
	c.expect(405, "MKCOL", "书", "")
	c.expect(409, "MKCOL", "没有/里面", "")
	header, _ := c.expect(201, "PUT", "书/甲 #1.md", "一", "If-None-Match", "*")
	tag := header.Get("ETag")
	_, list := c.expect(207, "PROPFIND", "书/", "", "Depth", "1")
	for _, want := range []string{"<D:href>/dav/%E4%B9%A6/</D:href>", "<D:href>/dav/%E4%B9%A6/%E7%94%B2%20%231.md</D:href>", "<D:collection/>", "<D:getcontentlength>3</D:getcontentlength>", strings.ReplaceAll(tag, `"`, "&#34;")} {
		if !strings.Contains(list, want) {
			t.Errorf("没有 %s：%s", want, list)
		}
	}
	c.expect(412, "PUT", "书/甲 #1.md", "二", "If-None-Match", "*")
	c.expect(412, "PUT", "书/甲 #1.md", "二", "If-Match", `"别的"`)
	c.expect(412, "PUT", "书/没有.md", "二", "If-Match", tag)
	header, _ = c.expect(204, "PUT", "书/甲 #1.md", "二", "If-Match", tag)
	if header.Get("ETag") == tag || header.Get("ETag") == "" {
		t.Error("改了以后标记要变")
	}
	if _, body := c.expect(200, "GET", "书/甲 #1.md", ""); body != "二" {
		t.Error(body)
	}
	c.expect(304, "GET", "书/甲 #1.md", "", "If-None-Match", header.Get("ETag"))
	if _, body := c.expect(206, "GET", "书/甲 #1.md", "", "Range", "bytes=0-1"); len(body) != 2 {
		t.Error("只要两个字节")
	}
	c.expect(412, "DELETE", "书/甲 #1.md", "", "If-Match", tag)
	c.expect(204, "DELETE", "书/甲 #1.md", "", "If-Match", header.Get("ETag"))
	c.expect(404, "GET", "书/甲 #1.md", "")
	c.expect(404, "PROPFIND", "书/甲 #1.md", "", "Depth", "0")
	c.expect(403, "PROPFIND", "", "", "Depth", "infinity")
}

func Test搬家(t *testing.T) {
	c := open(t)
	c.expect(201, "PUT", "甲.md", "一")
	c.expect(201, "PUT", "乙.md", "二")
	to := func(name string) string { return c.base + url.PathEscape(name) }
	c.expect(412, "MOVE", "甲.md", "", "Destination", to("乙.md"), "Overwrite", "F")
	c.expect(201, "MOVE", "甲.md", "", "Destination", to("丙.md"), "Overwrite", "F")
	c.expect(204, "MOVE", "丙.md", "", "Destination", to("乙.md"), "Overwrite", "T")
	if _, body := c.expect(200, "GET", "乙.md", ""); body != "一" {
		t.Error(body)
	}
	c.expect(409, "MOVE", "乙.md", "", "Destination", c.base+"没有/乙.md")
	c.expect(201, "MKCOL", "夹", "")
	c.expect(403, "MOVE", "夹", "", "Destination", c.base+url.PathEscape("夹")+"/"+url.PathEscape("里"))
	c.expect(502, "MOVE", "乙.md", "", "Destination", "https://example.com/dav/x.md")
	c.expect(404, "MOVE", "没有.md", "", "Destination", to("x.md"))
}

func Test出不去(t *testing.T) {
	c := open(t)
	outside := filepath.Join(filepath.Dir(c.folder), "外面.txt")
	if err := os.WriteFile(outside, []byte("秘密"), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink(outside, filepath.Join(c.folder, "链接.txt")); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"..%2F" + url.PathEscape("外面.txt"), "a/..%2f..%2fx", url.PathEscape("链接.txt")} {
		r, _ := http.NewRequest("GET", c.base+name, nil)
		answer, err := http.DefaultClient.Do(r)
		if err != nil {
			t.Fatal(err)
		}
		data, _ := io.ReadAll(answer.Body)
		answer.Body.Close()
		if answer.StatusCode < 400 || strings.Contains(string(data), "秘密") {
			t.Errorf("%s 出去了：%d %s", name, answer.StatusCode, data)
		}
	}
	if _, list := c.expect(207, "PROPFIND", "", "", "Depth", "1"); strings.Contains(list, ".txt") {
		t.Error("指到外面的不列出来", list)
	}
	c.expect(403, "DELETE", "", "")
	header, _ := c.expect(201, "PUT", "a.html", "<script>1</script>")
	_ = header
	if header, _ := c.expect(200, "GET", "a.html", ""); !strings.HasPrefix(header.Get("Content-Security-Policy"), "sandbox") || strings.Contains(header.Get("Content-Type"), "html") {
		t.Error("网页不能在这里跑", header)
	}
}

// 几台设备同时拿着同一个标记来写，只能成一个。
func Test同时写只成一个(t *testing.T) {
	c := open(t)
	header, _ := c.expect(201, "PUT", "a.md", "0")
	tag := header.Get("ETag")
	for round := range 20 {
		var done atomic.Int32
		var next atomic.Value
		var all sync.WaitGroup
		for i := range 8 {
			all.Go(func() {
				// 每次写的长度都一样，标记只能靠时间分出来。
				status, header, _ := c.send("PUT", "a.md", fmt.Sprintf("%d", i), "If-Match", tag)
				if status == 204 {
					done.Add(1)
					next.Store(header.Get("ETag"))
				} else if status != 412 {
					t.Errorf("得到 %d", status)
				}
			})
		}
		all.Wait()
		if done.Load() != 1 {
			t.Fatalf("第 %d 轮成了 %d 个", round, done.Load())
		}
		tag = next.Load().(string)
	}
	left, _ := filepath.Glob(filepath.Join(c.folder, ".markio-tmp-*"))
	if len(left) > 0 {
		t.Error("没传成的要收拾掉", left)
	}
}
