package wechat

import (
	"bytes"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"image"
	"image/color"
	"image/png"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
)

func tinyPNGDataURL() string {
	img := image.NewRGBA(image.Rect(0, 0, 4, 4))
	img.Set(0, 0, color.RGBA{R: 20, G: 80, B: 140, A: 255})
	var buf bytes.Buffer
	_ = png.Encode(&buf, img)
	return "data:image/png;base64," + base64.StdEncoding.EncodeToString(buf.Bytes())
}

func Test存公众号草稿不转义中文且支持内联图与40007重建(t *testing.T) {
	var tokenCalls, uploadCalls, addCalls, updateCalls atomic.Int32
	var lastAddRaw string

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/cgi-bin/stable_token":
			tokenCalls.Add(1)
			var req map[string]any
			_ = json.NewDecoder(r.Body).Decode(&req)
			if req["appid"] == "bad" {
				_, _ = io.WriteString(w, `{"errcode":40164,"errmsg":"invalid ip 203.0.113.42 ipv6 ::ffff:203.0.113.42, not in whitelist"}`)
				return
			}
			_, _ = io.WriteString(w, `{"access_token":"tok_1","expires_in":7200}`)
		case "/cgi-bin/media/uploadimg":
			uploadCalls.Add(1)
			ct := r.Header.Get("Content-Type")
			raw, _ := io.ReadAll(r.Body)
			if !strings.Contains(ct, "multipart/form-data") || !bytes.Contains(raw, []byte(`filename="`)) {
				t.Errorf("uploadimg 缺少带引号的 filename: %s", ct)
			}
			_, _ = io.WriteString(w, `{"url":"http://mmbiz.qpic.cn/inline_1"}`)
		case "/cgi-bin/material/add_material":
			_, _ = io.WriteString(w, `{"media_id":"cover_mid_1","url":"http://mmbiz.qpic.cn/cover_1"}`)
		case "/cgi-bin/draft/add":
			addCalls.Add(1)
			raw, _ := io.ReadAll(r.Body)
			lastAddRaw = string(raw)
			_, _ = io.WriteString(w, `{"media_id":"draft_mid_new"}`)
		case "/cgi-bin/draft/update":
			n := updateCalls.Add(1)
			raw, _ := io.ReadAll(r.Body)
			// 核对 draft/update 的 articles 是单个对象而不是数组
			if strings.Contains(string(raw), `"articles":[`) {
				t.Errorf("draft/update 的 articles 必须是对象：%s", string(raw))
			}
			if n == 1 {
				_, _ = io.WriteString(w, `{"errcode":0,"errmsg":"ok"}`)
			} else {
				_, _ = io.WriteString(w, `{"errcode":40007,"errmsg":"invalid media_id"}`)
			}
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	defer srv.Close()

	c := NewClient()
	c.BaseURL = srv.URL

	// 1. IP 白名单错误要准确截出公网 IP
	err := c.Verify(context.Background(), "bad", "sec")
	var prob *Problem
	if !errors.As(err, &prob) || prob.Code != "ip_not_whitelisted" || !strings.Contains(prob.Message, "203.0.113.42") {
		t.Fatalf("IP 白名单报错不对：%v", err)
	}

	// 2. 新建草稿：内联图自动上传替换、封面自动生成、JSON 不把 < > 和中文转成 \uXXXX
	imgData := tinyPNGDataURL()
	res, err := c.SaveDraft(context.Background(), "wx123", "sec456", DraftRequest{
		Title:   "春茶手记",
		Author:  "陆羽",
		Content: `<section style="font-size:16px;"><p>绿茶八十五度</p><img src="` + imgData + `" data-w="4"></section>`,
	})
	if err != nil {
		t.Fatalf("新建草稿失败：%v", err)
	}
	if res.MediaID != "draft_mid_new" || res.Recreated {
		t.Fatalf("返回结果不对：%+v", res)
	}
	if strings.Contains(lastAddRaw, `\u003c`) || !strings.Contains(lastAddRaw, "绿茶八十五度") || !strings.Contains(lastAddRaw, "http://mmbiz.qpic.cn/inline_1") {
		t.Fatalf("草稿 JSON 转义或图片替换不对：%s", lastAddRaw)
	}
	if uploadCalls.Load() != 1 {
		t.Fatalf("内联图上传次数应为 1，实际 %d", uploadCalls.Load())
	}

	// 3. 更新已有草稿（复用缓存的 stable_token，不再重复请求 stable_token）
	beforeTok := tokenCalls.Load()
	res2, err := c.SaveDraft(context.Background(), "wx123", "sec456", DraftRequest{
		Title:   "春茶手记（改）",
		Content: `<section><p>改了一句</p></section>`,
		MediaID: "draft_mid_new",
	})
	if err != nil || res2.MediaID != "draft_mid_new" || res2.Recreated {
		t.Fatalf("更新草稿失败：%v %+v", err, res2)
	}
	if tokenCalls.Load() != beforeTok {
		t.Fatalf("stable_token 应当命中缓存")
	}

	// 4. 旧草稿已在后台发表或删除（40007）时自动退回新建
	res3, err := c.SaveDraft(context.Background(), "wx123", "sec456", DraftRequest{
		Title:   "春茶手记（重存）",
		Content: `<section><p>再存一份</p></section>`,
		MediaID: "draft_mid_gone",
	})
	if err != nil || !res3.Recreated || res3.MediaID != "draft_mid_new" {
		t.Fatalf("40007 自动重建失败：%v %+v", err, res3)
	}

	// 5. 超过 2 万字符直接拦下，提示改用“拷到公众号”
	_, err = c.SaveDraft(context.Background(), "wx123", "sec456", DraftRequest{
		Title:   "超长文",
		Content: "<section>" + strings.Repeat("茶", 20005) + "</section>",
	})
	if !errors.As(err, &prob) || prob.Code != "too_long" {
		t.Fatalf("超长文章未拦截：%v", err)
	}
}
