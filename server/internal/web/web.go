// Package web 是服务端给人看的部分：访客的网站，和站主自己用的那几页。
package web

import (
	"bytes"
	"compress/gzip"
	"context"
	"crypto/sha256"
	"embed"
	"encoding/hex"
	"fmt"
	"html/template"
	"io"
	"log"
	"net"
	"net/http"
	"net/netip"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/chenqi92/Markio/server/internal/bell"
	"github.com/chenqi92/Markio/server/internal/dav"
	"github.com/chenqi92/Markio/server/internal/disk"
	"github.com/chenqi92/Markio/server/internal/hue"
	"github.com/chenqi92/Markio/server/internal/keys"
	"github.com/chenqi92/Markio/server/internal/model"
	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/skin"
	"github.com/chenqi92/Markio/server/internal/talk"
	"github.com/chenqi92/Markio/server/internal/tex"
	"github.com/chenqi92/Markio/server/internal/wechat"
)

//go:embed static pages diagrams
var files embed.FS

// Settings 是站主定的几样。
type Settings struct {
	Name string `json:"name"`
	Skin string `json:"skin"`
	// Loose 是没放进文件夹的那些合成的文集叫什么。
	Loose string `json:"loose"`
	// Closed 是不收新问题。
	Closed bool `json:"closed,omitempty"`
	// Zone 是网页上的时间按哪里的算，空的跟服务器。
	Zone string `json:"zone,omitempty"`
	// Address 是从外面打开网站的地址，提醒和客户端里的链接用它。
	Address string  `json:"address,omitempty"`
	Answers Answers `json:"answers,omitzero"`
	Alerts  Alerts  `json:"alerts,omitzero"`
	Keeping Keeping `json:"backup,omitzero"`
}

// Server 是整个服务端。
type Server struct {
	folder string
	shelf  *shelf.Shelf
	talk   *talk.Desk
	keys   *keys.Keys
	sync   *dav.Handler
	pages  *template.Template
	docs   *shelf.Library

	mu       sync.RWMutex
	settings Settings
	secrets  Secrets
	// preview 是站主正在看的、还没公开的样子。
	preview *preview

	// building 让后建好的网站一定是新的那一版。
	building sync.Mutex
	stage    atomic.Pointer[stage]
	look     atomic.Pointer[look]
	// stirred 在库里有东西变了以后有一个。
	stirred chan struct{}
	news    *news

	asks, logins, devices, doors *keys.Limit

	// answers 是一个人、everyone 是整个网站问模型的次数，answering 是同时在写的几份。
	answers, everyone *keys.Limit
	answering         chan struct{}
	model             *model.Client
	meter             *meter
	written           written

	bell   *bell.Bell
	wechat *wechat.Client
	ringer ringer
	keeper keeper
	notes  notes
	// started 是什么时候起来的。
	started time.Time
}

// Open 打开数据文件夹和文档库。
func Open(library *shelf.Library, folder string) (*Server, error) {
	books, err := shelf.Open(library, folder)
	if err != nil {
		return nil, err
	}
	questions, err := talk.Open(folder)
	if err != nil {
		return nil, err
	}
	owner, err := keys.Open(folder)
	if err != nil {
		return nil, err
	}
	s := &Server{
		folder: folder, shelf: books, talk: questions, keys: owner, settings: Settings{Name: "Markio", Skin: skin.All()[0].ID, Loose: "随手记"}, stirred: make(chan struct{}, 1),
		asks: keys.NewLimit(12, 10*time.Minute), logins: keys.NewLimit(8, 5*time.Minute), devices: keys.NewLimit(20, 5*time.Minute), doors: keys.NewLimit(10, 10*time.Minute),
		answers: keys.NewLimit(10, 10*time.Minute), everyone: keys.NewLimit(60, 10*time.Minute), answering: make(chan struct{}, 4), model: model.NewClient(), bell: bell.New(), wechat: wechat.NewClient(),
		docs: library, started: time.Now(), news: newNews(),
	}
	if err := disk.Rescue(s.settingsFile(), &s.settings); err != nil {
		return nil, err
	}
	if err := disk.Rescue(s.secretsFile(), &s.secrets); err != nil {
		return nil, err
	}
	if s.meter, err = openMeter(folder, func() *time.Location { return zoneOf(s.current().Zone) }); err != nil {
		return nil, err
	}
	s.sync = &dav.Handler{Root: library.Root(), Prefix: "/dav", Changed: s.moved}
	s.pages = template.Must(template.New("").Funcs(template.FuncMap{"icon": icon, "day": s.dayOf, "moment": s.momentOf, "ago": s.agoOf, "size": sizeOf, "stem": titleOf, "comma": comma, "sections": func() []choice { return sections }}).ParseFS(files, "pages/*.html"))
	s.dress()
	s.rebuild()
	books.OnChange(s.rebuild)
	for _, it := range s.troubles() {
		log.Print(it.Text)
	}
	return s, nil
}

