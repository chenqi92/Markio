package web

import (
	"bytes"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func Test公众号设置与客户端存草稿接口(t *testing.T) {
	wx := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/cgi-bin/stable_token":
			_, _ = io.WriteString(w, `{"access_token":"tok_ok","expires_in":7200}`)
		case "/cgi-bin/material/add_material":
			_, _ = io.WriteString(w, `{"media_id":"cover_1"}`)
		case "/cgi-bin/draft/add":
			_, _ = io.WriteString(w, `{"media_id":"draft_99"}`)
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	defer wx.Close()

	p := open(t, tea)
	p.server.wechat.BaseURL = wx.URL
	secret := p.device("桌面")

	// 1. 没填公众号凭据时，configured 是 false，/desk/set/wechat 能正常打开
	if got := p.get(p.owner, "/desk/set/wechat"); got.StatusCode != http.StatusOK || !strings.Contains(got.body, "AppSecret") {
		t.Fatalf("管理页公众号设置异常：%d", got.StatusCode)
	}
	req1, _ := http.NewRequest(http.MethodGet, p.http.URL+"/api/v1/wechat", nil)
	req1.SetBasicAuth("markio", secret)
	if got := p.do(p.guest, req1); got.StatusCode != http.StatusOK || !strings.Contains(got.body, `"configured":false`) {
		t.Fatalf("未配置时 /api/v1/wechat 返回异常：%d %s", got.StatusCode, got.body)
	}

	// 2. 在管理页填好并点“试一试”
	gotTry := p.post(p.owner, "/desk/set/wechat", "appid", "wx_demo_1", "secret", "sec_demo_1", "do", "try")
	if gotTry.StatusCode != http.StatusOK || !strings.Contains(gotTry.body, "凭据和 IP 白名单都对") {
		t.Fatalf("管理页试一试失败：%d %s", gotTry.StatusCode, gotTry.body)
	}

	// 3. 客户端调 /api/v1/site 看到 wechat:true，并能存草稿
	reqSite, _ := http.NewRequest(http.MethodGet, p.http.URL+"/api/v1/site", nil)
	reqSite.SetBasicAuth("markio", secret)
	if got := p.do(p.guest, reqSite); !strings.Contains(got.body, `"wechat":true`) {
		t.Fatalf("/api/v1/site 缺少 wechat:true：%s", got.body)
	}

	payload, _ := json.Marshal(map[string]any{
		"title":   "泡茶的水",
		"author":  "茶馆",
		"content": `<section style="font-size:16px;"><p>八十五度。</p></section>`,
	})
	reqDraft, _ := http.NewRequest(http.MethodPost, p.http.URL+"/api/v1/wechat/draft", bytes.NewReader(payload))
	reqDraft.Header.Set("Content-Type", "application/json")
	reqDraft.SetBasicAuth("markio", secret)
	gotDraft := p.do(p.guest, reqDraft)
	if gotDraft.StatusCode != http.StatusOK || !strings.Contains(gotDraft.body, `"mediaId":"draft_99"`) {
		t.Fatalf("客户端存草稿失败：%d %s", gotDraft.StatusCode, gotDraft.body)
	}
}
