package disk

import (
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func Test读不懂的留着(t *testing.T) {
	folder := t.TempDir()
	at := filepath.Join(folder, "gaps.json")
	value := map[string]int{"原来的": 1}
	if err := Rescue(at, &value); err != nil || value["原来的"] != 1 {
		t.Error("还没有的文件不改 value", value, err)
	}
	if err := os.WriteFile(at, []byte(`{"写到一半`), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := Load(at, &value); !errors.Is(err, ErrGarbled) {
		t.Errorf("得到 %v", err)
	}
	if err := Rescue(at, &value); err != nil || value["原来的"] != 1 {
		t.Error("读不懂的当成还没有", value, err)
	}
	kept := Spoiled(folder)
	if len(kept) != 1 || kept[0].Was != "gaps.json" {
		t.Fatal(kept)
	}
	if data, _ := os.ReadFile(filepath.Join(folder, kept[0].Name)); string(data) != `{"写到一半` {
		t.Errorf("留下的是 %q", data)
	}
	if err := Save(at, map[string]int{"新的": 2}); err != nil {
		t.Fatal(err)
	}
	if err := Rescue(at, &value); err != nil || value["新的"] != 2 || len(Spoiled(folder)) != 1 {
		t.Error(value, err)
	}
}

// 括号都对、写的东西不对的，读到一半才发现，前半截不能留在手上。
func Test读到一半的不留下(t *testing.T) {
	at := filepath.Join(t.TempDir(), "shelf.json")
	if err := os.WriteFile(at, []byte(`{"books":{"书":{"slug":"a"},"茶":3},"name":"改了"}`), 0o600); err != nil {
		t.Fatal(err)
	}
	value := struct {
		Books map[string]struct{ Slug string }
		Name  string
	}{map[string]struct{ Slug string }{}, "原来的"}
	if err := Rescue(at, &value); err != nil {
		t.Fatal(err)
	}
	if len(value.Books) != 0 || value.Name != "原来的" {
		t.Errorf("留下了 %v", value)
	}
}
