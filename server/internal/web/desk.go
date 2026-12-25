package web

import (
	"errors"
	"fmt"
	"html/template"
	"net/http"
	"net/url"
	"path"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/chenqi92/Markio/server/internal/disk"
	"github.com/chenqi92/Markio/server/internal/keys"
	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/skin"
	"github.com/chenqi92/Markio/server/internal/talk"
	"github.com/chenqi92/Markio/server/internal/text"
)

const cookie = "markio"

// panel 是站主的一页要用的。
type panel struct {
	view
	// Tab 是正在哪一栏。
	Tab     string
	Waiting int
	Unread  int
	Threads []*talk.Thread
	Refs    []reference
	Gaps    []talk.Gap
	Volumes []volume
	Volume  volume
	Plan    *shelf.Plan
	Items   []itemGroup
	Skins   []tryOut
	Set     Settings
	Devices []keys.Device
	Address string
	// Fresh 是刚发的设备密码，只显示这一次。
	Fresh, FreshName string
	Folders          []string
	// IsList 是还没有点开哪一个问题。
	IsList   bool
	Done     string
	Troubles []trouble
	Zones    []choice
	// People 是请来的人，Rooms 是只给几个人看的几本。
	People []invited
	Rooms  []choice
	// 设置里那几页各自要用的。
	Model   modelPanel
	Ways    []wayPanel
	WeChat  wechatPanel
	Copies  []copied
	Kept    keepPanel
	State   []fact
	Report  string
	Noted   []noted
	Section string
}

// trouble 是站主该知道的一件坏事，URL 和 Link 是去哪里能修好，修不了的是空的。
type trouble struct{ Text, URL, Link string }

// reference 是找到的一段和指到它的写法。
type reference struct {
	shelf.Quote
	Link string
}

type volume struct {
	shelf.Volume
	Name, URL string
	Cover     template.HTML
}

type itemGroup struct {
	Name  string
	Items []shelf.Item
}

type tryOut struct {
	*skin.Skin
	Cover template.HTML
	IsOn  bool
}

func (s *Server) routeDesk(mux *http.ServeMux) {
	owner := func(pattern string, how http.HandlerFunc) {
		mux.HandleFunc(pattern, func(w http.ResponseWriter, r *http.Request) {
			w.Header().Set("Cache-Control", "no-store")
			w.Header().Set("Referrer-Policy", "same-origin")
			if it, err := r.Cookie(cookie); err != nil || !s.keys.IsSignedIn(it.Value) {
				if r.Method == http.MethodGet && !strings.Contains(r.URL.Path, "/news") {
					http.Redirect(w, r, "/desk/in?to="+url.QueryEscape(r.URL.RequestURI()), http.StatusSeeOther)
					return
				}
				s.door(w, http.StatusUnauthorized, r, "登录过期了，要重新登录。")
				return
			}
			how(w, r)
		})
	}
	mux.HandleFunc("GET /desk/in", s.serveIn)
	mux.HandleFunc("POST /desk/in", s.takeIn)
	owner("POST /desk/out", s.takeOut)
	owner("GET /desk", func(w http.ResponseWriter, r *http.Request) { http.Redirect(w, r, "/desk/", http.StatusSeeOther) })
	owner("GET /desk/{$}", func(w http.ResponseWriter, r *http.Request) {
		to := "/desk/questions"
		if len(s.talk.Threads()) == 0 {
			to = "/desk/books"
		}
		http.Redirect(w, r, to, http.StatusSeeOther)
	})
	owner("GET /desk/news", s.serveDeskNews)
	owner("GET /desk/questions", s.serveQuestions)
	owner("GET /desk/questions/{id}", s.serveQuestion)
	owner("POST /desk/questions/{id}", s.takeAnswer)
	owner("GET /desk/gaps", s.serveGaps)
	owner("POST /desk/gaps", s.takeGap)
	owner("GET /desk/books", s.serveBooks)
	owner("GET /desk/book", s.serveVolume)
	owner("POST /desk/book", s.takeVolume)
	owner("GET /desk/look", s.serveSkins)
	owner("POST /desk/look", s.takeSkin)
	owner("GET /desk/devices", s.serveDevices)
	owner("POST /desk/devices", s.takeDevice)
	owner("POST /desk/password", s.takePassword)
	s.routeSettings(owner)
	owner("GET /desk/try/{$}", s.previewed(func(w http.ResponseWriter, r *http.Request, site *shelf.Site) { s.home(w, site, tryBase) }))
	owner("GET /desk/try/ask", s.previewed(func(w http.ResponseWriter, r *http.Request, site *shelf.Site) { s.ask(w, r, site, tryBase) }))
	owner("GET /desk/try/{book}/{$}", s.previewed(func(w http.ResponseWriter, r *http.Request, site *shelf.Site) {
		s.book(w, r, site.Book(r.PathValue("book")), tryBase)
	}))
	owner("GET /desk/try/{book}/{page}", s.previewed(func(w http.ResponseWriter, r *http.Request, site *shelf.Site) {
		s.page(w, r, site.Book(r.PathValue("book")), tryBase)
	}))
	owner("GET /desk/try/files/{name}", s.previewed(s.previewFile))
	owner("GET /desk/try/files/{id}/{name}", s.previewed(s.previewFile))
}

