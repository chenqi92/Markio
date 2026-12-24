package main

import (
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"path"
	"sort"
	"strconv"
	"strings"
	"sync"
)

const bearer = "Bearer T1"

func open(w http.ResponseWriter, q *http.Request) bool {
	if q.Header.Get("Authorization") == bearer {
		return true
	}
	w.WriteHeader(http.StatusUnauthorized)
	return false
}

// thing 是盘上的一样东西。folder 为真时没有内容。
type thing struct {
	id, name, up string
	folder, root bool
	data         []byte
	etag, ctag   int
	gone         bool
	at           int // 第几次改动
}

// oneDrive 照微软的文档写：编号认东西，eTag 会自己长，cTag 只跟内容。
type oneDrive struct {
	mu     sync.Mutex
	base   string
	things map[string]*thing
	next   int
	turn   int
	lifted map[string]lift
	// 一页给几个。
	page int
}

type lift struct {
	id, up, name string
	ctag         int
	fresh        bool
}

func newOneDrive(base string) http.Handler {
	d := &oneDrive{base: base, things: map[string]*thing{}, lifted: map[string]lift{}, page: 5}
	d.things["root!1"] = &thing{id: "root!1", name: "root", folder: true, root: true}
	return d
}

func (d *oneDrive) hash(data []byte) string {
	sum := sha256.Sum256(data)
	return base64.StdEncoding.EncodeToString(sum[:20])
}

func (d *oneDrive) say(t *thing) map[string]any {
	out := map[string]any{"id": t.id, "name": t.name, "eTag": fmt.Sprintf(`"{%s},%d"`, t.id, t.etag), "parentReference": map[string]any{"id": t.up}}
	switch {
	case t.gone:
		out = map[string]any{"id": t.id, "deleted": map[string]any{"state": "deleted"}, "parentReference": map[string]any{"id": t.up}}
	case t.folder:
		out["folder"] = map[string]any{}
	default:
		out["cTag"] = fmt.Sprintf(`"c:{%s},%d"`, t.id, t.ctag)
		out["size"] = len(t.data)
		out["file"] = map[string]any{"hashes": map[string]any{"quickXorHash": d.hash(t.data)}}
	}
	if t.root {
		out["root"] = map[string]any{}
	}
	return out
}

func (d *oneDrive) child(up, name string) *thing {
	for _, t := range d.things {
		if !t.gone && t.up == up && strings.EqualFold(t.name, name) {
			return t
		}
	}
	return nil
}

func (d *oneDrive) touch(t *thing) { d.turn++; t.at = d.turn; t.etag++ }

func (d *oneDrive) add(up, name string, folder bool, data []byte) *thing {
	d.next++
	t := &thing{id: fmt.Sprintf("I!%d", d.next), name: name, up: up, folder: folder, data: data, ctag: 1}
	d.things[t.id] = t
	d.touch(t)
	return t
}

func (d *oneDrive) fits(q *http.Request, t *thing) bool {
	c := q.Header.Get("If-Match")
	return c == "" || c == "*" || c == fmt.Sprintf(`"c:{%s},%d"`, t.id, t.ctag) || c == fmt.Sprintf(`"{%s},%d"`, t.id, t.etag)
}

func fail(w http.ResponseWriter, status int, code string) {
	tell(w, status, map[string]any{"error": map[string]any{"code": code, "message": code}})
}

func (d *oneDrive) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	body, err := io.ReadAll(q.Body)
	if err != nil {
		return
	}
	d.mu.Lock()
	defer d.mu.Unlock()
	if id, ok := strings.CutPrefix(q.URL.Path, "/up/"); ok {
		d.finish(w, q, id, body)
		return
	}
	if !open(w, q) {
		return
	}
	at, ok := strings.CutPrefix(q.URL.EscapedPath(), "/v1.0/me/drive")
	if !ok {
		http.NotFound(w, q)
		return
	}
	switch {
	case at == "/root" && q.Method == "GET":
		tell(w, 200, d.say(d.things["root!1"]))
	case at == "/root/delta":
		d.delta(w, q)
	case at == "/root/children" && q.Method == "GET":
		d.children(w, "root!1")
	case at == "/test/bump":
		// 没有人动，eTag 自己长了。
		for _, t := range d.things {
			t.etag++
		}
	case strings.HasPrefix(at, "/items/"):
		d.item(w, q, strings.TrimPrefix(at, "/items/"), body)
	default:
		http.NotFound(w, q)
	}
}