func (s *Server) settingsFile() string { return filepath.Join(s.folder, "settings.json") }

func (s *Server) current() Settings {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.settings
}

// adjust 改几样和网页的样子没关系的。
func (s *Server) adjust(how func(*Settings)) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.settings
	how(&next)
	if next == s.settings {
		return nil
	}
	err := disk.Save(s.settingsFile(), next)
	if err == nil {
		s.settings = next
	}
	return err
}

// change 改完把整个网站重新排一遍。
func (s *Server) change(how func(*Settings)) error {
	if err := s.adjust(how); err != nil {
		return err
	}
	s.dress()
	s.rebuild()
	return nil
}

func (s *Server) options(base string) shelf.Options {
	return shelf.Options{Base: base, Loose: s.current().Loose, Math: tex.MathML, Code: hue.Paint}
}

// moved 是同步进来的有几处变了。
func (s *Server) moved(r *http.Request, names ...string) {
	// 先传到旁边再换上去的，旁边那一份不用说。
	names = slices.DeleteFunc(names, func(name string) bool { return strings.HasPrefix(name, ".") || strings.Contains(name, "/.") })
	if len(names) > 0 {
		s.news.add(r.Header.Get(clientHeader), names...)
	}
	s.stir()
}

// Leave 让挂着等消息的都回去，关服务端以前叫。
func (s *Server) Leave() { s.news.close() }

func (s *Server) stir() {
	select {
	case s.stirred <- struct{}{}:
	default:
	}
}

// Watch 盯着文档库，打开了自动公开的文集跟着更新。同步进来的几秒以后就更新，在别处改的隔一分钟看一次。回收站每天收拾一遍。
// 该提醒的、该备份的，也在这时候各管各的。
func (s *Server) Watch(stop <-chan struct{}) {
	ctx, leave := context.WithCancel(context.Background())
	defer leave()
	go every(ctx, 30*time.Second, func() { s.ring(ctx, time.Now()) })
	go every(ctx, time.Minute, func() { s.keepOnTime(ctx, time.Now()) })
	tick := time.NewTicker(time.Minute)
	defer tick.Stop()
	var swept time.Time
	for {
		if time.Since(swept) > 24*time.Hour {
			swept = time.Now()
			if err := s.sync.Sweep(); err != nil {
				s.note("回收站", "回收站没收拾完", err)
			}
		}
		select {
		case <-stop:
			return
		case <-tick.C:
		case <-s.stirred:
			// 一批文件往往连着来，等它停一停。
			for quiet := false; !quiet; {
				select {
				case <-stop:
					return
				case <-s.stirred:
				case <-time.After(3 * time.Second):
					quiet = true
				}
			}
		}
		if err := s.shelf.Refresh(); err != nil {
			s.note("公开", "没能自动更新", err)
		}
	}
}

// every 隔一会儿做一次，做完了才开始等下一次。
func every(ctx context.Context, long time.Duration, how func()) {
	tick := time.NewTicker(long)
	defer tick.Stop()
	for {
		select {
		case <-ctx.Done():
			return
		case <-tick.C:
			how()
		}
	}
}

// SetupCode 是第一次设密码要填的码。
func (s *Server) SetupCode() string { return s.keys.SetupCode() }

// ---------- 样式和脚本 ----------

type asset struct {
	kind string
	data []byte
	etag string
	// zip 是压好了的，大的只压一次。空的就是没压。
	zip func() []byte
	// rule 是自己单独的规矩，空的跟着整个网站。
	rule string
}

