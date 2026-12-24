package backup

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"
)

const passphrase = "备份用的口令要长一点"

type place struct {
	t          *testing.T
	docs, data string
	root       *os.Root
}

func write(t *testing.T, at, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(at), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(at, []byte(content), 0o600); err != nil {
		t.Fatal(err)
	}
}

func hashOf(content string) string {
	sum := sha256.Sum256([]byte(content))
	return hex.EncodeToString(sum[:])
}

func setup(t *testing.T) *place {
	folder := t.TempDir()
	p := &place{t: t, docs: filepath.Join(folder, "docs"), data: filepath.Join(folder, "data")}
	write(t, filepath.Join(p.docs, "茶", "水.md"), "# 水\n\n八十五度。\n")
	write(t, filepath.Join(p.docs, "茶", "图.png"), "不是真的图")
	write(t, filepath.Join(p.docs, ".markio", "回收站", "20261201-080000", "旧的.md"), "删掉的")
	write(t, filepath.Join(p.docs, ".markio-tmp-abc"), "传了一半")
	_ = os.MkdirAll(filepath.Join(p.docs, "空的"), 0o755)
	old := time.Date(2026, 11, 2, 3, 4, 5, 678901234, time.UTC)
	if err := os.Chtimes(filepath.Join(p.docs, "茶", "水.md"), old, old); err != nil {
		t.Fatal(err)
	}
	hash := hashOf("公开的那一版")
	write(t, filepath.Join(p.data, "public", hash[:2], hash), "公开的那一版")
	write(t, filepath.Join(p.data, "shelf.json"), `{"books":{"茶":{"articles":[{"hash":"`+hash+`"}]}}}`)
	write(t, filepath.Join(p.data, "talk", "abc.json"), `{"id":"abc"}`)
	write(t, filepath.Join(p.data, "settings.json"), `{"name":"茶馆"}`)
	write(t, filepath.Join(p.data, "keys.json"), `{"password":"登录密码算出来的"}`)
	write(t, filepath.Join(p.data, "secrets.json"), `{"model":"sk-synthetic"}`)
	write(t, filepath.Join(p.data, "secrets.json.坏了-20261201-000000"), `{"model":"sk-synthetic-old"`)
	write(t, filepath.Join(p.data, ".tmp-1"), "写了一半")
	root, err := os.OpenRoot(p.docs)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { root.Close() })
	p.root = root
	return p
}

func (p *place) source(seal *Seal) Source {
	return Source{Docs: p.root, Data: p.data, Version: "测试", Seal: seal}
}

func (p *place) save(seal *Seal) string {
	p.t.Helper()
	at := filepath.Join(p.t.TempDir(), "备份.zip")
	file, err := os.Create(at)
	if err != nil {
		p.t.Fatal(err)
	}
	defer file.Close()
	if _, err := Write(context.Background(), file, p.source(seal)); err != nil {
		p.t.Fatal(err)
	}
	return at
}

func names(t *testing.T, at string) (out []string) {
	t.Helper()
	file, err := zip.OpenReader(at)
	if err != nil {
		t.Fatal(err)
	}
	defer file.Close()
	for _, it := range file.File {
		out = append(out, it.Name)
	}
	slices.Sort(out)
	return out
}

func Test抄走再放回来一模一样(t *testing.T) {
	p := setup(t)
	seal, err := NewSeal(passphrase)
	if err != nil {
		t.Fatal(err)
	}
	at := p.save(&seal)
	got, err := Verify(context.Background(), at, passphrase)
	if err != nil || got.Docs != 3 || got.Data != 4 || !got.IsSealed || got.Torn != 0 || len(got.Missed) != 0 {
		t.Fatalf("查出来是 %+v %v", got, err)
	}
	to := Goal{Docs: filepath.Join(t.TempDir(), "新", "docs"), Data: filepath.Join(t.TempDir(), "data"), Passphrase: passphrase}
	done, err := Restore(context.Background(), at, to)
	if err != nil || !done.HasSecrets || len(done.Moved) != 0 {
		t.Fatalf("放回去：%+v %v", done, err)
	}
	for from, goal := range map[string]string{p.docs: to.Docs, p.data: to.Data} {
		_ = filepath.WalkDir(from, func(name string, entry os.DirEntry, err error) error {
			rest, _ := filepath.Rel(from, name)
			if strings.Contains(rest, "tmp-") {
				if _, err := os.Stat(filepath.Join(goal, rest)); err == nil {
					t.Errorf("%s 也抄了", rest)
				}
				return nil
			}
			was, _ := os.Stat(name)
			now, err := os.Stat(filepath.Join(goal, rest))
			if err != nil {
				t.Errorf("少了 %s", rest)
				return nil
			}
			if entry.IsDir() {
				return nil
			}
			one, _ := os.ReadFile(name)
			two, _ := os.ReadFile(filepath.Join(goal, rest))
			if !bytes.Equal(one, two) {
				t.Errorf("%s 不一样", rest)
			}
			// 日子差一点，每台设备都会当成改过了重新下一遍。
			if from == p.docs && !was.ModTime().Equal(now.ModTime()) {
				t.Errorf("%s 的日子是 %v，应是 %v", rest, now.ModTime(), was.ModTime())
			}
			return nil
		})
		left, _ := filepath.Glob(filepath.Join(goal, ".正在放回-*"))
		if len(left) != 0 {
			t.Error("半路用的文件夹还在")
		}
	}
}

