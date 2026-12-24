// Package bell 有事的时候告诉站主一声：网址、Bark、飞书、企业微信、邮件，用哪几样都行。
package bell

import (
	"bytes"
	"context"
	"crypto/hmac"
	"crypto/sha256"
	"crypto/tls"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"time"
)

// Item 是一个等着回的问题。
type Item struct {
	ID         string    `json:"id"`
	Question   string    `json:"question"`
	HasContact bool      `json:"hasContact"`
	Time       time.Time `json:"time"`
	URL        string    `json:"url,omitempty"`
}

// Message 是要说的一次。一批只有一条。
type Message struct {
	// Site 是网站的名字，URL 是点开去哪里。
	Site, Title, URL string
	Items            []Item
	// More 是没列出来的还有几个。
	More int
	// IsTest 是站主按了“试一试”。
	IsTest bool
}

// most 是正文里最多列几个。
const most = 5

// lines 是正文的几行，一个问题一行。
func (m Message) lines() []string {
	var out []string
	if over := len(m.Items) - most; over > 0 {
		m.Items, m.More = m.Items[:most], m.More+over
	}
	for _, it := range m.Items {
		line := "· " + it.Question
		if it.HasContact {
			line += "（留了联系方式）"
		}
		out = append(out, line)
	}
	if m.More > 0 {
		out = append(out, "还有 "+strconv.Itoa(m.More)+" 个")
	}
	return out
}

func (m Message) text(most int) string {
	head, tail := m.Site+"："+m.Title, ""
	if m.URL != "" {
		tail = "\n" + m.URL
	}
	body := head
	for _, line := range m.lines() {
		if len(body)+len(line)+len(tail)+8 > most {
			body += "\n……"
			break
		}
		body += "\n" + line
	}
	return body + tail
}

// Ways 是往哪里说。空着的就是不用。
type Ways struct {
	// Webhook 是自己的网址，Secret 填了就给每条签个名。
	Webhook string `json:"webhook,omitempty"`
	Secret  string `json:"secret,omitempty"`
	// Bark 是应用里给的那个网址，带着设备的编号。
	Bark string `json:"bark,omitempty"`
	// Feishu、WeCom 是群机器人的网址。
	Feishu       string `json:"feishu,omitempty"`
	FeishuSecret string `json:"feishuSecret,omitempty"`
	WeCom        string `json:"wecom,omitempty"`
	Mail         Mail   `json:"mail,omitzero"`
}

// Way 是一种说的办法的编号。
type Way string

const (
	Webhook Way = "webhook"
	Bark    Way = "bark"
	Feishu  Way = "feishu"
	WeCom   Way = "wecom"
	Email   Way = "mail"
)

// Names 是每一种叫什么。
var Names = map[Way]string{Webhook: "自己的网址", Bark: "Bark", Feishu: "飞书", WeCom: "企业微信", Email: "邮件"}

// Set 是填好了的几种。
func (w Ways) Set() (out []Way) {
	for _, it := range []struct {
		way Way
		on  bool
	}{{Webhook, w.Webhook != ""}, {Bark, w.Bark != ""}, {Feishu, w.Feishu != ""}, {WeCom, w.WeCom != ""}, {Email, w.Mail.IsSet()}} {
		if it.on {
			out = append(out, it.way)
		}
	}
	return out
}

// Trouble 是没说成。只有原因，不带网址：网址里有密钥。
type Trouble struct{ Say string }

func (t *Trouble) Error() string { return t.Say }

var (
	errAddress = &Trouble{"网址不对，要以 https:// 或 http:// 开头"}
	errReach   = &Trouble{"连不上，看看网络和地址"}
)

// Bell 去说。
type Bell struct {
	HTTP *http.Client
	// TLS 是连发信服务器用的，平常是空的。
	TLS *tls.Config
	now func() time.Time
	// tlsPort 是一上来就加密的端口，测试里换成别的。
	tlsPort int
}

// New 是平常用的。
func New() *Bell {
	return &Bell{now: time.Now, tlsPort: 465, HTTP: &http.Client{
		Timeout: 15 * time.Second,
		// 正文里可能有别人问的话，转去别处的不跟。
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
	}}
}

