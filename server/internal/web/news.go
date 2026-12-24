package web

import (
	"context"
	"crypto/rand"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
)

// 文档库里哪些变了，挂着等的设备马上知道。只管经同步进来的；直接在这台机器上改的，靠客户端自己隔一会儿全看一遍。

const (
	// maxNews 是记着最近多少处，比这还早的就请对方全看一遍。
	maxNews = 1000
	// maxPaths 是一次最多说几处，再多不如全看一遍。
	maxPaths = 200
	// longestWait 是一次最多挂多久，短于常见代理的一分钟。
	longestWait = 50 * time.Second
	// maxWaiting 是一共能挂着几个，每台设备最多几个。
	maxWaiting, maxWaitingEach = 256, 4
	// gather 是知道有变化以后等一等，一起传上来的几篇一次说完。
	gather = 300 * time.Millisecond
)

type change struct {
	path string
	// by 是哪个客户端自己做的，不用再告诉它。
	by string
}

type news struct {
	mu sync.Mutex
	// life 是这一次开着的记号，重开以后以前的位置都不算数。
	life string
	// first 是 changes 里第一处是第几处。
	first   int
	changes []change
	// fresh 在下一次有变化时关上。
	fresh chan struct{}
	// left 在不再等的时候关上。
	left    chan struct{}
	leave   sync.Once
	waiting map[string]int
	total   int
}

func newNews() *news {
	return &news{life: strings.ToLower(rand.Text()[:10]), fresh: make(chan struct{}), left: make(chan struct{}), waiting: map[string]int{}}
}

func (n *news) add(by string, paths ...string) {
	n.mu.Lock()
	defer n.mu.Unlock()
	for _, path := range paths {
		n.changes = append(n.changes, change{path, by})
	}
	if over := len(n.changes) - maxNews; over > 0 {
		n.changes = slices.Clone(n.changes[over:])
		n.first += over
	}
	close(n.fresh)
	n.fresh = make(chan struct{})
}

// close 让挂着的都回去，关服务端时不用干等。
func (n *news) close() { n.leave.Do(func() { close(n.left) }) }

// newsReply 是给客户端的。All 是要全看一遍。
type newsReply struct {
	Mark  string   `json:"mark"`
	All   bool     `json:"all"`
	Paths []string `json:"paths"`
}

// since 是从 mark 以后变了什么，me 自己做的不说。isNews 是有没有值得说的，fresh 在下一次有变化时关上。
func (n *news) since(mark, me string) (reply newsReply, isNews bool, fresh <-chan struct{}) {
	n.mu.Lock()
	defer n.mu.Unlock()
	last := n.first + len(n.changes)
	reply = newsReply{Mark: n.life + "-" + strconv.Itoa(last), Paths: []string{}}
	life, number, _ := strings.Cut(mark, "-")
	from, err := strconv.Atoi(number)
	if err != nil || life != n.life || from < n.first || from > last {
		reply.All = true
		return reply, true, n.fresh
	}
	seen := map[string]bool{}
	for _, it := range n.changes[from-n.first:] {
		if (it.by == "" || it.by != me) && !seen[it.path] {
			seen[it.path] = true
			reply.Paths = append(reply.Paths, it.path)
		}
	}
	if len(reply.Paths) > maxPaths {
		reply.All, reply.Paths = true, []string{}
	}
	return reply, reply.All || len(reply.Paths) > 0, n.fresh
}

// sit 占一个位子，坐满了就不等。
func (n *news) sit(who string) (stand func(), ok bool) {
	n.mu.Lock()
	defer n.mu.Unlock()
	if n.total >= maxWaiting || n.waiting[who] >= maxWaitingEach {
		return nil, false
	}
	n.total++
	n.waiting[who]++
	return func() {
		n.mu.Lock()
		defer n.mu.Unlock()
		n.total--
		if n.waiting[who]--; n.waiting[who] == 0 {
			delete(n.waiting, who)
		}
	}, true
}

// wait 等到有值得说的，或者时间到。
func (n *news) wait(ctx context.Context, mark, me string, long time.Duration) newsReply {
	ctx, stop := context.WithTimeout(ctx, long)
	defer stop()
	reply, isNews, fresh := n.since(mark, me)
	if isNews {
		return reply
	}
	for {
		select {
		case <-ctx.Done():
			return reply
		case <-n.left:
			return reply
		case <-fresh:
		}
		if reply, isNews, fresh = n.since(mark, me); !isNews {
			continue
		}
		select {
		case <-ctx.Done():
		case <-n.left:
		case <-time.After(gather):
		}
		reply, _, _ = n.since(mark, me)
		return reply
	}
}

// clientHeader 是客户端给自己起的名字，随机的，只用来认出自己做的。
const clientHeader = "Markio-Client"

func (s *Server) apiNews(r *http.Request) (any, error) {
	query := r.URL.Query()
	long := longestWait
	if text := query.Get("wait"); text != "" {
		seconds, err := strconv.Atoi(text)
		if err != nil || seconds < 0 {
			return nil, errAPIWait
		}
		long = min(long, time.Duration(min(seconds, 60))*time.Second)
	}
	device, _ := s.device(r)
	stand, ok := s.news.sit(device.ID)
	if !ok {
		return nil, errAPICrowd
	}
	defer stand()
	reply := s.news.wait(r.Context(), query.Get("since"), r.Header.Get(clientHeader), long)
	// 等着的时候被收回的，文件名也不能再给它。
	if _, status := s.device(r); status != http.StatusOK {
		return nil, errAPIKeyGone
	}
	return reply, nil
}
