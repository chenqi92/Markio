package web

import (
	"html/template"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"sync"

	"github.com/chenqi92/Markio/server/internal/keys"
	"github.com/chenqi92/Markio/server/internal/shelf"
)

// 有的文集只给几个人看。各人看得到的是各自的一整个网站：首页、搜索、回答、图片和订阅都从那一份里来，
// 不在里面的就和没有一样，一处都漏不掉。

// stage 是眼下公开着的样子，换一版就整个换掉。
type stage struct {
	books []*shelf.Book
	// every 是全部，给站主用；open 是谁都能看的。
	every, open *shelf.Site
	// few 是只给几个人看的那几本。
	few map[string]bool

	mu sync.Mutex
	// rooms 是请来的人看到的，看得到的几本一样就是同一份，用到才建。
	rooms map[string]*shelf.Site
}

// maxRooms 是最多同时留着几份，每一份都占内存。
const maxRooms = 12

func (s *Server) rebuild() {
	s.building.Lock()
	defer s.building.Unlock()
	it := &stage{books: s.shelf.Public(), few: map[string]bool{}, rooms: map[string]*shelf.Site{}}
	for _, book := range it.books {
		if book.Few {
			it.few[book.Folder] = true
		}
	}
	it.every = s.shelf.Build(it.books, nil, s.options(""))
	it.open = it.every
	if len(it.few) > 0 {
		it.open = s.part(it, nil)
	}
	s.stage.Store(it)
}

// part 是只有谁都能看的和 more 里那几本的网站。
func (s *Server) part(it *stage, more []string) *shelf.Site {
	options := s.options("")
	options.IsPart = true
	return s.shelf.Build(slices.DeleteFunc(slices.Clone(it.books), func(book *shelf.Book) bool { return book.Few && !slices.Contains(more, book.Folder) }), nil, options)
}

// all 是全部公开了的，只给站主用。
func (s *Server) all() *shelf.Site { return s.stage.Load().every }

// room 是能看 folders 这几本的人看到的网站。
func (s *Server) room(it *stage, folders []string) *shelf.Site {
	folders = slices.DeleteFunc(slices.Clone(folders), func(folder string) bool { return !it.few[folder] })
	slices.Sort(folders)
	folders = slices.Compact(folders)
	switch len(folders) {
	case 0:
		return it.open
	case len(it.few):
		return it.every
	}
	key := strings.Join(folders, "\x00")
	it.mu.Lock()
	defer it.mu.Unlock()
	if known := it.rooms[key]; known != nil {
		return known
	}
	if len(it.rooms) >= maxRooms {
		clear(it.rooms)
	}
	it.rooms[key] = s.part(it, folders)
	return it.rooms[key]
}

const guestCookie = "markio-guest"

// guest 是请来的哪一位，isHost 是站主自己。
func (s *Server) guest(r *http.Request) (guest keys.Guest, isHost, ok bool) {
	it, err := r.Cookie(guestCookie)
	if err != nil {
		return keys.Guest{}, false, false
	}
	return s.keys.GuestOf(it.Value)
}

// siteFor 是这位访客看得到的网站。
func (s *Server) siteFor(r *http.Request) *shelf.Site {
	it := s.stage.Load()
	if len(it.few) == 0 {
		return it.open
	}
	guest, isHost, ok := s.guest(r)
	switch {
	case !ok:
		return it.open
	case isHost:
		return it.every
	}
	return s.room(it, guest.Books)
}

// hush 是有几本只给几个人看时，路上谁都不能替访客留着网页。
func (s *Server) hush(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if len(s.stage.Load().few) > 0 {
			w.Header().Set("Cache-Control", "private, no-cache")
			w.Header().Add("Vary", "Cookie")
		}
		next(w, r)
	}
}

