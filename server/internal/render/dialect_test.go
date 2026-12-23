package render

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/chenqi92/Markio/server/internal/text"
)

// expected 是 HTML 要满足的：整段相等，要有的片段，不许有的片段。
type expected struct {
	Is    *string  `json:"is"`
	Has   []string `json:"has"`
	Lacks []string `json:"lacks"`
}

func (e *expected) check(t *testing.T, name, got string) {
	if e == nil {
		return
	}
	t.Helper()
	got = strings.TrimRight(got, "\n")
	if e.Is != nil && got != *e.Is {
		t.Errorf("%s\n得到 %s\n应为 %s", name, got, *e.Is)
	}
	for _, one := range e.Has {
		if !strings.Contains(got, one) {
			t.Errorf("%s\n得到 %s\n应有 %s", name, got, one)
		}
	}
	for _, one := range e.Lacks {
		if strings.Contains(got, one) {
			t.Errorf("%s\n得到 %s\n不该有 %s", name, got, one)
		}
	}
}

func resolve(_ text.LinkKind, target, _ string) Address {
	switch {
	case strings.Contains(target, "没有"):
		return Address{Status: Missing}
	case strings.Contains(target, "内部"):
		return Address{Status: Hidden}
	}
	return Address{URL: "/" + target}
}

func Test方言用例(t *testing.T) {
	files, _ := filepath.Glob("../../../dialect/markdown/*.json")
	if len(files) == 0 {
		t.Fatal("没有找到用例")
	}
	for _, file := range files {
		data, err := os.ReadFile(file)
		if err != nil {
			t.Fatal(err)
		}
		var suite struct {
			About string `json:"about"`
			Cases []struct {
				Name       string          `json:"name"`
				Text       string          `json:"text"`
				Analysis   json.RawMessage `json:"analysis"`
				Aliases    []string        `json:"aliases"`
				HTML       *expected       `json:"html"`
				PublicHTML *expected       `json:"public_html"`
			} `json:"cases"`
		}
		decoder := json.NewDecoder(bytes.NewReader(data))
		decoder.DisallowUnknownFields()
		if err := decoder.Decode(&suite); err != nil {
			t.Fatalf("%s：%v", file, err)
		}
		for _, one := range suite.Cases {
			t.Run(strings.TrimSuffix(filepath.Base(file), ".json")+"/"+one.Name, func(t *testing.T) {
				doc := text.Parse(one.Text)
				analysis := doc.Analyze()
				one.HTML.check(t, "自己看的", Render(doc, analysis, Options{Resolve: resolve}).HTML)
				one.PublicHTML.check(t, "公开的", Render(doc, analysis, Options{Resolve: resolve, Public: true}).HTML)
			})
		}
	}
}
