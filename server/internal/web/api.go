package web

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"mime"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/find"
	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/talk"
	"github.com/chenqi92/Markio/server/internal/text"
)

// 给客户端用的接口，`/api/v1/…`，用同步的那个设备密码。要的和给的都是 JSON，每次给的都带编号：
// 拿着编号再来，没变就回 304；改的时候带上，别处刚改过就回 412，不会互相盖掉。

const apiBase = "/api/v1"

// maxListed 是一次最多给几个问题。
const maxListed = 200

// apiError 是没办成。code 给程序认，message 给人看。
type apiError struct {
	status        int
	Code, Message string
}

func (e *apiError) Error() string { return e.Message }

var (
	errAPIMissing  = &apiError{http.StatusNotFound, "not_found", "没有这一样"}
	errAPIBody     = &apiError{http.StatusBadRequest, "bad_request", "看不懂送来的 JSON"}
	errAPIChanged  = &apiError{http.StatusPreconditionFailed, "changed", "别处刚改过，先拿新的再改"}
	errAPIKind     = &apiError{http.StatusUnsupportedMediaType, "not_json", "要用 application/json 送"}
	errAPINoNote   = &apiError{http.StatusNotFound, "no_note", "库里没有这一篇，或者它自己写着不公开"}
	errAPIFew      = &apiError{http.StatusConflict, "few_differs", "这一本已经公开了，给谁看要在整本上改"}
	errAPINoDocs   = &apiError{http.StatusBadRequest, "no_docs", "还没公开的，要说公开哪几篇"}
	errAPIState    = &apiError{http.StatusBadRequest, "bad_state", "只能改成 waiting、solved 或 spam"}
	errAPIKeyGone  = &apiError{http.StatusUnauthorized, "unauthorized", "设备密码不对，或者已经收回了"}
	errAPIWait     = &apiError{http.StatusBadRequest, "bad_wait", "wait 是等几秒，写一个数"}
	errAPICrowd    = &apiError{http.StatusServiceUnavailable, "crowded", "挂着等的太多了，过一会儿再来"}
	errAPINoFolder = &apiError{http.StatusNotFound, "no_book", "库里没有这一本"}
)

func (s *Server) routeAPI(mux *http.ServeMux) {
	// 看编号和动手之间不让别的写插进来。
	var writing sync.Mutex
	read := func(pattern string, how func(*http.Request) (any, error)) {
		mux.HandleFunc("GET "+apiBase+pattern, s.apiOnly(func(w http.ResponseWriter, r *http.Request) { s.reply(w, r, how) }))
	}
	// write 先对编号再动手，做完了给出新的样子。now 是空的就不对编号，next 是空的就没有要给的。
	write := func(pattern string, now func(*http.Request) (any, error), how func(*http.Request) error, next func(*http.Request) (any, error)) {
		method, path, _ := strings.Cut(pattern, " ")
		mux.HandleFunc(method+" "+apiBase+path, s.apiOnly(func(w http.ResponseWriter, r *http.Request) {
			writing.Lock()
			defer writing.Unlock()
			if want := r.Header.Get("If-Match"); want != "" && now != nil {
				so, err := now(r)
				if err != nil {
					s.apiFail(w, err)
					return
				}
				if !hasTag(want, tagOf(encode(so))) {
					s.apiFail(w, errAPIChanged)
					return
				}
			}
			if err := how(r); err != nil {
				s.apiFail(w, err)
				return
			}
			if next == nil {
				w.WriteHeader(http.StatusNoContent)
				return
			}
			s.reply(w, r, next)
		}))
	}
	read("/site", s.apiSite)
	read("/changes", s.apiNews)
	read("/books", s.apiBooks)
	read("/book", s.apiBook)
	write("PUT /book", s.apiBook, s.apiPutBook, s.apiBook)
	write("DELETE /book", s.apiBook, func(r *http.Request) error {
		if s.shelf.Book(folderOf(r)) == nil {
			return errAPINoFolder
		}
		return s.shelf.Withdraw(folderOf(r))
	}, nil)
	read("/note", s.apiNote)
	write("PUT /note", s.apiNote, s.apiPutNote, s.apiNote)
	write("DELETE /note", s.apiNote, func(r *http.Request) error { return s.publishNote(r.URL.Query().Get("path"), false, nil) }, s.apiNote)
	read("/questions", s.apiQuestions)
	read("/questions/{id}", s.apiQuestion)
	read("/questions/{id}/refs", s.apiRefs)
	write("PUT /questions/{id}", s.apiQuestion, s.apiPutQuestion, s.apiQuestion)
	write("POST /questions/{id}/messages", s.apiQuestion, s.apiSay, s.apiQuestion)
	read("/gaps", s.apiGaps)
	write("DELETE /gaps", nil, func(r *http.Request) error {
		err := s.talk.ChangeGap(r.URL.Query().Get("question"), func(*talk.Gap) bool { return false })
		if errors.Is(err, talk.ErrMissing) {
			return errAPIMissing
		}
		return err
	}, nil)
	read("/wechat", s.apiWeChat)
	mux.HandleFunc("POST "+apiBase+"/wechat/draft", s.apiOnly(func(w http.ResponseWriter, r *http.Request) {
		s.reply(w, r, s.apiWeChatDraft)
	}))
	mux.HandleFunc("/", s.apiOnly(func(w http.ResponseWriter, r *http.Request) { s.apiFail(w, errAPIMissing) }))
}