func (s *Server) panel(tab, title string) panel {
	it := panel{view: s.view(title), Tab: tab, Waiting: s.talk.Waiting(), Set: s.current()}
	it.Style, it.IsPrivate = s.look.Load().desk, true
	if it.Waiting > 0 {
		it.Title = "(" + itoa(it.Waiting) + ") " + it.Title
	}
	return it
}

func itoa(n int) string {
	if n > 99 {
		return "99+"
	}
	return strconv.Itoa(n)
}

func (s *Server) broken(w http.ResponseWriter, err error) {
	s.note("管理页", "有一件事没做成", err)
	http.Error(w, "出错了："+err.Error(), http.StatusInternalServerError)
}

// back 做完以后回到原来那一页，刷新也不会再做一遍。
func back(w http.ResponseWriter, r *http.Request, to string) {
	http.Redirect(w, r, to, http.StatusSeeOther)
}

// ---------- 进门 ----------

func (s *Server) serveIn(w http.ResponseWriter, r *http.Request) { s.door(w, http.StatusOK, r, "") }

func (s *Server) door(w http.ResponseWriter, status int, r *http.Request, problem string) {
	title := "登录"
	isFirst := s.keys.SetupCode() != ""
	if isFirst {
		title = "设密码"
	}
	it := s.panel("", title)
	it.Title = strings.TrimPrefix(it.Title, "("+itoa(it.Waiting)+") ")
	it.Problem, it.Focus, it.Question = problem, isFirst, r.FormValue("to")
	w.Header().Set("Cache-Control", "no-store")
	s.show(w, status, "door", it)
}

func (s *Server) takeIn(w http.ResponseWriter, r *http.Request) {
	who := visitor(r)
	if !s.logins.Take(who) {
		s.door(w, http.StatusTooManyRequests, r, "试得太多了，过几分钟再来。")
		return
	}
	password := r.PostFormValue("password")
	if s.keys.SetupCode() != "" {
		switch err := s.keys.Setup(r.PostFormValue("code"), password); {
		case errors.Is(err, keys.ErrWrong):
			s.door(w, http.StatusForbidden, r, "设置码不对，终端里有。")
			return
		case errors.Is(err, keys.ErrShort):
			s.door(w, http.StatusBadRequest, r, "密码至少要 8 个字。")
			return
		case err != nil:
			s.broken(w, err)
			return
		}
	} else if !s.keys.IsPassword(password) {
		s.door(w, http.StatusForbidden, r, "密码不对。")
		return
	}
	s.signIn(w, r)
	to := r.PostFormValue("to")
	if !strings.HasPrefix(to, "/desk/") || strings.HasPrefix(to, "/desk/in") || strings.ContainsAny(to, "\\\r\n") {
		to = "/desk/"
	}
	back(w, r, to)
}

func (s *Server) signIn(w http.ResponseWriter, r *http.Request) {
	token, err := s.keys.SignIn()
	if err != nil {
		s.note("登录", "登录的记录没存下来", err)
	}
	s.learnAddress(origin(r))
	http.SetCookie(w, &http.Cookie{Name: cookie, Value: token, Path: "/desk", HttpOnly: true, Secure: isSecure(r), SameSite: http.SameSiteLaxMode, MaxAge: 400 * 24 * 3600})
}

