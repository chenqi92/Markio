package main

import (
	"encoding/json"
	"fmt"
	"net/http"
	"path"
	"slices"
	"strings"
)

func (b *box) mkdir(p string) {
	if p == "/" || p == "" || p == "." {
		return
	}
	b.mkdir(path.Dir(p))
	if low := strings.ToLower(p); b.dirs[low] == "" {
		b.dirs[low] = p
		b.note(p, "folder")
	}
}

func (b *box) taken(p string) bool {
	low := strings.ToLower(p)
	return b.files[low] != nil || b.dirs[low] != ""
}

// clash 是这个名字上已经有的：folder、file，上面有一级是文件的是 file_ancestor，都没有是空的。
func (b *box) clash(p string) string {
	low := strings.ToLower(p)
	if b.dirs[low] != "" {
		return "folder"
	}
	if b.files[low] != nil {
		return "file"
	}
	for up := path.Dir(low); up != "/" && up != "."; up = path.Dir(up) {
		if b.files[up] != nil {
			return "file_ancestor"
		}
	}
	return ""
}

func beside(p string, taken func(string) bool) string {
	return path.Join(path.Dir(p), spare(path.Base(p), func(name string) bool { return taken(path.Join(path.Dir(p), name)) }))
}

func (b *box) make(w http.ResponseWriter, a ask) {
	if isOdd(a.Path) {
		refuse(w, "path/malformed_path", tag("path", "path", tag("malformed_path")))
		return
	}
	p := a.Path
	if what := b.clash(p); what != "" {
		if !a.Autorename || what == "file_ancestor" {
			refuse(w, "path/conflict/"+what, tag("path", "path", tag("conflict", "conflict", tag(what))))
			return
		}
		p = beside(p, b.taken)
	}
	b.mkdir(p)
	tell(w, 200, map[string]any{"metadata": b.folder(p)})
}

// lookup 找分片的那一次，说好的位置要对得上。
func (b *box) lookup(a ask) (map[string]any, string) {
	one := b.sessions[a.session.ID]
	if one == nil {
		return tag("not_found"), "not_found"
	}
	if a.session.Offset != len(one.data) {
		return tag("incorrect_offset", "correct_offset", len(one.data)), "incorrect_offset"
	}
	return nil, ""
}

// upload 写一个文件。no 是没收下时怎么说，直接传的和分片的说法不一样。
func (b *box) upload(w http.ResponseWriter, c commit, data []byte, no func(why map[string]any, summary string)) bool {
	low, p := strings.ToLower(c.Path), c.Path
	old := b.files[low]
	mode := "add"
	var update struct {
		Tag    string `json:".tag"`
		Update string `json:"update"`
	}
	if len(c.Mode) > 0 && json.Unmarshal(c.Mode, &mode) != nil {
		if json.Unmarshal(c.Mode, &update) != nil {
			http.Error(w, "mode 看不懂", 400)
			return false
		}
		mode = update.Tag
	}
	if !slices.Contains([]string{"add", "overwrite", "update"}, mode) || mode == "update" && update.Update == "" {
		http.Error(w, "mode 看不懂", 400)
		return false
	}
	if isOdd(p) {
		no(tag("malformed_path"), "malformed_path")
		return false
	}
	same := old != nil && contentHash(old.data) == contentHash(data)
	what := b.clash(p)
	switch {
	case what == "file" && (mode == "overwrite" || mode == "update" && old.rev == update.Update || same && !c.Strict):
		what = ""
	case what == "" && mode == "update" && c.Strict:
		// 要换的那一份已经不在了，也要说出来，不能悄悄放回去。
		what = "file"
	}
	if what != "" {
		if !c.Autorename || what == "file_ancestor" {
			no(tag("conflict", "conflict", tag(what)), "conflict/"+what)
			return false
		}
		p = beside(p, b.taken)
		low, old = strings.ToLower(p), nil
	}
	b.mkdir(path.Dir(p))
	f := &slip{path: p, data: data, rev: b.bump(), id: b.id()}
	if old != nil {
		// 换内容的，还是原来那一个、原来的写法。
		f.path, f.id = old.path, old.id
	}
	b.files[low] = f
	b.note(f.path, "file")
	tell(w, 200, b.say(f))
	return true
}

// id 一直跟着那一个走，换内容、挪地方都不变。
func (b *box) id() string { b.ids++; return fmt.Sprintf("id:a4ayc_80_OEAAAAAAAA%04d", b.ids) }