// apiOnly 只让设备进来。
func (s *Server) apiOnly(how http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Cache-Control", "private, no-cache")
		w.Header().Set("X-Robots-Tag", "noindex, nofollow")
		switch _, status := s.device(r); status {
		case http.StatusOK:
			how(w, r)
		case http.StatusTooManyRequests:
			w.Header().Set("Retry-After", "60")
			s.apiFail(w, &apiError{status, "slow_down", "密码猜错太多次，过几分钟再来"})
		default:
			w.Header().Set("WWW-Authenticate", `Basic realm="Markio", charset="UTF-8"`)
			s.apiFail(w, errAPIKeyGone)
		}
	}
}

func (s *Server) apiFail(w http.ResponseWriter, err error) {
	var it *apiError
	if !errors.As(err, &it) {
		s.note("接口", "有一件事没做成", err)
		it = &apiError{http.StatusInternalServerError, "failed", "没做成，" + plain(err)}
	}
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(it.status)
	_, _ = w.Write(encode(map[string]any{"error": map[string]string{"code": it.Code, "message": it.Message}}))
}

func encode(value any) []byte {
	var out strings.Builder
	writer := json.NewEncoder(&out)
	writer.SetEscapeHTML(false)
	if err := writer.Encode(value); err != nil {
		panic(err)
	}
	return []byte(out.String())
}

func tagOf(data []byte) string {
	sum := sha256.Sum256(data)
	return `"` + hex.EncodeToString(sum[:10]) + `"`
}

// hasTag 看条件里有没有这个编号。压缩过的会带上 W/，内容是一样的。
func hasTag(header, tag string) bool {
	return slices.ContainsFunc(strings.Split(header, ","), func(one string) bool {
		one = strings.TrimPrefix(strings.TrimSpace(one), "W/")
		return one == "*" || one == tag
	})
}

func (s *Server) reply(w http.ResponseWriter, r *http.Request, how func(*http.Request) (any, error)) {
	value, err := how(r)
	if err != nil {
		s.apiFail(w, err)
		return
	}
	data := encode(value)
	tag := tagOf(data)
	w.Header().Set("ETag", tag)
	if r.Method == http.MethodGet && r.Header.Get("If-None-Match") != "" && hasTag(r.Header.Get("If-None-Match"), tag) {
		w.WriteHeader(http.StatusNotModified)
		return
	}
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	_, _ = w.Write(data)
}

// take 读送来的 JSON，不认识的字段也算错：写错了名字要让人知道。空的正文当什么都没说。
func take(r *http.Request, value any) error {
	reader := json.NewDecoder(r.Body)
	reader.DisallowUnknownFields()
	err := reader.Decode(value)
	if errors.Is(err, io.EOF) {
		return nil
	}
	if kind, _, bad := mime.ParseMediaType(r.Header.Get("Content-Type")); bad != nil || kind != "application/json" {
		return errAPIKind
	}
	if err != nil || reader.Decode(&struct{}{}) != io.EOF {
		return errAPIBody
	}
	return nil
}

func folderOf(r *http.Request) string { return r.URL.Query().Get("folder") }

// ---------- 网站和文集 ----------

