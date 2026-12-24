package web

import (
	"context"
	"errors"
	"io/fs"
	"log"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"runtime/debug"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/chenqi92/Markio/server/internal/backup"
	"github.com/chenqi92/Markio/server/internal/shelf"
	"github.com/chenqi92/Markio/server/internal/text"
)

// Version 是服务端的版本。
const Version = "2.0"

// build 是从哪一次提交编出来的，不知道就是空的。
var build = sync.OnceValue(func() string {
	info, ok := debug.ReadBuildInfo()
	if !ok {
		return ""
	}
	revision, isChanged := "", false
	for _, it := range info.Settings {
		switch it.Key {
		case "vcs.revision":
			revision = it.Value[:min(8, len(it.Value))]
		case "vcs.modified":
			isChanged = it.Value == "true"
		}
	}
	if isChanged && revision != "" {
		revision += "+"
	}
	return revision
})

// ---------- 出过的错 ----------

// noted 是出过的一次错。只写是哪里、什么事，不写文件名、问题和地址。
type noted struct {
	Time  time.Time
	Where string
	What  string
	Count int
}

// notes 记着最近的几次，重启以后从头记。
type notes struct {
	mu  sync.Mutex
	all []noted
}

const maxNotes = 40

func (n *notes) add(where, what string) {
	n.mu.Lock()
	defer n.mu.Unlock()
	for i, it := range n.all {
		if it.Where == where && it.What == what {
			// 同一件事只占一行，挪到最后。
			it.Count, it.Time = it.Count+1, time.Now()
			n.all = append(append(n.all[:i:i], n.all[i+1:]...), it)
			return
		}
	}
	n.all = append(n.all, noted{time.Now(), where, what, 1})
	if len(n.all) > maxNotes {
		n.all = n.all[1:]
	}
}

// recent 是新的在前。
func (n *notes) recent() []noted {
	n.mu.Lock()
	defer n.mu.Unlock()
	out := make([]noted, 0, len(n.all))
	for i := len(n.all) - 1; i >= 0; i-- {
		out = append(out, n.all[i])
	}
	return out
}

// note 记下一次错：终端里写全，网页上只说是哪一类。
func (s *Server) note(where, what string, err error) {
	log.Print(what, "：", err)
	s.notes.add(where, what+"，"+plain(err))
}

// plain 把一个错说成一句话。错里面常带着文件名，那是文章的题目，不能照抄。
func plain(err error) string {
	var netErr net.Error
	for _, it := range []struct {
		err error
		say string
	}{
		{syscall.ENOSPC, "磁盘满了"}, {syscall.EROFS, "磁盘只能读"}, {syscall.EIO, "磁盘读写出错"}, {syscall.EMFILE, "打开的文件太多"},
		{fs.ErrPermission, "没有权限"}, {fs.ErrNotExist, "文件或文件夹不见了"}, {context.Canceled, "中途停了"}, {context.DeadlineExceeded, "等太久了"}, {errBusy, errBusy.Error()},
		{backup.ErrNoFolder, backup.ErrNoFolder.Error()}, {backup.ErrInside, backup.ErrInside.Error()}, {backup.ErrUnmarked, backup.ErrUnmarked.Error()}, {backup.ErrNotBackup, "写出来的那一份不对"},
	} {
		if errors.Is(err, it.err) {
			return it.say
		}
	}
	if errors.As(err, &netErr) {
		return "网络不通"
	}
	return "原因在终端里"
}

// ---------- 运行情况 ----------

// fact 是一行情况。
type fact struct{ Name, Value string }

// sizes 是一个文件夹里有几个文件、多大。
type sizes struct {
	files, docs int
	bytes       int64
}

func measure(root fs.FS, from string) (out sizes) {
	_ = fs.WalkDir(root, from, func(at string, entry fs.DirEntry, err error) error {
		if err != nil {
			return fs.SkipDir
		}
		if info, err := entry.Info(); err == nil && entry.Type().IsRegular() {
			out.files++
			out.bytes += info.Size()
			if text.IsDoc(at) {
				out.docs++
			}
		}
		return nil
	})
	return out
}