func (d *oneDrive) children(w http.ResponseWriter, up string) {
	out := []any{}
	for _, t := range d.sorted() {
		if !t.gone && t.up == up {
			out = append(out, d.say(t))
		}
	}
	tell(w, 200, map[string]any{"value": out})
}

func (d *oneDrive) sorted() []*thing {
	out := make([]*thing, 0, len(d.things))
	for _, t := range d.things {
		out = append(out, t)
	}
	sort.Slice(out, func(i, j int) bool { return out[i].at < out[j].at })
	return out
}

// 标记有两种：一趟的末尾是 “第几次改动”，中间一页是 “p.这一页到哪.这一趟从哪起”。
func (d *oneDrive) delta(w http.ResponseWriter, q *http.Request) {
	since, from := 0, 0
	if token := q.URL.Query().Get("token"); token != "" {
		_, err := fmt.Sscanf(token, "p.%d.%d", &from, &since)
		if err != nil {
			since, err = strconv.Atoi(token)
			from = since
		}
		if err != nil || from > d.turn {
			w.Header().Set("Location", d.base+"/v1.0/me/drive/root/delta")
			fail(w, http.StatusGone, "resyncChangesApplyDifferences")
			return
		}
	}
	link := func(token string) string { return d.base + "/v1.0/me/drive/root/delta?token=" + token }
	out, last := []any{}, from
	for _, t := range d.sorted() {
		// 从头列的第一页不说删了的；翻到后面几页时才删的要说。
		if t.at <= from && !(t.root && from == 0) || t.gone && from == 0 {
			continue
		}
		if len(out) == d.page {
			tell(w, 200, map[string]any{"value": out, "@odata.nextLink": link(fmt.Sprintf("p.%d.%d", last, since))})
			return
		}
		out, last = append(out, d.say(t)), t.at
	}
	tell(w, 200, map[string]any{"value": out, "@odata.deltaLink": link(strconv.Itoa(d.turn))})
}

func (d *oneDrive) item(w http.ResponseWriter, q *http.Request, at string, body []byte) {
	// {父}:/{名字}:/content 或 /createUploadSession
	if up, rest, ok := strings.Cut(at, ":/"); ok {
		name, verb, _ := strings.Cut(rest, ":/")
		plain, err := url.PathUnescape(name)
		parent := d.things[up]
		if err != nil || parent == nil || parent.gone || !parent.folder || strings.ContainsAny(plain, `"*:<>?/\|`) {
			fail(w, 404, "itemNotFound")
			return
		}
		old := d.child(up, plain)
		switch {
		case verb == "" && q.Method == "GET":
			if old == nil {
				fail(w, 404, "itemNotFound")
				return
			}
			tell(w, 200, d.say(old))
		case verb == "content" && q.Method == "PUT":
			if old == nil {
				tell(w, 201, d.say(d.add(up, plain, false, body)))
				return
			}
			if q.URL.Query().Get("@microsoft.graph.conflictBehavior") == "fail" {
				fail(w, 409, "nameAlreadyExists")
				return
			}
			old.data, old.ctag = body, old.ctag+1
			d.touch(old)
			tell(w, 200, d.say(old))
		case verb == "createUploadSession" && q.Method == "POST":
			if old != nil {
				fail(w, 409, "nameAlreadyExists")
				return
			}
			d.session(w, lift{up: up, name: plain, fresh: true})
		default:
			http.NotFound(w, q)
		}
		return
	}
	id, verb, _ := strings.Cut(at, "/")
	id, _ = url.PathUnescape(id)
	if id == "root" {
		id = "root!1"
	}
	t := d.things[id]
	if t == nil || t.gone {
		fail(w, 404, "itemNotFound")
		return
	}
	switch {
	case verb == "" && q.Method == "GET":
		tell(w, 200, d.say(t))
	case verb == "children" && q.Method == "GET":
		d.children(w, id)
	case verb == "children" && q.Method == "POST":
		var ask struct {
			Name string `json:"name"`
		}
		if json.Unmarshal(body, &ask) != nil || ask.Name == "" {
			fail(w, 400, "invalidRequest")
			return
		}
		if d.child(id, ask.Name) != nil {
			fail(w, 409, "nameAlreadyExists")
			return
		}
		tell(w, 201, d.say(d.add(id, ask.Name, true, nil)))
	case verb == "content" && q.Method == "GET":
		w.Header().Set("Content-Type", "application/octet-stream")
		w.Write(t.data)
	case verb == "createUploadSession" && q.Method == "POST":
		if !d.fits(q, t) {
			fail(w, 412, "preconditionFailed")
			return
		}
		d.session(w, lift{id: id, ctag: t.ctag})
	case verb == "" && q.Method == "DELETE":
		if !d.fits(q, t) {
			fail(w, 412, "preconditionFailed")
			return
		}
		d.drop(t)
		w.WriteHeader(204)
	case verb == "" && q.Method == "PATCH":
		if !d.fits(q, t) {
			fail(w, 412, "preconditionFailed")
			return
		}
		ask := struct {
			Name string `json:"name"`
			Up   struct {
				ID string `json:"id"`
			} `json:"parentReference"`
		}{Name: t.name}
		ask.Up.ID = t.up
		if json.Unmarshal(body, &ask) != nil || d.things[ask.Up.ID] == nil {
			fail(w, 400, "invalidRequest")
			return
		}
		if old := d.child(ask.Up.ID, ask.Name); old != nil && old != t {
			fail(w, 409, "nameAlreadyExists")
			return
		}
		t.name, t.up = ask.Name, ask.Up.ID
		d.touch(t)
		tell(w, 200, d.say(t))
	default:
		http.NotFound(w, q)
	}
}

