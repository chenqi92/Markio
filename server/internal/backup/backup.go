// Package backup 把文档库和服务端自己的东西整个抄成一个 zip，能查好没好，能放回去。
//
// 里面是 `docs/…`、`data/…`、最后一份 `manifest.json` 记着每个文件的大小和指纹。登录密码、设备和密钥这些
// 平常不放进去；设了口令就锁进 `secrets.sealed`，没有口令打不开。
package backup

import (
	"archive/zip"
	"bytes"
	"compress/flate"
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path"
	"path/filepath"
	"slices"
	"strings"
	"time"
	"unicode/utf8"
)

const (
	docs         = "docs/"
	data         = "data/"
	manifestName = "manifest.json"
	sealedName   = "secrets.sealed"
	// books 是公开的名单，里面指着 public 里的内容，要先读它。
	books = "shelf.json"
	// small 是整个读进内存的最大一份，读完看它中途变没变。
	small = 16 << 20
)

// secretFiles 是带着密码和密钥的几份。读不懂、改了名留着的也算。
var secretFiles = []string{"keys.json", "secrets.json"}

func isSecret(name string) bool {
	return slices.ContainsFunc(secretFiles, func(it string) bool { return strings.HasPrefix(name, it) })
}

// Source 是要抄什么。
type Source struct {
	Docs *os.Root
	// Data 是服务端自己的文件夹。
	Data    string
	Version string
	// Hold 让公开过的内容先别清，抄完了叫一声返回的那个。
	Hold func() (release func())
	// Seal 是空的就不带密码和密钥。
	Seal *Seal
}

// Entry 是名单里的一份。
type Entry struct {
	Name string    `json:"name"`
	Size int64     `json:"size"`
	Sum  string    `json:"sha256"`
	Time time.Time `json:"time"`
}

// manifest 是整个备份的名单，写在最后：没有它就是没抄完。
type manifest struct {
	Format  int       `json:"format"`
	Made    time.Time `json:"made"`
	Version string    `json:"version"`
	Files   []Entry   `json:"files"`
	// Missed 是没读到的，Moving 是抄的时候正好有人在改的大文件。
	Missed []string `json:"missed,omitempty"`
	Moving []string `json:"moving,omitempty"`
}

// Summary 是一份备份里有什么。
type Summary struct {
	Made    time.Time
	Version string
	Docs    int
	Data    int
	// Bytes 是没压缩时有多大。
	Bytes int64
	// IsSealed 是里面锁着密码和密钥。
	IsSealed bool
	Missed   []string
	Moving   []string
	// Torn 是抄之前就坏了、少了的几份公开的内容。
	Torn int
}

type writer struct {
	zip  *zip.Writer
	list manifest
}

// Write 抄一份，边抄边写。返回错的就是没抄完，写出去的那半截不能用。
func Write(ctx context.Context, to io.Writer, from Source) (Summary, error) {
	if from.Hold != nil {
		defer from.Hold()()
	}
	w := &writer{zip: zip.NewWriter(to), list: manifest{Format: 1, Made: time.Now().UTC().Truncate(time.Second), Version: from.Version}}
	w.zip.RegisterCompressor(zip.Deflate, func(out io.Writer) (io.WriteCloser, error) { return flate.NewWriter(out, flate.BestSpeed) })
	own, err := os.OpenRoot(from.Data)
	if err != nil {
		return Summary{}, err
	}
	defer own.Close()
	// 名单先读好，里面指着的内容这时候一定都在，抄的时候又不会清。
	shelf, err := own.ReadFile(books)
	if err != nil && !errors.Is(err, fs.ErrNotExist) {
		return Summary{}, err
	}
	hasShelf := err == nil
	if err := w.tree(ctx, from.Docs, docs, func(name string) bool { return strings.HasPrefix(path.Base(name), ".markio-tmp-") }); err != nil {
		return Summary{}, err
	}
	secrets := map[string]sealedFile{}
	err = w.tree(ctx, own, data, func(name string) bool {
		if isSecret(name) {
			if raw, err := own.ReadFile(name); err == nil {
				secrets[name] = sealedFile{Data: raw}
			}
			return true
		}
		return name == books || strings.HasPrefix(path.Base(name), ".tmp-")
	})
	if err == nil && hasShelf {
		err = w.add(data+books, time.Now(), bytes.NewReader(shelf), false)
	}
	if err == nil && from.Seal != nil {
		var locked []byte
		if locked, err = from.Seal.lock(secrets); err == nil {
			err = w.add(sealedName, time.Now(), bytes.NewReader(locked), false)
		}
	}
	if err != nil {
		return Summary{}, err
	}
	list, err := json.Marshal(w.list)
	if err != nil {
		return Summary{}, err
	}
	last, err := w.zip.CreateHeader(&zip.FileHeader{Name: manifestName, Method: zip.Deflate, Modified: w.list.Made})
	if err == nil {
		_, err = last.Write(list)
	}
	if err == nil {
		err = w.zip.Close()
	}
	return w.list.summary(), err
}

