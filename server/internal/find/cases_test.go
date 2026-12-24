package find

import (
	"encoding/json"
	"math"
	"os"
	"reflect"
	"slices"
	"testing"
)

// 客户端里问笔记用的是同一套打分，几端跑同一份用例。`WRITE_CASES=1` 时照现在的结果重写。
type shared struct {
	About    string   `json:"about"`
	Solid    []string `json:"solid"`
	Terms    []worded `json:"terms"`
	Passages []note   `json:"passages"`
	Asks     []asked  `json:"asks"`
	Quotes   []cut    `json:"quotes"`
}

type worded struct {
	Text string   `json:"text"`
	Out  []string `json:"out"`
}

type note struct {
	Title   string `json:"title"`
	Section string `json:"section"`
	Text    string `json:"text"`
}

type asked struct {
	Question string       `json:"question"`
	Match    string       `json:"match"`
	Found    [][3]float64 `json:"found"`
}

type cut struct {
	Passage  int    `json:"passage"`
	Question string `json:"question"`
	Most     int    `json:"most"`
	Out      string `json:"out"`
}

func Test共用的用例(t *testing.T) {
	const path = "../../../ai/cases/find.json"
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	var want shared
	if err := json.Unmarshal(data, &want); err != nil {
		t.Fatal(err)
	}
	if len(want.Solid) != len(solid) || slices.ContainsFunc(want.Solid, func(word string) bool { return !solid[word] }) {
		t.Errorf("实词表和用例里的不一样：%d 个和 %d 个", len(solid), len(want.Solid))
	}
	got := shared{About: want.About, Solid: want.Solid, Passages: want.Passages}
	for _, it := range want.Terms {
		got.Terms = append(got.Terms, worded{it.Text, append([]string{}, Terms(it.Text)...)})
	}
	var passages []Passage
	for _, it := range want.Passages {
		passages = append(passages, Passage{it.Title, it.Section, it.Text})
	}
	finder := New(passages)
	round := func(x float64) float64 { return math.Round(x*10_000) / 10_000 }
	for _, it := range want.Asks {
		found := finder.Find(it.Question, 3)
		one := asked{it.Question, [...]string{Nothing: "nothing", Maybe: "maybe", Clear: "clear"}[Judge(found)], [][3]float64{}}
		for _, hit := range found {
			one.Found = append(one.Found, [3]float64{float64(hit.Passage), round(hit.Score), round(hit.Cover)})
		}
		got.Asks = append(got.Asks, one)
	}
	for _, it := range want.Quotes {
		out := ""
		for _, part := range Quote(want.Passages[it.Passage].Text, it.Question, it.Most) {
			if part.IsHit {
				out += "[" + part.Text + "]"
			} else {
				out += part.Text
			}
		}
		got.Quotes = append(got.Quotes, cut{it.Passage, it.Question, it.Most, out})
	}
	out, _ := json.MarshalIndent(got, "", "  ")
	if os.Getenv("WRITE_CASES") != "" {
		if err := os.WriteFile(path, append(out, '\n'), 0o644); err != nil {
			t.Fatal(err)
		}
		return
	}
	if !reflect.DeepEqual(got, want) {
		t.Errorf("和用例对不上，现在是：\n%s", out)
	}
}