func (s *Server) takeOut(w http.ResponseWriter, r *http.Request) {
	if it, err := r.Cookie(cookie); err == nil {
		if err := s.keys.SignOut(it.Value); err != nil {
			s.broken(w, err)
			return
		}
	}
	http.SetCookie(w, &http.Cookie{Name: cookie, Path: "/desk", MaxAge: -1})
	// 自己打开过只给几个人看的，也一起收掉。
	if _, isHost, _ := s.guest(r); isHost {
		s.leave(w, r)
	}
	back(w, r, "/")
}

func (s *Server) takePassword(w http.ResponseWriter, r *http.Request) {
	if !s.logins.Take(visitor(r)) {
		s.devicePage(w, http.StatusTooManyRequests, r, func(it *panel) { it.Problem = "试得太多了，过几分钟再来。" })
		return
	}
	switch err := s.keys.Change(r.PostFormValue("old"), r.PostFormValue("password")); {
	case errors.Is(err, keys.ErrWrong):
		s.devicePage(w, http.StatusForbidden, r, func(it *panel) { it.Problem = "现在的密码不对。" })
	case errors.Is(err, keys.ErrShort):
		s.devicePage(w, http.StatusBadRequest, r, func(it *panel) { it.Problem = "新密码至少要 8 个字。" })
	case err != nil:
		s.broken(w, err)
	default:
		s.signIn(w, r)
		s.devicePage(w, http.StatusOK, r, func(it *panel) { it.Done = "密码换好了，别处要重新登录。" })
	}
}

// ---------- 问题 ----------

func (s *Server) serveDeskNews(w http.ResponseWriter, _ *http.Request) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	_, _ = w.Write([]byte(`{"waiting":` + strconv.Itoa(s.talk.Waiting()) + `}`))
}

func (s *Server) serveQuestions(w http.ResponseWriter, r *http.Request) {
	threads := s.talk.Threads()
	if len(threads) == 0 {
		it := s.panel("questions", "问题")
		it.Troubles = s.troubles()
		s.show(w, http.StatusOK, "questions", it)
		return
	}
	// 宽的屏幕上直接打开第一个，窄的只给名单。
	it := s.opened(threads[0], threads)
	it.IsList = true
	allowDrawing(w, it.Draw)
	s.show(w, http.StatusOK, "questions", it)
}

func (s *Server) serveQuestion(w http.ResponseWriter, r *http.Request) {
	s.question(w, http.StatusOK, r.PathValue("id"), "", "")
}

func (s *Server) question(w http.ResponseWriter, status int, id, draft, problem string) {
	thread := s.talk.Find(id)
	if thread == nil {
		w.Header().Set("Location", "/desk/questions")
		w.WriteHeader(http.StatusSeeOther)
		return
	}
	it := s.opened(thread, s.talk.Threads())
	it.Problem, it.Question = problem, draft
	allowDrawing(w, it.Draw)
	s.show(w, status, "questions", it)
}

func (s *Server) opened(thread *talk.Thread, all []*talk.Thread) panel {
	it := s.panel("questions", thread.Question)
	it.Threads, it.Thread = all, thread
	it.Messages, it.Draw = s.messages(thread, s.all())
	site := s.all()
	for _, quote := range s.refs(thread).Quotes {
		it.Refs = append(it.Refs, reference{quote, site.Link(quote.Page)})
	}
	it.Folders, it.Troubles = s.folders(), s.troubles()
	return it
}

// refs 拿对方说的话去文章里找，现成的能直接贴进回复。
func (s *Server) refs(thread *talk.Thread) shelf.Answer {
	asked := ""
	for _, one := range thread.Messages {
		if !one.Mine {
			asked = one.Text
		}
	}
	return s.all().Ask(cut(thread.Question+" "+asked, 400))
}

func (s *Server) folders() []string {
	folders, err := s.shelf.Folders()
	if err != nil {
		s.note("文集", "文档库列不出来", err)
	}
	return folders
}

