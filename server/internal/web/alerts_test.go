package web

import (
	"context"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/shelf"
)

// inbox 是测试里收提醒的假网址，只在本机。
type inbox struct {
	*httptest.Server
	mu     sync.Mutex
	got    []string
	status int
}

func receive(t *testing.T) *inbox {
	t.Helper()
	in := &inbox{status: http.StatusOK}
	in.Server = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		body, _ := io.ReadAll(r.Body)
		in.mu.Lock()
		defer in.mu.Unlock()
		in.got = append(in.got, string(body))
		w.WriteHeader(in.status)
	}))
	t.Cleanup(in.Server.Close)
	return in
}

func (in *inbox) take() []string {
	in.mu.Lock()
	defer in.mu.Unlock()
	out := in.got
	in.got = nil
	return out
}

func (in *inbox) answer(status int) {
	in.mu.Lock()
	defer in.mu.Unlock()
	in.status = status
}

func Test一批问题只说一次(t *testing.T) {
	p, in := open(t, nil), receive(t)
	if got := p.post(p.owner, "/desk/set/alerts", "address", "https://docs.example.com/", "wait", "10", "webhook", in.URL+"/hook/secret-tail"); got.StatusCode != http.StatusSeeOther {
		t.Fatalf("设不上：%d %s", got.StatusCode, got.body)
	}
	for _, words := range []string{"墨水屏能用吗", "怎么导出 PDF", "打 13800138000 找我，想合作"} {
		p.post(p.guest, "/ask", "text", words)
	}
	ctx, now := context.Background(), time.Now()
	p.server.ring(ctx, now)
	if got := in.take(); len(got) != 0 {
		t.Fatalf("刚问就说了：%v", got)
	}
	// 留了联系方式的一分钟就说，别的正等着的一起带上，免得过一会儿又响。
	p.server.ring(ctx, now.Add(2*time.Minute))
	first := in.take()
	if len(first) != 1 || strings.Contains(first[0], "13800138000") || strings.Count(first[0], `"hasContact":true`) != 1 || !strings.Contains(first[0], "https://docs.example.com/desk/questions") || !strings.Contains(first[0], "墨水屏") || !strings.Contains(first[0], "导出 PDF") {
		t.Fatalf("说的是 %v", first)
	}
	// 刚说过又来一批，隔够了再合成一条。
	for _, words := range []string{"能换字体吗", "能不能离线用"} {
		p.post(p.guest, "/ask", "text", words)
	}
	p.server.ring(ctx, now.Add(11*time.Minute))
	if got := in.take(); len(got) != 0 {
		t.Errorf("隔得太近：%v", got)
	}
	p.server.ring(ctx, now.Add(20*time.Minute))
	second := in.take()
	if len(second) != 1 || !strings.Contains(second[0], "换字体") || !strings.Contains(second[0], "离线") || strings.Contains(second[0], "墨水屏") {
		t.Fatalf("说的是 %v", second)
	}
	p.server.ring(ctx, now.Add(24*time.Hour))
	if got := in.take(); len(got) != 0 {
		t.Errorf("第二天又说：%v", got)
	}
	// 重新起来也记得说过了。
	library, err := shelf.OpenLibrary(p.docs)
	if err != nil {
		t.Fatal(err)
	}
	again, err := Open(library, p.server.folder)
	if err != nil {
		t.Fatal(err)
	}
	again.ring(ctx, now.Add(24*time.Hour))
	if got := in.take(); len(got) != 0 {
		t.Errorf("重新起来又说：%v", got)
	}
	// 回过了、解决了的不说；对方接着问的要再说。
	id := p.server.talk.Threads()[0].ID
	if _, err := p.server.talk.Say(id, "能用。", true); err != nil {
		t.Fatal(err)
	}
	p.server.ring(ctx, now.Add(48*time.Hour))
	if got := in.take(); len(got) != 0 {
		t.Errorf("回过的也说：%v", got)
	}
	p.post(p.guest, "/q/"+id, "text", "那怎么设置呢")
	p.server.ring(ctx, now.Add(72*time.Hour))
	if got := in.take(); len(got) != 1 {
		t.Errorf("接着问的没说：%v", got)
	}
}

