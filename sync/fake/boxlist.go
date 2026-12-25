package main

import (
	"fmt"
	"net/http"
	"path"
	"strconv"
	"strings"
	"time"
)

// cursor 是问到了第几条、连不连里面的、哪个文件夹。
type cursor struct {
	from      int
	recursive bool
	root      string
	// 还没列完，后面还有。
	isMid bool
}

func (c cursor) String() string {
	bits := 0
	if c.recursive {
		bits |= 1
	}
	if c.isMid {
		bits |= 2
	}
	return fmt.Sprintf("%d|%d|%s", c.from, bits, c.root)
}

// parse 看不懂的、比现在还新的都算作废了。
func (b *box) parse(text string) (cursor, bool) {
	parts := strings.SplitN(text, "|", 3)
	if len(parts) != 3 {
		return cursor{}, false
	}
	from, err := strconv.Atoi(parts[0])
	bits, odd := strconv.Atoi(parts[1])
	return cursor{from, bits&1 != 0, parts[2], bits&2 != 0}, err == nil && odd == nil && bits>>2 == 0 && from >= 0 && from <= len(b.log)
}

// covers 说这个位置归不归这个标记管。
func (c cursor) covers(low string) bool {
	if low != c.root && !strings.HasPrefix(low, c.root+"/") {
		return false
	}
	return c.recursive || path.Dir(low) == c.root || c.root == "" && path.Dir(low) == "/"
}

// lost 说这一条是不是上面哪一级删了、挪走了：这个标记的文件夹也就跟着没了。
func (c cursor) lost(one note) bool {
	return one.tag == "deleted" && strings.HasPrefix(c.root, strings.ToLower(one.path)+"/")
}

func (b *box) note(p, tag string) {
	b.log = append(b.log, note{p, tag})
	close(b.stir)
	b.stir = make(chan struct{})
}

// 按发生的先后给。删掉的照先后说：后来又建了的，后面还会再说一遍。gone 为假是头一次列，不说删掉的。
func (b *box) list(w http.ResponseWriter, at cursor, gone bool) {
	out := []any{}
	i := at.from
	for ; i < len(b.log) && len(out) < b.page; i++ {
		c := b.log[i]
		if at.lost(c) {
			// 说的是它自己没了：上面那一级不归这个标记管。
			c.path = at.root
		}
		low := strings.ToLower(c.path)
		if !at.covers(low) {
			continue
		}
		switch f := b.files[low]; {
		case c.tag == "file" && f != nil:
			out = append(out, with("file", b.say(f)))
		case c.tag == "folder" && b.dirs[low] != "":
			out = append(out, with("folder", b.folder(b.dirs[low])))
		case c.tag == "deleted" && gone:
			out = append(out, tag("deleted", "name", path.Base(c.path), "path_lower", low, "path_display", c.path))
		}
	}
	at.from, at.isMid = i, i < len(b.log)
	tell(w, 200, map[string]any{"entries": out, "cursor": at.String(), "has_more": at.isMid})
}

// poll 真的等着：有了动静马上说，到点了说没有。
func (b *box) poll(w http.ResponseWriter, q *http.Request, a ask) {
	long := 30 * time.Second
	if a.Timeout != nil {
		long = time.Duration(*a.Timeout) * time.Second
	}
	if b.manner.poll > 0 {
		long = min(long, b.manner.poll)
	}
	over := time.NewTimer(long)
	defer over.Stop()
	for {
		b.mu.Lock()
		at, ok := b.parse(a.mark)
		changed := false
		for i := at.from; ok && i < len(b.log) && !changed; i++ {
			changed = at.lost(b.log[i]) || at.covers(strings.ToLower(b.log[i].path))
		}
		stir := b.stir
		b.mu.Unlock()
		if !ok {
			refuse(w, "reset", tag("reset"))
			return
		}
		if changed {
			tell(w, 200, map[string]any{"changes": true})
			return
		}
		select {
		case <-stir:
		case <-over.C:
			tell(w, 200, map[string]any{"changes": false})
			return
		case <-q.Context().Done():
			return
		}
	}
}
