package dav

import (
	"errors"
	"io/fs"
	"net/http"
	"net/url"
	"strings"
)

var errGarbled = errors.New("看不懂的条件")

// refuses 看条件成不成立，都成立是 0。info 是空的就是还没有。
func (h *Handler) refuses(r *http.Request, name string, info fs.FileInfo) int {
	if !meets(r, info) {
		return http.StatusPreconditionFailed
	}
	switch fits, err := h.fits(r, name); {
	case err != nil:
		return http.StatusBadRequest
	case !fits:
		return http.StatusPreconditionFailed
	}
	return 0
}

// fits 看 If 头（RFC 4918 第 10.4 节）。一组括号里的要样样成立，几组里有一组成立就行。前面写了地址的，说的是那个地址上的文件，客户端搬一份盖上去的时候就靠它认那里是哪一版。
func (h *Handler) fits(r *http.Request, name string) (bool, error) {
	rest := strings.TrimSpace(strings.Join(r.Header.Values("If"), " "))
	if rest == "" {
		return true, nil
	}
	isNamed, fits, tag := rest[0] == '<', false, h.tagAt(name)
	for rest != "" {
		if rest[0] == '<' {
			address, after, found := strings.Cut(rest[1:], ">")
			if !found || !isNamed {
				return false, errGarbled
			}
			tag, rest = h.tagOver(r, address), strings.TrimSpace(after)
		}
		holds, after, err := group(rest, tag)
		if err != nil {
			return false, err
		}
		fits, rest = fits || holds, after
	}
	return fits, nil
}

// group 看开头的一组括号，返回后面剩下的。
func group(rest, tag string) (holds bool, after string, err error) {
	rest, found := strings.CutPrefix(rest, "(")
	if !found {
		return false, "", errGarbled
	}
	holds = true
	for count := 0; ; count++ {
		rest = strings.TrimSpace(rest)
		if after, found := strings.CutPrefix(rest, ")"); found && count > 0 {
			return holds, strings.TrimSpace(after), nil
		}
		isNot := len(rest) > 3 && strings.EqualFold(rest[:3], "not")
		if isNot {
			rest = strings.TrimSpace(rest[3:])
		}
		isSame := false
		switch {
		// 这里不给锁，带着锁来的都对不上。
		case strings.HasPrefix(rest, "<"):
			_, rest, found = strings.Cut(rest[1:], ">")
		case strings.HasPrefix(rest, "["):
			var one string
			one, rest, found = strings.Cut(strings.TrimPrefix(rest[1:], "W/"), `"]`)
			found = found && strings.HasPrefix(one, `"`)
			isSame = tag != "" && one+`"` == tag
		default:
			found = false
		}
		if !found {
			return false, "", errGarbled
		}
		holds = holds && isSame != isNot
	}
}

// tagAt 是一个文件现在的标记，没有这个文件是空的。
func (h *Handler) tagAt(name string) string {
	if info, err := h.stat(name); err == nil && info != nil && !info.IsDir() {
		return tagOf(info)
	}
	return ""
}

// tagOver 是一个地址上的文件现在的标记，不归这里管的是空的。
func (h *Handler) tagOver(r *http.Request, address string) string {
	it, err := url.Parse(address)
	if err != nil || it.Host != "" && it.Host != r.Host {
		return ""
	}
	name, ok := h.place(it.Path)
	if !ok {
		return ""
	}
	return h.tagAt(name)
}
