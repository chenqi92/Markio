package shelf

import (
	"errors"
	"fmt"
	"io/fs"
	"path"
	"strings"
	"unicode"
	"unicode/utf8"

	"golang.org/x/text/unicode/norm"
)

// Write 在库里新写一篇，返回放在哪里。不会盖掉已经有的：重名就在后面加编号。
func (l *Library) Write(folder, title, content string) (string, error) {
	name := fileName(title)
	if folder != "" {
		if err := l.root.MkdirAll(folder, 0o755); err != nil {
			return "", err
		}
	}
	for n := 1; n < 1000; n++ {
		at := path.Join(folder, name+".md")
		if n > 1 {
			at = path.Join(folder, fmt.Sprintf("%s %d.md", name, n))
		}
		if _, err := l.root.Lstat(at); err == nil {
			continue
		} else if !errors.Is(err, fs.ErrNotExist) {
			return "", err
		}
		// 先写到旁边再换上去，同步的人不会拿到半篇。
		draft := path.Join(folder, ".markio-tmp-"+path.Base(at))
		if err := l.root.WriteFile(draft, []byte(content), 0o644); err != nil {
			_ = l.root.Remove(draft)
			return "", err
		}
		// Link 在已经有这个名字时会失败，两个人同时写也不会盖掉谁的。不支持的硬盘退回改名。
		err := l.root.Link(draft, at)
		if errors.Is(err, fs.ErrExist) {
			_ = l.root.Remove(draft)
			continue
		}
		if err != nil {
			return at, l.root.Rename(draft, at)
		}
		return at, l.root.Remove(draft)
	}
	return "", fs.ErrExist
}

// fileName 是能在各个系统上当文件名的题目。
func fileName(title string) string {
	name := strings.Map(func(r rune) rune {
		if unicode.IsControl(r) || strings.ContainsRune(`/\:*?"<>|#^[]`, r) {
			return ' '
		}
		return r
	}, norm.NFC.String(title))
	name = strings.Trim(strings.Join(strings.Fields(name), " "), ". ？！。，")
	for len(name) > 150 {
		_, size := utf8.DecodeLastRuneInString(name)
		name = name[:len(name)-size]
	}
	if name == "" {
		return "未命名"
	}
	return name
}
