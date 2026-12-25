package main

import (
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

type side struct {
	t    *testing.T
	base string
}

// start 开一处新的，query 和 /new 后面写的一样。
func start(t *testing.T, query string) side {
	t.Helper()
	h := &house{rooms: map[string]*room{}, root: t.TempDir()}
	s := httptest.NewServer(h)
	t.Cleanup(s.Close)
	h.base = s.URL
	m, err := read(must(parse(query)))
	if err != nil {
		t.Fatal(err)
	}
	name, err := h.make(m)
	if err != nil {
		t.Fatal(err)
	}
	return side{t, s.URL + "/" + name}
}

func (s side) ask(method, at, body string, heads ...string) (int, map[string]any) {
	s.t.Helper()
	if !strings.HasPrefix(at, "http") {
		at = s.base + at
	}
	q, _ := http.NewRequest(method, at, strings.NewReader(body))
	q.Header.Set("Authorization", bearer)
	for i := 0; i+1 < len(heads); i += 2 {
		if heads[i+1] == "" {
			q.Header.Del(heads[i])
		} else {
			q.Header.Set(heads[i], heads[i+1])
		}
	}
	r, err := http.DefaultClient.Do(q)
	if err != nil {
		return 0, nil
	}
	defer r.Body.Close()
	raw, _ := io.ReadAll(r.Body)
	var out map[string]any
	if json.Unmarshal(raw, &out) != nil {
		out = map[string]any{"raw": string(raw)}
	}
	return r.StatusCode, out
}

func (s side) want(status int, method, at, body string, heads ...string) map[string]any {
	s.t.Helper()
	got, out := s.ask(method, at, body, heads...)
	if got != status {
		s.t.Fatalf("%s %s：要 %d，来了 %d %v", method, at, status, got, out)
	}
	return out
}

func Test真的git能克隆能推(t *testing.T) {
	s := start(t, "kind=git")
	dir := t.TempDir()
	git := func(ok bool, args ...string) {
		t.Helper()
		c := exec.Command("git", args...)
		c.Dir = dir
		c.Env = append(os.Environ(), "GIT_CONFIG_NOSYSTEM=1", "HOME="+dir, "GIT_TERMINAL_PROMPT=0", "GIT_AUTHOR_NAME=a", "GIT_AUTHOR_EMAIL=a@example.com", "GIT_COMMITTER_NAME=a", "GIT_COMMITTER_EMAIL=a@example.com")
		if out, err := c.CombinedOutput(); (err == nil) != ok {
			t.Fatalf("git %v：%v\n%s", args, err, out)
		}
	}
	at := strings.Replace(s.base, "http://", "http://me:"+gitToken+"@", 1) + "/notes.git"
	git(false, "clone", "-q", strings.Replace(at, gitToken, "bad", 1), "x")
	git(true, "clone", "-q", at, "a")
	os.WriteFile(filepath.Join(dir, "a", "茶.md"), []byte("春茶\n"), 0o644)
	git(true, "-C", "a", "add", "-A")
	git(true, "-C", "a", "commit", "-q", "-m", "一")
	git(true, "-C", "a", "push", "-q", "origin", "HEAD:main")
	git(true, "clone", "-q", "--filter=blob:none", "--depth=1", at, "b")
	if got, _ := os.ReadFile(filepath.Join(dir, "b", "茶.md")); string(got) != "春茶\n" {
		t.Fatalf("克隆下来的是 %q", got)
	}
	// 推到了，但没听见回音。
	s.want(200, "POST", "/fault", `{"method":"POST","path":"git-receive-pack","lose":true}`)
	os.WriteFile(filepath.Join(dir, "a", "茶.md"), []byte("新茶\n"), 0o644)
	git(true, "-C", "a", "commit", "-qam", "二")
	git(false, "-C", "a", "push", "-q", "origin", "HEAD:main")
	git(true, "clone", "-q", at, "c")
	if got, _ := os.ReadFile(filepath.Join(dir, "c", "茶.md")); string(got) != "新茶\n" {
		t.Fatalf("没听见回音，但该是写进去了：%q", got)
	}
}

// 话说到一半人走了：不能交给 git，不然它会一直空转下去。
func Test推到一半断了不去叫git(t *testing.T) {
	s := start(t, "kind=git")
	at, _ := url.Parse(s.base)
	c, err := net.Dial("tcp", at.Host)
	if err != nil {
		t.Fatal(err)
	}
	fmt.Fprintf(c, "POST %s/notes.git/git-receive-pack HTTP/1.1\r\nHost: %s\r\nAuthorization: Basic bWU6VDE=\r\nContent-Type: application/x-git-receive-pack-request\r\nContent-Length: 584\r\n\r\n0000", at.Path, at.Host)
	c.(*net.TCPConn).CloseWrite()
	got, _ := io.ReadAll(c)
	c.Close()
	if !strings.HasPrefix(string(got), "HTTP/1.1 400") {
		t.Fatalf("该回 400：%q", got)
	}
}

func must[T any](v T, err error) T {
	if err != nil {
		panic(err)
	}
	return v
}

func parse(text string) (url.Values, error) { return url.ParseQuery(text) }

func escape(text string) string { return strings.ReplaceAll(url.QueryEscape(text), "+", "%20") }