func (d *oneDrive) drop(t *thing) {
	for _, c := range d.things {
		if c.up == t.id && !c.gone {
			d.drop(c)
		}
	}
	t.gone = true
	d.touch(t)
}

func (d *oneDrive) session(w http.ResponseWriter, l lift) {
	d.next++
	key := fmt.Sprintf("s%d", d.next)
	d.lifted[key] = l
	tell(w, 200, map[string]any{"uploadUrl": d.base + "/up/" + key})
}

func (d *oneDrive) finish(w http.ResponseWriter, q *http.Request, key string, body []byte) {
	l, ok := d.lifted[key]
	switch {
	case !ok || q.Method != "PUT":
		fail(w, 404, "itemNotFound")
		return
	case q.Header.Get("Authorization") != "":
		w.WriteHeader(401)
		return
	case q.Header.Get("Content-Range") != fmt.Sprintf("bytes 0-%d/%d", len(body)-1, len(body)):
		// 假的只收一次传完的。
		fail(w, 416, "invalidRange")
		return
	}
	delete(d.lifted, key)
	if l.fresh {
		if d.child(l.up, l.name) != nil {
			fail(w, 409, "nameAlreadyExists")
			return
		}
		tell(w, 201, d.say(d.add(l.up, l.name, false, body)))
		return
	}
	t := d.things[l.id]
	if t == nil || t.gone {
		fail(w, 404, "itemNotFound")
		return
	}
	if t.ctag != l.ctag {
		fail(w, 412, "preconditionFailed")
		return
	}
	t.data, t.ctag = body, t.ctag+1
	d.touch(t)
	tell(w, 200, d.say(t))
}

// box 是假的 Dropbox：不分大小写，按 rev 认版本。
type box struct {
	mu    sync.Mutex
	files map[string]*slip // 小写的路径
	dirs  map[string]string
	log   []change
	rev   int
	page  int
}

type slip struct {
	path string
	data []byte
	rev  string
}

type change struct {
	path string
	tag  string
}

func newDropbox() http.Handler {
	return &box{files: map[string]*slip{}, dirs: map[string]string{}, page: 5}
}

// 每 4 MiB 算一次，拼起来再算一次。
func contentHash(data []byte) string {
	var all []byte
	for len(data) > 0 {
		n := min(len(data), 4<<20)
		sum := sha256.Sum256(data[:n])
		all, data = append(all, sum[:]...), data[n:]
	}
	sum := sha256.Sum256(all)
	return hex.EncodeToString(sum[:])
}

func (b *box) say(f *slip) map[string]any {
	return map[string]any{".tag": "file", "name": path.Base(f.path), "path_lower": strings.ToLower(f.path), "path_display": f.path, "id": "id:" + f.rev, "rev": f.rev, "size": len(f.data), "content_hash": contentHash(f.data), "is_downloadable": true, "server_modified": "2026-12-24T00:00:00Z"}
}

func (b *box) bump() string { b.rev++; return fmt.Sprintf("%09x", b.rev) }

func refuse(w http.ResponseWriter, summary string, v any) {
	tell(w, http.StatusConflict, map[string]any{"error_summary": summary + "/..", "error": v})
}

func tag(name string, more ...any) map[string]any {
	out := map[string]any{".tag": name}
	for i := 0; i+1 < len(more); i += 2 {
		out[more[i].(string)] = more[i+1]
	}
	return out
}