// isFew 是只给几个人看的一本，搜索引擎不能收。
func (s *Server) isFew(w http.ResponseWriter, book *shelf.PublicBook) bool {
	if book == nil || !s.stage.Load().few[book.Folder] {
		return false
	}
	w.Header().Set("X-Robots-Tag", "noindex, nofollow")
	return true
}

// ---------- 进门 ----------

func (s *Server) routeRooms(mux *http.ServeMux) {
	mux.HandleFunc("GET /in", s.hush(func(w http.ResponseWriter, r *http.Request) { s.entrance(w, http.StatusOK, r, "") }))
	mux.HandleFunc("GET /in/{code}", s.hush(func(w http.ResponseWriter, r *http.Request) { s.enter(w, r, r.PathValue("code")) }))
	mux.HandleFunc("POST /in", s.hush(func(w http.ResponseWriter, r *http.Request) {
		if r.PostFormValue("do") == "leave" {
			s.leave(w, r)
			back(w, r, "/")
			return
		}
		s.enter(w, r, r.PostFormValue("code"))
	}))
}

// inside 是自己网站上的一个地址，别处来的一律回首页。
func inside(to string) string {
	if !strings.HasPrefix(to, "/") || strings.HasPrefix(to, "//") || strings.HasPrefix(to, "/in") || strings.ContainsAny(to, "\\\r\n\t") {
		return "/"
	}
	return to
}

func (s *Server) entrance(w http.ResponseWriter, status int, r *http.Request, problem string) {
	it := s.view("访问码")
	it.IsPrivate, it.HasBox, it.Problem, it.Question = true, false, problem, r.FormValue("to")
	if guest, isHost, ok := s.guest(r); ok && !isHost {
		it.Who = guest.Name
	}
	quiet(w)
	s.show(w, status, "entrance", it)
}

// quiet 是地址里带着访问码的几页，哪里都不能留下。
func quiet(w http.ResponseWriter) {
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("Referrer-Policy", "no-referrer")
	w.Header().Set("X-Robots-Tag", "noindex, nofollow")
}

func (s *Server) enter(w http.ResponseWriter, r *http.Request, code string) {
	who := visitor(r)
	if !s.doors.Allows(who) {
		w.Header().Set("Retry-After", "60")
		s.entrance(w, http.StatusTooManyRequests, r, "试得太多了，过几分钟再来。")
		return
	}
	token, err := s.keys.Enter(code)
	if token == "" {
		s.doors.Take(who)
		s.entrance(w, http.StatusForbidden, r, "访问码不对，或者已经收回了。")
		return
	}
	if err != nil {
		s.note("来的人", "进来的记录没存下来", err)
	}
	s.leave(w, r)
	s.setGuest(w, r, token)
	quiet(w)
	to := inside(r.FormValue("to"))
	if to == "/" {
		to = s.firstRoom(token)
	}
	back(w, r, to)
}

// firstRoom 是只有一本给他看时，直接到那一本。
func (s *Server) firstRoom(token string) string {
	guest, _, _ := s.keys.GuestOf(token)
	it := s.stage.Load()
	var own []*shelf.PublicBook
	for _, book := range s.room(it, guest.Books).Volumes {
		if it.few[book.Folder] {
			own = append(own, book)
		}
	}
	if len(own) == 1 {
		return own[0].URL
	}
	return "/"
}

func (s *Server) setGuest(w http.ResponseWriter, r *http.Request, token string) {
	http.SetCookie(w, &http.Cookie{Name: guestCookie, Value: token, Path: "/", HttpOnly: true, Secure: isSecure(r), SameSite: http.SameSiteLaxMode, MaxAge: 400 * 24 * 3600})
}

// leave 作废这台浏览器上的条子。
func (s *Server) leave(w http.ResponseWriter, r *http.Request) {
	it, err := r.Cookie(guestCookie)
	if err != nil {
		return
	}
	if err := s.keys.Leave(it.Value); err != nil {
		s.note("来的人", "出去的记录没存下来", err)
	}
	http.SetCookie(w, &http.Cookie{Name: guestCookie, Path: "/", MaxAge: -1})
}

