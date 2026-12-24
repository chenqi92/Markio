// Package dav 是同步用的 WebDAV。只做客户端用得到的那几样，条件请求一条都不含糊：两台设备同时改一篇，后到的那台一定会知道。
package dav

import (
	"bytes"
	"crypto/rand"
	"encoding/hex"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"mime"
	"net/http"
	"net/url"
	"os"
	"path"
	"slices"
	"strings"
	"sync"
	"syscall"
	"time"
)

// Handler 把一个文件夹当 WebDAV 给出去。谁能进来由外面管。
type Handler struct {
	Root *os.Root
	// Prefix 是地址前面的部分，例如 `/dav`。
	Prefix string
	// Changed 在有东西变了以后叫一声，说是哪个请求、哪几处。
	Changed func(r *http.Request, names ...string)

	// mu 让看条件和动手之间插不进别的写。
	mu  sync.RWMutex
	now func() time.Time
	// kept 是哪个文件上一次盖掉前留过一份是什么时候。
	kept map[string]time.Time
}

const allowed = "OPTIONS, GET, HEAD, PUT, DELETE, MOVE, MKCOL, PROPFIND"

// drafts 是正在传的文件的名字开头，列文件夹时不给看。
const drafts = ".markio-tmp-"

func (h *Handler) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	name, ok := h.place(r.URL.Path)
	if !ok {
		w.WriteHeader(http.StatusForbidden)
		return
	}
	// 这里的文件可能带脚本，直接在浏览器里打开也不能跑。
	w.Header().Set("Content-Security-Policy", "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	w.Header().Set("Cache-Control", "no-cache")
	status := http.StatusMethodNotAllowed
	switch r.Method {
	case http.MethodOptions:
		w.Header().Set("DAV", "1")
		w.Header().Set("Allow", allowed)
		status = http.StatusOK
	case http.MethodGet, http.MethodHead:
		status = h.get(w, r, name)
	case http.MethodPut:
		status = h.put(w, r, name)
	case http.MethodDelete:
		status = h.delete(r, name)
	case "MKCOL":
		status = h.mkcol(r, name)
	case "MOVE":
		status = h.move(r, name)
	case "PROPFIND":
		status = h.propfind(w, r, name)
	default:
		w.Header().Set("Allow", allowed)
	}
	if status != 0 {
		w.WriteHeader(status)
	}
	if h.Changed == nil || status >= 300 {
		return
	}
	switch r.Method {
	case http.MethodPut, http.MethodDelete:
		h.Changed(r, name)
	case "MOVE":
		address, _ := url.Parse(r.Header.Get("Destination"))
		to, _ := h.place(address.Path)
		h.Changed(r, name, to)
	}
}

// place 把地址变成文件夹里的位置，根是 `.`。
func (h *Handler) place(address string) (string, bool) {
	rest, ok := strings.CutPrefix(address, h.Prefix)
	if !ok || rest != "" && rest[0] != '/' || strings.ContainsAny(rest, "\x00\\") {
		return "", false
	}
	parts := strings.Split(strings.Trim(rest, "/"), "/")
	if slices.Contains(parts, "..") {
		return "", false
	}
	return path.Join(".", strings.Join(parts, "/")), true
}

// isMissing 是没有这个文件。上面哪一级其实是个文件的，也算没有。
func isMissing(err error) bool {
	return errors.Is(err, fs.ErrNotExist) || errors.Is(err, syscall.ENOTDIR)
}

func statusOf(err error) int {
	switch {
	case isMissing(err):
		return http.StatusNotFound
	case errors.Is(err, fs.ErrPermission):
		return http.StatusForbidden
	case errors.Is(err, fs.ErrInvalid):
		return http.StatusBadRequest
	case strings.Contains(err.Error(), "no space"):
		return http.StatusInsufficientStorage
	case strings.Contains(err.Error(), "name too long"):
		return http.StatusBadRequest
	}
	return http.StatusInternalServerError
}

func tagOf(info fs.FileInfo) string {
	return fmt.Sprintf(`"%x-%x"`, info.Size(), info.ModTime().UnixNano())
}

// meets 看条件成不成立。info 是空的就是还没有。
func meets(r *http.Request, info fs.FileInfo) bool {
	matches := func(header string) bool {
		if info == nil {
			return false
		}
		tag := ""
		if !info.IsDir() {
			tag = tagOf(info)
		}
		for _, one := range strings.Split(header, ",") {
			if one = strings.TrimPrefix(strings.TrimSpace(one), "W/"); one == "*" || one != "" && one == tag {
				return true
			}
		}
		return false
	}
	if want := r.Header.Get("If-Match"); want != "" && !matches(want) {
		return false
	}
	if not := r.Header.Get("If-None-Match"); not != "" && matches(not) {
		return false
	}
	if since, err := http.ParseTime(r.Header.Get("If-Unmodified-Since")); err == nil && info != nil && info.ModTime().Truncate(time.Second).After(since) {
		return false
	}
	return true
}

