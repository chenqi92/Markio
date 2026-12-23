package shelf

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/disk"
	"github.com/chenqi92/Markio/server/internal/text"
)

// Article 是公开了的一篇。
type Article struct {
	// Path 是它在库里的位置。
	Path  string `json:"path"`
	Slug  string `json:"slug"`
	Title string `json:"title"`
	// Former 是以前用过的地址，打开会转到现在的。
	Former []string `json:"former,omitempty"`
	// Hash 是公开的那一版的内容。
	Hash string `json:"hash"`
	// Time 是网页上写的更新日期。
	Time  time.Time `json:"time"`
	Order *float64  `json:"order,omitempty"`
	// Links 是原文里写的目标，指到库里的哪个文件。
	Links map[string]string `json:"links,omitempty"`
}

// Asset 是跟着文章一起公开的图片和附件。
type Asset struct {
	Path   string `json:"path"`
	Hash   string `json:"hash"`
	Size   int64  `json:"size"`
	Width  int    `json:"width,omitempty"`
	Height int    `json:"height,omitempty"`
}

// Book 是一个文集公开的样子。
type Book struct {
	// Folder 是库里最外层的文件夹，没放进文件夹的那些是空的。
	Folder string `json:"folder"`
	Slug   string `json:"slug"`
	// Auto 是改过的和新写的自动公开。
	Auto bool `json:"auto,omitempty"`
	// Held 是留着不公开的几篇。
	Held     []string  `json:"held,omitempty"`
	Articles []Article `json:"articles"`
	Assets   []Asset   `json:"assets,omitempty"`
}

func (b *Book) clone() *Book {
	it := *b
	it.Held, it.Articles, it.Assets = slices.Clone(b.Held), slices.Clone(b.Articles), slices.Clone(b.Assets)
	return &it
}

// Shelf 是整个书架。
type Shelf struct {
	library *Library
	folder  string
	// changed 在公开的内容变了以后叫一声。
	changed func()

	mu    sync.RWMutex
	state state
}

type state struct {
	// Colors 是每个文集用第几种封皮颜色，定下来就不变。
	Colors map[string]int   `json:"colors"`
	Books  map[string]*Book `json:"books"`
}

// Open 读出书架。folder 是数据文件夹。
func Open(library *Library, folder string) (*Shelf, error) {
	s := &Shelf{library: library, folder: folder, state: state{map[string]int{}, map[string]*Book{}}, changed: func() {}}
	if err := disk.Load(s.file(), &s.state); err != nil {
		return nil, err
	}
	return s, nil
}

// OnChange 设好公开的内容变了以后叫谁。
func (s *Shelf) OnChange(changed func()) { s.changed = changed }

// Library 是文档库。
func (s *Shelf) Library() *Library { return s.library }

func (s *Shelf) file() string { return filepath.Join(s.folder, "shelf.json") }

func (s *Shelf) blob(hash string) string { return filepath.Join(s.folder, "public", hash[:2], hash) }

// Public 是公开了的文集，按名字排好。拿到的是抄出来的，随便看多久。
func (s *Shelf) Public() []*Book {
	s.mu.RLock()
	defer s.mu.RUnlock()
	var out []*Book
	for _, it := range s.state.Books {
		out = append(out, it.clone())
	}
	compare := byName()
	slices.SortFunc(out, func(a, b *Book) int { return compare(a.Folder, b.Folder) })
	return out
}

// Color 是一个文集用第几种封皮颜色。
func (s *Shelf) Color(folder string) int {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.state.Colors[folder]
}

// Blob 是公开的一份内容。
func (s *Shelf) Blob(hash string) (*os.File, error) {
	if len(hash) != 64 || hex.EncodeToString(mustHex(hash)) != hash {
		return nil, fs.ErrNotExist
	}
	return os.Open(s.blob(hash))
}

func mustHex(hash string) []byte {
	data, _ := hex.DecodeString(hash)
	return data
}

// Text 是公开的一篇的原文。
func (s *Shelf) Text(hash string) (string, error) {
	data, err := os.ReadFile(s.blob(hash))
	return string(data), err
}

// Volume 是库里的一个文集，不管公没公开。
type Volume struct {
	Folder string
	Color  int
	Docs   int
	// Book 是公开的样子，没公开是空的。
	Book *Book
	// Changes 是公开以后又有几篇不一样了。
	Changes int
}

