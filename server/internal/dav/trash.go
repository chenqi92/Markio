package dav

import (
	"errors"
	"io"
	"io/fs"
	"maps"
	"net/http"
	"os"
	"path"
	"strings"
	"syscall"
	"time"
)

// 扔掉的和盖掉的先放进 `.markio/回收站/<UTC 时间>/<原来的位置>`，和客户端自己的回收站一个样子，把这个文件夹直接打开也能还原。

const (
	private   = ".markio"
	trash     = private + "/回收站"
	trashTime = "20060102-150405"
	// patience 是在回收站里放多久。
	patience = 90 * 24 * time.Hour
	// pause 是连着存同一篇时，隔多久才再留一份。
	pause = 10 * time.Minute
	// stale 是没传完的草稿放多久就不会再有人要。
	stale = 24 * time.Hour
)

func (h *Handler) time() time.Time {
	if h.now != nil {
		return h.now()
	}
	return time.Now()
}

// isPassing 是不用留的：没传完的草稿，和已经在回收站里的。
func isPassing(name string) bool {
	return name == private || strings.HasPrefix(name, private+"/") || strings.HasPrefix(path.Base(name), drafts)
}

// slot 在回收站里找一个空着的位置。同一秒里扔过同一个的，往后挪一秒。
func (h *Handler) slot(name string) (string, error) {
	for step := range 3600 {
		at := h.time().UTC().Add(time.Duration(step) * time.Second).Format(trashTime)
		goal := path.Join(trash, at, name)
		// 原来是文件夹、后来成了文件的，也会说不是文件夹，一样往后挪。
		if _, err := h.Root.Lstat(goal); errors.Is(err, fs.ErrNotExist) {
			return goal, h.Root.MkdirAll(path.Dir(goal), 0o755)
		}
	}
	return "", fs.ErrExist
}

// discard 把一个文件或文件夹挪进回收站，返回挪到了哪里。不用留的真的删掉，返回空的。
func (h *Handler) discard(name string, info fs.FileInfo) (string, error) {
	if isPassing(name) {
		return "", h.Root.RemoveAll(name)
	}
	// 空的文件夹删得掉，里面有东西的删不掉。
	if info.IsDir() && h.Root.Remove(name) == nil {
		return "", nil
	}
	goal, err := h.slot(name)
	if err != nil {
		return "", err
	}
	err = h.Root.Rename(name, goal)
	// 有的文件夹是另挂上来的一块盘，搬不过去，只能抄。
	if errors.Is(err, syscall.EXDEV) {
		if err = h.copy(name, goal); err == nil {
			return goal, h.Root.RemoveAll(name)
		}
		_ = h.Root.RemoveAll(goal)
	}
	return goal, err
}

// knows 是对方说得出要盖掉的是哪一版。条件不成立的早就拦下了。
func knows(r *http.Request) bool {
	match := r.Header.Get("If-Match")
	return r.Method == http.MethodPut && match != "" && match != "*" || strings.Contains(r.Header.Get("If"), "[")
}

// keep 在一个文件被盖掉之前留一份，返回留在哪里。原件一直都在，中途断了也不会让别的设备以为它被删了。
// 说得出是哪一版的，新写的是接着它改的，十分钟里只留最早那一份；说不出的可能盖掉了没见过的字，每次都留。
func (h *Handler) keep(name string, info fs.FileInfo, isKnown bool) (string, error) {
	if isPassing(name) || info.Size() == 0 {
		return "", nil
	}
	now := h.time()
	if last, ok := h.kept[name]; ok && isKnown && now.Sub(last) < pause {
		return "", nil
	}
	goal, err := h.slot(name)
	if err != nil {
		return "", err
	}
	// 有的盘不能给一个文件挂两个名字。
	if h.Root.Link(name, goal) != nil {
		if err := h.copy(name, goal); err != nil {
			_ = h.Root.Remove(goal)
			return "", err
		}
	}
	if h.kept == nil {
		h.kept = map[string]time.Time{}
	}
	h.kept[name] = now
	return goal, nil
}

// copy 连里面的一起抄过去，时间也照旧。
func (h *Handler) copy(from, to string) error {
	info, err := h.Root.Lstat(from)
	switch {
	case err != nil:
		return err
	case info.IsDir():
		if err := h.Root.Mkdir(to, 0o755); err != nil {
			return err
		}
		entries, err := fs.ReadDir(h.Root.FS(), from)
		if err != nil {
			return err
		}
		for _, it := range entries {
			if err := h.copy(path.Join(from, it.Name()), path.Join(to, it.Name())); err != nil {
				return err
			}
		}
		return nil
	// 链接不带走，它指着的东西不归这里管。
	case !info.Mode().IsRegular():
		return nil
	}
	source, err := h.Root.Open(from)
	if err != nil {
		return err
	}
	defer source.Close()
	goal, err := h.Root.OpenFile(to, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o644)
	if err != nil {
		return err
	}
	if _, err = io.Copy(goal, source); err == nil {
		err = goal.Sync()
	}
	if shut := goal.Close(); err == nil {
		err = shut
	}
	if err == nil {
		err = h.Root.Chtimes(to, time.Time{}, info.ModTime())
	}
	return err
}

// Sweep 清掉回收站里放够 90 天的，和传到一半断了的草稿。
func (h *Handler) Sweep() error {
	h.mu.Lock()
	maps.DeleteFunc(h.kept, func(_ string, at time.Time) bool { return h.time().Sub(at) >= pause })
	h.mu.Unlock()
	return errors.Join(h.sweepDrafts(), h.sweepTrash())
}

func (h *Handler) sweepDrafts() error {
	return fs.WalkDir(h.Root.FS(), ".", func(at string, entry fs.DirEntry, err error) error {
		switch {
		// 哪个文件夹打不开就跳过它，别的照样看。
		case err != nil || entry.IsDir() && entry.Name() == private:
			return fs.SkipDir
		case entry.IsDir() || !strings.HasPrefix(entry.Name(), drafts):
			return nil
		}
		if info, err := entry.Info(); err == nil && h.time().Sub(info.ModTime()) > stale {
			_ = h.Root.Remove(at)
		}
		return nil
	})
}

func (h *Handler) sweepTrash() error {
	days, err := fs.ReadDir(h.Root.FS(), trash)
	if errors.Is(err, fs.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	var problem error
	for _, day := range days {
		// 名字不是时间的，不是我们放的。
		date, err := time.Parse(trashTime, day.Name())
		if err != nil || !day.IsDir() || h.time().Sub(date) <= patience {
			continue
		}
		if err := h.Root.RemoveAll(path.Join(trash, day.Name())); err != nil {
			problem = err
		}
	}
	return problem
}
