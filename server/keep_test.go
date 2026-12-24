package main

import (
	"bytes"
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/chenqi92/Markio/server/internal/backup"
)

const words = "备份用的口令要长一点"

func put(t *testing.T, at, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(at), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(at, []byte(content), 0o600); err != nil {
		t.Fatal(err)
	}
}

// saved 抄一份锁着密码的备份。
func saved(t *testing.T) string {
	t.Helper()
	folder := t.TempDir()
	docs, data := filepath.Join(folder, "docs"), filepath.Join(folder, "data")
	put(t, filepath.Join(docs, "茶", "水.md"), "# 水\n")
	put(t, filepath.Join(data, "settings.json"), `{"name":"茶馆"}`)
	put(t, filepath.Join(data, "keys.json"), `{"password":"算出来的"}`)
	root, err := os.OpenRoot(docs)
	if err != nil {
		t.Fatal(err)
	}
	defer root.Close()
	seal, err := backup.NewSeal(words)
	if err != nil {
		t.Fatal(err)
	}
	var out bytes.Buffer
	if _, err := backup.Write(context.Background(), &out, backup.Source{Docs: root, Data: data, Version: "测试", Seal: &seal}); err != nil {
		t.Fatal(err)
	}
	at := filepath.Join(folder, "备份.zip")
	put(t, at, out.String())
	return at
}

func Test查一份备份(t *testing.T) {
	at, secret := saved(t), filepath.Join(t.TempDir(), "口令")
	put(t, secret, words+"\n")
	var out bytes.Buffer
	if err := verify([]string{at}, &out); err != nil || !strings.Contains(out.String(), "是好的") || !strings.Contains(out.String(), "要口令") {
		t.Errorf("%v %s", err, out.String())
	}
	out.Reset()
	if err := verify([]string{at, "-passphrase-file", secret}, &out); err != nil || !strings.Contains(out.String(), "口令是对的") {
		t.Errorf("%v %s", err, out.String())
	}
	t.Setenv(passphraseName, "不是这个口令，猜的")
	if err := verify([]string{at}, &out); err == nil {
		t.Error("口令不对也说好")
	}
	data, _ := os.ReadFile(at)
	data[len(data)/3] ^= 0x55
	put(t, at, string(data))
	if err := verify([]string{at}, &out); err == nil {
		t.Error("坏了的也说好")
	}
	if err := verify(nil, &out); err == nil {
		t.Error("没说哪一份也说好")
	}
}

func Test放回去不悄悄盖掉(t *testing.T) {
	at, folder := saved(t), t.TempDir()
	docs, data := filepath.Join(folder, "docs"), filepath.Join(folder, "data")
	put(t, filepath.Join(docs, "后来写的.md"), "还没备份过")
	var out bytes.Buffer
	args := []string{at, "-docs", docs, "-data", data}
	if err := restore(args, &out); err == nil || !strings.Contains(err.Error(), "-replace") {
		t.Fatalf("里面有东西也放了：%v", err)
	}
	if _, err := os.Stat(data); err == nil {
		t.Error("说了不动，数据那边还是动了")
	}
	if so, _ := os.ReadFile(filepath.Join(docs, "后来写的.md")); string(so) != "还没备份过" {
		t.Error("原来的没了")
	}
	t.Setenv(passphraseName, words)
	if err := restore(append([]string{"-replace"}, args...), &out); err != nil {
		t.Fatal(err)
	}
	for name, want := range map[string]string{filepath.Join(docs, "茶", "水.md"): "# 水\n", filepath.Join(data, "settings.json"): `{"name":"茶馆"}`, filepath.Join(data, "keys.json"): `{"password":"算出来的"}`} {
		if so, _ := os.ReadFile(name); string(so) != want {
			t.Errorf("%s 是 %q", name, so)
		}
	}
	aside, _ := filepath.Glob(docs + ".原来的-*/后来写的.md")
	if len(aside) != 1 || !strings.Contains(out.String(), "原来的在") {
		t.Errorf("原来的在 %v：%s", aside, out.String())
	}
	if err := restore([]string{at, "-docs", docs, "-data", filepath.Join(docs, "里面")}, &out); err == nil {
		t.Error("数据放进了文档库里面")
	}
}