func (b *box) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	body, err := io.ReadAll(q.Body)
	if err != nil {
		return
	}
	at := strings.TrimPrefix(q.URL.Path, "/2/files/")
	if at == "list_folder/longpoll" {
		tell(w, 200, map[string]any{"changes": true})
		return
	}
	if !open(w, q) {
		return
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	raw := body
	if at == "upload" || at == "download" {
		raw = []byte(q.Header.Get("Dropbox-API-Arg"))
		for _, c := range raw {
			if c >= 0x7f {
				http.Error(w, "Dropbox-API-Arg 里只能是 ASCII", 400)
				return
			}
		}
	}
	var ask struct {
		Path       string          `json:"path"`
		Recursive  bool            `json:"recursive"`
		Cursor     string          `json:"cursor"`
		Mode       json.RawMessage `json:"mode"`
		Strict     bool            `json:"strict_conflict"`
		Autorename bool            `json:"autorename"`
		ParentRev  string          `json:"parent_rev"`
		From       string          `json:"from_path"`
		To         string          `json:"to_path"`
	}
	if err := json.Unmarshal(raw, &ask); err != nil {
		http.Error(w, err.Error(), 400)
		return
	}
	low := strings.ToLower(ask.Path)
	switch at {
	case "list_folder":
		if low != "" && b.dirs[low] == "" {
			refuse(w, "path/not_found", tag("path", "path", tag("not_found")))
			return
		}
		b.list(w, low, ask.Recursive, 0, 0)
	case "list_folder/continue":
		var root string
		var from, rec int
		parts := strings.SplitN(ask.Cursor, "|", 3)
		if len(parts) != 3 {
			refuse(w, "reset", tag("reset"))
			return
		}
		from, _ = strconv.Atoi(parts[0])
		rec, _ = strconv.Atoi(parts[1])
		root = parts[2]
		if from > len(b.log) {
			refuse(w, "reset", tag("reset"))
			return
		}
		b.list(w, root, rec == 1, from, 1)
	case "get_metadata":
		if f := b.files[low]; f != nil {
			tell(w, 200, b.say(f))
		} else if d := b.dirs[low]; d != "" {
			tell(w, 200, tag("folder", "name", path.Base(d), "path_lower", low, "path_display", d))
		} else {
			refuse(w, "path/not_found", tag("path", "path", tag("not_found")))
		}
	case "create_folder_v2":
		if b.dirs[low] != "" || b.files[low] != nil {
			refuse(w, "path/conflict/folder", tag("path", "path", tag("conflict", "conflict", tag("folder"))))
			return
		}
		b.mkdir(ask.Path)
		tell(w, 200, map[string]any{"metadata": map[string]any{"name": path.Base(ask.Path), "path_lower": low, "path_display": ask.Path}})
	case "download":
		f := b.files[low]
		if f == nil {
			refuse(w, "path/not_found", tag("path", "path", tag("not_found")))
			return
		}
		meta, _ := json.Marshal(b.say(f))
		w.Header().Set("Dropbox-API-Result", ascii(string(meta)))
		w.Write(f.data)
	case "upload":
		b.upload(w, ask.Path, ask.Mode, ask.Strict, body)
	case "delete_v2":
		f := b.files[low]
		if f == nil && b.dirs[low] == "" {
			refuse(w, "path_lookup/not_found", tag("path_lookup", "path_lookup", tag("not_found")))
			return
		}
		if f != nil && ask.ParentRev != "" && f.rev != ask.ParentRev {
			refuse(w, "path_write/conflict/file", tag("path_write", "path_write", tag("conflict", "conflict", tag("file"))))
			return
		}
		b.drop(low)
		tell(w, 200, map[string]any{"metadata": map[string]any{}})
	case "move_v2":
		b.move(w, ask.From, ask.To)
	default:
		http.NotFound(w, q)
	}
}

func ascii(s string) string {
	var out strings.Builder
	for _, r := range s {
		switch {
		case r < 0x7f:
			out.WriteRune(r)
		case r > 0xffff:
			r -= 0x10000
			fmt.Fprintf(&out, `\u%04x\u%04x`, 0xd800+r>>10, 0xdc00+r&0x3ff)
		default:
			fmt.Fprintf(&out, `\u%04x`, r)
		}
	}
	return out.String()
}

func (b *box) note(p, tag string) { b.log = append(b.log, change{p, tag}) }

