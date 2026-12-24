package bell

import (
	"bufio"
	"context"
	"crypto/hmac"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"mime"
	"net"
	"net/http"
	"net/http/httptest"
	"net/mail"
	"slices"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

var sample = Message{Site: "茶馆", Title: "2 个问题等你回", URL: "https://docs.example.com/desk/questions", More: 3, Items: []Item{
	{ID: "a", Question: "墨水屏能用吗", Time: time.Date(2026, 12, 24, 8, 0, 0, 0, time.UTC)}, {ID: "b", Question: "打 ＊＊＊ 找我", HasContact: true},
}}

type heard struct {
	path   string
	header http.Header
	raw    []byte
	body   map[string]any
}

// listen 是测试里的假对方，answer 是它回什么。
func listen(t *testing.T, status int, answer string) (string, *heard) {
	t.Helper()
	got := &heard{}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		got.path, got.header = r.URL.Path, r.Header
		got.raw, _ = io.ReadAll(r.Body)
		got.body = map[string]any{}
		_ = json.Unmarshal(got.raw, &got.body)
		w.WriteHeader(status)
		_, _ = io.WriteString(w, answer)
	}))
	t.Cleanup(server.Close)
	return server.URL, got
}

func Test每种办法发出去的样子(t *testing.T) {
	b := New()
	b.now = func() time.Time { return time.Unix(1_800_000_000, 0) }
	ring := func(ways Ways, way Way) {
		t.Helper()
		if err := b.Ring(context.Background(), ways, way, sample); err != nil {
			t.Fatal(way, err)
		}
	}
	const words = "茶馆：2 个问题等你回\n· 墨水屏能用吗\n· 打 ＊＊＊ 找我（留了联系方式）\n还有 3 个\nhttps://docs.example.com/desk/questions"

	at, got := listen(t, 200, `{"code":0,"msg":"success"}`)
	ring(Ways{Feishu: at + "/open-apis/bot/v2/hook/x", FeishuSecret: "秘密"}, Feishu)
	if got.body["msg_type"] != "text" || got.body["content"].(map[string]any)["text"] != words || got.body["timestamp"] != "1800000000" {
		t.Errorf("飞书：%s", got.raw)
	}
	sum := hmac.New(sha256.New, []byte("1800000000\n秘密"))
	if got.body["sign"] != base64.StdEncoding.EncodeToString(sum.Sum(nil)) {
		t.Errorf("飞书的签名：%v", got.body["sign"])
	}

	at, got = listen(t, 200, `{"errcode":0,"errmsg":"ok"}`)
	ring(Ways{WeCom: at + "/cgi-bin/webhook/send?key=x"}, WeCom)
	if got.body["msgtype"] != "text" || got.body["text"].(map[string]any)["content"] != words {
		t.Errorf("企业微信：%s", got.raw)
	}

	at, got = listen(t, 200, `{"code":200,"message":"success"}`)
	ring(Ways{Bark: at + "/devkey/推送内容?a=b"}, Bark)
	if got.path != "/push" || got.body["device_key"] != "devkey" || got.body["title"] != "茶馆：2 个问题等你回" || got.body["url"] != sample.URL || !strings.Contains(got.body["body"].(string), "墨水屏") {
		t.Errorf("Bark：%s %s", got.path, got.raw)
	}

	at, got = listen(t, 204, "")
	ring(Ways{Webhook: at + "/hook", Secret: "k"}, Webhook)
	sum = hmac.New(sha256.New, []byte("k"))
	sum.Write(got.raw)
	if got.body["event"] != "question.waiting" || got.body["count"] != 5.0 || len(got.body["items"].([]any)) != 2 || got.header.Get("X-Markio-Signature") != "sha256="+hex.EncodeToString(sum.Sum(nil)) {
		t.Errorf("网址：%s %v", got.raw, got.header)
	}
}

