package backup

import (
	"archive/zip"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

var (
	ErrNotBackup = errors.New("不是 Markio 的备份，或者没有抄完")
	// ErrOccupied 是要放的地方已经有东西了。
	ErrOccupied = errors.New("里面已经有东西")
)

// opened 是打开了的一份备份。
type opened struct {
	*zip.ReadCloser
	list  manifest
	files map[string]*zip.File
}

func open(name string) (*opened, error) {
	file, err := zip.OpenReader(name)
	if errors.Is(err, zip.ErrFormat) {
		return nil, ErrNotBackup
	}
	if err != nil {
		return nil, err
	}
	it := &opened{ReadCloser: file, files: map[string]*zip.File{}}
	for _, one := range file.File {
		if strings.HasSuffix(one.Name, "/") {
			continue
		}
		if it.files[one.Name] != nil {
			file.Close()
			return nil, fmt.Errorf("%w：%s 有两份", ErrNotBackup, one.Name)
		}
		it.files[one.Name] = one
	}
	last := it.files[manifestName]
	if last == nil {
		file.Close()
		return nil, ErrNotBackup
	}
	raw, err := read(last, 1<<30)
	if err == nil {
		err = json.Unmarshal(raw, &it.list)
	}
	if err != nil || it.list.Format != 1 {
		file.Close()
		return nil, ErrNotBackup
	}
	return it, nil
}

func read(from *zip.File, most int64) ([]byte, error) {
	body, err := from.Open()
	if err != nil {
		return nil, err
	}
	defer body.Close()
	return io.ReadAll(io.LimitReader(body, most))
}

// copyTo 抄出一份，边抄边对大小和指纹。
func (o *opened) copyTo(to io.Writer, it Entry) error {
	from := o.files[it.Name]
	if from == nil {
		return fmt.Errorf("少了 %s", it.Name)
	}
	body, err := from.Open()
	if err != nil {
		return fmt.Errorf("%s 坏了：%w", it.Name, err)
	}
	defer body.Close()
	sum := sha256.New()
	size, err := io.Copy(io.MultiWriter(to, sum), io.LimitReader(body, it.Size+1))
	if errors.Is(err, zip.ErrChecksum) || err == nil && (size != it.Size || hex.EncodeToString(sum.Sum(nil)) != it.Sum) {
		return fmt.Errorf("%s 坏了", it.Name)
	}
	return err
}

// place 是一份该放到哪里，名字不对劲的不要。
func (it Entry) place() (folder, name string, err error) {
	for _, prefix := range []string{docs, data} {
		if rest, found := strings.CutPrefix(it.Name, prefix); found && filepath.IsLocal(filepath.FromSlash(rest)) && path.Clean(rest) == rest && !strings.Contains(rest, `\`) {
			return prefix, rest, nil
		}
	}
	return "", "", fmt.Errorf("%w：不认识 %q", ErrNotBackup, it.Name)
}

// Verify 把一份备份从头读到尾，和名单对一遍。给了口令就试试打不打得开锁着的那一份。
func Verify(ctx context.Context, name, passphrase string) (Summary, error) {
	it, err := open(name)
	if err != nil {
		return Summary{}, err
	}
	defer it.Close()
	return it.verify(ctx, passphrase)
}

func (o *opened) verify(ctx context.Context, passphrase string) (Summary, error) {
	listed := map[string]Entry{manifestName: {}}
	for _, it := range o.list.Files {
		if ctx.Err() != nil {
			return Summary{}, ctx.Err()
		}
		if _, isTwice := listed[it.Name]; isTwice {
			return Summary{}, fmt.Errorf("%w：%s 记了两次", ErrNotBackup, it.Name)
		}
		listed[it.Name] = it
		if it.Name != sealedName {
			if _, _, err := it.place(); err != nil {
				return Summary{}, err
			}
		}
		if err := o.copyTo(io.Discard, it); err != nil {
			return Summary{}, err
		}
	}
	for name := range o.files {
		if _, known := listed[name]; !known {
			return Summary{}, fmt.Errorf("%w：多了 %s", ErrNotBackup, name)
		}
	}
	out := o.list.summary()
	// 公开的名单里指着的内容，都在不在。
	if shelf := o.files[data+books]; shelf != nil {
		raw, err := read(shelf, 1<<30)
		if err != nil {
			return Summary{}, err
		}
		var state struct {
			Books map[string]struct {
				Articles, Assets []struct {
					Hash string `json:"hash"`
				}
			} `json:"books"`
		}
		if json.Unmarshal(raw, &state) == nil {
			for _, book := range state.Books {
				for _, one := range slices.Concat(book.Articles, book.Assets) {
					if len(one.Hash) != 64 || listed[data+"public/"+one.Hash[:2]+"/"+one.Hash].Sum != one.Hash {
						out.Torn++
					}
				}
			}
		}
	}
	if out.IsSealed && passphrase != "" {
		raw, err := read(o.files[sealedName], 1<<30)
		if err == nil {
			_, err = unlock(raw, passphrase)
		}
		if err != nil {
			return Summary{}, err
		}
	}
	return out, nil
}

// Goal 是放回到哪里。
type Goal struct {
	Docs, Data string
	// Passphrase 是锁着密码和密钥的口令，空的就不放回那几样。
	Passphrase string
	// Replace 是那里有东西时，先整个挪到旁边再放。
	Replace bool
}

// Restored 是放回去以后的样子。
type Restored struct {
	Summary
	// HasSecrets 是密码和密钥也放回去了。
	HasSecrets bool
	// Moved 是原来的东西挪到了哪里。
	Moved []string
}

func isEmpty(folder string) bool {
	entries, err := os.ReadDir(folder)
	return errors.Is(err, os.ErrNotExist) || err == nil && len(entries) == 0
}

// Restore 先整份查一遍，再放回去。那里已经有东西的，不说清楚就不动。
func Restore(ctx context.Context, name string, to Goal) (Restored, error) {
	it, err := open(name)
	if err != nil {
		return Restored{}, err
	}
	defer it.Close()
	out := Restored{}
	if out.Summary, err = it.verify(ctx, to.Passphrase); err != nil {
		return Restored{}, err
	}
	folders := []struct{ prefix, at string }{{docs, to.Docs}, {data, to.Data}}
	var full []string
	for _, one := range folders {
		if !isEmpty(one.at) {
			full = append(full, one.at)
		}
	}
	if len(full) > 0 && !to.Replace {
		return Restored{}, fmt.Errorf("%s %w", strings.Join(full, " 和 "), ErrOccupied)
	}
	// 没放成就把原来的挪回来。
	var undo []func()
	fail := func(err error) (Restored, error) {
		for _, back := range slices.Backward(undo) {
			back()
		}
		return Restored{}, err
	}
	for _, one := range folders {
		if slices.Contains(full, one.at) {
			aside := strings.TrimRight(one.at, `/\`) + ".原来的-" + time.Now().UTC().Format(nameTime)
			if err := os.Rename(one.at, aside); err != nil {
				return fail(fmt.Errorf("原来的挪不开，请自己先挪走：%w", err))
			}
			out.Moved = append(out.Moved, aside)
			undo = append(undo, func() { _ = os.RemoveAll(one.at); _ = os.Rename(aside, one.at) })
		}
		if err := it.extract(ctx, one.prefix, one.at, to.Passphrase, &out); err != nil {
			return fail(err)
		}
	}
	return out, nil
}

// extract 先放进里面的一个小文件夹，全好了再一起挪上来，断在半路看得出来。
func (o *opened) extract(ctx context.Context, prefix, folder, passphrase string, out *Restored) error {
	files, folders := os.FileMode(0o644), os.FileMode(0o755)
	if prefix == data {
		files, folders = 0o600, 0o700
	}
	if err := os.MkdirAll(folder, folders); err != nil {
		return err
	}
	name := ".正在放回-" + random()
	temporary := filepath.Join(folder, name)
	if err := os.Mkdir(temporary, folders); err != nil {
		return err
	}
	defer os.RemoveAll(temporary)
	root, err := os.OpenRoot(temporary)
	if err != nil {
		return err
	}
	defer root.Close()
	put := func(at string, changed time.Time, how func(io.Writer) error) error {
		if err := root.MkdirAll(path.Dir(at), folders); err != nil {
			return err
		}
		file, err := root.OpenFile(at, os.O_WRONLY|os.O_CREATE|os.O_EXCL, files)
		if err != nil {
			return err
		}
		err = how(file)
		if shut := file.Close(); err == nil {
			err = shut
		}
		if err == nil && !changed.IsZero() {
			// 同步靠时间认文件，日子要和原来一点不差。
			err = root.Chtimes(at, changed, changed)
		}
		return err
	}
	for _, one := range o.list.Files {
		if ctx.Err() != nil {
			return ctx.Err()
		}
		if one.Name == sealedName {
			continue
		}
		in, at, err := one.place()
		if err != nil {
			return err
		}
		if in != prefix {
			continue
		}
		if err := put(at, one.Time, func(to io.Writer) error { return o.copyTo(to, one) }); err != nil {
			return err
		}
	}
	for _, one := range o.File {
		if at, found := strings.CutPrefix(one.Name, prefix); found && strings.HasSuffix(at, "/") && filepath.IsLocal(filepath.FromSlash(at)) {
			if err := root.MkdirAll(strings.TrimSuffix(at, "/"), folders); err != nil {
				return err
			}
		}
	}
	if prefix == data && passphrase != "" && o.files[sealedName] != nil {
		raw, err := read(o.files[sealedName], 1<<30)
		if err != nil {
			return err
		}
		secrets, err := unlock(raw, passphrase)
		if err != nil {
			return err
		}
		for name, one := range secrets {
			if !isSecret(name) || path.Base(name) != name || !filepath.IsLocal(name) {
				return fmt.Errorf("%w：不认识 %q", ErrNotBackup, name)
			}
			if err := put(name, time.Time{}, func(to io.Writer) error { _, err := to.Write(one.Data); return err }); err != nil {
				return err
			}
		}
		out.HasSecrets = true
	}
	entries, err := os.ReadDir(temporary)
	if err != nil {
		return err
	}
	for _, it := range entries {
		if err := os.Rename(filepath.Join(temporary, it.Name()), filepath.Join(folder, it.Name())); err != nil {
			return err
		}
	}
	return nil
}