func (b *box) drop(low string) {
	p := low
	if f := b.files[low]; f != nil {
		p = f.path
	} else if d := b.dirs[low]; d != "" {
		p = d
	}
	for k := range b.files {
		if k == low || strings.HasPrefix(k, low+"/") {
			delete(b.files, k)
		}
	}
	for k := range b.dirs {
		if k == low || strings.HasPrefix(k, low+"/") {
			delete(b.dirs, k)
		}
	}
	b.note(p, "deleted")
}

func (b *box) remove(w http.ResponseWriter, a ask) {
	low := strings.ToLower(a.Path)
	f, dir := b.files[low], b.dirs[low]
	switch {
	case isOdd(a.Path):
		refuse(w, "path_lookup/malformed_path", tag("path_lookup", "path_lookup", tag("malformed_path")))
		return
	case f == nil && dir == "":
		refuse(w, "path_lookup/not_found", tag("path_lookup", "path_lookup", tag("not_found")))
		return
	// 文件夹带不了版本。
	case a.ParentRev != "" && f == nil:
		refuse(w, "path_write/conflict/folder", tag("path_write", "path_write", tag("conflict", "conflict", tag("folder"))))
		return
	case a.ParentRev != "" && f.rev != a.ParentRev:
		refuse(w, "path_write/conflict/file", tag("path_write", "path_write", tag("conflict", "conflict", tag("file"))))
		return
	}
	var about map[string]any
	if f != nil {
		about = with("file", b.say(f))
	} else {
		about = with("folder", b.folder(dir))
	}
	b.drop(low)
	tell(w, 200, map[string]any{"metadata": about})
}

// below 是 p 在 top 下面的那一段，照几层数，不照几个字节：变成小写以后长短可能不一样。
func below(p, top string) string {
	parts := strings.Split(p, "/")[strings.Count(top, "/")+1:]
	return strings.TrimSuffix("/"+strings.Join(parts, "/"), "/")
}

// move 挪一个文件，或者一整夹连里面的。没有“源文件还是这一版”的条件。
func (b *box) move(w http.ResponseWriter, a ask) {
	from, to := strings.ToLower(a.From), strings.ToLower(a.To)
	f, dir := b.files[from], b.dirs[from]
	what := b.clash(a.To)
	switch {
	case isOdd(a.From) || f == nil && dir == "":
		refuse(w, "from_lookup/not_found", tag("from_lookup", "from_lookup", tag("not_found")))
		return
	case isOdd(a.To):
		refuse(w, "to/malformed_path", tag("to", "to", tag("malformed_path")))
		return
	// 只改大小写的它不会改。
	case from == to:
		refuse(w, "duplicated_or_nested_paths", tag("duplicated_or_nested_paths"))
		return
	case strings.HasPrefix(to, from+"/"):
		refuse(w, "cant_move_folder_into_itself", tag("cant_move_folder_into_itself"))
		return
	case what != "":
		if !a.Autorename || what == "file_ancestor" {
			refuse(w, "to/conflict/"+what, tag("to", "to", tag("conflict", "conflict", tag(what))))
			return
		}
		a.To = beside(a.To, b.taken)
	}
	// 里面的一样一样换到新的位置，先说没了，再说新的。
	var dirs []string
	var files []*slip
	for low, p := range b.dirs {
		if low == from || strings.HasPrefix(low, from+"/") {
			dirs = append(dirs, a.To+below(p, from))
		}
	}
	for low, one := range b.files {
		if low == from || strings.HasPrefix(low, from+"/") {
			files = append(files, &slip{path: a.To + below(one.path, from), id: one.id, data: one.data})
		}
	}
	slices.Sort(dirs)
	slices.SortFunc(files, func(x, y *slip) int { return strings.Compare(x.path, y.path) })
	b.drop(from)
	b.mkdir(path.Dir(a.To))
	for _, p := range dirs {
		b.mkdir(p)
	}
	for _, one := range files {
		one.rev = b.bump()
		b.files[strings.ToLower(one.path)] = one
		b.note(one.path, "file")
	}
	if f != nil {
		tell(w, 200, map[string]any{"metadata": with("file", b.say(files[0]))})
		return
	}
	tell(w, 200, map[string]any{"metadata": with("folder", b.folder(a.To))})
}