func (h *Handler) stat(name string) (fs.FileInfo, error) {
	info, err := h.Root.Stat(name)
	if isMissing(err) {
		return nil, nil
	}
	return info, err
}

func (h *Handler) get(w http.ResponseWriter, r *http.Request, name string) int {
	h.mu.RLock()
	file, err := h.Root.Open(name)
	h.mu.RUnlock()
	if err != nil {
		return statusOf(err)
	}
	defer file.Close()
	info, err := file.Stat()
	if err != nil {
		return statusOf(err)
	}
	if info.IsDir() {
		return http.StatusMethodNotAllowed
	}
	kind := mime.TypeByExtension(path.Ext(name))
	if kind == "" || strings.HasPrefix(kind, "text/html") {
		kind = "application/octet-stream"
	}
	w.Header().Set("Content-Type", kind)
	w.Header().Set("ETag", tagOf(info))
	http.ServeContent(w, r, "", info.ModTime(), file)
	return 0
}

func (h *Handler) put(w http.ResponseWriter, r *http.Request, name string) int {
	if name == "." || strings.HasSuffix(r.URL.Path, "/") {
		return http.StatusMethodNotAllowed
	}
	if r.Header.Get("Content-Range") != "" {
		return http.StatusBadRequest
	}
	folder := path.Dir(name)
	if info, err := h.Root.Stat(folder); err != nil || !info.IsDir() {
		return http.StatusConflict
	}
	// 条件明摆着不成立的，不用等传完。
	if so, err := h.stat(name); err != nil {
		return statusOf(err)
	} else if status := h.refuses(r, name, so); status != 0 {
		return status
	}
	draft := path.Join(folder, drafts+newName())
	if err := h.receive(draft, r); err != nil {
		_ = h.Root.Remove(draft)
		var tooLarge *http.MaxBytesError
		if errors.As(err, &tooLarge) {
			return http.StatusRequestEntityTooLarge
		}
		return statusOf(err)
	}
	h.mu.Lock()
	defer h.mu.Unlock()
	so, err := h.stat(name)
	if err == nil && so != nil && so.IsDir() {
		err = fs.ErrPermission
	}
	if err == nil {
		if status := h.refuses(r, name, so); status != 0 {
			_ = h.Root.Remove(draft)
			return status
		}
		err = h.replace(draft, name, so, knows(r))
	}
	if err != nil {
		_ = h.Root.Remove(draft)
		return statusOf(err)
	}
	info, err := h.Root.Stat(name)
	if err != nil {
		return statusOf(err)
	}
	w.Header().Set("ETag", tagOf(info))
	w.Header().Set("Last-Modified", info.ModTime().UTC().Format(http.TimeFormat))
	if so == nil {
		return http.StatusCreated
	}
	return http.StatusNoContent
}

// replace 把一个文件换到 name 上。there 是那里现在的，先留一份再盖掉，没有就是空的。
func (h *Handler) replace(from, name string, there fs.FileInfo, isKnown bool) error {
	if there == nil {
		return h.Root.Rename(from, name)
	}
	kept, err := h.keep(name, there, isKnown)
	if err != nil {
		return err
	}
	// 有的硬盘时间记得粗，紧接着写两次会是同一个时刻，标记就分不出来了。搬过来的旧文件，日子照旧。
	if now, err := h.Root.Stat(from); err == nil && (tagOf(now) == tagOf(there) || isPassing(from) && !now.ModTime().After(there.ModTime())) {
		_ = h.Root.Chtimes(from, time.Time{}, there.ModTime().Add(time.Millisecond))
	}
	err = h.Root.Rename(from, name)
	if err != nil && kept != "" {
		_ = h.Root.Remove(kept)
	}
	return err
}

func (h *Handler) receive(draft string, r *http.Request) error {
	file, err := h.Root.OpenFile(draft, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o644)
	if err != nil {
		return err
	}
	count, err := io.Copy(file, r.Body)
	if err == nil && r.ContentLength >= 0 && count != r.ContentLength {
		err = io.ErrUnexpectedEOF
	}
	if err == nil {
		err = file.Sync()
	}
	if shut := file.Close(); err == nil {
		err = shut
	}
	return err
}

func newName() string {
	data := make([]byte, 8)
	_, _ = rand.Read(data)
	return hex.EncodeToString(data)
}

func (h *Handler) delete(r *http.Request, name string) int {
	if name == "." {
		return http.StatusForbidden
	}
	h.mu.Lock()
	defer h.mu.Unlock()
	so, err := h.stat(name)
	switch {
	case err != nil:
		return statusOf(err)
	case so == nil:
		return http.StatusNotFound
	}
	if status := h.refuses(r, name, so); status != 0 {
		return status
	}
	if _, err := h.discard(name, so); err != nil {
		return statusOf(err)
	}
	return http.StatusNoContent
}