func (m *manifest) summary() Summary {
	out := Summary{Made: m.Made, Version: m.Version, Missed: m.Missed, Moving: m.Moving}
	for _, it := range m.Files {
		out.Bytes += it.Size
		switch {
		case strings.HasPrefix(it.Name, docs):
			out.Docs++
		case strings.HasPrefix(it.Name, data):
			out.Data++
		case it.Name == sealedName:
			out.IsSealed = true
		}
	}
	return out
}

// tree 抄一整个文件夹。哪一份读不到就记下来，不连累别的；链接不跟。
func (w *writer) tree(ctx context.Context, root *os.Root, prefix string, isLeft func(string) bool) error {
	return fs.WalkDir(root.FS(), ".", func(at string, entry fs.DirEntry, err error) error {
		if ctx.Err() != nil {
			return ctx.Err()
		}
		switch {
		case errors.Is(err, fs.ErrNotExist) && at != ".":
			return nil
		case err != nil && at == ".":
			return err
		case err != nil:
			w.list.Missed = append(w.list.Missed, shown(prefix+at))
			return fs.SkipDir
		case at == "." || isLeft(at):
			return nil
		case !utf8.ValidString(at) || strings.Contains(at, `\`):
			w.list.Missed = append(w.list.Missed, shown(prefix+at))
			if entry.IsDir() {
				return fs.SkipDir
			}
			return nil
		case entry.IsDir():
			// 空的文件夹也要在。
			if inside, err := fs.ReadDir(root.FS(), at); err == nil && len(inside) == 0 {
				_, err = w.zip.Create(prefix + at + "/")
				return err
			}
			return nil
		case !entry.Type().IsRegular():
			w.list.Missed = append(w.list.Missed, prefix+at)
			return nil
		}
		return w.file(root, at, prefix+at)
	})
}

// shown 是能写进名单的名字，认不出编码的字换掉。
func shown(name string) string { return strings.ToValidUTF8(name, "�") }

func (w *writer) file(root *os.Root, at, name string) error {
	for try := 0; ; try++ {
		file, err := root.Open(at)
		if errors.Is(err, fs.ErrNotExist) {
			return nil
		}
		if err != nil {
			w.list.Missed = append(w.list.Missed, name)
			return nil
		}
		before, err := file.Stat()
		if err != nil {
			file.Close()
			w.list.Missed = append(w.list.Missed, name)
			return nil
		}
		// 小的先读完，看它没变过才写；有人正在改就再读一遍。
		if before.Size() <= small {
			body, err := io.ReadAll(file)
			after, again := file.Stat()
			file.Close()
			if err != nil || again != nil {
				w.list.Missed = append(w.list.Missed, name)
				return nil
			}
			isSame := after.Size() == before.Size() && after.ModTime().Equal(before.ModTime()) && int64(len(body)) == before.Size()
			if !isSame && try < 3 {
				time.Sleep(50 * time.Millisecond)
				continue
			}
			if !isSame {
				w.list.Moving = append(w.list.Moving, name)
			}
			return w.add(name, before.ModTime(), bytes.NewReader(body), isPacked(at))
		}
		err = w.add(name, before.ModTime(), file, isPacked(at))
		if after, again := file.Stat(); err == nil && (again != nil || after.Size() != before.Size() || !after.ModTime().Equal(before.ModTime())) {
			w.list.Moving = append(w.list.Moving, name)
		}
		file.Close()
		return err
	}
}

// isPacked 是本来就压过的，再压只是白费力气。
func isPacked(name string) bool {
	switch strings.ToLower(path.Ext(name)) {
	case ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".heic", ".mp3", ".m4a", ".flac", ".mp4", ".mov", ".mkv", ".zip", ".gz", ".7z", ".rar", ".pdf", ".docx", ".xlsx", ".pptx", ".woff2":
		return true
	}
	return false
}

func (w *writer) add(name string, changed time.Time, from io.Reader, isStored bool) error {
	header := &zip.FileHeader{Name: name, Method: zip.Deflate, Modified: changed}
	if isStored {
		header.Method = zip.Store
	}
	header.SetMode(0o600)
	to, err := w.zip.CreateHeader(header)
	if err != nil {
		return err
	}
	sum := sha256.New()
	size, err := io.Copy(io.MultiWriter(to, sum), from)
	if err != nil {
		return err
	}
	w.list.Files = append(w.list.Files, Entry{Name: name, Size: size, Sum: hex.EncodeToString(sum.Sum(nil)), Time: changed.UTC()})
	return nil
}

// ---------- 存到文件夹里，留几份 ----------

const (
	nameTime = "20060102-150405"
	// mark 是放在备份文件夹里的记号。它不见了多半是那块盘没挂上，不能往空的挂载点里写。
	mark  = ".markio-备份"
	draft = ".markio-正在备份-"
)

var (
	ErrNoFolder = errors.New("没有这个文件夹，先建好")
	ErrInside   = errors.New("备份不能放在文档库和数据文件夹里面")
	ErrUnmarked = errors.New("备份的文件夹里少了记号，可能是那块盘没挂上")
)

// Copy 是存着的一份。
type Copy struct {
	Name string
	Size int64
	Time time.Time
}

func timeOf(name string) (time.Time, bool) {
	middle, isOurs := strings.CutPrefix(name, "markio-")
	middle, isZip := strings.CutSuffix(middle, ".zip")
	at, err := time.Parse(nameTime, middle)
	return at, isOurs && isZip && err == nil
}

// List 是存着的几份，新的在前。
func List(folder string) []Copy {
	entries, _ := os.ReadDir(folder)
	var out []Copy
	for _, it := range entries {
		at, ok := timeOf(it.Name())
		if info, err := it.Info(); ok && err == nil && info.Mode().IsRegular() {
			out = append(out, Copy{it.Name(), info.Size(), at})
		}
	}
	slices.SortFunc(out, func(a, b Copy) int { return b.Time.Compare(a.Time) })
	return out
}

// Prepare 看一个文件夹能不能放备份，能就留个记号。
func Prepare(folder string, docs, data string) error {
	info, err := os.Stat(folder)
	if err != nil || !info.IsDir() || !filepath.IsAbs(folder) {
		return ErrNoFolder
	}
	for _, it := range []string{docs, data} {
		if isInside(folder, it) {
			return ErrInside
		}
	}
	return os.WriteFile(filepath.Join(folder, mark), []byte("Markio 的备份放在这里。\n"), 0o600)
}

// isInside 看 folder 是不是 parent 自己或者在它里面，绕着链接走也算。
func isInside(folder, parent string) bool {
	real := func(name string) string {
		if at, err := filepath.Abs(name); err == nil {
			name = at
		}
		if at, err := filepath.EvalSymlinks(name); err == nil {
			name = at
		}
		return name
	}
	inside, err := filepath.Rel(real(parent), real(folder))
	return err == nil && filepath.IsLocal(inside)
}

// Save 存一份到文件夹里，查过没坏才算数，再清掉多出来的旧的。keep 是留几份。
func Save(ctx context.Context, from Source, folder string, keep int) (Summary, string, error) {
	if _, err := os.Stat(filepath.Join(folder, mark)); err != nil {
		return Summary{}, "", ErrUnmarked
	}
	sweepDrafts(folder)
	file, err := os.CreateTemp(folder, draft+"*")
	if err != nil {
		return Summary{}, "", err
	}
	defer os.Remove(file.Name())
	out, err := Write(ctx, file, from)
	if err == nil {
		err = file.Sync()
	}
	if shut := file.Close(); err == nil {
		err = shut
	}
	if err != nil {
		return Summary{}, "", err
	}
	if _, err := Verify(ctx, file.Name(), ""); err != nil {
		return Summary{}, "", fmt.Errorf("写完读回来对不上：%w", err)
	}
	name := "markio-" + out.Made.UTC().Format(nameTime) + ".zip"
	if err := os.Rename(file.Name(), filepath.Join(folder, name)); err != nil {
		return Summary{}, "", err
	}
	all := List(folder)
	for _, it := range all[min(len(all), max(1, keep)):] {
		if err := os.Remove(filepath.Join(folder, it.Name)); err != nil {
			return out, name, err
		}
	}
	return out, name, nil
}

// sweepDrafts 清掉上次断在半路的。
func sweepDrafts(folder string) {
	entries, _ := os.ReadDir(folder)
	for _, it := range entries {
		if info, err := it.Info(); strings.HasPrefix(it.Name(), draft) && err == nil && time.Since(info.ModTime()) > 24*time.Hour {
			_ = os.Remove(filepath.Join(folder, it.Name()))
		}
	}
}

func random() string {
	raw := make([]byte, 6)
	_, _ = rand.Read(raw)
	return hex.EncodeToString(raw)
}
