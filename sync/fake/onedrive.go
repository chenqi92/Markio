package main

import (
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"regexp"
	"slices"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode/utf16"
)

// thing 是盘上的一样东西。folder 为真时没有内容。
type thing struct {
	id, name, up string
	folder, root bool
	// 笔记本是 package，别人共享进来的是 remoteItem，平常的空着。
	odd        string
	data       []byte
	etag, ctag int
	gone       bool
	at         int // 第几次改动
}

// holds 说里面能不能放东西。笔记本不算文件夹，里面照样有分区。
func (t *thing) holds() bool { return t.folder || t.odd == "package" }

// oneDrive 照微软的文档写：编号认东西，eTag 会自己长，cTag 只跟内容。
type oneDrive struct {
	mu     sync.Mutex
	base   string
	things map[string]*thing
	next   int
	turn   int
	lag    int
	lifted map[string]*lift
	// 取内容的地址，哪个是哪一样。
	fetched map[string]string
	*clerk
}

const root = "root!1"

func newOneDrive(base string, m manner, leak func(string)) *oneDrive {
	d := &oneDrive{base: base, things: map[string]*thing{}, lifted: map[string]*lift{}, fetched: map[string]string{}, clerk: newClerk(m, leak, "Files.ReadWrite offline_access")}
	// 最外面那一个也占一次改动：从 0 起的是从头列，翻过了它才算往前走。
	d.turn = 1
	d.things[root] = &thing{id: root, name: "root", folder: true, root: true, at: 1}
	return d
}

func (d *oneDrive) eTag(t *thing) string { return fmt.Sprintf(`"{%s},%d"`, t.id, t.etag) }
func (d *oneDrive) cTag(t *thing) string { return fmt.Sprintf(`"c:{%s},%d"`, t.id, t.ctag) }