func (b *box) mkdir(p string) {
	if p == "/" || p == "" || p == "." {
		return
	}
	b.mkdir(path.Dir(p))
	if low := strings.ToLower(p); b.dirs[low] == "" {
		b.dirs[low] = p
		b.note(p, "folder")
	}
}

func (b *box) drop(low string) {
	p := low
	if f := b.files[low]; f != nil {
		p = f.path
	} else if d := b.dirs[low]; d != "" {
		p = d
	}
	for k := range b.files {
		if k == low || strings.HasPrefix(k, low+"/") {
			delete(b.files, k)
		}
	}
	for k := range b.dirs {
		if k == low || strings.HasPrefix(k, low+"/") {
			delete(b.dirs, k)
		}
	}
	b.note(p, "deleted")
}

// 按发生的先后给，现在还在的才说；删掉的在接着问的时候说。
func (b *box) list(w http.ResponseWriter, root string, recursive bool, from, more int) {
	out := []any{}
	i := from
	for ; i < len(b.log) && len(out) < b.page; i++ {
		c := b.log[i]
		low := strings.ToLower(c.path)
		if low != root && !strings.HasPrefix(low, root+"/") || !recursive && path.Dir(low) != root && !(root == "" && path.Dir(low) == "/") {
			continue
		}
		switch f := b.files[low]; {
		case c.tag == "file" && f != nil:
			out = append(out, b.say(f))
		case c.tag == "folder" && b.dirs[low] != "":
			out = append(out, tag("folder", "name", path.Base(c.path), "path_lower", low, "path_display", b.dirs[low]))
		case c.tag == "deleted" && more == 1 && f == nil && b.dirs[low] == "":
			out = append(out, tag("deleted", "name", path.Base(c.path), "path_lower", low, "path_display", c.path))
		}
	}
	rec := 0
	if recursive {
		rec = 1
	}
	tell(w, 200, map[string]any{"entries": out, "cursor": fmt.Sprintf("%d|%d|%s", i, rec, root), "has_more": i < len(b.log)})
}

func (b *box) upload(w http.ResponseWriter, p string, mode json.RawMessage, strict bool, data []byte) {
	low := strings.ToLower(p)
	old := b.files[low]
	var name string
	var update struct {
		Tag    string `json:".tag"`
		Update string `json:"update"`
	}
	if json.Unmarshal(mode, &name) != nil {
		if json.Unmarshal(mode, &update) != nil {
			http.Error(w, "mode 看不懂", 400)
			return
		}
		name = update.Tag
	}
	clash := func(what string) {
		tell(w, http.StatusConflict, map[string]any{"error_summary": "path/conflict/" + what + "/..", "error": map[string]any{".tag": "path", "reason": tag("conflict", "conflict", tag(what)), "upload_session_id": "x"}})
	}
	same := old != nil && contentHash(old.data) == contentHash(data)
	switch {
	case b.dirs[low] != "":
		clash("folder")
		return
	case name == "add" && old != nil && (strict || !same):
		clash("file")
		return
	case name == "update" && (old == nil && strict || old != nil && old.rev != update.Update && (strict || !same)):
		clash("file")
		return
	}
	for up := path.Dir(low); up != "/" && up != "."; up = path.Dir(up) {
		if b.files[up] != nil {
			clash("file_ancestor")
			return
		}
	}
	b.mkdir(path.Dir(p))
	if old != nil {
		p = old.path
	}
	f := &slip{path: p, data: data, rev: b.bump()}
	b.files[low] = f
	b.note(p, "file")
	meta := b.say(f)
	delete(meta, ".tag")
	tell(w, 200, meta)
}

func (b *box) move(w http.ResponseWriter, from, to string) {
	a, z := strings.ToLower(from), strings.ToLower(to)
	f := b.files[a]
	switch {
	case f == nil:
		refuse(w, "from_lookup/not_found", tag("from_lookup", "from_lookup", tag("not_found")))
		return
	case a == z:
		refuse(w, "duplicated_or_nested_paths", tag("duplicated_or_nested_paths"))
		return
	case b.files[z] != nil || b.dirs[z] != "":
		refuse(w, "to/conflict/file", tag("to", "to", tag("conflict", "conflict", tag("file"))))
		return
	}
	b.mkdir(path.Dir(to))
	b.drop(a)
	g := &slip{path: to, data: f.data, rev: b.bump()}
	b.files[z] = g
	b.note(to, "file")
	tell(w, 200, map[string]any{"metadata": b.say(g)})
}
