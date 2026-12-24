// Package model 和大模型说话：有哪几家、怎么发、怎么收、没成的时候怎么说。
//
// 说话的方式只有两种，用例在 `ai/cases`，和几个客户端跑同一份。发出去的字只收 Cleaned，它只能从 Clean 来。
package model

import (
	"bytes"
	_ "embed"
	"encoding/json"
	"errors"
	"net"
	"net/netip"
	"net/url"
	"strings"
)

const (
	// Anthropic 和 OpenAI 是两种说话的方式，不是只有这两家。
	Anthropic = "anthropic"
	OpenAI    = "openai"
)

// Provider 是能接的一家。
type Provider struct {
	ID   string `json:"id"`
	Name string `json:"name"`
	Wire string `json:"wire"`
	Base string `json:"base"`
	// Keys 是去哪里拿密钥。
	Keys string `json:"keys"`
	CN   bool   `json:"cn"`
	// LimitKey 是上限写在哪个名字里，空的是 max_tokens。
	LimitKey string `json:"limitKey"`
	// Usage 是能不能要用量，没写就是能。
	Usage   *bool `json:"usage"`
	Keyless bool  `json:"keyless"`
	Local   bool  `json:"local"`
}

// 程序包不能到自己外面去拿文件，这里放着一份抄来的，测试看着它和 `ai/providers.json` 一个字不差。
//
//go:embed providers.json
var listed []byte

var catalog = func() (all struct {
	About     string     `json:"about"`
	Providers []Provider `json:"providers"`
	Hides     []string   `json:"hides"`
}) {
	if err := decode(listed, &all); err != nil {
		panic("能接哪几家读不出来：" + err.Error())
	}
	return all
}()

// decode 读 JSON，多出来不认识的也算错。
func decode(data []byte, value any) error {
	reader := json.NewDecoder(bytes.NewReader(data))
	reader.DisallowUnknownFields()
	return reader.Decode(value)
}

// Providers 是全部能接的。
func Providers() []Provider { return catalog.Providers }

// Find 按编号找一家。
func Find(id string) (Provider, bool) {
	for _, it := range catalog.Providers {
		if it.ID == id {
			return it, true
		}
	}
	return Provider{}, false
}

var (
	ErrAddress = errors.New("地址要以 https:// 开头，后面是对方的网址")
	ErrPlain   = errors.New("不加密的 http 只能用在本机和家里的地址上")
)

// CheckBase 看一个地址能不能用。密钥会跟着发过去，外面的地址一定要加密。
func CheckBase(base string) error {
	at, err := url.Parse(base)
	if err != nil || at.Host == "" || at.Scheme != "http" && at.Scheme != "https" || at.User != nil || at.RawQuery != "" || at.Fragment != "" {
		return ErrAddress
	}
	if at.Scheme == "http" && !isNearby(at.Hostname()) {
		return ErrPlain
	}
	return nil
}

// isNearby 是本机和家里的地址。
func isNearby(host string) bool {
	if ip, err := netip.ParseAddr(host); err == nil {
		return ip.IsLoopback() || ip.IsPrivate() || ip.IsLinkLocalUnicast()
	}
	return !strings.Contains(host, ".") || strings.HasSuffix(host, ".local") || strings.HasSuffix(host, ".lan") || strings.HasSuffix(host, ".internal")
}

// Origin 是一个地址的协议、主机和端口。密钥只认它，换了地方就不再给。
func Origin(base string) string {
	at, err := url.Parse(base)
	if err != nil {
		return ""
	}
	port := at.Port()
	if port == "" {
		port = map[string]string{"http": "80", "https": "443"}[at.Scheme]
	}
	return at.Scheme + "://" + net.JoinHostPort(strings.ToLower(at.Hostname()), port)
}