func Test没有口令就不带密码(t *testing.T) {
	p := setup(t)
	at := p.save(nil)
	for _, it := range names(t, at) {
		if strings.Contains(it, "keys.json") || strings.Contains(it, "secrets") {
			t.Errorf("带了 %s", it)
		}
	}
	raw, _ := os.ReadFile(at)
	seal, _ := NewSeal(passphrase)
	locked, _ := os.ReadFile(p.save(&seal))
	for _, secret := range []string{"sk-synthetic", "登录密码算出来的", passphrase} {
		if bytes.Contains(raw, []byte(secret)) || bytes.Contains(locked, []byte(secret)) {
			t.Errorf("看得见 %s", secret)
		}
	}
	done, err := Restore(context.Background(), at, Goal{Docs: filepath.Join(t.TempDir(), "a"), Data: filepath.Join(t.TempDir(), "b")})
	if err != nil || done.HasSecrets || done.IsSealed {
		t.Errorf("%+v %v", done, err)
	}
	if _, err := NewSeal("太短了"); err != ErrShort {
		t.Error(err)
	}
	if _, err := Verify(context.Background(), p.save(&seal), "不是这个口令不是这个口令"); err != ErrPassphrase {
		t.Errorf("口令不对：%v", err)
	}
}

func Test不会悄悄盖掉(t *testing.T) {
	p := setup(t)
	at := p.save(nil)
	to := Goal{Docs: filepath.Join(t.TempDir(), "docs"), Data: filepath.Join(t.TempDir(), "data")}
	write(t, filepath.Join(to.Docs, "正在写的.md"), "没有备份过")
	if _, err := Restore(context.Background(), at, to); !errors.Is(err, ErrOccupied) || !strings.Contains(err.Error(), to.Docs) {
		t.Fatalf("得到 %v", err)
	}
	if _, err := os.Stat(to.Data); err == nil {
		t.Error("说了不放，还是放了一半")
	}
	to.Replace = true
	done, err := Restore(context.Background(), at, to)
	if err != nil || len(done.Moved) != 1 {
		t.Fatalf("%+v %v", done, err)
	}
	if raw, _ := os.ReadFile(filepath.Join(done.Moved[0], "正在写的.md")); string(raw) != "没有备份过" {
		t.Error("原来的没有留着")
	}
	if _, err := os.Stat(filepath.Join(to.Docs, "正在写的.md")); err == nil {
		t.Error("两边混在一起了")
	}
}

// remake 把一份备份拆开，改一改再装回去。
func remake(t *testing.T, at string, how func(name string, body []byte) (string, []byte)) string {
	t.Helper()
	from, err := zip.OpenReader(at)
	if err != nil {
		t.Fatal(err)
	}
	defer from.Close()
	goal := filepath.Join(t.TempDir(), "改过的.zip")
	file, _ := os.Create(goal)
	defer file.Close()
	to := zip.NewWriter(file)
	for _, it := range from.File {
		body, _ := it.Open()
		raw, _ := io.ReadAll(body)
		if name, raw := how(it.Name, raw); name != "" {
			one, _ := to.Create(name)
			_, _ = one.Write(raw)
		}
	}
	_ = to.Close()
	return goal
}

