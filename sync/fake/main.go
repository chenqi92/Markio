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
	"net/url"
	"os"
	"slices"
	"strconv"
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
	leaks  []string
	serve  http.Handler
	// 接下来几次问变了什么，都当成还没听说。
	late func(times int)
}

// leak 记一笔令牌送错了地方的。只记送到哪里，不记令牌。
func (r *room) leak(what string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.leaks = append(r.leaks, what)
}

// take 拿走攒下的一串。
func (r *room) take(list *[]string) []string {
	r.mu.Lock()
	defer r.mu.Unlock()
	out := append([]string{}, *list...)
	*list = nil
	return out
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

// manner 是要一处新的时候说好的脾气，写在地址的问号后面。
type manner struct {
	kind, format string
	// 列目录一页给几个。within 是列一夹的时候给几个：没说的照真的来，两百个。
	page, within int
	// 单位的盘：增量里不给 cTag。mute 是列一夹的时候也不给。
	work, mute bool
	// 单位的上传地址要带这个主机的令牌，空的是地址自己就是凭据。
	host string
	// 取内容时怎么给：空的转到自带凭据的地址，direct 直接给，graph 转到接口自己的地址，host 转到 host 那里。
	content string
	// 换令牌：rotate 是用过的续期令牌当场作废，refuse 是不给 host 的令牌。
	rotate, refuse bool
	// Dropbox 几个一起写的，后来的拦下来。
	busy bool
	// longpoll 最多真的等这么久，零是照它要的等。
	poll time.Duration
}

// belongs 是每一家认识的开关。
var belongs = map[string]string{
	"git":      "format",
	"onedrive": "page work mute host content rotate refuse",
	"dropbox":  "page busy poll",
}

// read 看懂开关。写错名字、写错值、写了别家的都不收：悄悄当成没开，测的就不是想测的那一样。
func read(q url.Values) (m manner, err error) {
	m.page, m.within = 5, 200
	own, ok := belongs[q.Get("kind")]
	if !ok {
		return m, fmt.Errorf("没有这一家：%q", q.Get("kind"))
	}
	for key, values := range q {
		if key != "kind" && !slices.Contains(strings.Fields(own), key) || len(values) != 1 {
			return m, fmt.Errorf("%s 没有这个开关，或者写了两遍：%q", q.Get("kind"), key)
		}
		v, on := values[0], false
		switch key {
		case "page", "poll":
			n, bad := strconv.Atoi(v)
			if bad != nil || n < 1 {
				return m, fmt.Errorf("%s 要是正整数：%q", key, v)
			}
			if key == "page" {
				m.page, m.within = n, min(n, 200)
			} else {
				m.poll = time.Duration(n) * time.Millisecond
			}
			continue
		case "work", "mute", "rotate", "refuse", "busy":
			if v != "1" && v != "0" {
				return m, fmt.Errorf("%s 只有 1 和 0：%q", key, v)
			}
			on = v == "1"
		}
		switch key {
		case "kind":
			m.kind = v
		case "format":
			m.format = v
		case "host":
			m.host = v
		case "content":
			m.content = v
		case "work":
			m.work = on
		case "mute":
			m.mute = on
		case "rotate":
			m.rotate = on
		case "refuse":
			m.refuse = on
		case "busy":
			m.busy = on
		}
	}
	if !slices.Contains([]string{"", "direct", "graph", "host"}, m.content) || m.content == "host" && m.host == "" {
		return m, fmt.Errorf("content 只有 direct、graph、host，host 还要说是哪个主机：%q", m.content)
	}
	return m, nil
}

func (h *house) make(m manner) (string, error) {
	h.mu.Lock()
	defer h.mu.Unlock()
	name := fmt.Sprintf("%s%d", m.kind, len(h.rooms)+1)
	base := h.base + "/" + name
	r := &room{}
	switch m.kind {
	case "git":
		g, err := newGit(h.root, name, m.format)
		if err != nil {
			return "", err
		}
		r.serve = g
	case "onedrive":
		d := newOneDrive(base, m, r.leak)
		r.serve, r.late = d, d.late
	case "dropbox":
		b := newDropbox(m, r.leak)
		r.serve, r.late = b, b.late
	default:
		return "", fmt.Errorf("没有这一家：%q", m.kind)
	}
	r.serve = http.StripPrefix("/"+name, r.serve)
	h.rooms[name] = r
	return name, nil
}

func (h *house) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	name, rest, _ := strings.Cut(strings.TrimPrefix(q.URL.Path, "/"), "/")
	if name == "new" && q.Method == http.MethodPost {
		m, err := read(q.URL.Query())
		made := ""
		if err == nil {
			made, err = h.make(m)
		}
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
		in := json.NewDecoder(q.Body)
		in.DisallowUnknownFields()
		if err := in.Decode(&f); err != nil {
			http.Error(w, err.Error(), http.StatusBadRequest)
			return
		}
		r.mu.Lock()
		r.faults = append(r.faults, &f)
		r.mu.Unlock()
	case rest == "asked":
		// 问过些什么，问完就清掉。
		tell(w, http.StatusOK, r.take(&r.asked))
	case rest == "lag" && q.Method == http.MethodPost && r.late != nil:
		times, err := strconv.Atoi(q.URL.Query().Get("times"))
		if err != nil {
			times = 1
		}
		r.late(times)
	case rest == "leaks":
		tell(w, http.StatusOK, r.take(&r.leaks))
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