// Ring 用一种办法说一次。
func (b *Bell) Ring(ctx context.Context, ways Ways, way Way, it Message) error {
	switch way {
	case Webhook:
		return b.webhook(ctx, ways.Webhook, ways.Secret, it)
	case Bark:
		return b.bark(ctx, ways.Bark, it)
	case Feishu:
		body := map[string]any{"msg_type": "text", "content": map[string]string{"text": it.text(16 << 10)}}
		if ways.FeishuSecret != "" {
			stamp := strconv.FormatInt(b.now().Unix(), 10)
			// 它的规矩：拿“时间、换行、密钥”当钥匙，给空的内容签名。
			sum := hmac.New(sha256.New, []byte(stamp+"\n"+ways.FeishuSecret))
			body["timestamp"], body["sign"] = stamp, base64.StdEncoding.EncodeToString(sum.Sum(nil))
		}
		return b.post(ctx, ways.Feishu, body, nil, true)
	case WeCom:
		// 一条最多 2048 个字节。
		return b.post(ctx, ways.WeCom, map[string]any{"msgtype": "text", "text": map[string]string{"content": it.text(2000)}}, nil, true)
	case Email:
		return b.mail(ctx, ways.Mail, it)
	}
	return errors.New("没有这种办法")
}

func (b *Bell) webhook(ctx context.Context, to, secret string, it Message) error {
	kind := "question.waiting"
	if it.IsTest {
		kind = "test"
	}
	items := it.Items
	if items == nil {
		items = []Item{}
	}
	return b.post(ctx, to, map[string]any{
		"event": kind, "site": it.Site, "title": it.Title, "url": it.URL, "count": len(it.Items) + it.More, "items": items, "time": b.now().UTC().Format(time.RFC3339),
	}, func(r *http.Request, body []byte) {
		if secret != "" {
			sum := hmac.New(sha256.New, []byte(secret))
			sum.Write(body)
			r.Header.Set("X-Markio-Signature", "sha256="+hex.EncodeToString(sum.Sum(nil)))
		}
	}, false)
}

// bark 的网址是 `https://主机/编号`，后面可能还带着应用里的例子。编号放进正文，不留在对面的访问记录里。
func (b *Bell) bark(ctx context.Context, to string, it Message) error {
	at, err := url.Parse(to)
	if err != nil || at.Host == "" {
		return errAddress
	}
	key, _, _ := strings.Cut(strings.Trim(at.Path, "/"), "/")
	if key == "" {
		return &Trouble{"网址里没有设备的编号，从 Bark 里整个拷过来"}
	}
	at.Path, at.RawPath, at.RawQuery, at.Fragment = "/push", "", "", ""
	text := strings.Join(it.lines(), "\n")
	if text == "" {
		text = it.Title
	}
	body := map[string]any{"device_key": key, "title": it.Site + "：" + it.Title, "body": text, "group": it.Site}
	if it.URL != "" {
		body["url"] = it.URL
	}
	return b.post(ctx, at.String(), body, nil, true)
}

// post 发一份 JSON。saysCode 是对方不管成没成都回 200，要看回答里写的代号。
func (b *Bell) post(ctx context.Context, to string, body any, sign func(*http.Request, []byte), saysCode bool) error {
	at, err := url.Parse(to)
	if err != nil || at.Host == "" || at.Scheme != "https" && at.Scheme != "http" {
		return errAddress
	}
	var data bytes.Buffer
	writer := json.NewEncoder(&data)
	writer.SetEscapeHTML(false)
	if err := writer.Encode(body); err != nil {
		return err
	}
	r, err := http.NewRequestWithContext(ctx, http.MethodPost, to, bytes.NewReader(data.Bytes()))
	if err != nil {
		return errAddress
	}
	r.Header.Set("Content-Type", "application/json; charset=utf-8")
	if sign != nil {
		sign(r, data.Bytes())
	}
	got, err := b.HTTP.Do(r)
	if err != nil {
		return errReach
	}
	defer got.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(got.Body, 64<<10))
	var said struct {
		Code    *int   `json:"code"`
		ErrCode *int   `json:"errcode"`
		Msg     string `json:"msg"`
		ErrMsg  string `json:"errmsg"`
		Message string `json:"message"`
	}
	_ = json.Unmarshal(answer, &said)
	reason := ""
	for _, one := range []string{said.Msg, said.ErrMsg, said.Message} {
		if reason == "" {
			reason = one
		}
	}
	if letters := []rune(reason); len(letters) > 120 {
		reason = string(letters[:119]) + "…"
	}
	isGood := got.StatusCode >= 200 && got.StatusCode < 300
	if isGood && saysCode {
		for _, code := range []*int{said.Code, said.ErrCode} {
			isGood = isGood && (code == nil || *code == 0 || *code == http.StatusOK)
		}
	}
	if isGood {
		return nil
	}
	if reason != "" {
		return &Trouble{"对方没收：" + reason}
	}
	return &Trouble{"对方没收，回的是 " + strconv.Itoa(got.StatusCode)}
}