func (s sizes) String() string { return comma(s.files) + " 个文件，" + sizeOf(s.bytes) }

func lasted(long time.Duration) string {
	switch {
	case long < time.Hour:
		return strconv.Itoa(int(long.Minutes())) + " 分钟"
	case long < 48*time.Hour:
		return strconv.Itoa(int(long.Hours())) + " 小时"
	}
	return strconv.Itoa(int(long.Hours())/24) + " 天"
}

func (s *Server) facts() []fact {
	version := Version
	if at := build(); at != "" {
		version += "（" + at + "）"
	}
	docs, trash := measure(s.docs.Root().FS(), "."), sizes{}
	if _, err := s.docs.Root().Stat(".markio/回收站"); err == nil {
		trash = measure(s.docs.Root().FS(), ".markio/回收站")
	}
	public := sizes{}
	if _, err := os.Stat(filepath.Join(s.folder, "public")); err == nil {
		public = measure(os.DirFS(s.folder), "public")
	}
	own := measure(os.DirFS(s.folder), ".")
	articles, few := 0, 0
	for _, it := range s.all().Volumes {
		articles += len(it.Pages)
		if s.stage.Load().few[it.Folder] {
			few++
		}
	}
	var memory runtime.MemStats
	runtime.ReadMemStats(&memory)
	out := []fact{
		{"版本", version}, {"系统", runtime.GOOS + " " + runtime.GOARCH + "，" + strings.Replace(runtime.Version(), "go", "Go ", 1)}, {"已经开着", lasted(time.Since(s.started))},
		{"内存", sizeOf(int64(memory.Sys - memory.HeapReleased))},
		{"文档库", comma(docs.docs-trash.docs) + " 篇，" + docs.String()}, {"回收站", trash.String()},
		{"公开着", bookCount(s.all(), few) + "，" + comma(articles) + " 篇，" + sizeOf(public.bytes)}, {"数据", own.String()},
		{"问题", comma(len(s.talk.Threads())) + " 个，" + comma(s.talk.Waiting()) + " 个等你回，" + comma(len(s.talk.Gaps())) + " 个没写到"},
	}
	if set := s.current().Answers; set.On {
		today := s.meter.today()
		out = append(out, fact{"今天的回答", comma(today.Asks) + " 次，用了 " + comma(today.total()) + "，上限 " + comma(s.budget())})
	}
	keeping := "没有设"
	if folder := s.current().Keeping.Folder; folder != "" {
		if all := backup.List(folder); len(all) > 0 {
			keeping = strconv.Itoa(len(all)) + " 份，最近一份 " + sizeOf(all[0].Size) + "，" + s.agoOf(all[0].Time)
		} else {
			keeping = "还没有一份"
		}
	}
	return append(out, fact{"备份", keeping})
}

func bookCount(site *shelf.Site, few int) string {
	out := strconv.Itoa(len(site.Volumes)) + " 本"
	if few > 0 {
		out += "（" + strconv.Itoa(few) + " 本只给几个人看）"
	}
	return out
}

func (s *Server) serveState(w http.ResponseWriter, _ *http.Request) {
	it := s.setPanel("state", "运行情况")
	it.State, it.Devices, it.Noted, it.Troubles = s.facts(), s.keys.Devices(), s.notes.recent(), s.troubles()
	// 拷出去给别人看的一份，设备的名字不带。
	var report strings.Builder
	report.WriteString("Markio 服务端\n")
	for _, one := range it.State {
		report.WriteString(one.Name + "：" + one.Value + "\n")
	}
	for i, one := range it.Devices {
		seen := "还没连过"
		if !one.Seen.IsZero() {
			seen = one.Seen.UTC().Format(time.RFC3339)
		}
		report.WriteString("设备 " + strconv.Itoa(i+1) + "：" + seen + "\n")
	}
	for _, one := range it.Noted {
		report.WriteString(one.Time.UTC().Format(time.RFC3339) + " " + one.Where + "：" + one.What + " ×" + strconv.Itoa(one.Count) + "\n")
	}
	it.Report = report.String()
	s.show(w, http.StatusOK, "state", it)
}
