// Package disk 把小东西存成文件：先写到旁边再换上去，断电也不会留下半个文件。
package disk

import (
	"encoding/json"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// Write 换掉一个文件的内容。文件夹没有就建。
func Write(path string, data []byte) error {
	folder := filepath.Dir(path)
	if err := os.MkdirAll(folder, 0o700); err != nil {
		return err
	}
	file, err := os.CreateTemp(folder, ".tmp-*")
	if err != nil {
		return err
	}
	defer os.Remove(file.Name())
	if _, err = file.Write(data); err == nil {
		err = file.Sync()
	}
	if shut := file.Close(); err == nil {
		err = shut
	}
	if err != nil {
		return err
	}
	return os.Rename(file.Name(), path)
}

// Save 存成 JSON。
func Save(path string, value any) error {
	data, err := json.MarshalIndent(value, "", "  ")
	if err != nil {
		return err
	}
	return Write(path, append(data, '\n'))
}

// ErrGarbled 是文件还在，里面写的读不懂了。
var ErrGarbled = errors.New("读不懂")

// Load 读出 JSON，文件还没有时 value 不变。
func Load(path string, value any) error {
	data, err := os.ReadFile(path)
	if errors.Is(err, fs.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	if err := json.Unmarshal(data, value); err != nil {
		return fmt.Errorf("%s %w：%v", filepath.Base(path), ErrGarbled, err)
	}
	return nil
}

// spoiled 接在读不懂的文件名后面，再后面是什么时候发现的。
const spoiled = ".坏了-"

// Rescue 和 Load 一样，不过读不懂的改个名字留着，当成还没有，别让一个文件坏了就整个起不来。
func Rescue[T any](path string, value *T) error {
	// 先往空的里读一遍：读到一半才出错的，前半截会留在 value 里。
	err := Load(path, new(T))
	if err == nil {
		return Load(path, value)
	}
	if !errors.Is(err, ErrGarbled) {
		return err
	}
	return os.Rename(path, path+spoiled+time.Now().UTC().Format("20060102-150405"))
}

// Kept 是改了名留着的一个文件。Was 是它原来的名字。
type Kept struct{ Name, Was string }

// Spoiled 是文件夹里读不懂、改了名留着的那几个。
func Spoiled(folder string) []Kept {
	var out []Kept
	entries, _ := os.ReadDir(folder)
	for _, it := range entries {
		if was, _, found := strings.Cut(it.Name(), spoiled); found {
			out = append(out, Kept{it.Name(), was})
		}
	}
	return out
}