// look 是眼下的样子。地址里带着内容的编号，浏览器可以一直留着。
type look struct {
	skin                *skin.Skin
	zone                *time.Location
	attributes          template.HTMLAttr
	style, desk, script string
	// draw 是画图表的那一小页，有图表的网页才用。
	draw  string
	files map[string]asset
}

func read(name string) string {
	data, err := files.ReadFile("static/" + name)
	if err != nil {
		panic(err)
	}
	return string(data)
}

func (s *Server) dress() {
	it := &look{skin: skin.Find(s.current().Skin), zone: zoneOf(s.current().Zone), files: map[string]asset{}}
	var attributes strings.Builder
	for name, value := range it.skin.Attributes() {
		fmt.Fprintf(&attributes, ` %s="%s"`, name, template.HTMLEscapeString(value))
	}
	it.attributes = template.HTMLAttr(attributes.String())
	add := func(extension, kind, content string) string {
		sum := sha256.Sum256([]byte(content))
		name := hex.EncodeToString(sum[:8]) + extension
		it.files[name] = asset{kind: kind, data: []byte(content), etag: `"` + name + `"`}
		return "/look/" + name
	}
	fonts, own := skin.FontFaces("/look/"), it.skin.Styles(":root")
	it.style = add(".css", "text/css; charset=utf-8", fonts+own+read("base.css")+read("doc.css")+read("site.css"))
	var every strings.Builder
	for _, one := range skin.All() {
		every.WriteString(one.Styles(`.try[data-try="` + one.ID + `"]`))
	}
	it.desk = add(".css", "text/css; charset=utf-8", fonts+own+every.String()+read("base.css")+read("doc.css")+read("site.css")+read("desk.css"))
	it.script = add(".js", "text/javascript; charset=utf-8", read("site.js"))
	it.files[artist().name] = artist().asset
	var page bytes.Buffer
	if err := s.pages.ExecuteTemplate(&page, "draw", map[string]string{
		"Program": "/look/" + artist().name,
		"Script":  add(".js", "text/javascript; charset=utf-8", "const looks={light:"+it.skin.Diagram(false)+",dark:"+it.skin.Diagram(true)+"};\n"+read("draw.js")),
	}); err != nil {
		panic(err)
	}
	it.draw = add(".html", "text/html; charset=utf-8", page.String())
	drawing := it.files[strings.TrimPrefix(it.draw, "/look/")]
	// 画图的程序要自己写样式，只有这一小页放行。它关在沙盒里，什么都取不到，网页自己的规矩不用松。
	drawing.rule = "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'self'; sandbox allow-scripts"
	it.files[strings.TrimPrefix(it.draw, "/look/")] = drawing
	s.look.Store(it)
}

type program struct {
	name string
	asset
}

// artist 是画图表的程序，几兆大，编号和压缩都只算一次。
var artist = sync.OnceValue(func() program {
	data, err := files.ReadFile("diagrams/mermaid.min.js")
	if err != nil {
		panic(err)
	}
	sum := sha256.Sum256(data)
	name := hex.EncodeToString(sum[:8]) + ".js"
	return program{name, asset{kind: "text/javascript; charset=utf-8", data: data, etag: `"` + name + `"`, zip: sync.OnceValue(func() []byte {
		var out bytes.Buffer
		zip := gzip.NewWriter(&out)
		_, _ = zip.Write(data)
		_ = zip.Close()
		return out.Bytes()
	})}}
})

func (s *Server) serveLook(w http.ResponseWriter, r *http.Request) {
	name := r.PathValue("name")
	it, found := s.look.Load().files[name]
	if !found && strings.HasSuffix(name, ".woff2") {
		data, err := skin.Font(name)
		it, found = asset{kind: "font/woff2", data: data, etag: `"` + name + `"`}, err == nil
	}
	if !found {
		http.NotFound(w, r)
		return
	}
	w.Header().Set("Content-Type", it.kind)
	w.Header().Set("Cache-Control", "public, max-age=31536000, immutable")
	w.Header().Set("ETag", it.etag)
	if it.rule != "" {
		w.Header().Set("Content-Security-Policy", it.rule)
	}
	data := it.data
	if it.zip != nil && strings.Contains(r.Header.Get("Accept-Encoding"), "gzip") && r.Header.Get("Range") == "" {
		data = it.zip()
		w.Header().Set("Content-Encoding", "gzip")
		w.Header().Set("Vary", "Accept-Encoding")
		w.Header().Set("ETag", "W/"+it.etag)
	}
	http.ServeContent(w, r, "", time.Time{}, bytes.NewReader(data))
}

