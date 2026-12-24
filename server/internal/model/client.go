package model

import (
	"bytes"
	"context"
	"errors"
	"io"
	"net/http"
	"time"
)

// Client 去发，去收。
type Client struct {
	HTTP *http.Client
	// Quiet 是多久一个字都没来就算断了。
	Quiet time.Duration
	// pause 等几秒再试，测试里不真等。
	pause func(context.Context, time.Duration) error
}

// NewClient 是平常用的。
func NewClient() *Client {
	transport := http.DefaultTransport.(*http.Transport).Clone()
	transport.ResponseHeaderTimeout = 90 * time.Second
	return &Client{Quiet: 90 * time.Second, HTTP: &http.Client{
		Transport: transport,
		// 转去别处时密钥会跟着走，一律不跟。
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
	}}
}

func (c *Client) wait(ctx context.Context, long time.Duration) error {
	if c.pause != nil {
		return c.pause(ctx, long)
	}
	timer := time.NewTimer(long)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		return ctx.Err()
	case <-timer.C:
		return nil
	}
}

// Send 发一串话，收到一件事叫一声 on。没开始说就没成的自己再试，说过字的一次都不试。返回的错要么是 *Problem，要么是 ctx 的。
func (c *Client) Send(ctx context.Context, to Target, talk Talk, on func(Event)) error {
	written, err := to.request(talk)
	if err != nil {
		return err
	}
	for tries := 0; ; tries++ {
		problem := c.once(ctx, to, written, tries, on)
		if ctx.Err() != nil {
			return ctx.Err()
		}
		if problem == nil {
			return nil
		}
		if !problem.Retry {
			return problem
		}
		if err := c.wait(ctx, time.Duration(problem.Wait)*time.Second); err != nil {
			return err
		}
	}
}

// once 发一次。开始说了以后不管怎么停，都从 on 里说，不算没成。
func (c *Client) once(ctx context.Context, to Target, written request, tries int, on func(Event)) *Problem {
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	asked, err := http.NewRequestWithContext(ctx, http.MethodPost, written.url, bytes.NewReader(written.body))
	if err != nil {
		return &Problem{Say: sayCannotGet}
	}
	for name, value := range written.headers {
		asked.Header.Set(name, value)
	}
	got, err := c.HTTP.Do(asked)
	if err != nil {
		return judge(0, "", nil, tries)
	}
	defer got.Body.Close()
	if got.StatusCode != http.StatusOK {
		body, _ := io.ReadAll(io.LimitReader(got.Body, 64<<10))
		return judge(got.StatusCode, got.Header.Get("Retry-After"), body, tries)
	}
	reader, buffer := NewReader(to.Provider.Wire), make([]byte, 32<<10)
	// 对面连着却不说话，不能一直等。
	quiet := time.AfterFunc(c.Quiet, stop)
	defer quiet.Stop()
	for !reader.isOver {
		count, err := got.Body.Read(buffer)
		quiet.Reset(c.Quiet)
		for _, it := range reader.Feed(buffer[:count]) {
			on(it)
		}
		if err != nil {
			for _, it := range reader.Close() {
				on(it)
			}
			break
		}
	}
	return nil
}

// List 拉名单。
func (c *Client) List(ctx context.Context, to Target) ([]Choice, error) {
	var out []Choice
	at := to.modelsURL()
	// 名单再长也不会有这么多页，免得对面一直说还有。
	for range 20 {
		asked, err := http.NewRequestWithContext(ctx, http.MethodGet, at, nil)
		if err != nil {
			return nil, &Problem{Say: sayCannotGet}
		}
		for name, value := range to.credentials() {
			asked.Header.Set(name, value)
		}
		got, err := c.HTTP.Do(asked)
		if err != nil {
			return nil, judge(0, "", nil, maxTries)
		}
		body, err := io.ReadAll(io.LimitReader(got.Body, 16<<20))
		got.Body.Close()
		if got.StatusCode != http.StatusOK {
			return nil, judge(got.StatusCode, "", body, maxTries)
		}
		if err != nil {
			return nil, judge(0, "", nil, maxTries)
		}
		page, next, err := readList(at, body)
		if err != nil {
			return nil, &Problem{Status: got.StatusCode, Say: "没有这个模型，或者地址不对"}
		}
		out = append(out, page...)
		if next == "" {
			return out, nil
		}
		at = next
	}
	return out, nil
}

// AsProblem 是 Send 和 List 返回的错里给人看的那一句。
func AsProblem(err error) (*Problem, bool) {
	var it *Problem
	return it, errors.As(err, &it)
}
