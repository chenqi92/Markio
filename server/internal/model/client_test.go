package model

import (
	"context"
	"errors"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

const said = "data: {\"choices\":[{\"delta\":{\"content\":\"好\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n"

// fake 是测试里的假服务，只在本机。
func fake(t *testing.T, how http.HandlerFunc) (*Client, Target, *[]time.Duration) {
	t.Helper()
	server := httptest.NewServer(how)
	t.Cleanup(server.Close)
	client, waits := NewClient(), &[]time.Duration{}
	client.pause = func(ctx context.Context, long time.Duration) error { *waits = append(*waits, long); return ctx.Err() }
	provider, _ := Find("custom")
	return client, Target{Provider: provider, Base: server.URL + "/v1", Key: "假的", Model: "m"}, waits
}

func words(client *Client, to Target) (out string, end Ending, err error) {
	question, _ := Clean("你好")
	err = client.Send(context.Background(), to, Talk{Messages: []Message{{Role: "user", Text: question}}}, func(it Event) {
		out += it.Text
		if it.Kind == End {
			end = it.End
		}
	})
	return out, end, err
}

func Test没开始说的自己再试(t *testing.T) {
	var count atomic.Int32
	client, to, waits := fake(t, func(w http.ResponseWriter, r *http.Request) {
		if count.Add(1) < 3 {
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
		_, _ = io.WriteString(w, said)
	})
	if got, end, err := words(client, to); got != "好" || end != Done || err != nil {
		t.Errorf("得到 %q %s %v", got, end, err)
	}
	if len(*waits) != 2 || (*waits)[0] != time.Second || (*waits)[1] != 3*time.Second {
		t.Errorf("等了 %v", *waits)
	}
	// 一直不行，试过两次就算了。
	count.Store(-100)
	if _, _, err := words(client, to); err == nil || err.Error() != "对面太忙了，等一会儿再试" || count.Load() != -97 {
		t.Errorf("得到 %v，发了 %d 次", err, count.Load()+100)
	}
}

func Test说过字的一次都不再试(t *testing.T) {
	var count atomic.Int32
	client, to, _ := fake(t, func(w http.ResponseWriter, r *http.Request) {
		count.Add(1)
		w.Header().Set("Content-Length", "9999")
		_, _ = io.WriteString(w, "data: {\"choices\":[{\"delta\":{\"content\":\"半句\"}}]}\n\n")
	})
	if got, end, err := words(client, to); got != "半句" || end != Cut || err != nil || count.Load() != 1 {
		t.Errorf("得到 %q %s %v，发了 %d 次", got, end, err, count.Load())
	}
}

func Test不跟着转去别处(t *testing.T) {
	var leaked atomic.Bool
	other := httptest.NewServer(http.HandlerFunc(func(_ http.ResponseWriter, r *http.Request) { leaked.Store(true) }))
	defer other.Close()
	client, to, _ := fake(t, func(w http.ResponseWriter, r *http.Request) {
		http.Redirect(w, r, other.URL, http.StatusTemporaryRedirect)
	})
	if _, _, err := words(client, to); err == nil || leaked.Load() {
		t.Errorf("得到 %v，密钥跟过去了：%v", err, leaked.Load())
	}
	if _, err := client.List(context.Background(), to); err == nil || leaked.Load() {
		t.Errorf("名单得到 %v，密钥跟过去了：%v", err, leaked.Load())
	}
}

func Test人走了就停(t *testing.T) {
	gone := make(chan struct{})
	client, to, _ := fake(t, func(w http.ResponseWriter, r *http.Request) {
		_, _ = io.WriteString(w, "data: {\"choices\":[{\"delta\":{\"content\":\"一\"}}]}\n\n")
		w.(http.Flusher).Flush()
		<-r.Context().Done()
		close(gone)
	})
	ctx, leave := context.WithCancel(context.Background())
	err := client.Send(ctx, to, Talk{}, func(it Event) {
		if it.Kind == Text {
			leave()
		}
	})
	if !errors.Is(err, context.Canceled) {
		t.Errorf("得到 %v", err)
	}
	select {
	case <-gone:
	case <-time.After(5 * time.Second):
		t.Error("对面还在写")
	}
}

func Test一直不说话的算断了(t *testing.T) {
	client, to, _ := fake(t, func(w http.ResponseWriter, r *http.Request) {
		_, _ = io.WriteString(w, "data: {\"choices\":[{\"delta\":{\"content\":\"一\"}}]}\n\n")
		w.(http.Flusher).Flush()
		<-r.Context().Done()
	})
	client.Quiet = 50 * time.Millisecond
	if got, end, err := words(client, to); got != "一" || end != Cut || err != nil {
		t.Errorf("得到 %q %s %v", got, end, err)
	}
}

func Test名单一页一页拉(t *testing.T) {
	client, to, _ := fake(t, func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/v1/models" || r.Header.Get("x-api-key") != "假的" {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		if r.URL.Query().Get("after_id") == "" {
			_, _ = io.WriteString(w, `{"data":[{"id":"a"}],"has_more":true,"last_id":"a"}`)
			return
		}
		_, _ = io.WriteString(w, `{"data":[{"id":"b"}],"has_more":false}`)
	})
	to.Provider, _ = Find("anthropic")
	to.Base = strings.TrimSuffix(to.Base, "/v1")
	list, err := client.List(context.Background(), to)
	if err != nil || len(list) != 2 || list[1].ID != "b" {
		t.Errorf("得到 %v %v", list, err)
	}
}

func Test地址能不能用(t *testing.T) {
	for base, want := range map[string]error{
		"https://api.example.com/v1": nil, "http://127.0.0.1:11434/v1": nil, "http://192.168.1.9:8000/v1/": nil, "http://nas.local:1234": nil, "http://ollama:11434/v1": nil,
		"http://api.example.com/v1": ErrPlain, "http://8.8.8.8/v1": ErrPlain, "ftp://a.b/": ErrAddress, "api.example.com": ErrAddress, "": ErrAddress,
		"https://user:pass@example.com": ErrAddress, "https://example.com/?a=b": ErrAddress,
	} {
		if got := CheckBase(base); got != want {
			t.Errorf("%q：%v，应是 %v", base, got, want)
		}
	}
	if Origin("https://A.example.com/v1") != Origin("https://a.example.com:443/other") || Origin("https://a.example.com") == Origin("http://a.example.com") {
		t.Error("同一处的认不出来，或者不同的当成一处")
	}
}