func Test联系方式要打开才写进提醒(t *testing.T) {
	p, in := open(t, nil), receive(t)
	p.post(p.guest, "/ask", "text", "想合作，微信 abc12345")
	p.post(p.owner, "/desk/set/alerts", "wait", "10", "webhook", in.URL, "contact", "on")
	p.server.ring(context.Background(), time.Now().Add(time.Hour))
	if got := in.take(); len(got) != 1 || !strings.Contains(got[0], "abc12345") {
		t.Errorf("打开了也没写：%v", got)
	}
}

func Test没说成的过一会儿再说(t *testing.T) {
	p, in := open(t, nil), receive(t)
	p.post(p.owner, "/desk/set/alerts", "wait", "10", "webhook", in.URL+"/secret-tail")
	p.post(p.guest, "/ask", "text", "墨水屏能用吗")
	in.answer(http.StatusInternalServerError)
	ctx, now := context.Background(), time.Now().Add(time.Hour)
	p.server.ring(ctx, now)
	p.server.ring(ctx, now.Add(30*time.Second))
	if got := in.take(); len(got) != 1 {
		t.Errorf("没说成的连着说了 %d 次", len(got))
	}
	page := p.get(p.owner, "/desk/set/alerts")
	if !strings.Contains(page.body, "上次没说成") || strings.Contains(page.body, "secret-tail") {
		t.Error("没说成站主不知道，或者网址露出来了")
	}
	if state := p.get(p.owner, "/desk/set/state"); !strings.Contains(state.body, "没说成") || strings.Contains(state.body, "secret-tail") || strings.Contains(state.body, "墨水屏") {
		t.Error("运行情况里没有，或者带着不该有的")
	}
	in.answer(http.StatusOK)
	p.server.ring(ctx, now.Add(3*time.Minute))
	if got := in.take(); len(got) != 1 {
		t.Errorf("好了以后没有补上：%v", got)
	}
}

func Test提醒试一试(t *testing.T) {
	p, in := open(t, nil), receive(t)
	got := p.post(p.owner, "/desk/set/alerts", "do", "try-webhook", "wait", "10", "webhook", in.URL+"/secret-tail", "secret", "签名的密钥")
	if sent := in.take(); len(sent) != 1 || !strings.Contains(got.body, "发出去了") || strings.Contains(got.body, "secret-tail") || strings.Contains(got.body, "签名的密钥") {
		t.Errorf("试一试：%v", sent)
	}
	// 空着的不改，换了网址签名的密钥不跟过去。
	p.post(p.owner, "/desk/set/alerts", "do", "save", "wait", "60")
	if ways := p.server.hidden().Ways; ways.Webhook != in.URL+"/secret-tail" || ways.Secret != "签名的密钥" || p.server.current().Alerts.Wait != 60 {
		t.Errorf("空着的改掉了：%+v", ways)
	}
	p.post(p.owner, "/desk/set/alerts", "do", "save", "wait", "60", "webhook", in.URL+"/别处")
	if ways := p.server.hidden().Ways; ways.Secret != "" {
		t.Error("签名的密钥跟着去了别处")
	}
	if got := p.post(p.owner, "/desk/set/alerts", "do", "try-bark", "wait", "60"); got.StatusCode != http.StatusBadRequest {
		t.Errorf("没填的也能试：%d", got.StatusCode)
	}
	p.post(p.owner, "/desk/set/alerts", "do", "drop-webhook")
	if ways := p.server.hidden().Ways; ways.Webhook != "" {
		t.Error("拿不掉")
	}
	for _, bad := range [][]string{{"webhook", "file:///etc/passwd"}, {"address", "docs.example.com"}, {"port", "99999"}} {
		if got := p.post(p.owner, "/desk/set/alerts", bad...); got.StatusCode != http.StatusBadRequest {
			t.Errorf("%v 是 %d", bad, got.StatusCode)
		}
	}
}
