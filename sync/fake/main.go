// 假的对面：给几端的同步测试用，不连任何真的服务。
//
//	go run . -at 127.0.0.1:0 -root /某个空文件夹
//
// 起来以后在标准输出写一行 JSON，说各家的地址。每个测试先 POST /new 要一处新的，互不相干。
// 要它出错时 POST /{名字}/fault，正文是 Fault；一条用完就没了。
package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"strings"
	"sync"
	"time"
)

// Fault 是一次故障。
type Fault struct {
	// 请求的方法和地址里要有的字，空的是都算。
	Method string `json:"method"`
	Path   string `json:"path"`
	// 先放过几次。
	Skip int `json:"skip"`
	// 连着出几次，0 当成 1。
	Times int `json:"times"`
	// 回这个状态，不真的做。
	Status  int               `json:"status"`
	Headers map[string]string `json:"headers"`
	Body    string            `json:"body"`
	// 事情做成了，但不给回音，直接断开。
	Lose bool `json:"lose"`
	// 回答只给前这么多字节就断开。
	Cut int `json:"cut"`
	// 做之前先等多少毫秒。
	Wait int `json:"wait"`
}

// room 是一处来源：一个仓库、一个盘。
type room struct {
	mu     sync.Mutex
	faults []*Fault
	asked  []string
	serve  http.Handler
}

func (r *room) fault(q *http.Request) *Fault {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.asked = append(r.asked, q.Method+" "+q.URL.RequestURI())
	for i, f := range r.faults {
		if f.Method != "" && f.Method != q.Method || !strings.Contains(q.URL.RequestURI(), f.Path) {
			continue
		}
		if f.Skip > 0 {
			f.Skip--
			continue
		}
		if f.Times--; f.Times <= 0 {
			r.faults = append(r.faults[:i:i], r.faults[i+1:]...)
		}
		return f
	}
	return nil
}

// short 把回答截在半路。
type short struct {
	http.ResponseWriter
	left int
}

func (s *short) Write(b []byte) (int, error) {
	if len(b) > s.left {
		s.ResponseWriter.Write(b[:s.left])
		s.ResponseWriter.(http.Flusher).Flush()
		panic(http.ErrAbortHandler)
	}
	s.left -= len(b)
	return s.ResponseWriter.Write(b)
}

// deaf 什么都不说。
type deaf struct{ h http.Header }

func (d deaf) Header() http.Header         { return d.h }
func (d deaf) Write(b []byte) (int, error) { return len(b), nil }
func (d deaf) WriteHeader(int)             {}

func (r *room) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	f := r.fault(q)
	if f == nil {
		r.serve.ServeHTTP(w, q)
		return
	}
	time.Sleep(time.Duration(f.Wait) * time.Millisecond)
	switch {
	case f.Status != 0:
		for k, v := range f.Headers {
			w.Header().Set(k, v)
		}
		w.WriteHeader(f.Status)
		w.Write([]byte(f.Body))
	case f.Lose:
		r.serve.ServeHTTP(deaf{http.Header{}}, q)
		panic(http.ErrAbortHandler)
	case f.Cut > 0:
		r.serve.ServeHTTP(&short{w, f.Cut}, q)
	default:
		r.serve.ServeHTTP(w, q)
	}
}

type house struct {
	mu    sync.Mutex
	rooms map[string]*room
	root  string
	base  string
}

func (h *house) make(kind, format string) (string, error) {
	h.mu.Lock()
	defer h.mu.Unlock()
	name := fmt.Sprintf("%s%d", kind, len(h.rooms)+1)
	base := h.base + "/" + name
	var serve http.Handler
	switch kind {
	case "git":
		g, err := newGit(h.root, name, format)
		if err != nil {
			return "", err
		}
		serve = g
	case "onedrive":
		serve = newOneDrive(base)
	case "dropbox":
		serve = newDropbox()
	default:
		return "", fmt.Errorf("没有这一家：%q", kind)
	}
	h.rooms[name] = &room{serve: http.StripPrefix("/"+name, serve)}
	return name, nil
}

func (h *house) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	name, rest, _ := strings.Cut(strings.TrimPrefix(q.URL.Path, "/"), "/")
	if name == "new" && q.Method == http.MethodPost {
		made, err := h.make(q.URL.Query().Get("kind"), q.URL.Query().Get("format"))
		if err != nil {
			http.Error(w, err.Error(), http.StatusBadRequest)
			return
		}
		tell(w, http.StatusOK, map[string]string{"name": made, "at": h.base + "/" + made})
		return
	}
	h.mu.Lock()
	r := h.rooms[name]
	h.mu.Unlock()
	switch {
	case r == nil:
		http.NotFound(w, q)
	case rest == "fault" && q.Method == http.MethodPost:
		var f Fault
		if err := json.NewDecoder(q.Body).Decode(&f); err != nil {
			http.Error(w, err.Error(), http.StatusBadRequest)
			return
		}
		r.mu.Lock()
		r.faults = append(r.faults, &f)
		r.mu.Unlock()
	case rest == "asked":
		// 问过些什么，问完就清掉。
		r.mu.Lock()
		asked := r.asked
		r.asked = nil
		r.mu.Unlock()
		tell(w, http.StatusOK, append([]string{}, asked...))
	default:
		r.ServeHTTP(w, q)
	}
}

func tell(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	json.NewEncoder(w).Encode(v)
}

func main() {
	at := flag.String("at", "127.0.0.1:0", "听在哪里")
	root := flag.String("root", "", "仓库放在哪个文件夹")
	flag.Parse()
	if *root == "" {
		dir, err := os.MkdirTemp("", "markio-fake-")
		if err != nil {
			log.Fatal(err)
		}
		*root = dir
	}
	l, err := net.Listen("tcp", *at)
	if err != nil {
		log.Fatal(err)
	}
	h := &house{rooms: map[string]*room{}, root: *root, base: "http://" + l.Addr().String()}
	json.NewEncoder(os.Stdout).Encode(map[string]string{"at": h.base, "root": *root})
	log.Fatal(http.Serve(l, h))
}
