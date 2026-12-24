package model

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"
)

const shared = "../../../ai"

// here 是服务端跑的几份共用用例，elsewhere 是不归它管的和为什么。
var (
	here      = []string{"clean.json", "errors.json", "models.json", "request.json", "stream.json"}
	elsewhere = map[string]string{
		"find.json":  "在 internal/find 里跑",
		"tidy.json":  "是把模型写的换进原文之前的收拾，服务端不替人改原文",
		"held.json":  "同上",
		"place.json": "同上",
		"after.json": "同上",
	}
)

func Test每一份用例都有人跑(t *testing.T) {
	files, err := filepath.Glob(shared + "/cases/*.json")
	if err != nil || len(files) == 0 {
		t.Fatal("找不到用例：", err)
	}
	var names []string
	for _, it := range files {
		name := filepath.Base(it)
		names = append(names, name)
		if !slices.Contains(here, name) && elsewhere[name] == "" {
			t.Errorf("%s 没有人跑", name)
		}
	}
	for _, it := range here {
		if !slices.Contains(names, it) {
			t.Errorf("%s 不见了", it)
		}
	}
}

func Test抄来的那份没有走样(t *testing.T) {
	want, err := os.ReadFile(shared + "/providers.json")
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(want, listed) {
		t.Error("ai/providers.json 改过了，重新抄一份到 internal/model/providers.json")
	}
	if want, err = os.ReadFile(shared + "/secrets.json"); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(want, hidden) {
		t.Error("ai/secrets.json 改过了，重新抄一份到 internal/model/secrets.json")
	}
	for _, it := range Providers() {
		if it.Wire != Anthropic && it.Wire != OpenAI {
			t.Errorf("%s 的说话方式是 %q", it.ID, it.Wire)
		}
		if it.Base != "" && CheckBase(it.Base) != nil {
			t.Errorf("%s 的地址不能用：%v", it.ID, CheckBase(it.Base))
		}
	}
}

func load[T any](t *testing.T, name string) []T {
	t.Helper()
	data, err := os.ReadFile(shared + "/cases/" + name)
	if err != nil {
		t.Fatal(err)
	}
	var file struct {
		About string `json:"about"`
		Cases []T    `json:"cases"`
	}
	if err := decode(data, &file); err != nil {
		t.Fatalf("%s 里有不认识的：%v", name, err)
	}
	if len(file.Cases) == 0 {
		t.Fatalf("%s 是空的", name)
	}
	return file.Cases
}

// same 按内容比两份 JSON，不管先后和空格。
func same(a, b []byte) bool {
	var one, two any
	return json.Unmarshal(a, &one) == nil && json.Unmarshal(b, &two) == nil && reflect.DeepEqual(one, two)
}

func Test清洗(t *testing.T) {
	for _, it := range load[struct {
		Name  string          `json:"name"`
		Text  json.RawMessage `json:"text"`
		Out   string          `json:"out"`
		Count int             `json:"count"`
	}](t, "clean.json") {
		var parts []string
		if json.Unmarshal(it.Text, &parts) != nil {
			parts = []string{str(it.Text)}
		}
		got, count := Clean(strings.Join(parts, ""))
		if got.String() != it.Out || count != it.Count {
			t.Errorf("%s：\n得到 %q，%d 处\n应是 %q，%d 处", it.Name, got, count, it.Out, it.Count)
		}
	}
	// 在说密码这件事，不是写着密码。
	if got, count := Clean("密码：忘了怎么办？token 是什么"); count != 0 {
		t.Errorf("误伤了：%s", got)
	}
}

func Test没成的时候(t *testing.T) {
	for _, it := range load[struct {
		Name   string `json:"name"`
		Status int    `json:"status"`
		After  string `json:"after"`
		Body   string `json:"body"`
		Tries  int    `json:"tries"`
		Say    string `json:"say"`
		More   string `json:"more"`
		Retry  bool   `json:"retry"`
		Wait   int    `json:"wait"`
	}](t, "errors.json") {
		got := judge(it.Status, it.After, []byte(it.Body), it.Tries)
		if want := (Problem{it.Status, it.Say, it.More, it.Retry, it.Wait}); *got != want {
			t.Errorf("%s：\n得到 %+v\n应是 %+v", it.Name, *got, want)
		}
	}
}

func Test读名单(t *testing.T) {
	for _, it := range load[struct {
		Name     string          `json:"name"`
		Provider string          `json:"provider"`
		URL      string          `json:"url"`
		Body     json.RawMessage `json:"body"`
		Out      [][3]any        `json:"out"`
		Next     string          `json:"next"`
	}](t, "models.json") {
		provider, _ := Find(it.Provider)
		if got := (Target{Provider: provider}).modelsURL(); got != it.URL {
			t.Errorf("%s：去的是 %s，应是 %s", it.Name, got, it.URL)
		}
		list, next, err := readList(it.URL, it.Body)
		if err != nil {
			t.Fatal(it.Name, err)
		}
		got := [][3]any{}
		for _, one := range list {
			var room any
			if one.Room > 0 {
				room = float64(one.Room)
			}
			got = append(got, [3]any{one.ID, one.Name, room})
		}
		if !reflect.DeepEqual(got, it.Out) || next != it.Next {
			t.Errorf("%s：得到 %v %q，应是 %v %q", it.Name, got, next, it.Out, it.Next)
		}
	}
}