func (s *Server) takeAnswer(w http.ResponseWriter, r *http.Request) {
	id, words := r.PathValue("id"), r.PostFormValue("text")
	here := "/desk/questions/" + id
	var err error
	switch r.PostFormValue("do") {
	case "solved":
		_, err = s.talk.SetState(id, talk.Solved)
	case "open":
		_, err = s.talk.SetState(id, talk.Waiting)
	case "spam":
		_, err = s.talk.SetState(id, talk.Spam)
		here = "/desk/questions"
	case "remove":
		err, here = s.talk.Remove(id), "/desk/questions"
	case "write":
		thread := s.talk.Find(id)
		if thread == nil {
			err = talk.ErrMissing
			break
		}
		var file string
		if file, err = s.writeDraft(r.PostFormValue("folder"), thread.Question, answers(thread)); err == nil {
			err = s.talk.SetDoc(id, file)
		}
	default:
		if _, err = s.talk.Say(id, words, true); err != nil && !errors.Is(err, talk.ErrMissing) {
			s.question(w, http.StatusBadRequest, id, words, s.sayWhy(err))
			return
		}
	}
	if err != nil && !errors.Is(err, talk.ErrMissing) {
		s.broken(w, err)
		return
	}
	back(w, r, here)
}

func answers(thread *talk.Thread) string {
	var out []string
	for _, it := range thread.Messages {
		if it.Mine {
			out = append(out, it.Text)
		}
	}
	return strings.Join(out, "\n\n")
}

// writeDraft 在库里起一篇草稿，写好以前不会公开。
func (s *Server) writeDraft(folder, title, body string) (string, error) {
	if folder != "" && !slices.Contains(s.folders(), folder) {
		folder = ""
	}
	title = strings.TrimRight(strings.TrimSpace(title), "？?")
	content := "---\ndraft: true\n---\n# " + strings.ReplaceAll(title, "\n", " ") + "\n"
	if body != "" {
		content += "\n" + body + "\n"
	}
	name, err := s.shelf.Library().Write(folder, title, content)
	if err == nil {
		s.news.add("", name)
	}
	return name, err
}

// ---------- 没写到的 ----------

func (s *Server) serveGaps(w http.ResponseWriter, _ *http.Request) {
	it := s.panel("gaps", "没写到的")
	it.Gaps = s.openGaps()
	it.Folders = s.folders()
	s.show(w, http.StatusOK, "gaps", it)
}

func (s *Server) takeGap(w http.ResponseWriter, r *http.Request) {
	question := r.PostFormValue("question")
	var file string
	var err error
	if r.PostFormValue("do") == "write" {
		if file, err = s.writeDraft(r.PostFormValue("folder"), question, ""); err != nil {
			s.broken(w, err)
			return
		}
	}
	err = s.talk.ChangeGap(question, func(it *talk.Gap) bool {
		it.Doc = file
		return file != ""
	})
	if err != nil && !errors.Is(err, talk.ErrMissing) {
		s.broken(w, err)
		return
	}
	back(w, r, "/desk/gaps")
}

// ---------- 文集 ----------

func (s *Server) volume(id string, it shelf.Volume) volume {
	name := s.nameOf(it.Folder)
	out := volume{Volume: it, Name: name, Cover: template.HTML(s.look.Load().skin.Cover(id, name, it.Color, it.Docs))}
	if it.Book != nil {
		out.URL = "/" + url.PathEscape(it.Book.Slug) + "/"
	}
	return out
}

// troubles 是存着的东西里坏了、跳过去了的。
func (s *Server) troubles() []trouble {
	var out []trouble
	// few 只写前几个名字，多的说有几份。
	few := func(names []string, unit string) string {
		if len(names) > 3 {
			return fmt.Sprintf("%s等 %d %s", strings.Join(names[:3], "、"), len(names), unit)
		}
		return strings.Join(names, "、")
	}
	torn, folders := map[string][]string{}, []string{}
	for _, it := range s.all().Torn {
		if torn[it.Folder] == nil {
			folders = append(folders, it.Folder)
		}
		file := path.Base(it.Path)
		if text.IsDoc(file) {
			file = titleOf(file)
		}
		torn[it.Folder] = append(torn[it.Folder], "“"+file+"”")
	}
	for _, folder := range folders {
		out = append(out, trouble{few(torn[folder], "份") + "存着的那一份坏了，网页上先不放。", "/desk/book?folder=" + url.QueryEscape(folder), "更新“" + s.nameOf(folder) + "”"})
	}
	if lost := s.talk.Unreadable(); len(lost) > 0 {
		for i := range lost {
			lost[i] = "talk/" + lost[i]
		}
		out = append(out, trouble{Text: "有的问题读不出来，先跳过了：" + few(lost, "个") + "。"})
	}
	for _, it := range disk.Spoiled(s.folder) {
		what := map[string]string{
			"secrets.json": "模型和提醒的密钥读不出来，要重新填", "usage.json": "用了多少读不出来，从头算", "shelf.json": "公开的名单读不出来，文集要重新公开", "settings.json": "网站的设置读不出来，先用默认的", "gaps.json": "没写到的问题读不出来，先当成没有",
		}[it.Was]
		if what != "" {
			out = append(out, trouble{Text: what + "。原来的留在 " + it.Name + "。"})
		}
	}
	return append(out, s.keepTroubles()...)
}

