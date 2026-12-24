package web

import (
	"encoding/json"
	"encoding/xml"
	"errors"
	"html/template"
	"mime"
	"net/http"
	"net/url"
	"path"
	"slices"
	"strings"
	"time"

	"github.com/chenqi92/Markio/server/internal/find"
	"github.com/chenqi92/Markio/server/internal/render"
	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/talk"
	"github.com/chenqi92/Markio/server/internal/text"
)

// view 是访客的一页要用的。
type view struct {
	Attributes          template.HTMLAttr
	Style, Script       string
	Base, Name          string
	Title, Summary      string
	Color               int
	IsPrivate           bool
	HasBox, Focus, Jump bool
	Question, Problem   string
	// Why 是为什么打不开，Back 是能回到哪里，空的是首页。
	Why, Back            string
	Cover                template.HTML
	Books                []cover
	Book                 *shelf.PublicBook
	Page                 *shelf.Page
	Before, After, Intro template.HTML
	Near, Recent         []*shelf.Page
	Answer               shelf.Answer
	IsUnsure, CanAsk     bool
	Thread               *talk.Thread
	// Words 是没发出去的那几句，放回框里。
	Words    string
	Asked    time.Time
	Messages []message
	// Draw 是画图表的那一小页，这一页没有图表就是空的。
	Draw string
	// Door 是去哪里填访问码，没有只给几个人看的就是空的。Who 是已经进来了的这一位。
	Door, Who string
	// AnswerURL 是去哪里要模型写的回答，IsAuto 是不用等人按。
	AnswerURL string
	IsAuto    bool
}

type cover struct {
	Name, URL string
	Count     int
	Cover     template.HTML
}

type message struct {
	talk.Message
	HTML template.HTML
}

func (s *Server) routeSite(mux *http.ServeMux) {
	page := func(pattern string, how http.HandlerFunc) { mux.HandleFunc(pattern, s.hush(how)) }
	page("GET /{$}", s.serveHome)
	page("GET /{book}", func(w http.ResponseWriter, r *http.Request) {
		if s.siteFor(r).Book(r.PathValue("book")) == nil {
			s.lost(w, r)
			return
		}
		http.Redirect(w, r, r.URL.EscapedPath()+"/", http.StatusMovedPermanently)
	})
	page("GET /{book}/{$}", s.serveBook)
	page("GET /{book}/{page}", s.servePage)
	page("GET /files/{name}", s.serveFile)
	page("GET /files/{id}/{name}", s.serveFile)
	page("GET /ask", s.serveAsk)
	page("POST /ask", s.takeQuestion)
	page("POST /ask/answer", s.serveAnswer)
	page("GET /q/{id}", s.serveThread)
	page("POST /q/{id}", s.takeReply)
	page("GET /q/{id}/news", s.serveNews)
	page("GET /feed", s.serveFeed)
	page("GET /sitemap.xml", s.serveSitemap)
	s.routeRooms(mux)
	mux.HandleFunc("GET /robots.txt", func(w http.ResponseWriter, r *http.Request) {
		// 按开头比的，只写 /dav 会连叫 davinci 的文集一起挡住。
		_, _ = w.Write([]byte("User-agent: *\nDisallow: /ask$\nDisallow: /ask?\nDisallow: /q/\nDisallow: /in$\nDisallow: /in?\nDisallow: /in/\nDisallow: /desk$\nDisallow: /desk/\nDisallow: /dav$\nDisallow: /dav/\nDisallow: /api/\n\nSitemap: " + origin(r) + "/sitemap.xml\n"))
	})
	page("/", s.lost)
}

func (s *Server) view(title string) view {
	look, name := s.look.Load(), s.current().Name
	if title == "" {
		title = name
	} else {
		title += " - " + name
	}
	return view{Attributes: look.attributes, Style: look.style, Script: look.script, Name: name, Title: title, Color: -1, HasBox: true, CanAsk: !s.current().Closed}
}

// lost 是没有这一页。只给几个人看的也这么说，不然一试就知道有没有。
func (s *Server) lost(w http.ResponseWriter, r *http.Request) {
	it := s.view("没有这一页")
	it.Problem, it.IsPrivate = "没有这一页", true
	if len(s.stage.Load().few) > 0 {
		it.Door = "/in?to=" + url.QueryEscape(r.URL.Path)
	}
	s.show(w, http.StatusNotFound, "lost", it)
}