// Volumes 是库里的全部文集。
func (s *Shelf) Volumes() ([]Volume, error) {
	files, err := s.library.Files()
	if err != nil {
		return nil, err
	}
	docs := map[string]int{}
	for _, file := range files {
		if text.IsDoc(file.Path) {
			docs[topOf(file.Path)]++
		}
	}
	if err := s.giveColors(docs); err != nil {
		return nil, err
	}
	var out []Volume
	for _, it := range s.Public() {
		if _, there := docs[it.Folder]; !there {
			docs[it.Folder] = 0
		}
	}
	for folder, count := range docs {
		volume := Volume{Folder: folder, Docs: count, Color: s.Color(folder), Book: s.Book(folder)}
		if volume.Book != nil {
			plan, err := s.plan(files, folder)
			if err != nil {
				return nil, err
			}
			volume.Changes = plan.Changes()
		}
		out = append(out, volume)
	}
	compare := byName()
	slices.SortFunc(out, func(a, b Volume) int { return compare(a.Folder, b.Folder) })
	return out, nil
}

// Book 是一个文集公开的样子，没公开是空的。
func (s *Shelf) Book(folder string) *Book {
	s.mu.RLock()
	defer s.mu.RUnlock()
	if it := s.state.Books[folder]; it != nil {
		return it.clone()
	}
	return nil
}

func (s *Shelf) giveColors(docs map[string]int) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	var fresh []string
	next := 0
	for _, color := range s.state.Colors {
		next = max(next, color+1)
	}
	for folder := range docs {
		if _, known := s.state.Colors[folder]; !known {
			fresh = append(fresh, folder)
		}
	}
	if len(fresh) == 0 {
		return nil
	}
	slices.SortFunc(fresh, byName())
	for i, folder := range fresh {
		s.state.Colors[folder] = next + i
	}
	return s.save()
}

// save 要在拿着锁的时候叫。
func (s *Shelf) save() error { return disk.Save(s.file(), &s.state) }

// Publish 按 plan 说的公开一个文集。
func (s *Shelf) Publish(plan *Plan) error {
	for hash, data := range plan.blobs {
		if _, err := os.Stat(s.blob(hash)); err == nil {
			continue
		}
		if err := disk.Write(s.blob(hash), data); err != nil {
			return err
		}
	}
	s.mu.Lock()
	s.state.Books[plan.Next.Folder] = plan.Next.clone()
	err := s.save()
	s.mu.Unlock()
	if err != nil {
		return err
	}
	s.changed()
	return s.sweep()
}

// Withdraw 撤下一个文集，抄出来的那一份也删掉。
func (s *Shelf) Withdraw(folder string) error {
	s.mu.Lock()
	delete(s.state.Books, folder)
	err := s.save()
	s.mu.Unlock()
	if err != nil {
		return err
	}
	s.changed()
	return s.sweep()
}

// SetAuto 改要不要自动公开。
func (s *Shelf) SetAuto(folder string, auto bool) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if it := s.state.Books[folder]; it != nil {
		it.Auto = auto
	}
	return s.save()
}

// sweep 删掉没有文集再用的内容。
func (s *Shelf) sweep() error {
	s.mu.Lock()
	defer s.mu.Unlock()
	used := map[string]bool{}
	for _, book := range s.state.Books {
		for _, it := range book.Articles {
			used[it.Hash] = true
		}
		for _, it := range book.Assets {
			used[it.Hash] = true
		}
	}
	err := filepath.WalkDir(filepath.Join(s.folder, "public"), func(at string, entry fs.DirEntry, err error) error {
		if err != nil || entry.IsDir() || used[entry.Name()] || len(entry.Name()) != 64 {
			return err
		}
		return os.Remove(at)
	})
	if errors.Is(err, fs.ErrNotExist) {
		return nil
	}
	return err
}

// Refresh 更新打开了自动公开的文集。
func (s *Shelf) Refresh() error {
	var files []File
	for _, book := range s.Public() {
		if !book.Auto {
			continue
		}
		if files == nil {
			var err error
			if files, err = s.library.Files(); err != nil {
				return err
			}
		}
		plan, err := s.plan(files, book.Folder)
		if err != nil {
			return err
		}
		// 一篇都不剩多半是磁盘没挂上，不跟着清空。
		if plan.Changes() == 0 || len(plan.Next.Articles) == 0 {
			continue
		}
		if err := s.Publish(plan); err != nil {
			return err
		}
	}
	return nil
}

func hashOf(data []byte) string {
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}