func Test坏了的查得出来(t *testing.T) {
	p := setup(t)
	at := p.save(nil)
	swap := func(from, to string) func(string, []byte) (string, []byte) {
		return func(name string, body []byte) (string, []byte) {
			return name, bytes.ReplaceAll(body, []byte(from), []byte(to))
		}
	}
	for what, bad := range map[string]string{
		"改了一个字": remake(t, at, swap("八十五", "八十四")),
		"少了一份": remake(t, at, func(name string, body []byte) (string, []byte) {
			if strings.HasSuffix(name, "水.md") {
				return "", nil
			}
			return name, body
		}),
		"没有名单": remake(t, at, func(name string, body []byte) (string, []byte) {
			if name == manifestName {
				return "", nil
			}
			return name, body
		}),
		"多了一份": remake(t, at, func(name string, body []byte) (string, []byte) {
			return strings.Replace(name, "图.png", "别的.png", 1), body
		}),
		"想写到外面": remake(t, at, func(name string, body []byte) (string, []byte) {
			return strings.Replace(name, "docs/茶/水.md", "docs/../../外面.md", 1), bytes.ReplaceAll(body, []byte("docs/茶/水.md"), []byte("docs/../../外面.md"))
		}),
		"直接写到根上": remake(t, at, func(name string, body []byte) (string, []byte) {
			return strings.Replace(name, "docs/茶/水.md", "/tmp/外面.md", 1), bytes.ReplaceAll(body, []byte("docs/茶/水.md"), []byte("/tmp/外面.md"))
		}),
	} {
		if _, err := Verify(context.Background(), bad, ""); err == nil {
			t.Errorf("%s没查出来", what)
		}
		goal := t.TempDir()
		if _, err := Restore(context.Background(), bad, Goal{Docs: filepath.Join(goal, "a"), Data: filepath.Join(goal, "b")}); err == nil {
			t.Errorf("%s还是放回去了", what)
		}
		if left, _ := os.ReadDir(goal); len(left) != 0 {
			t.Errorf("%s：没放成却留下了 %v", what, left)
		}
	}
	raw, _ := os.ReadFile(at)
	for what, body := range map[string][]byte{"断在半路": raw[:len(raw)/2], "空的": {}, "别的文件": []byte("你好")} {
		bad := filepath.Join(t.TempDir(), "x.zip")
		_ = os.WriteFile(bad, body, 0o600)
		if _, err := Verify(context.Background(), bad, ""); !errors.Is(err, ErrNotBackup) {
			t.Errorf("%s：%v", what, err)
		}
	}
	// 抄之前公开的那一份就少了，备份本身没坏，但是要说。
	_ = os.RemoveAll(filepath.Join(p.data, "public"))
	if got, err := Verify(context.Background(), p.save(nil), ""); err != nil || got.Torn != 1 {
		t.Errorf("%+v %v", got, err)
	}
}

func Test留几份(t *testing.T) {
	p := setup(t)
	folder := t.TempDir()
	if _, _, err := Save(context.Background(), p.source(nil), folder, 2); err != ErrUnmarked {
		t.Errorf("没有记号也写了：%v", err)
	}
	if err := Prepare(folder, p.docs, p.data); err != nil {
		t.Fatal(err)
	}
	for _, it := range []string{"markio-20260101-030000.zip", "markio-20260102-030000.zip", "markio-20260103-030000.zip", "别的.zip", "markio-自己起的.zip"} {
		write(t, filepath.Join(folder, it), "x")
	}
	_, name, err := Save(context.Background(), p.source(nil), folder, 2)
	if err != nil {
		t.Fatal(err)
	}
	var left []string
	entries, _ := os.ReadDir(folder)
	for _, it := range entries {
		left = append(left, it.Name())
	}
	want := []string{".markio-备份", "markio-20260103-030000.zip", name, "markio-自己起的.zip", "别的.zip"}
	slices.Sort(left)
	slices.Sort(want)
	if !slices.Equal(left, want) {
		t.Errorf("剩下 %v，应是 %v", left, want)
	}
	for _, bad := range []struct {
		folder string
		want   error
	}{{p.docs, ErrInside}, {filepath.Join(p.docs, "茶"), ErrInside}, {p.data, ErrInside}, {filepath.Join(folder, "没有"), ErrNoFolder}, {"不是整个的", ErrNoFolder}} {
		if err := Prepare(bad.folder, p.docs, p.data); err != bad.want {
			t.Errorf("%s：%v", bad.folder, err)
		}
	}
	link := filepath.Join(t.TempDir(), "绕进去")
	if os.Symlink(p.docs, link) == nil {
		if err := Prepare(link, p.docs, p.data); err != ErrInside {
			t.Errorf("绕着链接进了文档库：%v", err)
		}
	}
}

func Test一边写一边抄(t *testing.T) {
	p := setup(t)
	stop := make(chan struct{})
	var writing sync.WaitGroup
	writing.Add(1)
	go func() {
		defer writing.Done()
		for i := 0; ; i++ {
			select {
			case <-stop:
				return
			default:
			}
			// 公开新的一版：先放内容，再换名单，和 shelf 一样。
			content := strings.Repeat("新", i%50+1)
			hash := hashOf(content)
			blob := filepath.Join(p.data, "public", hash[:2], hash)
			_ = os.MkdirAll(filepath.Dir(blob), 0o755)
			_ = os.WriteFile(blob, []byte(content), 0o600)
			state, _ := json.Marshal(map[string]any{"books": map[string]any{"茶": map[string]any{"articles": []any{map[string]string{"hash": hash}}}}})
			_ = os.WriteFile(filepath.Join(p.data, ".tmp-x"), state, 0o600)
			_ = os.Rename(filepath.Join(p.data, ".tmp-x"), filepath.Join(p.data, "shelf.json"))
			_ = os.WriteFile(filepath.Join(p.docs, "茶", "正在写.md"), []byte(strings.Repeat("字", i%3000)), 0o600)
		}
	}()
	for range 15 {
		got, err := Verify(context.Background(), p.save(nil), "")
		if err != nil || got.Torn != 0 {
			t.Errorf("%+v %v", got, err)
		}
	}
	close(stop)
	writing.Wait()
}