// refuse 是别的网站替人按的按钮，没有照做。
func (s *Server) refuse(w http.ResponseWriter, r *http.Request) {
	it := s.view("没有收下")
	it.Problem, it.Why, it.IsPrivate = "没有收下", "这次提交不像是从这个网站自己的页面上来的，什么都没有改。回到那一页再按一次。", true
	switch path := r.URL.Path; {
	case strings.HasPrefix(path, "/desk/"):
		it.Back = "/desk/"
	case path == "/ask" || strings.HasPrefix(path, "/q/"):
		it.Back = path
	}
	s.show(w, http.StatusForbidden, "lost", it)
}

func (s *Server) coverOf(id string, book *shelf.PublicBook) template.HTML {
	return template.HTML(s.look.Load().skin.Cover(id, book.Name, book.Color, len(book.Pages)))
}

func (s *Server) tint(color int) int { return color % len(s.look.Load().skin.Covers) }

func (s *Server) serveHome(w http.ResponseWriter, r *http.Request) {
	site := s.siteFor(r)
	// 全都只给几个人看的，没进来的人先填访问码。
	if len(site.Volumes) == 0 && len(s.stage.Load().few) > 0 {
		s.entrance(w, http.StatusOK, r, "")
		return
	}
	s.home(w, site, "")
}

func (s *Server) home(w http.ResponseWriter, site *shelf.Site, base string) {
	it := s.view("")
	it.Base = base
	switch len(site.Volumes) {
	case 0:
	// 只有一个文集时，首页就是它。
	case 1:
		book := site.Volumes[0]
		it.Book, it.Color, it.Cover = book, s.tint(book.Color), s.coverOf("c", book)
		it.introduce(book)
		it.IsPrivate = base == "" && s.isFew(w, book)
	default:
		for i, book := range site.Volumes {
			it.Books = append(it.Books, cover{book.Name, book.URL, len(book.Pages), s.coverOf("c"+string(rune('a'+i%26))+string(rune('a'+i/26)), book)})
		}
	}
	if len(site.Volumes) > 1 {
		it.Recent = recent(site, 8)
	}
	it.Draw = s.draws(it.Intro)
	allowDrawing(w, it.Draw)
	s.show(w, http.StatusOK, "home", it)
}

func (s *Server) serveBook(w http.ResponseWriter, r *http.Request) {
	s.book(w, r, s.siteFor(r).Book(r.PathValue("book")), "")
}

func (s *Server) book(w http.ResponseWriter, r *http.Request, book *shelf.PublicBook, base string) {
	if book == nil {
		s.lost(w, r)
		return
	}
	it := s.view(book.Name)
	it.Base, it.Book, it.Color, it.Cover = base, book, s.tint(book.Color), s.coverOf("c", book)
	it.introduce(book)
	it.IsPrivate, it.Draw = base == "" && s.isFew(w, book), s.draws(it.Intro)
	allowDrawing(w, it.Draw)
	s.show(w, http.StatusOK, "book", it)
}

func (s *Server) servePage(w http.ResponseWriter, r *http.Request) {
	s.page(w, r, s.siteFor(r).Book(r.PathValue("book")), "")
}

func (s *Server) page(w http.ResponseWriter, r *http.Request, book *shelf.PublicBook, base string) {
	if book == nil {
		s.lost(w, r)
		return
	}
	page, elsewhere := book.Page(r.PathValue("page"))
	if elsewhere != "" {
		http.Redirect(w, r, elsewhere, http.StatusMovedPermanently)
		return
	}
	if page == nil {
		s.lost(w, r)
		return
	}
	it := s.view(page.Title)
	it.Base, it.Book, it.Page, it.Color, it.Summary, it.Jump = base, book, page, s.tint(book.Color), page.Summary, true
	// 日期插在题目下面。
	if it.Before, it.After = titled(page); it.Before == "" {
		it.Before = template.HTML("<h1>" + template.HTMLEscapeString(page.Title) + "</h1>")
	}
	for _, group := range book.Groups {
		if slices.Contains(group.Pages, page) && len(group.Pages) > 1 {
			it.Near = group.Pages
		}
	}
	it.IsPrivate, it.Draw = base == "" && s.isFew(w, book), s.draws(it.Before, it.After)
	allowDrawing(w, it.Draw)
	s.show(w, http.StatusOK, "article", it)
}