type apiBook struct {
	Folder string `json:"folder"`
	Name   string `json:"name"`
	Color  int    `json:"color"`
	// Docs 是库里有几篇，Articles 是公开着几篇，Changes 是公开以后又有几处不一样。
	Docs     int    `json:"docs"`
	IsPublic bool   `json:"public"`
	URL      string `json:"url,omitempty"`
	Auto     bool   `json:"auto"`
	Few      bool   `json:"few"`
	Articles int    `json:"articles"`
	Changes  int    `json:"changes"`
}

func (s *Server) apiSite(r *http.Request) (any, error) {
	set := s.current()
	return struct {
		API       int    `json:"api"`
		Version   string `json:"version"`
		Name      string `json:"name"`
		Address   string `json:"address"`
		TakesAsks bool   `json:"takesQuestions"`
		Answers   bool   `json:"answers"`
		Waiting   int    `json:"waiting"`
		WeChat    bool   `json:"wechat,omitempty"`
	}{1, Version, set.Name, s.address(r), !set.Closed, set.Answers.On, s.talk.Waiting(), s.hasWeChat()}, nil
}

func (s *Server) apiVolume(r *http.Request, it shelf.Volume) apiBook {
	out := apiBook{Folder: it.Folder, Name: s.nameOf(it.Folder), Color: it.Color, Docs: it.Docs, Changes: it.Changes}
	if it.Book != nil {
		out.IsPublic, out.Auto, out.Few, out.Articles = true, it.Book.Auto, it.Book.Few, len(it.Book.Articles)
		out.URL = s.address(r) + "/" + url.PathEscape(it.Book.Slug) + "/"
	}
	return out
}

func (s *Server) apiBooks(r *http.Request) (any, error) {
	volumes, err := s.shelf.Volumes()
	if err != nil {
		return nil, err
	}
	out := make([]apiBook, 0, len(volumes))
	for _, it := range volumes {
		out = append(out, s.apiVolume(r, it))
	}
	return map[string]any{"books": out}, nil
}

type apiItem struct {
	Path  string      `json:"path"`
	Title string      `json:"title"`
	Group string      `json:"group,omitempty"`
	State shelf.State `json:"state"`
	// IsPublic 是现在公开着，URL 是在哪里。
	IsPublic bool   `json:"public"`
	URL      string `json:"url,omitempty"`
}

func (s *Server) apiItemOf(r *http.Request, it shelf.Item) apiItem {
	out := apiItem{Path: it.Path, Title: it.Title, Group: it.Group, State: it.State}
	if page := s.all().At(it.Path); page != nil {
		out.IsPublic, out.URL = true, s.address(r)+page.URL
	}
	return out
}

func (s *Server) apiBook(r *http.Request) (any, error) {
	folder := folderOf(r)
	plan, err := s.shelf.Plan(folder)
	if err != nil {
		return nil, err
	}
	book := s.shelf.Book(folder)
	if len(plan.Items) == 0 && book == nil || !r.URL.Query().Has("folder") {
		return nil, errAPINoFolder
	}
	type lost struct {
		Title string `json:"title"`
		Count int    `json:"count"`
	}
	type file struct {
		Path string `json:"path"`
		Size int64  `json:"size"`
	}
	out := struct {
		apiBook
		Notes []apiItem `json:"notes"`
		// Lost 是哪几篇里有链接指到没公开的，Pictures 和 Files 是跟着公开的。
		Lost     []lost `json:"lost"`
		Pictures int    `json:"pictures"`
		Files    []file `json:"files"`
	}{apiBook: s.apiVolume(r, shelf.Volume{Folder: folder, Color: s.shelf.Color(folder), Docs: len(plan.Items) - plan.Count(shelf.Gone), Book: book, Changes: plan.Changes()}), Notes: []apiItem{}, Lost: []lost{}, Files: []file{}}
	if book == nil {
		out.Changes = 0
	}
	for _, it := range plan.Items {
		out.Notes = append(out.Notes, s.apiItemOf(r, it))
	}
	for _, it := range plan.Lost {
		out.Lost = append(out.Lost, lost(it))
	}
	out.Pictures = len(plan.Pictures())
	for _, it := range plan.Attachments() {
		out.Files = append(out.Files, file{it.Path, it.Size})
	}
	return out, nil
}

