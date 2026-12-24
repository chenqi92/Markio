package main

import (
	"bytes"
	"fmt"
	"io"
	"net/http"
	"net/http/cgi"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
)

// 令牌对不上回 401。用户名是什么都行。
const gitToken = "T1"

// newGit 是一个空的裸仓库，由真的 git 接待。
func newGit(root, name, format string) (http.Handler, error) {
	if format == "" {
		format = "sha1"
	}
	home := filepath.Join(root, name)
	repo := filepath.Join(home, "notes.git")
	if err := os.MkdirAll(home, 0o755); err != nil {
		return nil, err
	}
	env := append(os.Environ(), "HOME="+home, "GIT_CONFIG_NOSYSTEM=1")
	run := func(args ...string) error {
		c := exec.Command("git", args...)
		c.Env = env
		if out, err := c.CombinedOutput(); err != nil {
			return fmt.Errorf("git %v：%w %s", args, err, out)
		}
		return nil
	}
	if err := run("init", "-q", "--bare", "--object-format="+format, "-b", "main", repo); err != nil {
		return nil, err
	}
	for _, set := range [][2]string{
		{"uploadpack.allowFilter", "true"}, {"uploadpack.allowAnySHA1InWant", "true"}, {"http.receivepack", "true"},
		{"receive.fsckObjects", "true"}, {"gc.auto", "0"}, {"receive.denyNonFastForwards", "true"},
	} {
		if err := run("-C", repo, "config", set[0], set[1]); err != nil {
			return nil, err
		}
	}
	path, err := exec.Command("git", "--exec-path").Output()
	if err != nil {
		return nil, err
	}
	back := &cgi.Handler{
		Path: filepath.Join(strings.TrimSpace(string(path)), "git-http-backend"),
		Dir:  home,
		Env:  []string{"GIT_PROJECT_ROOT=" + home, "GIT_HTTP_EXPORT_ALL=1", "HOME=" + home, "GIT_CONFIG_NOSYSTEM=1"},
	}
	return http.HandlerFunc(func(w http.ResponseWriter, q *http.Request) {
		if _, password, _ := q.BasicAuth(); password != gitToken {
			w.Header().Set("WWW-Authenticate", `Basic realm="fake"`)
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		// 先收全再交给 git：git-http-backend 碰到半截的正文会一直空转，替身退了它还在。
		body, err := io.ReadAll(q.Body)
		if err != nil || q.ContentLength >= 0 && int64(len(body)) != q.ContentLength {
			w.WriteHeader(http.StatusBadRequest)
			return
		}
		q.Body, q.ContentLength, q.TransferEncoding = io.NopCloser(bytes.NewReader(body)), int64(len(body)), nil
		h := *back
		h.Env = append(h.Env[:len(h.Env):len(h.Env)], "GIT_PROTOCOL="+q.Header.Get("Git-Protocol"), "REMOTE_USER=fake")
		h.ServeHTTP(w, q)
	}), nil
}
