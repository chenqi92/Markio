package shelf

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io/fs"
	"log"
	"maps"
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
	Time time.Time `json:"time"`
	// Day 是作者自己写的那一天，2026-12-01 这样，在哪个时区都原样显示。
	Day   string   `json:"day,omitempty"`
	Order *float64 `json:"order,omitempty"`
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
	// Few 是只给几个人看，别人不知道有这一本。
	Few bool `json:"few,omitempty"`
	// Held 是留着不公开的几篇。
	Held []string `json:"held,omitempty"`
	// Marks 是留着的几篇各自的指纹，改了名、挪了地方照样认得出来。
	Marks    map[string][]uint32 `json:"marks,omitempty"`
	Articles []Article           `json:"articles"`
	Assets   []Asset             `json:"assets,omitempty"`
}

func (b *Book) clone() *Book {
	it := *b
	it.Held, it.Marks, it.Articles, it.Assets = slices.Clone(b.Held), maps.Clone(b.Marks), slices.Clone(b.Articles), slices.Clone(b.Assets)
	return &it
}

// Shelf 是整个书架。
type Shelf struct {
	library *Library
	folder  string
	// changed 在公开的内容变了以后叫一声。
	changed func()

	// work 让公开、收回和自动更新一次只做一样，不会把别人刚写好的当成没人用的清掉。
	work sync.Mutex

	mu    sync.RWMutex
	state state
	// torn 是公开的那几份里坏了、少了的。
	torn map[string]bool
	// seen 是上一趟自动更新时的文件名单，没变就整趟跳过。
	seen []File
	// version 在名单换过一次后加一，volumes 是算好的全部文集，两样都没变就不用再读一遍文件。
	version int
	volumes *counted
	// pins 是有几处正在抄整个数据文件夹，这时候不能清没人用的内容。
	pins int
}

// counted 是算好的一次文集。
type counted struct {
	files   []File
	version int
	out     []Volume
}

type state struct {
	// Colors 是每个文集用第几种封皮颜色，定下来就不变。
	Colors map[string]int   `json:"colors"`
	Books  map[string]*Book `json:"books"`
}