func (s *Server) serveBooks(w http.ResponseWriter, _ *http.Request) {
	it := s.panel("books", "文集")
	it.Troubles = s.troubles()
	volumes, err := s.shelf.Volumes()
	if err != nil {
		s.broken(w, err)
		return
	}
	// 公开了的排在前面。
	slices.SortStableFunc(volumes, func(a, b shelf.Volume) int {
		switch {
		case (a.Book != nil) == (b.Book != nil):
			return 0
		case a.Book != nil:
			return -1
		}
		return 1
	})
	for i, one := range volumes {
		it.Volumes = append(it.Volumes, s.volume("b"+strconv.Itoa(i), one))
	}
	s.show(w, http.StatusOK, "books", it)
}

func (s *Server) serveVolume(w http.ResponseWriter, r *http.Request) {
	folder := r.URL.Query().Get("folder")
	plan, err := s.shelf.Plan(folder)
	if err != nil {
		s.broken(w, err)
		return
	}
	book := s.shelf.Book(folder)
	if len(plan.Items) == 0 && book == nil {
		back(w, r, "/desk/books")
		return
	}
	one := s.volume("b", shelf.Volume{Folder: folder, Color: s.shelf.Color(folder), Docs: len(plan.Items), Book: book, Changes: plan.Changes()})
	it := s.panel("books", one.Name)
	it.Volume, it.Plan, it.Address = one, plan, origin(r)
	for _, item := range plan.Items {
		if last := len(it.Items) - 1; last < 0 || it.Items[last].Name != item.Group {
			it.Items = append(it.Items, itemGroup{Name: item.Group})
		}
		group := &it.Items[len(it.Items)-1]
		group.Items = append(group.Items, item)
	}
	s.show(w, http.StatusOK, "book-plan", it)
}

// choose 是照选好的公开会是什么样：勾着的公开，没勾的留着。listed 是选的时候表上有的，后来才写的、表上没有的，这次不公开。
func (s *Server) choose(folder string, listed, chosen []string) (*shelf.Plan, error) {
	plan, err := s.shelf.Plan(folder)
	if err != nil {
		return nil, err
	}
	// 眼下不在库里、列不出来的，原来留着的还留着。
	held := slices.DeleteFunc(slices.Clone(plan.Next.Held), func(path string) bool {
		return slices.ContainsFunc(plan.Items, func(it shelf.Item) bool { return it.Path == path })
	})
	for _, it := range plan.Items {
		if !slices.Contains(chosen, it.Path) && (slices.Contains(listed, it.Path) || it.State == shelf.Fresh || it.State == shelf.Held) {
			held = append(held, it.Path)
		}
	}
	return s.shelf.PlanWith(folder, held)
}

func (s *Server) takeVolume(w http.ResponseWriter, r *http.Request) {
	if err := r.ParseForm(); err != nil {
		http.Error(w, "看不懂", http.StatusBadRequest)
		return
	}
	folder := r.PostForm.Get("folder")
	here := "/desk/book?folder=" + url.QueryEscape(folder)
	switch r.PostForm.Get("do") {
	case "publish", "try":
		plan, err := s.choose(folder, r.PostForm["listed"], r.PostForm["doc"])
		if err != nil {
			s.broken(w, err)
			return
		}
		if r.PostForm.Get("do") == "try" {
			s.openPreview(plan)
			back(w, r, tryBase+"/"+url.PathEscape(plan.Next.Slug)+"/")
			return
		}
		plan.Next.Auto, plan.Next.Few = r.PostForm.Get("auto") == "on", r.PostForm.Get("few") == "on"
		if err := s.shelf.Publish(plan); err != nil {
			s.broken(w, err)
			return
		}
	case "withdraw":
		if err := s.shelf.Withdraw(folder); err != nil {
			s.broken(w, err)
			return
		}
	}
	back(w, r, here)
}