func Test写请求(t *testing.T) {
	type message struct {
		Role    string                     `json:"role"`
		Text    string                     `json:"text"`
		From    [2]string                  `json:"from"`
		Content []json.RawMessage          `json:"content"`
		Keep    map[string]json.RawMessage `json:"keep"`
		Calls   []Call                     `json:"calls"`
		Results []struct {
			ID      string `json:"id"`
			Text    string `json:"text"`
			IsError bool   `json:"isError"`
		} `json:"results"`
	}
	for _, it := range load[struct {
		Name     string            `json:"name"`
		Provider string            `json:"provider"`
		Model    string            `json:"model"`
		Base     string            `json:"base"`
		Key      *string           `json:"key"`
		System   string            `json:"system"`
		Messages []message         `json:"messages"`
		Tools    []Tool            `json:"tools"`
		URL      string            `json:"url"`
		Headers  map[string]string `json:"headers"`
		Body     json.RawMessage   `json:"body"`
	}](t, "request.json") {
		provider, found := Find(it.Provider)
		if !found {
			t.Fatalf("%s：没有 %s", it.Name, it.Provider)
		}
		key := "K"
		if it.Key != nil {
			key = *it.Key
		}
		talk := Talk{System: it.System, Tools: it.Tools}
		for _, one := range it.Messages {
			message := Message{Role: one.Role, Text: Cleaned{one.Text}, From: one.From, Content: one.Content, Keep: one.Keep, Calls: one.Calls}
			for _, result := range one.Results {
				message.Results = append(message.Results, Result{result.ID, Cleaned{result.Text}, result.IsError})
			}
			talk.Messages = append(talk.Messages, message)
		}
		got, err := Target{provider, it.Base, key, it.Model}.request(talk)
		if err != nil {
			t.Fatal(it.Name, err)
		}
		if got.url != it.URL || !reflect.DeepEqual(got.headers, it.Headers) || !same(got.body, it.Body) {
			t.Errorf("%s（%s）：\n得到 %s %v\n%s\n应是 %s %v\n%s", it.Name, it.Provider, got.url, got.headers, got.body, it.URL, it.Headers, it.Body)
		}
	}
}

func Test读流(t *testing.T) {
	for _, it := range load[struct {
		Name     string                     `json:"name"`
		Wire     string                     `json:"wire"`
		Stream   string                     `json:"stream"`
		Text     string                     `json:"text"`
		Thinking string                     `json:"thinking"`
		Tools    []json.RawMessage          `json:"tools"`
		Usage    []int                      `json:"usage"`
		End      Ending                     `json:"end"`
		Error    map[string]string          `json:"error"`
		Content  json.RawMessage            `json:"content"`
		Keep     map[string]json.RawMessage `json:"keep"`
	}](t, "stream.json") {
		for _, size := range []int{len(it.Stream), 1, 7} {
			reader := NewReader(it.Wire)
			var events []Event
			for data := []byte(it.Stream); len(data) > 0; {
				count := min(size, len(data))
				events = append(events, reader.Feed(data[:count])...)
				data = data[count:]
			}
			events = append(events, reader.Close()...)
			var words, thought string
			var tools []json.RawMessage
			var usage []int
			var ends []Event
			for _, one := range events {
				switch one.Kind {
				case Text:
					words += one.Text
				case Thinking:
					thought += one.Text
				case ToolUse:
					raw := object{"id": one.Tool.ID, "name": one.Tool.Name, "input": one.Tool.Input}
					if one.Tool.Extra != nil {
						raw["extra"] = one.Tool.Extra
					}
					tools = append(tools, rawOf(raw))
				case Usage:
					usage = []int{one.In, one.Out}
				case End:
					ends = append(ends, one)
				}
			}
			bad := func(what string, got, want any) {
				t.Errorf("%s（%s，每次 %d 字节）%s：得到 %v，应是 %v", it.Name, it.Wire, size, what, got, want)
			}
			if words != it.Text {
				bad("正文", words, it.Text)
			}
			if thought != it.Thinking {
				bad("思考", thought, it.Thinking)
			}
			if !same(rawOf(append([]json.RawMessage{}, tools...)), rawOf(append([]json.RawMessage{}, it.Tools...))) {
				bad("工具", string(rawOf(tools)), string(rawOf(it.Tools)))
			}
			if !slices.Equal(usage, it.Usage) {
				bad("用量", usage, it.Usage)
			}
			if len(ends) != 1 || ends[0].End != it.End || events[len(events)-1].Kind != End {
				bad("停法", ends, it.End)
			} else if ends[0].Code != it.Error["code"] || ends[0].Message != it.Error["message"] {
				bad("原因", ends[0], it.Error)
			}
			if it.Content != nil && !same(rawOf(reader.Content()), it.Content) {
				bad("原样的几块", string(rawOf(reader.Content())), string(it.Content))
			}
			if it.Keep != nil && !same(rawOf(reader.Keep()), rawOf(it.Keep)) {
				bad("要带回去的", string(rawOf(reader.Keep())), string(rawOf(it.Keep)))
			}
		}
	}
}