// Open 读出书架。folder 是数据文件夹。
func Open(library *Library, folder string) (*Shelf, error) {
	s := &Shelf{library: library, folder: folder, state: state{map[string]int{}, map[string]*Book{}}, changed: func() {}}
	if err := disk.Rescue(s.file(), &s.state); err != nil {
		return nil, err
	}
	if s.state.Colors == nil {
		s.state.Colors = map[string]int{}
	}
	if s.state.Books == nil {
		s.state.Books = map[string]*Book{}
	}
	maps.DeleteFunc(s.state.Books, func(_ string, it *Book) bool { return it == nil })
	// 后来才留给网站自己用的地址，以前公开的可能正叫这个。
	for folder, it := range s.state.Books {
		if slices.Contains(reserved, it.Slug) {
			it.Slug = s.bookSlug(folder)
		}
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

var errTorn = errors.New("公开的那一份坏了")

// Text 是公开的一篇的原文。
func (s *Shelf) Text(hash string) (string, error) {
	data, err := os.ReadFile(s.blob(hash))
	if err == nil && hashOf(data) != hash {
		err = errTorn
	}
	return string(data), err
}

func (s *Shelf) isTorn(hash string) bool {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.torn[hash]
}

// forget 让下一趟自动更新从头看一遍。
func (s *Shelf) forget() {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.seen = nil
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

// count 是每个文集里有几篇。公开了的文集就算一篇都不剩也在里面。
func (s *Shelf) count(files []File) map[string]int {
	docs := map[string]int{}
	for _, it := range s.Public() {
		docs[it.Folder] = 0
	}
	for _, file := range files {
		if text.IsDoc(file.Path) {
			docs[topOf(file.Path)]++
		}
	}
	return docs
}

// Folders 是全部文集的文件夹名，不读文件的内容。没放进文件夹的那些不算。
func (s *Shelf) Folders() ([]string, error) {
	files, err := s.library.Files()
	if err != nil {
		return nil, err
	}
	docs := s.count(files)
	delete(docs, "")
	return slices.SortedFunc(maps.Keys(docs), byName()), nil
}

// Volumes 是库里的全部文集。
func (s *Shelf) Volumes() ([]Volume, error) {
	files, err := s.library.Files()
	if err != nil {
		return nil, err
	}
	docs := s.count(files)
	if err := s.giveColors(docs); err != nil {
		return nil, err
	}
	s.mu.RLock()
	version, known := s.version, s.volumes
	s.mu.RUnlock()
	if known != nil && known.version == version && slices.EqualFunc(known.files, files, File.isSame) {
		return slices.Clone(known.out), nil
	}
	var out []Volume
	isWhole := true
	for folder, count := range docs {
		volume := Volume{Folder: folder, Docs: count, Color: s.Color(folder), Book: s.Book(folder)}
		if volume.Book != nil {
			plan, err := s.plan(files, folder)
			if err != nil {
				return nil, err
			}
			volume.Changes = plan.Changes()
			isWhole = isWhole && !plan.isPartial
		}
		out = append(out, volume)
	}
	compare := byName()
	slices.SortFunc(out, func(a, b Volume) int { return compare(a.Folder, b.Folder) })
	if isWhole {
		s.mu.Lock()
		s.volumes = &counted{files, version, slices.Clone(out)}
		s.mu.Unlock()
	}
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
func (s *Shelf) save() error {
	s.version++
	return disk.Save(s.file(), &s.state)
}

// put 换上一个文集公开的样子，空的是收回。没存成的话手上的也不变，不然看着没有改动，网页就一直停在旧的。
func (s *Shelf) put(folder string, next *Book) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	was := maps.Clone(s.state.Books)
	if next != nil {
		s.state.Books[folder] = next
	} else {
		delete(s.state.Books, folder)
	}
	err := s.save()
	if err != nil {
		s.state.Books = was
	}
	return err
}

// Publish 按 plan 说的公开一个文集。
func (s *Shelf) Publish(plan *Plan) error {
	s.work.Lock()
	defer s.work.Unlock()
	// 计划是刚才做的，这中间库里可能又变了，下一趟要重新看。
	s.forget()
	return s.publish(plan)
}

// publish 要在拿着 work 的时候叫。
func (s *Shelf) publish(plan *Plan) error {
	next := plan.Next.clone()
	if s.Book(next.Folder) == nil {
		// 做计划的时候还空着的地址，现在可能给了别的文集。
		next.Slug = s.bookSlug(next.Folder)
	}
	for hash, data := range plan.blobs {
		if _, err := os.Stat(s.blob(hash)); err == nil && !s.isTorn(hash) {
			continue
		}
		if err := disk.Write(s.blob(hash), data); err != nil {
			return err
		}
	}
	if err := s.put(next.Folder, next); err != nil {
		return err
	}
	s.changed()
	return s.sweep()
}

// Withdraw 撤下一个文集，抄出来的那一份也删掉。
func (s *Shelf) Withdraw(folder string) error {
	s.work.Lock()
	defer s.work.Unlock()
	if err := s.put(folder, nil); err != nil {
		return err
	}
	s.changed()
	return s.sweep()
}

// Set 改要不要自动公开、给谁看，公开的内容不动。没公开的不用改。
func (s *Shelf) Set(folder string, auto, few bool) error {
	s.work.Lock()
	defer s.work.Unlock()
	next := s.Book(folder)
	if next == nil || next.Auto == auto && next.Few == few {
		return nil
	}
	next.Auto, next.Few = auto, few
	s.forget()
	if err := s.put(folder, next); err != nil {
		return err
	}
	s.changed()
	return nil
}

// Pin 让公开过的内容先都留着，好让人整个抄走。抄完了叫一声返回的那个。
func (s *Shelf) Pin() (release func()) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.pins++
	return sync.OnceFunc(func() {
		s.mu.Lock()
		s.pins--
		s.mu.Unlock()
		if err := s.sweep(); err != nil {
			log.Print("没人用的内容没清完：", err)
		}
	})
}

// sweep 删掉没有文集再用的内容。
func (s *Shelf) sweep() error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.pins > 0 {
		return nil
	}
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

// Refresh 更新打开了自动公开的文集。文件的名单、大小和时间都没变就什么也不读。
func (s *Shelf) Refresh() error {
	books := slices.DeleteFunc(s.Public(), func(it *Book) bool { return !it.Auto })
	if len(books) == 0 {
		return nil
	}
	files, err := s.library.Files()
	if err != nil {
		return err
	}
	s.mu.Lock()
	isSame := s.seen != nil && slices.EqualFunc(s.seen, files, File.isSame)
	s.seen = files
	s.mu.Unlock()
	if isSame {
		return nil
	}
	isWhole := true
	for _, book := range books {
		done, err := s.renew(files, book.Folder)
		if err != nil {
			s.forget()
			return err
		}
		isWhole = isWhole && done
	}
	if !isWhole {
		s.forget()
	}
	return nil
}

// renew 更新一个文集，有没读到的返回 false。做计划和公开之间不能插进别的：站主刚收回的、刚去掉的，不能又放出去。
func (s *Shelf) renew(files []File, folder string) (bool, error) {
	s.work.Lock()
	defer s.work.Unlock()
	s.mu.RLock()
	isOld := s.seen == nil
	s.mu.RUnlock()
	if book := s.Book(folder); isOld || book == nil || !book.Auto {
		return true, nil
	}
	plan, err := s.plan(files, folder)
	if err != nil {
		return false, err
	}
	// 一篇都不剩多半是磁盘没挂上，不跟着清空。
	if plan.Changes() == 0 || len(plan.Next.Articles) == 0 {
		return !plan.isPartial, s.keepHeld(plan.Next)
	}
	return !plan.isPartial, s.publish(plan)
}

// keepHeld 只记下留着的是哪几篇、现在什么样，公开的不动。
func (s *Shelf) keepHeld(next *Book) error {
	book := s.Book(next.Folder)
	if book == nil || slices.Equal(book.Held, next.Held) && maps.EqualFunc(book.Marks, next.Marks, slices.Equal[[]uint32]) {
		return nil
	}
	book = book.clone()
	book.Held, book.Marks = next.Held, next.Marks
	return s.put(next.Folder, book)
}

func hashOf(data []byte) string {
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}
