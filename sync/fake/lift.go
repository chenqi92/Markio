package main

import (
	"encoding/json"
	"fmt"
	"net/http"
	"strconv"
)

// lift 是一次上传会话。
type lift struct {
	id, up, name string
	// 照名字开的，不是照编号。
	fresh bool
	// 撞了怎么办。
	mode string
	// 开的时候带着的条件，交的时候再核对一次。没带的不核对，谁后写谁算。
	match string
	size  int
	data  []byte
}

const (
	step  = 320 << 10
	sheer = 60 << 20
)

// session 开一次会话。没写明撞了怎么办的，文档说是 fail：照编号去换已经有的，最后也会 409。
func (d *oneDrive) session(w http.ResponseWriter, q *http.Request, l *lift, body []byte) {
	var ask struct {
		Item struct {
			Conflict string          `json:"@microsoft.graph.conflictBehavior"`
			Name     string          `json:"name"`
			About    string          `json:"description"`
			Size     int             `json:"fileSize"`
			Times    json.RawMessage `json:"fileSystemInfo"`
		} `json:"item"`
		Defer bool `json:"deferCommit"`
	}
	err := strict(q, body, &ask)
	mode, ok := clash(ask.Item.Conflict, "fail")
	if err != nil || !ok || ask.Defer || ask.Item.Name != "" && ask.Item.Name != l.name {
		fail(w, 400, "invalidRequest")
		return
	}
	if l.fresh && mode == "fail" && d.child(l.up, l.name) != nil {
		fail(w, 409, "nameAlreadyExists")
		return
	}
	d.next++
	key := fmt.Sprintf("s%d", d.next)
	l.mode, l.match = mode, q.Header.Get("If-Match")
	d.lifted[key] = l
	at := d.base + "/up/" + key
	if d.host != "" {
		at = d.base + "/site/up/" + key
	}
	tell(w, 200, map[string]any{"uploadUrl": at, "expirationDateTime": "2027-01-01T00:00:00Z"})
}

func (l *lift) say(w http.ResponseWriter, status int) {
	tell(w, status, map[string]any{"expirationDateTime": "2027-01-01T00:00:00Z", "nextExpectedRanges": []string{fmt.Sprintf("%d-", len(l.data))}})
}

// lift 收一片。交完了的、停掉的、没开过的都是没有。
func (d *oneDrive) lift(w http.ResponseWriter, q *http.Request, key string, body []byte) {
	l := d.lifted[key]
	if l == nil {
		fail(w, 404, "itemNotFound")
		return
	}
	switch q.Method {
	case "GET":
		l.say(w, 200)
		return
	case "DELETE":
		delete(d.lifted, key)
		w.WriteHeader(204)
		return
	case "PUT":
	default:
		fail(w, 400, "invalidRequest")
		return
	}
	var from, to, all int
	n, err := fmt.Sscanf(q.Header.Get("Content-Range"), "bytes %d-%d/%d", &from, &to, &all)
	isLast := to+1 == all
	switch {
	case err != nil || n != 3 || len(body) != to-from+1 || to >= all || l.size != 0 && l.size != all:
		fail(w, 400, "invalidRequest")
		return
	case len(body) >= sheer || !isLast && len(body)%step != 0:
		fail(w, 400, "invalidRequest")
		return
	case from != len(l.data):
		// 收过的、跳着来的，都要先问一声该从哪里接。
		fail(w, 416, "invalidRange")
		return
	}
	l.size, l.data = all, append(l.data, body...)
	if !isLast {
		l.say(w, 202)
		return
	}
	delete(d.lifted, key)
	d.commit(w, l)
}

func (d *oneDrive) commit(w http.ResponseWriter, l *lift) {
	if l.fresh {
		up := d.things[l.up]
		if up == nil || up.gone {
			fail(w, 404, "itemNotFound")
			return
		}
		if old := d.child(l.up, l.name); old != nil && l.match != "" && l.match != "*" && l.match != d.cTag(old) && l.match != d.eTag(old) {
			fail(w, 412, "preconditionFailed")
			return
		}
		d.put(w, l.up, l.name, l.mode, l.data)
		return
	}
	t := d.things[l.id]
	switch {
	case t == nil || t.gone:
		fail(w, 404, "itemNotFound")
	case l.match != "" && l.match != "*" && l.match != d.cTag(t) && l.match != d.eTag(t):
		fail(w, 412, "preconditionFailed")
	case l.mode != "replace":
		fail(w, 409, "nameAlreadyExists")
	default:
		// 照编号换掉的，中间改了名、挪了地方也还是它。
		t.data, t.ctag = l.data, t.ctag+1
		d.touch(t)
		tell(w, 200, d.say(t, false))
	}
}

// point 说内容在哪里取：平常转到一个自带凭据的地址去。
func (d *oneDrive) point(w http.ResponseWriter, t *thing) {
	if d.content == "direct" {
		send(w, t.data)
		return
	}
	d.next++
	key := fmt.Sprintf("d%d", d.next)
	d.fetched[key] = t.id
	at := map[string]string{"": "/down/", "graph": "/v1.0/me/drive/test/content/", "host": "/site/down/"}[d.content]
	w.Header().Set("Location", d.base+at+key)
	w.WriteHeader(http.StatusFound)
}

func (d *oneDrive) fetch(w http.ResponseWriter, q *http.Request, key string) {
	t := d.things[d.fetched[key]]
	if t == nil || t.gone || q.Method != "GET" {
		fail(w, 404, "itemNotFound")
		return
	}
	send(w, t.data)
}

func send(w http.ResponseWriter, data []byte) {
	w.Header().Set("Content-Type", "application/octet-stream")
	w.Header().Set("Content-Length", strconv.Itoa(len(data)))
	w.Write(data)
}