// ---------- 站主请人 ----------

// invited 是请来的一位和他能看的几本。
type invited struct {
	keys.Guest
	Rooms []choice
}

func (s *Server) routePeople(owner func(string, http.HandlerFunc)) {
	owner("GET /desk/set/people", func(w http.ResponseWriter, r *http.Request) { s.people(w, http.StatusOK, r, func(*panel) {}) })
	owner("POST /desk/set/people", s.takePeople)
	// 站主自己也要能照着地址打开只给几个人看的那几本。
	owner("GET /desk/open", func(w http.ResponseWriter, r *http.Request) {
		if _, isHost, _ := s.guest(r); !isHost {
			token, err := s.keys.EnterAsHost()
			if err != nil {
				s.broken(w, err)
				return
			}
			s.setGuest(w, r, token)
		}
		back(w, r, inside(r.URL.Query().Get("to")))
	})
}

func (s *Server) people(w http.ResponseWriter, status int, r *http.Request, how func(*panel)) {
	it := s.setPanel("people", "来的人")
	it.Address = s.address(r)
	few := s.fewBooks(nil)
	it.Rooms = few
	for _, guest := range s.keys.Guests() {
		it.People = append(it.People, invited{guest, s.fewBooks(guest.Books)})
	}
	how(&it)
	s.show(w, status, "people", it)
}

// fewBooks 是只给几个人看的几本，on 里有的勾着。
func (s *Server) fewBooks(on []string) (out []choice) {
	for _, book := range s.shelf.Public() {
		if book.Few {
			out = append(out, choice{book.Folder, s.nameOf(book.Folder), slices.Contains(on, book.Folder)})
		}
	}
	return out
}

func (s *Server) nameOf(folder string) string {
	if folder == "" {
		return s.current().Loose
	}
	return folder
}

func (s *Server) takePeople(w http.ResponseWriter, r *http.Request) {
	id := r.PostFormValue("id")
	fresh := func(guest keys.Guest, code string, err error) {
		if err != nil {
			s.broken(w, err)
			return
		}
		// 码只存了算出来的那一份，这一页关掉就再也看不到了。
		s.people(w, http.StatusOK, r, func(it *panel) { it.Fresh, it.FreshName = code, guest.Name })
	}
	var err error
	switch r.PostFormValue("do") {
	case "add":
		fresh(s.keys.AddGuest(r.PostFormValue("name"), r.PostForm["book"]))
		return
	case "renew":
		fresh(s.keys.RenewGuest(id))
		return
	case "books":
		err = s.keys.ChangeGuest(id, r.PostForm["book"])
	case "remove":
		err = s.keys.RemoveGuest(id)
	}
	if err != nil {
		s.broken(w, err)
		return
	}
	back(w, r, "/desk/set/people")
}

// address 是从外面打开网站的地址，没填就照现在打开的这一个。
func (s *Server) address(r *http.Request) string {
	if at := s.current().Address; at != "" {
		return at
	}
	return origin(r)
}

// cleanAddress 看填的网址能不能用，去掉后面多余的。
func cleanAddress(written string) (string, bool) {
	written = strings.TrimRight(strings.TrimSpace(written), "/")
	at, err := url.Parse(written)
	if err != nil || at.Host == "" || at.Scheme != "https" && at.Scheme != "http" || at.User != nil {
		return "", written == ""
	}
	return at.Scheme + "://" + at.Host, true
}

func (s *Server) draws(html ...template.HTML) string {
	for _, it := range html {
		if shelf.HasDiagram(it) {
			return s.look.Load().draw
		}
	}
	return ""
}

// allowDrawing 只在有图表的网页上放行自己的那一小页，别的规矩一条都不松。
func allowDrawing(w http.ResponseWriter, draw string) {
	if draw != "" {
		w.Header().Set("Content-Security-Policy", houseRule+"; frame-src 'self'")
	}
}