// apiPutBook 公开或者更新一本。docs 是要公开的全部；不写就只改 auto 和 few，内容不动。
func (s *Server) apiPutBook(r *http.Request) error {
	var it struct {
		Docs *[]string `json:"docs"`
		Auto *bool     `json:"auto"`
		Few  *bool     `json:"few"`
	}
	if err := take(r, &it); err != nil {
		return err
	}
	if !r.URL.Query().Has("folder") {
		return errAPINoFolder
	}
	folder := folderOf(r)
	book := s.shelf.Book(folder)
	pick := func(wanted *bool, so bool) bool {
		if wanted != nil {
			return *wanted
		}
		return so
	}
	if it.Docs == nil {
		if book == nil {
			return errAPINoDocs
		}
		return s.shelf.Set(folder, pick(it.Auto, book.Auto), pick(it.Few, book.Few))
	}
	plan, err := s.shelf.Plan(folder)
	if err != nil {
		return err
	}
	var listed []string
	for _, one := range plan.Items {
		listed = append(listed, one.Path)
	}
	if len(listed) == 0 {
		return errAPINoFolder
	}
	for _, path := range *it.Docs {
		at := slices.IndexFunc(plan.Items, func(one shelf.Item) bool { return one.Path == path })
		// 名单是照旧的样子写的，里面的那篇已经没了或者改成不公开了，不能当没看见。
		if at < 0 || slices.Contains([]shelf.State{shelf.Gone, shelf.Draft, shelf.Broken}, plan.Items[at].State) {
			return errAPINoNote
		}
	}
	if plan, err = s.choose(folder, listed, *it.Docs); err != nil {
		return err
	}
	plan.Next.Auto, plan.Next.Few = pick(it.Auto, plan.Next.Auto), pick(it.Few, plan.Next.Few)
	return s.shelf.Publish(plan)
}

func (s *Server) apiNote(r *http.Request) (any, error) {
	path := r.URL.Query().Get("path")
	folder, _, isInside := strings.Cut(path, "/")
	if !isInside {
		folder = ""
	}
	if !text.IsDoc(path) {
		return nil, errAPINoNote
	}
	state, item := shelf.State(""), shelf.Item{Path: path, Title: titleOf(path)}
	book := s.shelf.Book(folder)
	plan, err := s.shelf.PlanNote(path, true)
	switch {
	case errors.Is(err, shelf.ErrNoDoc):
		// 写着不公开的也在库里，要说得清楚。
		whole, err := s.shelf.Plan(folder)
		if err != nil {
			return nil, err
		}
		plan = whole
	case err != nil:
		return nil, err
	}
	at := slices.IndexFunc(plan.Items, func(it shelf.Item) bool { return it.Path == path })
	if at < 0 {
		return nil, errAPINoNote
	}
	item = plan.Items[at]
	state = item.State
	if state == shelf.Fresh && book != nil && slices.Contains(book.Held, path) {
		state = shelf.Held
	}
	item.State = state
	return struct {
		apiItem
		Folder string `json:"folder"`
		Few    bool   `json:"few"`
	}{s.apiItemOf(r, item), folder, book != nil && book.Few}, nil
}

func (s *Server) apiPutNote(r *http.Request) error {
	var it struct {
		Few *bool `json:"few"`
	}
	if err := take(r, &it); err != nil {
		return err
	}
	return s.publishNote(r.URL.Query().Get("path"), true, it.Few)
}

// publishNote 公开或者收回一篇，别的不动。few 只在整本还没公开时算数：不能因为公开一篇就把整本换了人看。
func (s *Server) publishNote(path string, isPublic bool, few *bool) error {
	plan, err := s.shelf.PlanNote(path, isPublic)
	if errors.Is(err, shelf.ErrNoDoc) {
		return errAPINoNote
	}
	if err != nil {
		return err
	}
	if few != nil {
		if so := s.shelf.Book(plan.Folder); so != nil && so.Few != *few {
			return errAPIFew
		}
		plan.Next.Few = *few
	}
	return s.shelf.Publish(plan)
}

// ---------- 问题 ----------

type apiMessage struct {
	// IsMine 是站主说的。
	IsMine bool      `json:"mine"`
	Text   string    `json:"text"`
	Time   time.Time `json:"time"`
}

type apiThread struct {
	ID       string     `json:"id"`
	Question string     `json:"question"`
	State    talk.State `json:"state"`
	Updated  time.Time  `json:"updated"`
	Count    int        `json:"count"`
	// Doc 是写成了库里的哪一篇。
	Doc string `json:"doc,omitempty"`
}

func threadOf(it *talk.Thread) apiThread {
	return apiThread{it.ID, it.Question, it.State, it.Updated(), len(it.Messages), it.Doc}
}

