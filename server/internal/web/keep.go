package web

import (
	"context"
	"errors"
	"net/http"
	"net/url"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/backup"
)

// Keeping 是到时候自己备份。
type Keeping struct {
	Folder string `json:"folder,omitempty"`
	// Every 是 day 或者 week，空的就是不自己备份。
	Every string `json:"every,omitempty"`
	// Keep 是留几份。
	Keep int `json:"keep,omitempty"`
}

const (
	defaultKeep = 7
	mostKeep    = 365
	// keepHour 是几点备份，按网站的时区。
	keepHour = 3
)

// keeper 是备份走到哪一步了。
type keeper struct {
	// busy 同时只抄一份。
	busy sync.Mutex

	mu sync.Mutex
	// problem 是上一次为什么没成，成了是空的；at 是什么时候的事，missed 是没读到的几个。
	problem string
	at      time.Time
	missed  []string
	// after 之前先不再试。
	after time.Time
}

func (k *keeper) done(problem string, missed []string, now time.Time) {
	k.mu.Lock()
	defer k.mu.Unlock()
	k.problem, k.missed, k.at = problem, missed, now
	if problem != "" {
		k.after = now.Add(time.Hour)
	}
}

func (s *Server) source() backup.Source {
	return backup.Source{Docs: s.docs.Root(), Data: s.folder, Version: Version, Hold: s.shelf.Pin, Seal: s.hidden().Seal}
}

// nextKeep 是上一份以后该什么时候再来一份。
func nextKeep(last time.Time, every string, zone *time.Location) time.Time {
	last = last.In(zone)
	next := time.Date(last.Year(), last.Month(), last.Day(), keepHour, 0, 0, 0, zone)
	days := 1
	if every == "week" {
		days = 7
	}
	for !next.After(last) {
		next = next.AddDate(0, 0, 1)
	}
	return next.AddDate(0, 0, days-1)
}

// keepOnTime 到了时候就备份一份。关着机错过的，起来以后补。
func (s *Server) keepOnTime(ctx context.Context, now time.Time) {
	set := s.current().Keeping
	if set.Every == "" || set.Folder == "" {
		return
	}
	s.keeper.mu.Lock()
	isEarly := now.Before(s.keeper.after)
	s.keeper.mu.Unlock()
	last := time.Time{}
	if all := backup.List(set.Folder); len(all) > 0 {
		last = all[0].Time
	}
	if isEarly || !last.IsZero() && now.Before(nextKeep(last, set.Every, s.look.Load().zone)) {
		return
	}
	_ = s.keepNow(ctx)
}

var errBusy = errors.New("正在备份，等这一份抄完")

func (s *Server) keepNow(ctx context.Context) error {
	if !s.keeper.busy.TryLock() {
		return errBusy
	}
	defer s.keeper.busy.Unlock()
	set := s.current().Keeping
	keep := set.Keep
	if keep <= 0 {
		keep = defaultKeep
	}
	out, _, err := backup.Save(ctx, s.source(), set.Folder, keep)
	if ctx.Err() != nil {
		return ctx.Err()
	}
	problem := ""
	if err != nil {
		problem = plain(err)
		s.note("备份", "备份没成", err)
	}
	s.keeper.done(problem, out.Missed, time.Now())
	return err
}

func (s *Server) keepTroubles() (out []trouble) {
	s.keeper.mu.Lock()
	defer s.keeper.mu.Unlock()
	if s.keeper.problem != "" {
		out = append(out, trouble{"备份没成：" + s.keeper.problem + "。", "/desk/set/backup", "去看看"})
	}
	return out
}

// ---------- 设置里的那一页 ----------

// keepPanel 是“备份”那一页要用的。
type keepPanel struct {
	Keeping
	HasSeal bool
	Next    time.Time
	Missed  []string
}

// copied 是存着的一份。
type copied struct {
	Name string
	Size int64
	Time time.Time
}

func (s *Server) routeKeeping(owner func(string, http.HandlerFunc)) {
	owner("GET /desk/set/backup", func(w http.ResponseWriter, r *http.Request) { s.keepPage(w, http.StatusOK, func(*panel) {}) })
	owner("POST /desk/set/backup", s.takeKeeping)
	owner("POST /desk/set/backup/download", s.download)
}