func (h *Handler) mkcol(r *http.Request, name string) int {
	if r.ContentLength > 0 {
		return http.StatusUnsupportedMediaType
	}
	h.mu.Lock()
	defer h.mu.Unlock()
	if so, err := h.stat(name); err != nil {
		return statusOf(err)
	} else if so != nil {
		return http.StatusMethodNotAllowed
	}
	if status := h.refuses(r, name, nil); status != 0 {
		return status
	}
	if err := h.Root.Mkdir(name, 0o755); isMissing(err) {
		return http.StatusConflict
	} else if err != nil {
		return statusOf(err)
	}
	return http.StatusCreated
}

func (h *Handler) move(r *http.Request, name string) int {
	address, err := url.Parse(r.Header.Get("Destination"))
	if err != nil || address.Path == "" {
		return http.StatusBadRequest
	}
	if address.Host != "" && address.Host != r.Host {
		return http.StatusBadGateway
	}
	to, ok := h.place(address.Path)
	// 搬进自己里面，或者盖到自己上面那一级，都会把自己弄没。
	if !ok || name == "." || to == "." || to != name && (strings.HasPrefix(to, name+"/") || strings.HasPrefix(name, to+"/")) {
		return http.StatusForbidden
	}
	h.mu.Lock()
	defer h.mu.Unlock()
	so, err := h.stat(name)
	if err != nil {
		return statusOf(err)
	}
	if so == nil {
		return http.StatusNotFound
	}
	if status := h.refuses(r, name, so); status != 0 {
		return status
	}
	if info, err := h.Root.Stat(path.Dir(to)); err != nil || !info.IsDir() {
		return http.StatusConflict
	}
	there, err := h.stat(to)
	if err != nil {
		return statusOf(err)
	}
	if there == nil {
		if err := h.Root.Rename(name, to); err != nil {
			return statusOf(err)
		}
		return http.StatusCreated
	}
	// 只改大小写时，不分大小写的硬盘上看到的是它自己。
	switch isSelf := os.SameFile(so, there); {
	case !isSelf && strings.EqualFold(r.Header.Get("Overwrite"), "F"):
		return http.StatusPreconditionFailed
	case !isSelf && (there.IsDir() || so.IsDir()):
		var kept string
		if kept, err = h.discard(to, there); err == nil {
			// 没搬成的，把原来的放回去。
			if err = h.Root.Rename(name, to); err != nil && kept != "" {
				_ = h.Root.Rename(kept, to)
			}
		}
	case !isSelf:
		err = h.replace(name, to, there, knows(r))
	default:
		err = h.Root.Rename(name, to)
	}
	if err != nil {
		return statusOf(err)
	}
	return http.StatusNoContent
}

func (h *Handler) propfind(w http.ResponseWriter, r *http.Request, name string) int {
	depth := r.Header.Get("Depth")
	if depth != "0" && depth != "1" {
		return http.StatusForbidden
	}
	h.mu.RLock()
	defer h.mu.RUnlock()
	so, err := h.Root.Stat(name)
	if err != nil {
		return statusOf(err)
	}
	var out bytes.Buffer
	out.WriteString(xml.Header + `<D:multistatus xmlns:D="DAV:">`)
	h.describe(&out, name, so)
	if depth == "1" && so.IsDir() {
		folder, err := h.Root.Open(name)
		if err != nil {
			return statusOf(err)
		}
		entries, err := folder.ReadDir(-1)
		folder.Close()
		if err != nil {
			return statusOf(err)
		}
		slices.SortFunc(entries, func(a, b fs.DirEntry) int { return strings.Compare(a.Name(), b.Name()) })
		for _, it := range entries {
			if strings.HasPrefix(it.Name(), drafts) {
				continue
			}
			// 指到外面去的链接打不开，也就不列。
			if info, err := h.Root.Stat(path.Join(name, it.Name())); err == nil && (info.IsDir() || info.Mode().IsRegular()) {
				h.describe(&out, path.Join(name, it.Name()), info)
			}
		}
	}
	out.WriteString(`</D:multistatus>`)
	w.Header().Set("Content-Type", "application/xml; charset=utf-8")
	w.WriteHeader(http.StatusMultiStatus)
	_, _ = w.Write(out.Bytes())
	return 0
}

func (h *Handler) describe(out *bytes.Buffer, name string, info fs.FileInfo) {
	address := h.Prefix + "/"
	if name != "." {
		address += name
		if info.IsDir() {
			address += "/"
		}
	}
	out.WriteString(`<D:response><D:href>`)
	_ = xml.EscapeText(out, []byte((&url.URL{Path: address}).EscapedPath()))
	out.WriteString(`</D:href><D:propstat><D:prop>`)
	fmt.Fprintf(out, `<D:getlastmodified>%s</D:getlastmodified>`, info.ModTime().UTC().Format(http.TimeFormat))
	if info.IsDir() {
		out.WriteString(`<D:resourcetype><D:collection/></D:resourcetype>`)
	} else {
		out.WriteString(`<D:resourcetype/>`)
		fmt.Fprintf(out, `<D:getcontentlength>%d</D:getcontentlength><D:getetag>`, info.Size())
		_ = xml.EscapeText(out, []byte(tagOf(info)))
		out.WriteString(`</D:getetag>`)
	}
	out.WriteString(`</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>`)
}
