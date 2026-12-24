package model

import (
	"encoding/json"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"time"
)

// Problem 是没成，和怎么跟人说。
type Problem struct {
	Status int
	// Say 是给人看的一句，More 是对面的原话，只给站主看。
	Say, More string
	// Retry 是值得自己再试一次，等 Wait 秒。
	Retry bool
	Wait  int
}

func (p *Problem) Error() string {
	if p.More != "" {
		return p.Say + "：" + p.More
	}
	return p.Say
}

const (
	sayTooLong   = "太长了，它装不下"
	sayNoMoney   = "账户里的余额不够了"
	sayCannotGet = "连不上，看看网络和地址"
	// patience 是最多等几秒再试，再久就直接说。
	patience = 20
	// maxTries 是最多自己再试几次。
	maxTries = 2
)

// judge 看一次没成的回答。status 是 0 就是连不上，after 是对面说的等多久，tries 是已经再试过几次。
func judge(status int, after string, body []byte, tries int) *Problem {
	code, message := failure(body)
	low := strings.ToLower(code + " " + message)
	has := func(words ...string) bool {
		return slices.ContainsFunc(words, func(word string) bool { return strings.Contains(low, word) })
	}
	it := &Problem{Status: status}
	switch {
	case status == 0:
		it.Say = sayCannotGet
	case status == http.StatusUnauthorized:
		it.Say = "密钥不对，或者没有权限"
	case status == http.StatusForbidden:
		it.Say, it.More = "密钥不对，或者没有权限", message
	case status == http.StatusPaymentRequired:
		it.Say = sayNoMoney
	case status == http.StatusNotFound, status >= 300 && status < 400:
		it.Say = "没有这个模型，或者地址不对"
	case status == http.StatusRequestEntityTooLarge:
		it.Say = sayTooLong
	case (status == http.StatusTooManyRequests || status == http.StatusBadRequest) && has("insufficient_quota", "insufficient balance", "credit balance", "余额"):
		it.Say = sayNoMoney
		return it
	case status == http.StatusTooManyRequests:
		it.Say = "问得太快了，等一会儿再试"
	case status == http.StatusRequestTimeout || status == 502 || status == 503 || status == 504 || status == 529:
		it.Say = "对面太忙了，等一会儿再试"
	case status >= 500:
		it.Say = "对面出错了，等一会儿再试"
	case has("context_length", "context length", "too long", "maximum context", "too many tokens"):
		it.Say = sayTooLong
	default:
		it.Say, it.More = "它不认这个请求", message
	}
	if tries >= maxTries || !slices.Contains([]int{0, 429, 500, 502, 503, 504, 529}, status) {
		return it
	}
	it.Retry, it.Wait = true, 1+2*tries
	if seconds, ok := waitOf(after); ok {
		it.Wait = seconds
	}
	if it.Wait > patience {
		it.Retry, it.Wait = false, 0
	}
	return it
}

// waitOf 读 `retry-after`，写的是几秒或者一个时刻。
func waitOf(after string) (int, bool) {
	if seconds, err := strconv.Atoi(strings.TrimSpace(after)); err == nil && seconds >= 0 {
		return seconds, true
	}
	if at, err := http.ParseTime(after); err == nil {
		return max(0, int(time.Until(at).Seconds()+.999)), true
	}
	return 0, false
}

// failure 从对面的回答里找出原因。
func failure(body []byte) (code, message string) {
	var it struct {
		Error   json.RawMessage `json:"error"`
		Message string          `json:"message"`
	}
	if json.Unmarshal(body, &it) != nil {
		return "", ""
	}
	if code, message = failureOf(it.Error); message == "" {
		message = it.Message
	}
	return code, message
}

// failureOf 读 `error` 里面的。代号可能是字也可能是数，整个也可能只是一句话。
func failureOf(raw json.RawMessage) (code, message string) {
	if json.Unmarshal(raw, &message) == nil {
		return "", cut(message)
	}
	var it struct {
		Type    string `json:"type"`
		Code    any    `json:"code"`
		Message string `json:"message"`
	}
	_ = json.Unmarshal(raw, &it)
	switch value := it.Code.(type) {
	case string:
		code = value
	case float64:
		code = strconv.FormatFloat(value, 'f', -1, 64)
	}
	if code == "" {
		code = it.Type
	}
	return code, cut(it.Message)
}

func cut(words string) string {
	if letters := []rune(words); len(letters) > 300 {
		return string(letters[:299]) + "…"
	}
	return words
}