// ---------- 总入口 ----------

// Handler 是全部地址。
func (s *Server) Handler() http.Handler {
	site := http.NewServeMux()
	s.routeSite(site)
	s.routeDesk(site)
	site.HandleFunc("GET /look/{name}", s.serveLook)
	site.HandleFunc("GET /favicon.ico", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "image/png")
		w.Header().Set("Cache-Control", "public, max-age=604800")
		_, _ = w.Write(skin.Icon())
	})
	// 接口自己一套地址，不和文集的地址混在一起认。
	api := http.NewServeMux()
	s.routeAPI(api)
	both := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.HasPrefix(r.URL.Path, "/api/") {
			api.ServeHTTP(w, r)
			return
		}
		site.ServeHTTP(w, r)
	})
	// 别的网站上的表单不能替站主按按钮。
	guard := http.NewCrossOriginProtection()
	guard.SetDenyHandler(http.HandlerFunc(s.refuse))
	browsing := squeeze(secure(guard.Handler(both)))
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		defer func() {
			if problem := recover(); problem != nil && problem != http.ErrAbortHandler {
				log.Printf("%s %s 出错了：%v", r.Method, r.URL.Path, problem)
				s.notes.add("网页", "有一页写到一半出错了")
				w.WriteHeader(http.StatusInternalServerError)
			}
		}()
		if r.URL.Path == "/dav" || strings.HasPrefix(r.URL.Path, "/dav/") {
			s.serveSync(w, r)
			return
		}
		r.Body = http.MaxBytesReader(w, r.Body, 1<<20)
		browsing.ServeHTTP(w, r)
	})
}

// serveSync 是同步的入口，每台设备用自己的密码。
func (s *Server) serveSync(w http.ResponseWriter, r *http.Request) {
	_, status := s.device(r)
	switch status {
	case http.StatusOK:
	case http.StatusTooManyRequests:
		w.Header().Set("Retry-After", "60")
		w.WriteHeader(status)
		return
	default:
		w.Header().Set("WWW-Authenticate", `Basic realm="Markio", charset="UTF-8"`)
		w.WriteHeader(status)
		return
	}
	watched := &watcher{ResponseWriter: w}
	s.sync.ServeHTTP(watched, r)
	if watched.status >= http.StatusInternalServerError {
		s.notes.add("同步", "有一次 "+r.Method+" 没成，回的是 "+strconv.Itoa(watched.status))
	}
}

// device 看是哪台设备来的，密码写在 Basic 或者 Bearer 里。猜错太多次的先停一停。
func (s *Server) device(r *http.Request) (keys.Device, int) {
	who := visitor(r)
	_, password, given := r.BasicAuth()
	if bearer, found := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer "); found {
		password, given = bearer, true
	}
	if !s.devices.Allows(who) {
		return keys.Device{}, http.StatusTooManyRequests
	}
	if given {
		if it, ok := s.keys.DeviceOf(password); ok {
			return it, http.StatusOK
		}
		s.devices.Take(who)
	}
	return keys.Device{}, http.StatusUnauthorized
}

// watcher 记下回的是几。
type watcher struct {
	http.ResponseWriter
	status int
}

func (w *watcher) WriteHeader(status int) {
	if w.status == 0 {
		w.status = status
	}
	w.ResponseWriter.WriteHeader(status)
}

// ReadFrom 让大文件照旧直接从硬盘送到网上。
func (w *watcher) ReadFrom(from io.Reader) (int64, error) { return io.Copy(w.ResponseWriter, from) }

func (w *watcher) Unwrap() http.ResponseWriter { return w.ResponseWriter }