func (s *Server) apiQuestions(r *http.Request) (any, error) {
	wanted := talk.State(r.URL.Query().Get("state"))
	type listed struct {
		apiThread
		Last apiMessage `json:"last"`
	}
	out := struct {
		Waiting   int      `json:"waiting"`
		Questions []listed `json:"questions"`
		HasMore   bool     `json:"more"`
	}{Waiting: s.talk.Waiting(), Questions: []listed{}}
	for _, it := range s.talk.Threads() {
		if wanted != "" && it.State != wanted {
			continue
		}
		if len(out.Questions) == maxListed {
			out.HasMore = true
			break
		}
		last := it.Messages[len(it.Messages)-1]
		out.Questions = append(out.Questions, listed{threadOf(it), apiMessage{last.Mine, last.Text, last.Time}})
	}
	return out, nil
}

func (s *Server) apiQuestion(r *http.Request) (any, error) {
	it := s.talk.Find(r.PathValue("id"))
	if it == nil {
		return nil, errAPIMissing
	}
	out := struct {
		apiThread
		Messages []apiMessage `json:"messages"`
	}{apiThread: threadOf(it)}
	for _, one := range it.Messages {
		out.Messages = append(out.Messages, apiMessage{one.Mine, one.Text, one.Time})
	}
	return out, nil
}

// apiRefs 是写过的、可能用得上的几段。link 是放进回复里的写法。
func (s *Server) apiRefs(r *http.Request) (any, error) {
	it := s.talk.Find(r.PathValue("id"))
	if it == nil {
		return nil, errAPIMissing
	}
	type ref struct {
		Title   string `json:"title"`
		Section string `json:"section,omitempty"`
		URL     string `json:"url"`
		Path    string `json:"path"`
		Text    string `json:"text"`
		Link    string `json:"link"`
	}
	out := []ref{}
	site := s.all()
	for _, quote := range s.refs(it).Quotes {
		one := ref{Title: quote.Page.Title, Section: quote.Section, URL: s.address(r) + quote.URL, Path: quote.Page.Path, Link: site.Link(quote.Page)}
		for _, part := range quote.Parts {
			one.Text += part.Text
		}
		out = append(out, one)
	}
	return map[string]any{"refs": out}, nil
}

func (s *Server) apiPutQuestion(r *http.Request) error {
	var it struct {
		State talk.State `json:"state"`
	}
	if err := take(r, &it); err != nil {
		return err
	}
	if !slices.Contains([]talk.State{talk.Waiting, talk.Solved, talk.Spam}, it.State) {
		return errAPIState
	}
	_, err := s.talk.SetState(r.PathValue("id"), it.State)
	if errors.Is(err, talk.ErrMissing) {
		return errAPIMissing
	}
	return err
}

// apiSay 回一句。对方没说话之前又送来一模一样的，是上次没收到回音，不再说一遍。
func (s *Server) apiSay(r *http.Request) error {
	var it struct {
		Text string `json:"text"`
	}
	if err := take(r, &it); err != nil {
		return err
	}
	id := r.PathValue("id")
	if so := s.talk.Find(id); so != nil {
		if last := so.Messages[len(so.Messages)-1]; last.Mine && last.Text == strings.TrimSpace(strings.ReplaceAll(it.Text, "\r\n", "\n")) {
			return nil
		}
	}
	_, err := s.talk.Say(id, it.Text, true)
	switch {
	case errors.Is(err, talk.ErrMissing):
		return errAPIMissing
	case errors.Is(err, talk.ErrEmpty), errors.Is(err, talk.ErrLong), errors.Is(err, talk.ErrFull):
		return &apiError{http.StatusBadRequest, "bad_text", strings.TrimSuffix(s.sayWhy(err), "。")}
	}
	return err
}

func (s *Server) apiGaps(*http.Request) (any, error) {
	type gap struct {
		Question string    `json:"question"`
		Count    int       `json:"count"`
		Last     time.Time `json:"last"`
		Doc      string    `json:"doc,omitempty"`
	}
	out := []gap{}
	for _, it := range s.openGaps() {
		out = append(out, gap(it))
	}
	return map[string]any{"gaps": out}, nil
}

// openGaps 是还没写到的，后来写到了的不用再管。
func (s *Server) openGaps() (out []talk.Gap) {
	site := s.all()
	for _, it := range s.talk.Gaps() {
		if site.Ask(it.Question).Match != find.Clear {
			out = append(out, it)
		}
	}
	return out
}
