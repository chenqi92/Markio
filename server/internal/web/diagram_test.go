package web

import (
	"bytes"
	"compress/gzip"
	"io"
	"net/http"
	"os"
	"regexp"
	"strings"
	"testing"
)

const drawn = "# 流程\n\n```mermaid\nflowchart LR\n  A[写] --> B[公开]\n```\n"

func Test有图表的那一页才放行(t *testing.T) {
	p := open(t, map[string]string{"茶/流程.md": drawn, "茶/水.md": "# 水\n\n八十五度。\n"})
	p.publish("茶", "茶/流程.md", "茶/水.md")
	for _, page := range p.server.all().Volumes[0].Pages {
		got := p.get(p.guest, page.URL)
		rule, isDrawn := got.Header.Get("Content-Security-Policy"), page.Title == "流程"
		if strings.Contains(got.body, "data-draw=") != isDrawn || strings.Contains(rule, "frame-src 'self'") != isDrawn || strings.Contains(rule, "unsafe") {
			t.Errorf("%s 的规矩是 %q", page.Title, rule)
		}
		if strings.Contains(got.body, artist().name) {
			t.Errorf("%s 自己带上了画图的程序", page.Title)
		}
		// 没有脚本时，原文照样读得到。
		if isDrawn && (!strings.Contains(got.body, "A[写] --&gt; B[公开]") || !strings.Contains(got.body, "<pre")) {
			t.Errorf("原文读不到：%s", got.body)
		}
	}
	for _, at := range []string{"/", "/茶/", "/ask?q=水"} {
		if got := p.get(p.guest, at); strings.Contains(got.body, "data-draw=") || strings.Contains(got.Header.Get("Content-Security-Policy"), "frame-src") {
			t.Errorf("%s 用不着也放行了", at)
		}
	}
	look := p.server.look.Load()
	got := p.get(p.guest, look.draw)
	if rule := got.Header.Get("Content-Security-Policy"); !strings.Contains(rule, "sandbox allow-scripts") || strings.Contains(rule, "allow-same-origin") || !strings.Contains(rule, "default-src 'none'") || !strings.Contains(rule, "frame-ancestors 'self'") || strings.Contains(rule, "connect-src") || strings.Contains(rule, "unsafe-eval") {
		t.Errorf("画图那一小页的规矩是 %q", rule)
	}
	for _, script := range regexp.MustCompile(`<script src="([^"]+)"`).FindAllStringSubmatch(got.body, -1) {
		if got := p.get(p.guest, script[1]); got.StatusCode != http.StatusOK || !strings.Contains(got.Header.Get("Cache-Control"), "immutable") {
			t.Errorf("%s 是 %d", script[1], got.StatusCode)
		}
	}
	// 几兆大的程序要压着送，解开来一个字节都不差。
	request, _ := http.NewRequest(http.MethodGet, p.http.URL+"/look/"+artist().name, nil)
	request.Header.Set("Accept-Encoding", "gzip")
	zipped := p.do(&http.Client{Transport: &http.Transport{DisableCompression: true}}, request)
	if zipped.Header.Get("Content-Encoding") != "gzip" || len(zipped.body) > len(artist().data)/2 {
		t.Errorf("有 %d 个字节，%v", len(zipped.body), zipped.Header)
	}
	reader, err := gzip.NewReader(strings.NewReader(zipped.body))
	if err != nil {
		t.Fatal(err)
	}
	if data, _ := io.ReadAll(reader); !bytes.Equal(data, artist().data) {
		t.Error("解开来不一样")
	}
}

func Test回复里也能有图表(t *testing.T) {
	p := open(t, nil)
	at := p.post(p.guest, "/ask", "text", "流程是怎样的").Header.Get("Location")
	desk := "/desk/questions/" + strings.TrimPrefix(at, "/q/")
	p.post(p.owner, desk, "text", drawn)
	for who, path := range map[*http.Client]string{p.guest: at, p.owner: desk} {
		if got := p.get(who, path); !strings.Contains(got.body, "data-draw=") || !strings.Contains(got.Header.Get("Content-Security-Policy"), "frame-src 'self'") {
			t.Errorf("%s 画不了", path)
		}
	}
}

// 程序是从 design 抄来的一份，那边换了版本这里要跟着换。
func Test画图的程序和设计里的一样(t *testing.T) {
	for _, name := range []string{"mermaid.min.js", "LICENSE"} {
		own, err := files.ReadFile("diagrams/" + name)
		if err != nil {
			t.Fatal(err)
		}
		theirs, err := os.ReadFile("../../../design/diagrams/" + name)
		if err != nil {
			t.Skip("没有整个仓库")
		}
		if !bytes.Equal(own, theirs) {
			t.Errorf("%s 不一样了", name)
		}
	}
}