// visitor 是从哪里来的。前面有反向代理时看它转来的地址，直接连上来的不能自己说。
func visitor(r *http.Request) string {
	host, _, err := net.SplitHostPort(r.RemoteAddr)
	if err != nil {
		return r.RemoteAddr
	}
	direct, err := netip.ParseAddr(host)
	if err != nil {
		return host
	}
	if direct = direct.Unmap(); !direct.IsLoopback() && !direct.IsPrivate() {
		return household(direct)
	}
	hops := strings.Split(r.Header.Get("X-Forwarded-For"), ",")
	if from, err := netip.ParseAddr(strings.TrimSpace(hops[len(hops)-1])); err == nil {
		return household(from)
	}
	return household(direct)
}

// household 是算次数时的一个人。IPv6 一家分到一整段地址，换个尾巴就是新的，要按前 64 位算。
func household(from netip.Addr) string {
	if from = from.Unmap().WithZone(""); from.Is4() {
		return from.String()
	}
	return netip.PrefixFrom(from, 64).Masked().String()
}

func isSecure(r *http.Request) bool {
	return r.TLS != nil || r.Header.Get("X-Forwarded-Proto") == "https"
}

// houseRule 是整个网站的规矩：只用自己的样式和脚本，不许写在标签里。
const houseRule = "default-src 'none'; img-src 'self' https: data:; style-src 'self'; script-src 'self'; font-src 'self'; connect-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'"

func secure(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		h := w.Header()
		h.Set("Content-Security-Policy", houseRule)
		h.Set("X-Content-Type-Options", "nosniff")
		h.Set("Referrer-Policy", "strict-origin-when-cross-origin")
		next.ServeHTTP(w, r)
	})
}

// squeeze 压缩网页和样式。图片、字体本来就压过了。
func squeeze(next http.Handler) http.Handler {
	pool := sync.Pool{New: func() any { return gzip.NewWriter(io.Discard) }}
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(r.Header.Get("Accept-Encoding"), "gzip") || r.Method == http.MethodHead || r.Header.Get("Range") != "" {
			next.ServeHTTP(w, r)
			return
		}
		it := &squeezer{ResponseWriter: w, pool: &pool}
		defer it.close()
		next.ServeHTTP(it, r)
	})
}

type squeezer struct {
	http.ResponseWriter
	pool    *sync.Pool
	zip     *gzip.Writer
	decided bool
}

func (z *squeezer) WriteHeader(status int) {
	if !z.decided {
		z.decided = true
		h, kind := z.Header(), z.Header().Get("Content-Type")
		// 边写边送的不压，压了要攒够一批才出得去。
		isText := strings.HasPrefix(kind, "text/") && !strings.HasPrefix(kind, "text/event-stream") || strings.HasPrefix(kind, "application/json") || strings.Contains(kind, "xml")
		if isText {
			h.Add("Vary", "Accept-Encoding")
		}
		if isText && status == http.StatusOK && h.Get("Content-Encoding") == "" {
			h.Set("Content-Encoding", "gzip")
			h.Del("Content-Length")
			if tag := h.Get("ETag"); tag != "" && !strings.HasPrefix(tag, "W/") {
				h.Set("ETag", "W/"+tag)
			}
			z.zip = z.pool.Get().(*gzip.Writer)
			z.zip.Reset(z.ResponseWriter)
		}
	}
	z.ResponseWriter.WriteHeader(status)
}

func (z *squeezer) Write(data []byte) (int, error) {
	if !z.decided {
		if z.Header().Get("Content-Type") == "" {
			z.Header().Set("Content-Type", http.DetectContentType(data))
		}
		z.WriteHeader(http.StatusOK)
	}
	if z.zip != nil {
		return z.zip.Write(data)
	}
	return z.ResponseWriter.Write(data)
}

func (z *squeezer) Unwrap() http.ResponseWriter { return z.ResponseWriter }

func (z *squeezer) close() {
	if z.zip != nil {
		_ = z.zip.Close()
		z.pool.Put(z.zip)
	}
}

// show 写出一页。先写到内存里，写到一半出错时不会给人看半页。
func (s *Server) show(w http.ResponseWriter, status int, page string, data any) {
	var out bytes.Buffer
	if err := s.pages.ExecuteTemplate(&out, page, data); err != nil {
		log.Printf("%s 写不出来：%v", page, err)
		http.Error(w, "出错了", http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	if w.Header().Get("Cache-Control") == "" {
		w.Header().Set("Cache-Control", "no-cache")
	}
	w.WriteHeader(status)
	_, _ = w.Write(out.Bytes())
}