// titled 把开头的大标题和后面的分开。
func titled(page *shelf.Page) (title, rest template.HTML) {
	body := string(page.HTML)
	if at := strings.Index(body, "</h1>"); page.HasTitle && at >= 0 {
		return template.HTML(body[:at+5]), template.HTML(body[at+5:])
	}
	return "", page.HTML
}

// introduce 放上文集的介绍，不带它自己的大标题：上面已经有文集的名字了。
func (it *view) introduce(book *shelf.PublicBook) {
	if book.Intro != nil {
		_, it.Intro = titled(book.Intro)
		it.Summary = book.Intro.Summary
	}
}

// recent 是最近更新的几篇，新的在前。
func recent(site *shelf.Site, most int) []*shelf.Page {
	var pages []*shelf.Page
	for _, book := range site.Volumes {
		pages = append(pages, book.Pages...)
	}
	slices.SortStableFunc(pages, func(a, b *shelf.Page) int { return b.Time.Compare(a.Time) })
	return pages[:min(len(pages), most)]
}

func (s *Server) serveFile(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	if id == "" {
		id, _, _ = strings.Cut(r.PathValue("name"), ".")
	}
	it := s.siteFor(r).Asset(id)
	// 只给几个人看的图，路上不能有人替他留着，收回以后也要马上看不到。
	if it != nil && s.stage.Load().open.Asset(id) == nil {
		w = &guarded{w}
	}
	s.file(w, r, it)
}

// guarded 不让谁都能留着一份：每次都来问，路上的缓存不能存。
type guarded struct{ http.ResponseWriter }

func (g *guarded) WriteHeader(status int) {
	g.Header().Set("Cache-Control", "private, no-cache")
	g.Header().Set("X-Robots-Tag", "noindex, nofollow")
	g.ResponseWriter.WriteHeader(status)
}

func (g *guarded) Unwrap() http.ResponseWriter { return g.ResponseWriter }

func (s *Server) file(w http.ResponseWriter, r *http.Request, it *shelf.Asset) {
	if it == nil {
		s.lost(w, r)
		return
	}
	file, err := s.shelf.Blob(it.Hash)
	if err != nil {
		s.lost(w, r)
		return
	}
	defer file.Close()
	fileHeaders(w, it.Path, it.Hash)
	http.ServeContent(w, r, "", time.Time{}, file)
}

func fileHeaders(w http.ResponseWriter, name, hash string) {
	extension := strings.ToLower(path.Ext(name))
	kind := mime.TypeByExtension(extension)
	if kind == "" {
		kind = "application/octet-stream"
	}
	h := w.Header()
	h.Set("Content-Type", kind)
	h.Set("Cache-Control", "public, max-age=31536000, immutable")
	h.Set("ETag", `"`+hash[:32]+`"`)
	// 矢量图里可能带着脚本，单独打开也不能跑。
	h.Set("Content-Security-Policy", "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:")
	isShown := strings.HasPrefix(kind, "image/") || strings.HasPrefix(kind, "audio/") || strings.HasPrefix(kind, "video/") || kind == "application/pdf"
	if !isShown {
		h.Set("Content-Disposition", "attachment; filename*=UTF-8''"+url.PathEscape(path.Base(name)))
	}
	// 浏览器自己的 PDF 页面在沙盒里打不开。
	if kind == "application/pdf" {
		h.Del("Content-Security-Policy")
	}
}

func (s *Server) serveAsk(w http.ResponseWriter, r *http.Request) { s.ask(w, r, s.siteFor(r), "") }

func (s *Server) ask(w http.ResponseWriter, r *http.Request, site *shelf.Site, base string) {
	if typed := r.URL.Query().Get("suggest"); typed != "" {
		type hit struct {
			Title string `json:"title"`
			URL   string `json:"url"`
		}
		hits := []hit{}
		for _, page := range site.Suggest(cut(typed, 80), 7) {
			hits = append(hits, hit{page.Title, page.URL})
		}
		w.Header().Set("Content-Type", "application/json; charset=utf-8")
		_ = json.NewEncoder(w).Encode(hits)
		return
	}
	question := cut(strings.TrimSpace(r.URL.Query().Get("q")), 200)
	it := s.askView(question, site, base)
	// 从自己的网页上问的才记，爬虫和外面的链接不算。
	if base == "" && question != "" && it.Answer.Match != find.Clear && isFromHere(r) && s.asks.Take("miss "+visitor(r)) {
		if err := s.talk.Miss(question); err != nil {
			s.note("问题", "没写到的问题没能记下来", err)
		}
	}
	if base == "" && it.Answer.Match != find.Nothing && s.canAnswer() {
		it.AnswerURL, it.IsAuto = "/ask/answer", isFromHere(r)
	}
	s.show(w, http.StatusOK, "ask", it)
}

