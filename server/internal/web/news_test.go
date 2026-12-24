package web

import (
	"context"
	"encoding/json"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"
)

// news 问一次有什么变了。
func (p *place) news(secret, since, me, wait string) (newsReply, answer) {
	p.t.Helper()
	request, _ := http.NewRequest(http.MethodGet, p.http.URL+"/api/v1/changes?since="+url.QueryEscape(since)+"&wait="+wait, nil)
	request.SetBasicAuth("markio", secret)
	if me != "" {
		request.Header.Set(clientHeader, me)
	}
	got := p.do(p.guest, request)
	var reply newsReply
	if got.StatusCode == http.StatusOK {
		if err := json.Unmarshal([]byte(got.body), &reply); err != nil {
			p.t.Fatal(err)
		}
	}
	return reply, got
}

func (p *place) dav(secret, method, at, body, me, to string) int {
	p.t.Helper()
	request, _ := http.NewRequest(method, p.http.URL+at, strings.NewReader(body))
	request.SetBasicAuth("markio", secret)
	if me != "" {
		request.Header.Set(clientHeader, me)
	}
	if to != "" {
		request.Header.Set("Destination", p.http.URL+to)
	}
	return p.do(p.guest, request).StatusCode
}

func Test有变化马上知道(t *testing.T) {
	p := open(t, map[string]string{"茶/水温.md": "# 水温\n"})
	secret := p.device("手机")
	start, _ := p.news(secret, "", "a", "0")
	if !start.All || start.Mark == "" {
		t.Fatalf("头一次要全看一遍：%+v", start)
	}
	if again, _ := p.news(secret, start.Mark, "a", "0"); again.All || len(again.Paths) > 0 || again.Mark != start.Mark {
		t.Fatalf("没有变化：%+v", again)
	}
	got := make(chan newsReply, 1)
	began := time.Now()
	go func() {
		reply, _ := p.news(secret, start.Mark, "a", "30")
		got <- reply
	}()
	time.Sleep(100 * time.Millisecond)
	// 自己做的不叫自己，旁边那一份也不说。
	p.dav(secret, "PUT", "/dav/茶/自己写的.md", "x", "a", "")
	p.dav(secret, "PUT", "/dav/茶/.markio-tmp-1", "x", "b", "")
	select {
	case it := <-got:
		t.Fatalf("不该有动静：%+v", it)
	case <-time.After(500 * time.Millisecond):
	}
	p.dav(secret, "MOVE", "/dav/茶/.markio-tmp-1", "", "b", "/dav/茶/新的.md")
	p.dav(secret, "DELETE", "/dav/茶/水温.md", "", "b", "")
	it := <-got
	if spent := time.Since(began); spent > 5*time.Second {
		t.Errorf("等了 %v", spent)
	}
	if want := []string{"茶/新的.md", "茶/水温.md"}; it.All || !slices.Equal(it.Paths, want) {
		t.Fatalf("%+v，应是 %v", it, want)
	}
	// 没说自己是谁的，全都告诉它。
	if every, _ := p.news(secret, start.Mark, "", "0"); len(every.Paths) != 3 {
		t.Errorf("%+v", every)
	}
	if next, _ := p.news(secret, it.Mark, "a", "0"); len(next.Paths) > 0 {
		t.Errorf("说过的又说了一遍：%+v", next)
	}
	// 重开以后的、太早的、看不懂的位置，都请它全看一遍。
	for _, mark := range []string{"old-3", start.Mark + "9999", "乱写的", "-"} {
		if reply, _ := p.news(secret, mark, "a", "30"); !reply.All {
			t.Errorf("%q：%+v", mark, reply)
		}
	}
	if _, bad := p.news(secret, it.Mark, "a", "x"); bad.StatusCode != http.StatusBadRequest {
		t.Errorf("等几秒写错了：%d", bad.StatusCode)
	}
	if _, bad := p.news(password, it.Mark, "a", "0"); bad.StatusCode != http.StatusUnauthorized {
		t.Errorf("密码不对：%d", bad.StatusCode)
	}
}

func Test收回的设备等不到消息(t *testing.T) {
	p := open(t, nil)
	secret := p.device("丢了的")
	other := p.device("别的")
	start, _ := p.news(secret, "", "a", "0")
	status := make(chan int, 1)
	go func() {
		_, got := p.news(secret, start.Mark, "a", "30")
		status <- got.StatusCode
	}()
	time.Sleep(100 * time.Millisecond)
	for _, it := range p.server.keys.Devices() {
		if it.Name == "丢了的" {
			if err := p.server.keys.RemoveDevice(it.ID); err != nil {
				t.Fatal(err)
			}
		}
	}
	p.dav(other, "PUT", "/dav/私事.md", "x", "", "")
	if got := <-status; got != http.StatusUnauthorized {
		t.Errorf("收回以后还告诉它：%d", got)
	}
}

func Test记着的有数(t *testing.T) {
	n := newNews()
	mark := func() string { it, _, _ := n.since("", ""); return it.Mark }
	old := mark()
	for range maxNews + 5 {
		n.add("b", "茶.md")
	}
	if it, _, _ := n.since(old, "a"); !it.All {
		t.Error("太早的要全看一遍")
	}
	now := mark()
	n.add("b", "茶.md", "茶.md", "水.md")
	if it, _, _ := n.since(now, "a"); it.All || !slices.Equal(it.Paths, []string{"茶.md", "水.md"}) {
		t.Errorf("一处只说一次：%+v", it)
	}
	now = mark()
	for i := range maxPaths + 1 {
		n.add("b", strings.Repeat("a", i+1))
	}
	if it, _, _ := n.since(now, "a"); !it.All || len(it.Paths) > 0 {
		t.Error("太多了不如全看一遍")
	}
	var stands []func()
	for range maxWaitingEach {
		stand, ok := n.sit("一")
		if !ok {
			t.Fatal("还有位子")
		}
		stands = append(stands, stand)
	}
	if _, ok := n.sit("一"); ok {
		t.Error("一台设备占太多了")
	}
	if _, ok := n.sit("二"); !ok {
		t.Error("别的设备还能坐")
	}
	stands[0]()
	if _, ok := n.sit("一"); !ok {
		t.Error("走了一个就有位子")
	}
}

func Test关的时候都放回去(t *testing.T) {
	n := newNews()
	start, _, _ := n.since("", "")
	var all sync.WaitGroup
	began := time.Now()
	for range 20 {
		all.Go(func() { n.wait(context.Background(), start.Mark, "a", time.Minute) })
	}
	time.Sleep(50 * time.Millisecond)
	n.close()
	n.close()
	all.Wait()
	if spent := time.Since(began); spent > 2*time.Second {
		t.Errorf("等了 %v 才放", spent)
	}
}