// ---------- 公开之前先看看 ----------

const tryBase = "/desk/try"

type preview struct {
	site *shelf.Site
	plan *shelf.Plan
	made time.Time
}

func (s *Server) openPreview(plan *shelf.Plan) {
	var books []*shelf.Book
	for _, it := range s.shelf.Public() {
		if it.Folder != plan.Folder {
			books = append(books, it)
		}
	}
	site := s.shelf.Build(append(books, plan.Next), plan, s.options(tryBase))
	s.mu.Lock()
	s.preview = &preview{site, plan, time.Now()}
	s.mu.Unlock()
}

func (s *Server) previewed(how func(http.ResponseWriter, *http.Request, *shelf.Site)) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		s.mu.RLock()
		it := s.preview
		s.mu.RUnlock()
		if it == nil {
			back(w, r, "/desk/books")
			return
		}
		how(w, r, it.site)
	}
}

func (s *Server) previewFile(w http.ResponseWriter, r *http.Request, site *shelf.Site) {
	id := r.PathValue("id")
	if id == "" {
		id, _, _ = strings.Cut(r.PathValue("name"), ".")
	}
	it := site.Asset(id)
	if it == nil {
		s.lost(w, r)
		return
	}
	s.mu.RLock()
	data := s.preview.plan.Data(it.Hash)
	s.mu.RUnlock()
	if data == nil {
		s.file(w, r, it)
		return
	}
	fileHeaders(w, it.Path, it.Hash)
	w.Header().Set("Cache-Control", "no-store")
	_, _ = w.Write(data)
}

// ---------- 样子 ----------

func (s *Server) serveSkins(w http.ResponseWriter, _ *http.Request) {
	it := s.panel("look", "外观")
	it.Zones = zoneChoices(s.current().Zone)
	name, color := "技术笔记", 0
	if site := s.all(); len(site.Volumes) > 0 {
		name, color = site.Volumes[0].Name, site.Volumes[0].Color
	}
	for _, one := range skin.All() {
		it.Skins = append(it.Skins, tryOut{one, template.HTML(one.Cover("s"+one.ID, name, color, 12)), one.ID == s.look.Load().skin.ID})
	}
	s.show(w, http.StatusOK, "skins", it)
}

func (s *Server) takeSkin(w http.ResponseWriter, r *http.Request) {
	short := func(field, otherwise string) string {
		if words := cut(strings.Join(strings.Fields(r.PostFormValue(field)), " "), 40); words != "" {
			return words
		}
		return otherwise
	}
	err := s.change(func(it *Settings) {
		it.Name, it.Loose = short("name", it.Name), short("loose", it.Loose)
		it.Skin = skin.Find(r.PostFormValue("skin")).ID
		it.Closed = r.PostFormValue("open") != "on"
		if zone := r.PostFormValue("zone"); r.PostForm.Has("zone") && (zone == "" || zoneOf(zone) != time.Local) {
			it.Zone = zone
		}
	})
	if err != nil {
		s.broken(w, err)
		return
	}
	back(w, r, "/desk/look")
}

// ---------- 设备 ----------

func (s *Server) serveDevices(w http.ResponseWriter, r *http.Request) {
	s.devicePage(w, http.StatusOK, r, func(*panel) {})
}

func (s *Server) devicePage(w http.ResponseWriter, status int, r *http.Request, how func(*panel)) {
	it := s.panel("devices", "设备")
	it.Devices, it.Address = s.keys.Devices(), origin(r)+"/dav/"
	how(&it)
	s.show(w, status, "devices", it)
}

func (s *Server) takeDevice(w http.ResponseWriter, r *http.Request) {
	if id := r.PostFormValue("remove"); id != "" {
		if err := s.keys.RemoveDevice(id); err != nil {
			s.broken(w, err)
			return
		}
		back(w, r, "/desk/devices")
		return
	}
	device, password, err := s.keys.AddDevice(r.PostFormValue("name"))
	if err != nil {
		s.broken(w, err)
		return
	}
	// 密码只存了算出来的那一份，这一页关掉就再也看不到了。
	s.devicePage(w, http.StatusOK, r, func(it *panel) { it.Fresh, it.FreshName = password, device.Name })
}

// titleOf 是库里一篇的名字，给“写成了哪一篇”用。
func titleOf(file string) string { return text.Stem(path.Base(file)) }