// isFromHere 看是不是从自己的网页上来的。用 http 明文打开局域网地址时浏览器不说，那就看是从哪一页来的。
func isFromHere(r *http.Request) bool {
	if from := r.Header.Get("Sec-Fetch-Site"); from != "" {
		return from == "same-origin"
	}
	from, err := url.Parse(r.Referer())
	return err == nil && from.Host != "" && from.Host == r.Host
}

func (s *Server) askView(question string, site *shelf.Site, base string) view {
	it := s.view(question)
	if question == "" {
		it = s.view("提问")
		it.Focus = true
	}
	it.Question, it.HasBox, it.IsPrivate, it.Base = question, false, true, base
	it.CanAsk = it.CanAsk && base == ""
	if question != "" {
		it.Answer = site.Ask(question)
		it.IsUnsure = it.Answer.Match == find.Maybe
	}
	return it
}

func cut(s string, most int) string {
	letters := []rune(s)
	return string(letters[:min(len(letters), most)])
}

const tooMany = "问得太快了，过几分钟再来。"

func (s *Server) sayWhy(err error) string {
	switch {
	case errors.Is(err, talk.ErrEmpty):
		return "还没有写字。"
	case errors.Is(err, talk.ErrLong):
		return "太长了，最多 4000 字。"
	case errors.Is(err, talk.ErrFull):
		return "现在收不下新的了。"
	}
	s.note("问题", "没有存下来", err)
	return "没有存下来，过一会儿再试。"
}

func (s *Server) takeQuestion(w http.ResponseWriter, r *http.Request) {
	words := r.PostFormValue("text")
	fail := func(status int, why string) {
		it := s.askView("", s.siteFor(r), "")
		it.Question, it.Problem, it.Focus = words, why, false
		s.show(w, status, "ask", it)
	}
	switch {
	case s.current().Closed:
		s.lost(w, r)
		return
	// 人看不见的格子填了字，是机器。
	case r.PostFormValue("url") != "":
		http.Redirect(w, r, "/", http.StatusSeeOther)
		return
	case !s.asks.Take(visitor(r)):
		fail(http.StatusTooManyRequests, tooMany)
		return
	}
	thread, err := s.talk.Ask(words)
	if err != nil {
		fail(http.StatusBadRequest, s.sayWhy(err))
		return
	}
	http.Redirect(w, r, "/q/"+thread.ID, http.StatusSeeOther)
}

func (s *Server) serveThread(w http.ResponseWriter, r *http.Request) {
	s.thread(w, r, http.StatusOK, r.PathValue("id"), "", "")
}

func (s *Server) thread(w http.ResponseWriter, r *http.Request, status int, id, words, problem string) {
	thread, err := s.talk.Visit(id)
	if err != nil {
		s.lost(w, r)
		return
	}
	it := s.view(thread.Question)
	it.Thread, it.IsPrivate, it.Words, it.Problem = thread, true, words, problem
	it.Messages, it.Draw = s.messages(thread, s.siteFor(r))
	allowDrawing(w, it.Draw)
	// 第一句就是题目时不再重复一遍。
	if len(it.Messages) > 0 && it.Messages[0].Text == thread.Question {
		it.Asked, it.Messages = it.Messages[0].Time, it.Messages[1:]
	}
	s.show(w, status, "thread", it)
}

// messages 把站主的回复排好版，访客的话照原样。回复里指到这位看不到的文章的，只留文字。
func (s *Server) messages(thread *talk.Thread, site *shelf.Site) (out []message, draw string) {
	for _, it := range thread.Messages {
		one := message{Message: it}
		if it.Mine {
			doc := text.Parse(it.Text)
			one.HTML = template.HTML(render.Render(doc, doc.Analyze(), render.Options{Public: true, Scroll: true, Resolve: site.Named}).HTML)
			if draw == "" {
				draw = s.draws(one.HTML)
			}
		}
		out = append(out, one)
	}
	return out, draw
}