func Test对方没收要说得出来(t *testing.T) {
	b := New()
	for _, it := range []struct {
		way    Way
		status int
		answer string
		want   string
	}{
		{Feishu, 200, `{"code":19021,"msg":"sign match fail"}`, "sign match fail"}, {WeCom, 200, `{"errcode":93000,"errmsg":"invalid webhook url"}`, "invalid webhook url"},
		{Bark, 400, `{"code":400,"message":"failed to get device token"}`, "device token"}, {Webhook, 500, "oops", "500"}, {Webhook, 302, "", "302"},
	} {
		at, _ := listen(t, it.status, it.answer)
		ways := Ways{Webhook: at + "/secret-token", Bark: at + "/secret-token", Feishu: at + "/secret-token", WeCom: at + "/secret-token"}
		err := b.Ring(context.Background(), ways, it.way, sample)
		if err == nil || !strings.Contains(err.Error(), it.want) || strings.Contains(err.Error(), "secret-token") {
			t.Errorf("%s 回 %d：%v", it.way, it.status, err)
		}
	}
	server := httptest.NewServer(http.NotFoundHandler())
	server.Close()
	if err := b.Ring(context.Background(), Ways{Webhook: server.URL + "/secret-token"}, Webhook, sample); err != errReach {
		t.Errorf("连不上：%v", err)
	}
	for _, bad := range []string{"", "docs.example.com", "ftp://a/b", "file:///etc/passwd"} {
		if err := b.Ring(context.Background(), Ways{Webhook: bad}, Webhook, sample); err != errAddress {
			t.Errorf("%q：%v", bad, err)
		}
	}
}

func Test太长的要截短(t *testing.T) {
	long := sample
	for range 200 {
		long.Items = append(long.Items, Item{Question: strings.Repeat("长", 300)})
	}
	if got := long.text(2000); len(got) > 2048 || !strings.HasSuffix(got, sample.URL) {
		t.Errorf("有 %d 个字节", len(got))
	}
	if got := long.text(1 << 20); strings.Count(got, "\n· ") != most || !strings.Contains(got, "还有 200 个") {
		t.Errorf("列了 %d 个", strings.Count(got, "\n· "))
	}
}

// post 是测试里的假发信服务器。
type post struct {
	port   int
	letter chan string
	// plain 是有几句密码是没加密就送来的。
	plain atomic.Int32
}

func office(t *testing.T, cert *tls.Certificate, implicit bool) *post {
	t.Helper()
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { listener.Close() })
	p := &post{port: listener.Addr().(*net.TCPAddr).Port, letter: make(chan string, 1)}
	go func() {
		for {
			line, err := listener.Accept()
			if err != nil {
				return
			}
			if implicit {
				line = tls.Server(line, &tls.Config{Certificates: []tls.Certificate{*cert}})
			}
			p.serve(line, cert, implicit)
		}
	}()
	return p
}

func (p *post) serve(line net.Conn, cert *tls.Certificate, isTLS bool) {
	defer line.Close()
	reader := bufio.NewReader(line)
	say := func(words string) { fmt.Fprint(line, words+"\r\n") }
	say("220 fake")
	for {
		got, err := reader.ReadString('\n')
		if err != nil {
			return
		}
		switch verb := strings.ToUpper(strings.Fields(got + " x")[0]); verb {
		case "EHLO":
			if !isTLS {
				say("250-fake\r\n250-STARTTLS\r\n250 AUTH PLAIN")
			} else {
				say("250-fake\r\n250 AUTH PLAIN")
			}
		case "STARTTLS":
			say("220 go")
			line, isTLS = tls.Server(line, &tls.Config{Certificates: []tls.Certificate{*cert}}), true
			reader = bufio.NewReader(line)
		case "AUTH":
			if !isTLS {
				p.plain.Add(1)
			}
			if data, _ := base64.StdEncoding.DecodeString(strings.Fields(got)[2]); !strings.HasSuffix(string(data), "\x00right") {
				say("535 no: someone@example.com")
				continue
			}
			say("235 ok")
		case "DATA":
			say("354 go")
			var body strings.Builder
			for {
				one, err := reader.ReadString('\n')
				if err != nil || one == ".\r\n" {
					break
				}
				body.WriteString(one)
			}
			p.letter <- body.String()
			say("250 ok")
		case "QUIT":
			say("221 bye")
			return
		default:
			say("250 ok")
		}
	}
}

