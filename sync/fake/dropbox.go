package main

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"path"
	"regexp"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// box 是假的 Dropbox：不分大小写，按 rev 认版本。
type box struct {
	mu    sync.Mutex
	files map[string]*slip // 小写的路径
	dirs  map[string]string
	log   []note
	rev   int
	ids   int
	lag   int
	// 每次有了动静就关掉，换一个新的：等着的都知道。
	stir     chan struct{}
	sessions map[string]*batch
	writing  atomic.Int32
	*clerk
}

type slip struct {
	path, id, rev string
	data          []byte
}

// batch 是分片传到一半的。isShut 是说好不再往里放，只能交了。
type batch struct {
	data   []byte
	isShut bool
}

type note struct {
	path string
	tag  string
}

// sheet 是一次最多带多少，只有测试会改小。
var sheet = 150 << 20

func newDropbox(m manner, leak func(string)) *box {
	return &box{files: map[string]*slip{}, dirs: map[string]string{}, stir: make(chan struct{}), sessions: map[string]*batch{}, clerk: newClerk(m, leak, "")}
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

// say 是一份文件的元数据。列目录、挪、删的带 .tag，传完、取完的不带。
func (b *box) say(f *slip) map[string]any {
	return map[string]any{"name": path.Base(f.path), "path_lower": strings.ToLower(f.path), "path_display": f.path, "id": f.id, "rev": f.rev, "size": len(f.data),
		"content_hash": contentHash(f.data), "is_downloadable": true, "client_modified": "2026-12-24T00:00:00Z", "server_modified": "2026-12-24T00:00:00Z"}
}

func with(name string, about map[string]any) map[string]any {
	about[".tag"] = name
	return about
}

func (b *box) folder(p string) map[string]any {
	return map[string]any{"name": path.Base(p), "path_lower": strings.ToLower(p), "path_display": p, "id": "id:d" + hex.EncodeToString([]byte(strings.ToLower(p)))}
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

// fields 是每一步认识的参数，别的一律 400。
var fields = map[string]string{
	"upload":                   "path mode autorename client_modified mute property_groups strict_conflict content_hash",
	"download":                 "path rev",
	"get_metadata":             "path include_media_info include_deleted include_has_explicit_shared_members include_property_groups",
	"list_folder":              "path recursive include_media_info include_deleted include_has_explicit_shared_members include_mounted_folders limit shared_link include_property_groups include_non_downloadable_files",
	"list_folder/continue":     "cursor",
	"list_folder/longpoll":     "cursor timeout",
	"delete_v2":                "path parent_rev",
	"move_v2":                  "from_path to_path allow_shared_folder autorename allow_ownership_transfer",
	"create_folder_v2":         "path autorename",
	"upload_session/start":     "close session_type content_hash",
	"upload_session/append_v2": "cursor close content_hash",
	"upload_session/finish":    "cursor commit content_hash",
}

// commit 里认识的。散列不在里面：它说的是这一次带来的那些。
const committed = "path mode autorename client_modified mute property_groups strict_conflict"

type commit struct {
	Path       string          `json:"path"`
	Mode       json.RawMessage `json:"mode"`
	Strict     bool            `json:"strict_conflict"`
	Autorename bool            `json:"autorename"`
	Mute       bool            `json:"mute"`
}

type ask struct {
	commit
	Hash      string          `json:"content_hash"`
	Recursive bool            `json:"recursive"`
	Deleted   bool            `json:"include_deleted"`
	Limit     *int            `json:"limit"`
	Cursor    json.RawMessage `json:"cursor"`
	Timeout   *int            `json:"timeout"`
	ParentRev string          `json:"parent_rev"`
	From      string          `json:"from_path"`
	To        string          `json:"to_path"`
	Transfer  bool            `json:"allow_ownership_transfer"`
	Close     bool            `json:"close"`
	Commit    json.RawMessage `json:"commit"`
	// cursor 有两种：列目录的是一串字，分片的是一个对象。
	mark    string
	session struct {
		ID     string `json:"session_id"`
		Offset int    `json:"offset"`
	}
}

// 参数写在头里的那几样，正文是内容。
func isContent(what string) bool {
	return what == "upload" || what == "download" || strings.HasPrefix(what, "upload_session/")
}

// 真的还认 id:、ns:、rev: 开头的，这里不会，一律不收：当成名字的话，测的就不是那一样了。
var whole = regexp.MustCompile(`(?s)^(/.*)?$`)

// argue 照文档挑参数：写的类型、放在头里的只能是 ASCII、不认识的字段、最外面要写成空的。
func argue(what string, q *http.Request, body []byte) (a ask, err error) {
	kind := q.Header.Get("Content-Type")
	fine := map[bool][]string{true: {"application/octet-stream", "text/plain; charset=dropbox-cors-hack"}, false: {"application/json", "application/json; charset=utf-8", "text/plain; charset=dropbox-cors-hack"}}[isContent(what)]
	if what == "download" {
		fine = []string{"", "application/octet-stream", "text/plain", "text/plain; charset=utf-8"}
	}
	if !slices.Contains(fine, kind) {
		return a, fmt.Errorf("Bad HTTP %q header: %q", "Content-Type", kind)
	}
	raw := body
	if isContent(what) {
		raw = []byte(q.Header.Get("Dropbox-API-Arg"))
		for _, c := range raw {
			if c >= 0x7f {
				return a, fmt.Errorf("Dropbox-API-Arg 里只能是 ASCII")
			}
		}
	}
	if err = known(raw, fields[what]); err != nil {
		return a, err
	}
	if err = json.Unmarshal(raw, &a); err != nil {
		return a, err
	}
	switch {
	case what == "upload_session/append_v2" || what == "upload_session/finish":
		if err = known(a.Cursor, "session_id offset"); err == nil {
			err = json.Unmarshal(a.Cursor, &a.session)
		}
		if err == nil && what == "upload_session/finish" {
			if err = known(a.Commit, committed); err == nil {
				err = json.Unmarshal(a.Commit, &a.commit)
			}
		}
	case strings.HasPrefix(what, "list_folder/"):
		err = json.Unmarshal(a.Cursor, &a.mark)
	}
	if err != nil {
		return a, err
	}
	if a.Limit != nil && (*a.Limit < 1 || *a.Limit > 2000) || a.Timeout != nil && (*a.Timeout < 30 || *a.Timeout > 480) {
		return a, fmt.Errorf("数字超出了范围")
	}
	for _, p := range []string{a.Path, a.From, a.To} {
		if p == "/" {
			return a, fmt.Errorf(`path: Specify the root folder as an empty string rather than as "/".`)
		}
		if !whole.MatchString(p) {
			return a, fmt.Errorf("path: %q did not match pattern", p)
		}
	}
	needsPath := slices.Contains([]string{"upload", "upload_session/finish", "download", "get_metadata", "delete_v2", "create_folder_v2"}, what)
	if needsPath && a.Path == "" || what == "move_v2" && (a.From == "" || a.To == "") {
		return a, fmt.Errorf("少了 path")
	}
	return a, nil
}

func known(raw []byte, names string) error {
	var all map[string]json.RawMessage
	if err := json.Unmarshal(raw, &all); err != nil {
		return err
	}
	for name := range all {
		if !slices.Contains(strings.Fields(names), name) {
			return fmt.Errorf("unknown field '%s'", name)
		}
	}
	return nil
}

// isOdd 是它不收的写法：结尾是空白、斜杠，中间有反斜杠，一段超过 255。
func isOdd(p string) bool {
	if p == "" {
		return false
	}
	for _, name := range strings.Split(p[1:], "/") {
		if name == "" || strings.TrimRight(name, " \t\r\n") != name || strings.Contains(name, `\`) || units(name) > 255 {
			return true
		}
	}
	return false
}

func (b *box) late(times int) {
	b.mu.Lock()
	defer b.mu.Unlock()
	b.lag = times
}

func (b *box) ServeHTTP(w http.ResponseWriter, q *http.Request) {
	body, err := io.ReadAll(q.Body)
	if err != nil {
		return
	}
	if isToken(q) {
		b.mu.Lock()
		defer b.mu.Unlock()
		b.exchange(w, q, body, q.URL.Path == "/oauth2/token" || q.URL.Path == "/api/oauth2/token")
		return
	}
	// 三台主机各管各的：分开接到 /api、/content、/notify 的，送错了地方会 404。直接接在外面的不查。
	host, what := "", ""
	for _, one := range []string{"", "/api", "/content", "/notify"} {
		if rest, ok := strings.CutPrefix(q.URL.Path, one+"/2/files/"); ok {
			host, what = one, rest
		}
	}
	right := "/api"
	if isContent(what) {
		right = "/content"
	} else if what == "list_folder/longpoll" {
		right = "/notify"
	}
	if fields[what] == "" || q.Method != http.MethodPost || host != "" && host != right {
		http.NotFound(w, q)
		return
	}
	isPolling := what == "list_folder/longpoll"
	b.mu.Lock()
	isOpen := isPolling && b.bare(w, q) || !isPolling && b.open(w, q)
	b.mu.Unlock()
	if !isOpen {
		return
	}
	a, err := argue(what, q, body)
	if err != nil {
		http.Error(w, fmt.Sprintf("Error in call to API function %q: %v", "files/"+what, err), 400)
		return
	}
	if isPolling {
		b.poll(w, q, a)
		return
	}
	if b.busy && slices.Contains([]string{"upload", "upload_session/finish", "delete_v2", "move_v2", "create_folder_v2"}, what) {
		defer b.writing.Add(-1)
		if b.writing.Add(1) > 1 {
			w.Header().Set("Retry-After", "1")
			tell(w, http.StatusTooManyRequests, map[string]any{"error_summary": "too_many_write_operations/..", "error": map[string]any{"reason": tag("too_many_write_operations"), "retry_after": 1}})
			return
		}
		// 慢一点，几个一起写的才碰得上。
		time.Sleep(3 * time.Millisecond)
	}
	b.mu.Lock()
	defer b.mu.Unlock()
	b.answer(w, what, a, body)
}

func (b *box) answer(w http.ResponseWriter, what string, a ask, body []byte) {
	low := strings.ToLower(a.Path)
	// 一次最多带这么多，散列说的也是这一次带来的。哪一样不对都不收下。
	if isContent(what) && what != "download" {
		if len(body) > sheet {
			refuse(w, "payload_too_large", tag("payload_too_large"))
			return
		}
		if a.Hash != "" && a.Hash != contentHash(body) {
			refuse(w, "content_hash_mismatch", tag("content_hash_mismatch"))
			return
		}
	}
	missing := func() { refuse(w, "path/not_found", tag("path", "path", tag("not_found"))) }
	switch what {
	case "list_folder", "get_metadata", "download":
		if isOdd(a.Path) {
			refuse(w, "path/malformed_path", tag("path", "path", tag("malformed_path")))
			return
		}
	}
	switch what {
	case "list_folder":
		switch {
		case b.files[low] != nil:
			refuse(w, "path/not_folder", tag("path", "path", tag("not_folder")))
		case low != "" && b.dirs[low] == "":
			missing()
		default:
			b.list(w, cursor{recursive: a.Recursive, root: low}, a.Deleted)
		}
	case "list_folder/continue":
		at, ok := b.parse(a.mark)
		switch {
		case !ok:
			refuse(w, "reset", tag("reset"))
		case at.root != "" && b.dirs[at.root] == "":
			missing()
		// 列到一半的不算慢：没列完就说列完了，真的从来不这样。
		case b.lag > 0 && !at.isMid:
			b.lag--
			tell(w, 200, map[string]any{"entries": []any{}, "cursor": a.mark, "has_more": false})
		default:
			b.list(w, at, true)
		}
	case "get_metadata":
		if f := b.files[low]; f != nil {
			tell(w, 200, with("file", b.say(f)))
		} else if d := b.dirs[low]; d != "" {
			tell(w, 200, with("folder", b.folder(d)))
		} else {
			missing()
		}
	case "create_folder_v2":
		b.make(w, a)
	case "download":
		f := b.files[low]
		if f == nil {
			missing()
			return
		}
		meta, _ := json.Marshal(b.say(f))
		w.Header().Set("Dropbox-API-Result", ascii(string(meta)))
		send(w, f.data)
	case "upload":
		b.upload(w, a.commit, body, func(why map[string]any, summary string) {
			refuse(w, "path/"+summary, tag("path", "reason", why, "upload_session_id", "x"))
		})
	case "upload_session/start":
		b.ids++
		id := fmt.Sprintf("s%d", b.ids)
		b.sessions[id] = &batch{body, a.Close}
		tell(w, 200, map[string]any{"session_id": id})
	case "upload_session/append_v2":
		if why, summary := b.lookup(a); why != nil {
			refuse(w, summary, why)
			return
		}
		one := b.sessions[a.session.ID]
		if one.isShut {
			refuse(w, "closed", tag("closed"))
			return
		}
		one.data, one.isShut = append(one.data, body...), a.Close
		tell(w, 200, nil)
	case "upload_session/finish":
		if why, summary := b.lookup(a); why != nil {
			refuse(w, "lookup_failed/"+summary, tag("lookup_failed", "lookup_failed", why))
			return
		}
		// 带来的这一片先收下，再交。没交成的它也在里面了：文档说再交要从后面接，正文是空的。
		one := b.sessions[a.session.ID]
		one.data = append(slices.Clip(one.data), body...)
		if b.upload(w, a.commit, one.data, func(why map[string]any, summary string) {
			refuse(w, "path/"+summary, tag("path", "path", why))
		}) {
			delete(b.sessions, a.session.ID)
		}
	case "delete_v2":
		b.remove(w, a)
	case "move_v2":
		b.move(w, a)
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
