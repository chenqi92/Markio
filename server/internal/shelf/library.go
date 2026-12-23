// Package shelf 管书架：文档库里有哪些文集，哪些公开了，公开的是哪一版。
//
// 公开就是把选中的那几篇抄一份到数据文件夹里，网页只读抄出来的那一份。文档库里接着写什么，不更新就不会出现在网页上。
package shelf

import (
	"io/fs"
	"os"
	"path"
	"regexp"
	"slices"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/chenqi92/Markio/server/internal/text"
)

// Library 是文档库：一个文件夹，里面最外层的每个文件夹是一个文集。
type Library struct {
	root *os.Root
}

// File 是库里的一个文件，路径从库的根算起，用 `/` 隔开。
type File struct {
	Path string
	Size int64
	Time time.Time
}

// OpenLibrary 打开一个文件夹，没有就建。
func OpenLibrary(folder string) (*Library, error) {
	if err := os.MkdirAll(folder, 0o755); err != nil {
		return nil, err
	}
	root, err := os.OpenRoot(folder)
	if err != nil {
		return nil, err
	}
	return &Library{root}, nil
}

// Root 是库的文件夹，出不去。
func (l *Library) Root() *os.Root { return l.root }

// clash 是合不上时另存的那一份，几个平台都这样起名：`原名（冲突 设备名 2026-12-22 1405）`。
var clash = regexp.MustCompile(`.（冲突 .*）[ 0-9]*$`)

// isPrivate 是点开头的、系统留下的，和冲突副本，都不算库里的文档。
func isPrivate(name string) bool {
	return strings.HasPrefix(name, ".") || name == "@eaDir" || name == "#recycle" || name == "Thumbs.db" || name == "desktop.ini" ||
		!utf8.ValidString(name) || clash.MatchString(text.Stem(name))
}

// Files 是库里全部能用的文件，按路径排好。
func (l *Library) Files() ([]File, error) {
	var files []File
	err := fs.WalkDir(l.root.FS(), ".", func(at string, entry fs.DirEntry, err error) error {
		switch {
		case at == ".":
			return err
		case isPrivate(entry.Name()):
			if entry.IsDir() {
				return fs.SkipDir
			}
			return nil
		// 一个文件夹打不开，别的照样要列。
		case err != nil:
			if entry.IsDir() {
				return fs.SkipDir
			}
			return nil
		case !entry.Type().IsRegular():
			return nil
		}
		info, err := entry.Info()
		if err == nil {
			files = append(files, File{at, info.Size(), info.ModTime()})
		}
		return nil
	})
	slices.SortFunc(files, func(a, b File) int { return strings.Compare(a.Path, b.Path) })
	return files, err
}

func (l *Library) read(name string) ([]byte, error) { return l.root.ReadFile(name) }

// topOf 是一个文件在哪个文集里，没放进文件夹的是空的。
func topOf(file string) string {
	top, _, found := strings.Cut(file, "/")
	if !found {
		return ""
	}
	return top
}

// groupOf 是一篇在文集里的哪个小文件夹。
func groupOf(file string) string {
	folder := path.Dir(file)
	_, rest, _ := strings.Cut(folder, "/")
	if folder == "." {
		return ""
	}
	return strings.ReplaceAll(rest, "/", " › ")
}