func (s *Server) keepPage(w http.ResponseWriter, status int, how func(*panel)) {
	it := s.setPanel("backup", "备份")
	set := s.current().Keeping
	if set.Keep == 0 {
		set.Keep = defaultKeep
	}
	it.Kept = keepPanel{Keeping: set, HasSeal: s.hidden().Seal != nil}
	if set.Folder != "" {
		for _, one := range backup.List(set.Folder) {
			it.Copies = append(it.Copies, copied(one))
		}
	}
	if set.Every != "" && set.Folder != "" {
		last := time.Now()
		if len(it.Copies) > 0 {
			last = it.Copies[0].Time
		}
		it.Kept.Next = nextKeep(last, set.Every, s.look.Load().zone)
	}
	s.keeper.mu.Lock()
	it.Kept.Missed = s.keeper.missed
	if s.keeper.problem != "" {
		it.Problem = "上一次没成：" + s.keeper.problem + "。"
	}
	s.keeper.mu.Unlock()
	for _, one := range []choice{{ID: "", Name: "不自己备份"}, {ID: "day", Name: "每天"}, {ID: "week", Name: "每个星期"}} {
		one.IsOn = one.ID == set.Every
		it.Zones = append(it.Zones, one)
	}
	how(&it)
	s.show(w, status, "backup", it)
}

func (s *Server) takeKeeping(w http.ResponseWriter, r *http.Request) {
	do := r.PostFormValue("do")
	fail := func(why string) {
		s.keepPage(w, http.StatusBadRequest, func(it *panel) {
			it.Problem = why
			if r.PostForm.Has("folder") {
				it.Kept.Folder = r.PostFormValue("folder")
			}
		})
	}
	switch do {
	case "lock":
		seal, err := backup.NewSeal(r.PostFormValue("passphrase"))
		if err != nil {
			fail(err.Error() + "。")
			return
		}
		if err := s.hide(func(it *Secrets) { it.Seal = &seal }); err != nil {
			s.broken(w, err)
			return
		}
	case "unlock":
		if err := s.hide(func(it *Secrets) { it.Seal = nil }); err != nil {
			s.broken(w, err)
			return
		}
	default:
		next := Keeping{Folder: strings.TrimSpace(r.PostFormValue("folder")), Every: r.PostFormValue("every")}
		if next.Every != "day" && next.Every != "week" {
			next.Every = ""
		}
		keep, err := strconv.Atoi(strings.TrimSpace(r.PostFormValue("keep")))
		if err != nil || keep < 1 || keep > mostKeep {
			fail("留几份填 1 到 " + strconv.Itoa(mostKeep) + "。")
			return
		}
		next.Keep = keep
		if next.Folder != "" {
			next.Folder = filepath.Clean(next.Folder)
			if err := backup.Prepare(next.Folder, s.docs.Root().Name(), s.folder); err != nil {
				fail(plain(err) + "。")
				return
			}
		} else if next.Every != "" || do == "now" {
			fail("先填放在哪个文件夹。")
			return
		}
		if err := s.adjust(func(it *Settings) { it.Keeping = next }); err != nil {
			s.broken(w, err)
			return
		}
		s.keeper.mu.Lock()
		s.keeper.after, s.keeper.problem = time.Time{}, ""
		s.keeper.mu.Unlock()
		if do == "now" {
			// 人走开了也接着抄完。
			err := s.keepNow(context.WithoutCancel(r.Context()))
			if err != nil {
				s.keepPage(w, http.StatusOK, func(it *panel) { it.Problem = "没成：" + plain(err) + "。" })
				return
			}
			s.keepPage(w, http.StatusOK, func(it *panel) { it.Done = "备份好了，也查过了。" })
			return
		}
	}
	back(w, r, "/desk/set/backup")
}

// download 边抄边下。中途出错就断开，免得留下一份看着像好的。
func (s *Server) download(w http.ResponseWriter, r *http.Request) {
	if !s.keeper.busy.TryLock() {
		s.keepPage(w, http.StatusConflict, func(it *panel) { it.Problem = errBusy.Error() + "。" })
		return
	}
	defer s.keeper.busy.Unlock()
	name := "markio-" + time.Now().UTC().Format("20060102-150405") + ".zip"
	w.Header().Set("Content-Type", "application/zip")
	w.Header().Set("Content-Disposition", "attachment; filename*=UTF-8''"+url.PathEscape(name))
	if _, err := backup.Write(r.Context(), w, s.source()); err != nil {
		if r.Context().Err() == nil {
			s.note("备份", "下载的那一份没抄完", err)
		}
		panic(http.ErrAbortHandler)
	}
}