func Test邮件(t *testing.T) {
	// 借测试服务器的证书，只认它。
	web := httptest.NewTLSServer(http.NotFoundHandler())
	defer web.Close()
	cert, roots := web.TLS.Certificates[0], x509.NewCertPool()
	roots.AddCert(web.Certificate())
	for name, implicit := range map[string]bool{"先连再加密": false, "一上来就加密": true} {
		office := office(t, &cert, implicit)
		b := New()
		b.TLS = &tls.Config{RootCAs: roots}
		if implicit {
			b.tlsPort = office.port
		}
		mine := Mail{Host: "127.0.0.1", Port: office.port, User: "tea@example.com", Password: "right", To: "me@example.com"}
		if err := b.Ring(context.Background(), Ways{Mail: mine}, Email, sample); err != nil {
			t.Fatal(name, err)
		}
		letter, err := mail.ReadMessage(strings.NewReader(<-office.letter))
		if err != nil {
			t.Fatal(name, err)
		}
		subject, _ := new(mime.WordDecoder).DecodeHeader(letter.Header.Get("Subject"))
		raw, _ := io.ReadAll(letter.Body)
		body, err := base64.StdEncoding.DecodeString(strings.ReplaceAll(string(raw), "\r\n", ""))
		if err != nil || subject != "茶馆：2 个问题等你回" || !strings.Contains(string(body), "墨水屏能用吗") || letter.Header.Get("To") != "<me@example.com>" {
			t.Errorf("%s：%q %v\n%s", name, subject, err, body)
		}
		mine.Password = "wrong"
		if err := b.Ring(context.Background(), Ways{Mail: mine}, Email, sample); err == nil || !strings.Contains(err.Error(), "授权码") || strings.Contains(err.Error(), "example.com") {
			t.Errorf("%s：密码不对时说 %v", name, err)
		}
		if office.plain.Load() != 0 {
			t.Errorf("%s：没有加密就把密码交出去了", name)
		}
	}
	// 证书不认得的不发。
	office := office(t, &cert, false)
	if err := New().Ring(context.Background(), Ways{Mail: Mail{Host: "127.0.0.1", Port: office.port, To: "me@example.com", From: "a@example.com"}}, Email, sample); err == nil {
		t.Error("不认得的证书也发了")
	}
	// 想在地址里夹带别的头。
	if err := New().Ring(context.Background(), Ways{Mail: Mail{Host: "127.0.0.1", Port: 1, To: "me@example.com\r\nBcc: x@example.com", From: "a@example.com"}}, Email, sample); err == nil || !strings.Contains(err.Error(), "收信") {
		t.Errorf("夹带的：%v", err)
	}
}

func Test不加密的只给本机发(t *testing.T) {
	for host, want := range map[string]bool{"127.0.0.1": true, "::1": true, "localhost": true, "smtp.example.com": false, "192.168.1.2": false, "": false} {
		if isHere(host) != want {
			t.Errorf("%q 不是 %v", host, want)
		}
	}
}

func Test填了哪几种(t *testing.T) {
	if got := (Ways{}).Set(); len(got) != 0 {
		t.Error(got)
	}
	ways := Ways{Webhook: "a", Bark: "b", Feishu: "c", WeCom: "d", Mail: Mail{Host: "h", To: "t"}}
	if got := ways.Set(); !slices.Equal(got, []Way{Webhook, Bark, Feishu, WeCom, Email}) {
		t.Error(got)
	}
	for _, it := range ways.Set() {
		if Names[it] == "" {
			t.Errorf("%s 没有名字", it)
		}
	}
}
