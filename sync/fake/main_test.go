package main

import (
	"bytes"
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

func start(t *testing.T, kind string) side {
	h := &house{rooms: map[string]*room{}, root: t.TempDir()}
	s := httptest.NewServer(h)
	t.Cleanup(s.Close)
	h.base = s.URL
	name, err := h.make(kind, "")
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
	s := start(t, "git")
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
	s := start(t, "git")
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

func Test微软的盘(t *testing.T) {
	s := start(t, "onedrive")
	const me = "/v1.0/me/drive"
	root := s.want(200, "GET", me+"/root", "")["id"].(string)
	f := s.want(201, "POST", me+"/items/"+root+"/children", `{"name":"笔记","folder":{}}`)["id"].(string)
	made := func(name, text string) map[string]any {
		return s.want(201, "PUT", me+"/items/"+f+":/"+name+":/content?@microsoft.graph.conflictBehavior=fail", text)
	}
	tea := made("tea.md", "一")
	s.want(409, "PUT", me+"/items/"+f+":/TEA.md:/content?@microsoft.graph.conflictBehavior=fail", "二")
	for i := range 9 {
		made(fmt.Sprintf("n%d.md", i), "x")
	}
	walk := func(at string) (map[string]bool, string) {
		seen := map[string]bool{}
		for {
			out := s.want(200, "GET", at, "")
			for _, v := range out["value"].([]any) {
				item := v.(map[string]any)
				if item["deleted"] != nil {
					seen["-"+item["id"].(string)] = true
				} else {
					seen[item["name"].(string)] = true
				}
			}
			if next, ok := out["@odata.nextLink"].(string); ok {
				at = next
				continue
			}
			return seen, out["@odata.deltaLink"].(string)
		}
	}
	all, mark := walk(me + "/root/delta")
	if len(all) != 12 {
		t.Fatalf("该有 12 样：%v", all)
	}
	id := tea["id"].(string)
	up := s.want(200, "POST", me+"/items/"+id+"/createUploadSession", "{}", "If-Match", tea["cTag"].(string))["uploadUrl"].(string)
	s.want(401, "PUT", up, "新", "Content-Range", "bytes 0-2/3")
	s.want(200, "PUT", up, "新", "Content-Range", "bytes 0-2/3", "Authorization", "")
	s.want(412, "POST", me+"/items/"+id+"/createUploadSession", "{}", "If-Match", tea["cTag"].(string))
	s.want(412, "DELETE", me+"/items/"+id, "", "If-Match", tea["cTag"].(string))
	if now, _ := walk(mark); !now["tea.md"] || now["n1.md"] {
		t.Fatalf("只该说变了的：%v", now)
	}
	_, mark = walk(mark)
	s.want(204, "DELETE", me+"/items/"+id, "")
	if now, _ := walk(mark); !now["-"+id] {
		t.Fatalf("删了要说：%v", now)
	}
	s.want(410, "GET", me+"/root/delta?token=999", "")
	s.want(200, "POST", "/fault", `{"path":"/root/delta","status":429,"headers":{"Retry-After":"7"}}`)
	s.want(429, "GET", me+"/root/delta", "")
	s.want(200, "GET", me+"/root/delta", "")
}

func Test另一家盘(t *testing.T) {
	s := start(t, "dropbox")
	up := func(status int, arg, text string) map[string]any {
		t.Helper()
		return s.want(status, "POST", "/2/files/upload", text, "Dropbox-API-Arg", arg)
	}
	tea := up(200, `{"path":"/\u7b14\u8bb0/tea.md","mode":"add","strict_conflict":true}`, "一")
	up(409, `{"path":"/\u7b14\u8bb0/Tea.md","mode":"add","strict_conflict":true}`, "二")
	rev := tea["rev"].(string)
	with := func(rev string) string {
		return `{"path":"/\u7b14\u8bb0/tea.md","mode":{".tag":"update","update":"` + rev + `"},"strict_conflict":true}`
	}
	now := up(200, with(rev), "新")["rev"].(string)
	up(409, with(rev), "旧的")
	out := s.want(200, "POST", "/2/files/list_folder", `{"path":"/笔记","recursive":true}`)
	if len(out["entries"].([]any)) == 0 {
		t.Fatal("没列出来")
	}
	cursor := out["cursor"].(string)
	s.want(409, "POST", "/2/files/delete_v2", `{"path":"/笔记/tea.md","parent_rev":"`+rev+`"}`)
	s.want(409, "POST", "/2/files/move_v2", `{"from_path":"/笔记/tea.md","to_path":"/笔记/Tea.md"}`)
	s.want(200, "POST", "/2/files/delete_v2", `{"path":"/笔记/tea.md","parent_rev":"`+now+`"}`)
	raw, _ := json.Marshal(map[string]string{"cursor": cursor})
	out = s.want(200, "POST", "/2/files/list_folder/continue", string(raw))
	if !bytes.Contains(must(json.Marshal(out)), []byte(`"deleted"`)) {
		t.Fatalf("删了要说：%v", out)
	}
	s.want(409, "POST", "/2/files/list_folder", `{"path":"/没有"}`)
	s.want(409, "POST", "/2/files/list_folder/continue", `{"cursor":"old"}`)
}

func must[T any](v T, err error) T {
	if err != nil {
		panic(err)
	}
	return v
}