func (s *Server) takeReply(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	if r.PostFormValue("do") == "solved" {
		// 标成垃圾的，对方改不回来。
		if it := s.talk.Find(id); it != nil && it.State == talk.Spam {
			http.Redirect(w, r, "/q/"+id, http.StatusSeeOther)
			return
		}
		if _, err := s.talk.SetState(id, talk.Solved); err != nil {
			s.lost(w, r)
			return
		}
		http.Redirect(w, r, "/q/"+id, http.StatusSeeOther)
		return
	}
	words := r.PostFormValue("text")
	if !s.asks.Take(visitor(r)) {
		s.thread(w, r, http.StatusTooManyRequests, id, words, tooMany)
		return
	}
	if _, err := s.talk.Say(id, words, false); errors.Is(err, talk.ErrMissing) {
		s.lost(w, r)
		return
	} else if err != nil {
		s.thread(w, r, http.StatusBadRequest, id, words, s.sayWhy(err))
		return
	}
	http.Redirect(w, r, "/q/"+id, http.StatusSeeOther)
}

// serveNews 告诉打开着的页面有几句话了，还有没有没看过的。
func (s *Server) serveNews(w http.ResponseWriter, r *http.Request) {
	thread := s.talk.Find(r.PathValue("id"))
	if thread == nil {
		w.WriteHeader(http.StatusNotFound)
		return
	}
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	_ = json.NewEncoder(w).Encode(map[string]any{"count": len(thread.Messages), "news": thread.HasNews()})
}

func origin(r *http.Request) string {
	if isSecure(r) {
		return "https://" + r.Host
	}
	return "http://" + r.Host
}

func (s *Server) serveFeed(w http.ResponseWriter, r *http.Request) {
	type link struct {
		Href string `xml:"href,attr"`
	}
	type entry struct {
		Title   string `xml:"title"`
		Link    link   `xml:"link"`
		ID      string `xml:"id"`
		Updated string `xml:"updated"`
		Summary string `xml:"summary,omitempty"`
	}
	type feed struct {
		XMLName xml.Name `xml:"http://www.w3.org/2005/Atom feed"`
		Title   string   `xml:"title"`
		Link    link     `xml:"link"`
		ID      string   `xml:"id"`
		Updated string   `xml:"updated"`
		Author  string   `xml:"author>name"`
		Entries []entry  `xml:"entry"`
	}
	base, name := origin(r), s.current().Name
	out := feed{Title: name, Link: link{base + "/"}, ID: base + "/", Updated: time.Unix(0, 0).UTC().Format(time.RFC3339), Author: name}
	for i, page := range recent(s.siteFor(r), 30) {
		if i == 0 {
			out.Updated = page.Time.UTC().Format(time.RFC3339)
		}
		out.Entries = append(out.Entries, entry{page.Title, link{base + page.URL}, base + page.URL, page.Time.UTC().Format(time.RFC3339), page.Summary})
	}
	writeXML(w, "application/atom+xml; charset=utf-8", out)
}

func (s *Server) serveSitemap(w http.ResponseWriter, r *http.Request) {
	type place struct {
		Loc     string `xml:"loc"`
		Lastmod string `xml:"lastmod,omitempty"`
	}
	type all struct {
		XMLName xml.Name `xml:"http://www.sitemaps.org/schemas/sitemap/0.9 urlset"`
		URLs    []place  `xml:"url"`
	}
	base := origin(r)
	out := all{URLs: []place{{Loc: base + "/"}}}
	for _, book := range s.stage.Load().open.Volumes {
		out.URLs = append(out.URLs, place{Loc: base + book.URL})
		for _, page := range book.Pages {
			out.URLs = append(out.URLs, place{base + page.URL, page.Time.UTC().Format("2006-01-02")})
		}
	}
	writeXML(w, "application/xml; charset=utf-8", out)
}

func writeXML(w http.ResponseWriter, kind string, value any) {
	data, err := xml.Marshal(value)
	if err != nil {
		http.Error(w, "出错了", http.StatusInternalServerError)
		return
	}
	w.Header().Set("Content-Type", kind)
	_, _ = w.Write([]byte(xml.Header))
	_, _ = w.Write(data)
}