// 单位的盘列目录时不给 cTag：bare 为真就是那一种。
func (d *oneDrive) say(t *thing, bare bool) map[string]any {
	kind := "personal"
	if d.work {
		kind = "business"
	}
	above := map[string]any{"driveId": "D1", "driveType": kind}
	if !t.root {
		above["id"] = t.up
	}
	if t.gone {
		return map[string]any{"id": t.id, "deleted": map[string]any{"state": "deleted"}, "parentReference": above}
	}
	at := time.Date(2026, 12, 24, 0, 0, t.at, 0, time.UTC)
	out := map[string]any{"id": t.id, "name": t.name, "eTag": d.eTag(t), "parentReference": above, "lastModifiedDateTime": at.Format(time.RFC3339)}
	switch {
	case t.odd == "package":
		out["package"] = map[string]any{"type": "oneNote"}
	case t.odd == "remoteItem":
		out["remoteItem"] = map[string]any{"id": "B!" + t.id, "folder": map[string]any{}}
	case t.folder:
		out["folder"] = map[string]any{}
	default:
		if !bare {
			out["cTag"] = d.cTag(t)
		}
		out["size"] = len(t.data)
		out["file"] = map[string]any{"hashes": map[string]any{"quickXorHash": quickXor(t.data)}}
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

func (d *oneDrive) add(t thing) *thing {
	d.next++
	t.id, t.ctag = fmt.Sprintf("I!%d", d.next), 1
	d.things[t.id] = &t
	d.touch(&t)
	return &t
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

func (d *oneDrive) fits(q *http.Request, t *thing) bool {
	c := q.Header.Get("If-Match")
	return c == "" || c == "*" || c == d.cTag(t) || c == d.eTag(t)
}

func fail(w http.ResponseWriter, status int, code string) {
	tell(w, status, map[string]any{"error": map[string]any{"code": code, "message": code}})
}

var reserved = regexp.MustCompile(`(?i)^(\.lock|con|prn|aux|nul|com[0-9]|lpt[0-9]|desktop\.ini)$|^~\$|_vti_`)

func units(s string) int { return len(utf16.Encode([]rune(s))) }

// fit 说这一夹里收不收这个名字：不许用的字、留着自己用的（forms 只有最外面不行）、一段最多 255、整条路最多 400。
func (d *oneDrive) fit(up, name string) bool {
	if name == "" || strings.ContainsAny(name, `"*:<>?/\|`) || name[0] == ' ' || name[len(name)-1] == ' ' || reserved.MatchString(name) || units(name) > 255 {
		return false
	}
	if d.things[up] != nil && d.things[up].root && strings.EqualFold(name, "forms") {
		return false
	}
	long := units(name)
	for t := d.things[up]; t != nil && !t.root; t = d.things[t.up] {
		long += 1 + units(t.name)
	}
	return long <= 400
}

// spare 是撞了名字以后编的号。
func spare(name string, taken func(string) bool) string {
	stem, ext := name, ""
	if at := strings.LastIndex(name, "."); at > 0 {
		stem, ext = name[:at], name[at:]
	}
	for i := 1; ; i++ {
		if made := fmt.Sprintf("%s %d%s", stem, i, ext); !taken(made) {
			return made
		}
	}
}

// strict 读正文：要写明是 JSON，不认识的字段不收。空的也行。
func strict(q *http.Request, body []byte, into any) error {
	if len(body) == 0 {
		return nil
	}
	if !strings.HasPrefix(q.Header.Get("Content-Type"), "application/json") {
		return fmt.Errorf("Content-Type 要是 application/json：%q", q.Header.Get("Content-Type"))
	}
	in := json.NewDecoder(strings.NewReader(string(body)))
	in.DisallowUnknownFields()
	return in.Decode(into)
}

const conflict = "@microsoft.graph.conflictBehavior"

// clash 是撞了怎么办，没写的照 other。
func clash(said, other string) (string, bool) {
	if said == "" {
		said = other
	}
	return said, slices.Contains([]string{"fail", "replace", "rename"}, said)
}

func (d *oneDrive) late(times int) {
	d.mu.Lock()
	defer d.mu.Unlock()
	d.lag = times
}

func (d *oneDrive) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	body, err := io.ReadAll(q.Body)
	if err != nil {
		return
	}
	d.mu.Lock()
	defer d.mu.Unlock()
	at := q.URL.EscapedPath()
	switch {
	case isToken(q):
		// 前面只有一段，说的是哪个租户。
		tenant := strings.TrimSuffix(q.URL.Path, "/oauth2/v2.0/token")
		d.exchange(w, q, body, strings.LastIndex(tenant, "/") == 0)
	case strings.HasPrefix(at, "/up/"):
		if d.bare(w, q) {
			d.lift(w, q, at[len("/up/"):], body)
		}
	case strings.HasPrefix(at, "/down/"):
		if d.bare(w, q) {
			d.fetch(w, q, at[len("/down/"):])
		}
	// 单位的那台 SharePoint，这底下的都要它自己的令牌。
	case strings.HasPrefix(at, "/site/up/"):
		if d.inside(w, q) {
			d.lift(w, q, at[len("/site/up/"):], body)
		}
	case strings.HasPrefix(at, "/site/down/"):
		if d.inside(w, q) {
			d.fetch(w, q, at[len("/site/down/"):])
		}
	case strings.HasPrefix(at, "/v1.0/me/drive"):
		if d.open(w, q) {
			d.graph(w, q, at[len("/v1.0/me/drive"):], body)
		}
	default:
		http.NotFound(w, q)
	}
}

func (d *oneDrive) graph(w http.ResponseWriter, q *http.Request, at string, body []byte) {
	switch {
	case at == "" && q.Method == "GET":
		kind, home := "personal", "https://onedrive.live.com?cid=d1"
		if d.work {
			kind = "business"
		}
		if d.host != "" {
			home = "https://" + d.host + "/personal/chen/Documents"
		}
		tell(w, 200, map[string]any{"id": "D1", "driveType": kind, "webUrl": home})
	case at == "/root" && q.Method == "GET":
		tell(w, 200, d.say(d.things[root], false))
	case at == "/root/delta" && q.Method == "GET":
		d.delta(w, q)
	case at == "/root/children" && q.Method == "GET":
		d.children(w, q, root)
	case strings.HasPrefix(at, "/test/content/"):
		d.fetch(w, q, at[len("/test/content/"):])
	case strings.HasPrefix(at, "/test/data/") && q.Method == "GET":
		// 不管开着哪个开关，内容直接给：测试看最后剩什么用。
		id, _ := url.PathUnescape(at[len("/test/data/"):])
		if t := d.things[id]; t != nil && !t.gone && !t.holds() {
			send(w, t.data)
			return
		}
		fail(w, 404, "itemNotFound")
	case strings.HasPrefix(at, "/test/") && q.Method == "POST":
		d.test(w, q, at[len("/test/"):], body)
	case strings.HasPrefix(at, "/items/"):
		d.item(w, q, strings.TrimPrefix(at, "/items/"), body)
	default:
		http.NotFound(w, q)
	}
}

// test 是测试才用的几样，真的没有。
func (d *oneDrive) test(w http.ResponseWriter, q *http.Request, what string, body []byte) {
	switch what {
	case "bump":
		// 没有人动，eTag 自己长了；增量里也会再说一遍。
		for _, t := range d.sorted() {
			if !t.gone && !t.root {
				d.touch(t)
			}
		}
	case "package", "shortcut":
		var ask change
		if err := strict(q, body, &ask); err != nil || ask.Up == nil || d.things[ask.Up.ID] == nil || ask.Name == nil || d.child(ask.Up.ID, *ask.Name) != nil {
			fail(w, 400, "invalidRequest")
			return
		}
		odd := map[string]string{"package": "package", "shortcut": "remoteItem"}[what]
		tell(w, 201, d.say(d.add(thing{up: ask.Up.ID, name: *ask.Name, odd: odd}), false))
	default:
		http.NotFound(w, q)
	}
}

func (d *oneDrive) sorted() []*thing {
	out := make([]*thing, 0, len(d.things))
	for _, t := range d.things {
		out = append(out, t)
	}
	sort.Slice(out, func(i, j int) bool { return out[i].at < out[j].at })
	return out
}

// 一页最多 200 个，$top、开关说要更少就更少。
func (d *oneDrive) children(w http.ResponseWriter, q *http.Request, up string) {
	top, skip := d.within, 0
	if v := q.URL.Query().Get("$top"); v != "" {
		n, err := strconv.Atoi(v)
		if err != nil || n < 1 {
			fail(w, 400, "invalidRequest")
			return
		}
		top = min(n, d.within)
	}
	if v := q.URL.Query().Get("$skiptoken"); v != "" {
		skip, _ = strconv.Atoi(v)
	}
	out, seen := []any{}, 0
	for _, t := range d.sorted() {
		if t.gone || t.root || t.up != up {
			continue
		}
		if seen++; seen <= skip {
			continue
		}
		if len(out) == top {
			next := fmt.Sprintf("%s/v1.0/me/drive/items/%s/children?$top=%d&$skiptoken=%d", d.base, up, top, skip+top)
			tell(w, 200, map[string]any{"value": out, "@odata.nextLink": next})
			return
		}
		out = append(out, d.say(t, d.mute))
	}
	tell(w, 200, map[string]any{"value": out})
}

// 标记有两种：一趟的末尾是 “第几次改动”，中间一页是 “p.这一页到哪.这一趟从哪起”。
func (d *oneDrive) delta(w http.ResponseWriter, q *http.Request) {
	link := func(token string) string { return d.base + "/v1.0/me/drive/root/delta?token=" + token }
	since, from := 0, 0
	token := q.URL.Query().Get("token")
	switch {
	case token == "latest":
		tell(w, 200, map[string]any{"value": []any{}, "@odata.deltaLink": link(strconv.Itoa(d.turn))})
		return
	case token != "":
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
	if d.lag > 0 && token != "" && !strings.HasPrefix(token, "p.") {
		// 慢半拍：刚才那几下还没听说。列到一半的不算：没列完就说列完了，真的从来不这样。
		d.lag--
		tell(w, 200, map[string]any{"value": []any{}, "@odata.deltaLink": link(token)})
		return
	}
	out, last := []any{}, from
	for _, t := range d.sorted() {
		// 从头列的第一页不说删了的；翻到后面几页时才删的要说。
		if t.at <= from || t.gone && from == 0 {
			continue
		}
		if len(out) == d.page {
			tell(w, 200, map[string]any{"value": out, "@odata.nextLink": link(fmt.Sprintf("p.%d.%d", last, since))})
			return
		}
		out, last = append(out, d.say(t, d.work)), t.at
	}
	tell(w, 200, map[string]any{"value": out, "@odata.deltaLink": link(strconv.Itoa(d.turn))})
}

// change 是建文件夹、改名、挪地方时能写的几样。
type change struct {
	Name     *string         `json:"name"`
	Folder   json.RawMessage `json:"folder"`
	Conflict string          `json:"@microsoft.graph.conflictBehavior"`
	About    string          `json:"description"`
	Times    json.RawMessage `json:"fileSystemInfo"`
	Up       *struct {
		ID    string `json:"id"`
		Drive string `json:"driveId"`
	} `json:"parentReference"`
}

func (d *oneDrive) item(w http.ResponseWriter, q *http.Request, at string, body []byte) {
	// {父}:/{名字}:/content 或 /createUploadSession
	if up, rest, ok := strings.Cut(at, ":/"); ok {
		name, verb, _ := strings.Cut(rest, ":/")
		plain, err := url.PathUnescape(name)
		up, _ = url.PathUnescape(up)
		parent := d.things[up]
		if err != nil || !d.fit(up, plain) {
			fail(w, 400, "invalidRequest")
			return
		}
		if parent == nil || parent.gone || !parent.holds() {
			fail(w, 404, "itemNotFound")
			return
		}
		d.named(w, q, up, plain, verb, body)
		return
	}
	id, verb, _ := strings.Cut(at, "/")
	id, _ = url.PathUnescape(id)
	if id == "root" {
		id = root
	}
	t := d.things[id]
	if t == nil || t.gone {
		fail(w, 404, "itemNotFound")
		return
	}
	// 文档写明认条件的是这三样；直接写内容的不认，带了也白带。
	if (verb == "createUploadSession" || verb == "" && q.Method != "GET") && !d.fits(q, t) {
		fail(w, 412, "preconditionFailed")
		return
	}
	switch {
	case verb == "" && q.Method == "GET":
		tell(w, 200, d.say(t, false))
	case verb == "children" && q.Method == "GET":
		d.children(w, q, id)
	case verb == "children" && q.Method == "POST":
		d.mkdir(w, q, t, body)
	case verb == "content" && q.Method == "GET" && !t.holds():
		d.point(w, t)
	case verb == "content" && q.Method == "PUT" && !t.holds():
		t.data, t.ctag = body, t.ctag+1
		d.touch(t)
		tell(w, 200, d.say(t, false))
	case verb == "createUploadSession" && q.Method == "POST" && !t.holds():
		d.session(w, q, &lift{id: id, up: t.up, name: t.name}, body)
	case verb == "" && q.Method == "DELETE" && !t.root:
		d.drop(t)
		w.WriteHeader(204)
	case verb == "" && q.Method == "PATCH" && !t.root:
		d.patch(w, q, t, body)
	default:
		fail(w, 400, "invalidRequest")
	}
}

func (d *oneDrive) named(w http.ResponseWriter, q *http.Request, up, name, verb string, body []byte) {
	old := d.child(up, name)
	switch {
	case verb == "" && q.Method == "GET":
		if old == nil {
			fail(w, 404, "itemNotFound")
			return
		}
		tell(w, 200, d.say(old, false))
	case verb == "content" && q.Method == "GET":
		if old == nil || old.holds() {
			fail(w, 404, "itemNotFound")
			return
		}
		d.point(w, old)
	case verb == "content" && q.Method == "PUT":
		mode, ok := clash(q.URL.Query().Get(conflict), "replace")
		if !ok {
			fail(w, 400, "invalidRequest")
			return
		}
		d.put(w, up, name, mode, body)
	case verb == "createUploadSession" && q.Method == "POST":
		if old != nil && !d.fits(q, old) {
			fail(w, 412, "preconditionFailed")
			return
		}
		d.session(w, q, &lift{up: up, name: name, fresh: true}, body)
	default:
		fail(w, 400, "invalidRequest")
	}
}

// put 照名字放：直传没写明的会盖掉同名的。
func (d *oneDrive) put(w http.ResponseWriter, up, name, mode string, data []byte) {
	old := d.child(up, name)
	if old != nil && mode == "rename" {
		name = spare(name, func(s string) bool { return d.child(up, s) != nil })
		old = nil
	}
	switch {
	case old == nil:
		tell(w, 201, d.say(d.add(thing{up: up, name: name, data: data}), false))
	case mode == "fail" || old.holds():
		fail(w, 409, "nameAlreadyExists")
	default:
		old.data, old.ctag = data, old.ctag+1
		d.touch(old)
		tell(w, 200, d.say(old, false))
	}
}

func (d *oneDrive) mkdir(w http.ResponseWriter, q *http.Request, up *thing, body []byte) {
	var ask change
	err := strict(q, body, &ask)
	mode, ok := clash(ask.Conflict, "fail")
	if err != nil || !ok || !up.holds() || ask.Name == nil || ask.Folder == nil || !d.fit(up.id, *ask.Name) {
		fail(w, 400, "invalidRequest")
		return
	}
	name := *ask.Name
	if d.child(up.id, name) != nil {
		if mode != "rename" {
			fail(w, 409, "nameAlreadyExists")
			return
		}
		name = spare(name, func(s string) bool { return d.child(up.id, s) != nil })
	}
	tell(w, 201, d.say(d.add(thing{up: up.id, name: name, folder: true}), false))
}

func (d *oneDrive) patch(w http.ResponseWriter, q *http.Request, t *thing, body []byte) {
	var ask change
	if err := strict(q, body, &ask); err != nil || len(body) == 0 {
		fail(w, 400, "invalidRequest")
		return
	}
	name, up := t.name, t.up
	if ask.Name != nil {
		name = *ask.Name
	}
	if ask.Up != nil {
		// 挪到最外面要用它真的编号，写 root 不认。
		up = ask.Up.ID
	}
	goal := d.things[up]
	if goal == nil || goal.gone {
		fail(w, 404, "itemNotFound")
		return
	}
	if !goal.holds() || !d.fit(up, name) || d.isUnder(goal, t) {
		fail(w, 400, "invalidRequest")
		return
	}
	// 名字被占了又没写明怎么办的，文档没说；不当成让盖。
	mode, ok := clash(q.URL.Query().Get(conflict)+ask.Conflict, "fail")
	old := d.child(up, name)
	switch {
	case !ok:
		fail(w, 400, "invalidRequest")
		return
	case old == nil || old == t:
	case mode == "replace":
		d.drop(old)
	case mode == "rename":
		name = spare(name, func(s string) bool { return d.child(up, s) != nil })
	default:
		fail(w, 409, "nameAlreadyExists")
		return
	}
	t.name, t.up = name, up
	d.touch(t)
	tell(w, 200, d.say(t, false))
}

// isUnder 说 t 是不是 top 自己，或者在它里面：一夹不能挪进自己里面。
func (d *oneDrive) isUnder(t, top *thing) bool {
	for ; t != nil; t = d.things[t.up] {
		if t == top {
			return true
		}
	}
	return false
}
