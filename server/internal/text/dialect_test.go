package text

import (
	"bytes"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
)

func load(t *testing.T, path string, into any) {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(into); err != nil {
		t.Fatalf("%s：%v", path, err)
	}
}

func same(t *testing.T, name string, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Errorf("%s\n得到 %#v\n应为 %#v", name, got, want)
	}
}

// 用例里没写的字段是 nil，不检查；写成 null 的是 "null"。
type raw = json.RawMessage

func isNull(it raw) bool { return string(it) == "null" }

func words(t *testing.T, it raw) string {
	t.Helper()
	if it == nil || isNull(it) {
		return ""
	}
	var out string
	if err := json.Unmarshal(it, &out); err != nil {
		t.Fatal(err)
	}
	return out
}

var kindNames = map[LinkKind]string{Markdown: "markdown", Image: "image", Wiki: "wiki", Embed: "embed", Auto: "auto"}

func Test分析(t *testing.T) {
	files, _ := filepath.Glob("../../../dialect/markdown/*.json")
	if len(files) == 0 {
		t.Fatal("没有找到用例")
	}
	for _, file := range files {
		var suite struct {
			About string `json:"about"`
			Cases []struct {
				Name     string `json:"name"`
				Text     string `json:"text"`
				Analysis *struct {
					Title    raw `json:"title"`
					Headings *[]struct {
						Level  int    `json:"level"`
						Text   string `json:"text"`
						Anchor string `json:"anchor"`
						Span   string `json:"span"`
					} `json:"headings"`
					Links *[]struct {
						Kind   string `json:"kind"`
						Target string `json:"target"`
						Anchor raw    `json:"anchor"`
						Label  raw    `json:"label"`
						// 服务端不改文档，用不到位置。
						Span       string `json:"span"`
						TargetSpan raw    `json:"target_span"`
					} `json:"links"`
					Blocks *[]struct {
						Kind    string `json:"kind"`
						Text    string `json:"text"`
						Section raw    `json:"section"`
						Span    string `json:"span"`
						ID      raw    `json:"id"`
					} `json:"blocks"`
					Front raw `json:"front"`
					// 标签和任务只在客户端用。
					Tags  raw `json:"tags"`
					Tasks raw `json:"tasks"`
				} `json:"analysis"`
				Aliases    []string `json:"aliases"`
				HTML       raw      `json:"html"`
				PublicHTML raw      `json:"public_html"`
			} `json:"cases"`
		}
		load(t, file, &suite)
		for _, one := range suite.Cases {
			t.Run(strings.TrimSuffix(filepath.Base(file), ".json")+"/"+one.Name, func(t *testing.T) {
				doc := Parse(one.Text)
				got := doc.Analyze()
				if one.Aliases != nil {
					same(t, "别名", doc.Front.Aliases(), one.Aliases)
				}
				want := one.Analysis
				if want == nil {
					return
				}
				if want.Title != nil {
					same(t, "题目", got.Title, words(t, want.Title))
				}
				if want.Headings != nil {
					same(t, "标题个数", len(got.Headings), len(*want.Headings))
					for i, it := range *want.Headings {
						same(t, "标题", Heading{it.Level, it.Text, it.Anchor, got.Headings[i].Node}, got.Headings[i])
					}
				}
				if want.Links != nil {
					same(t, "链接个数", len(got.Links), len(*want.Links))
					for i, it := range *want.Links {
						link := got.Links[i]
						same(t, "链接种类", kindNames[link.Kind], it.Kind)
						// 站外的在用例里写的是整个地址。
						target := link.Target.Path
						if link.Target.External {
							target = it.Target
							if !strings.HasPrefix(link.Target.URL, it.Target) {
								t.Errorf("网址 得到 %s 应为 %s", link.Target.URL, it.Target)
							}
						}
						same(t, "链接目标", target, it.Target)
						if it.Anchor != nil {
							same(t, "链接到的标题", link.Target.Anchor, words(t, it.Anchor))
						}
						if it.Label != nil {
							same(t, "链接的字", link.Label, words(t, it.Label))
						}
					}
				}
				if want.Blocks != nil {
					same(t, "块数", len(got.Blocks), len(*want.Blocks))
					for i, it := range *want.Blocks {
						if i >= len(got.Blocks) {
							break
						}
						same(t, "块", [2]string{string(got.Blocks[i].Kind), got.Blocks[i].Text}, [2]string{it.Kind, it.Text})
						if it.Section != nil {
							section := -1
							if !isNull(it.Section) {
								_ = json.Unmarshal(it.Section, &section)
							}
							same(t, "小节", got.Blocks[i].Section, section)
						}
						if it.ID != nil {
							same(t, "块编号", got.Blocks[i].ID, words(t, it.ID))
						}
					}
				}
				checkFront(t, doc.Front, want.Front)
			})
		}
	}
}

func checkFront(t *testing.T, got *Front, want raw) {
	t.Helper()
	if want == nil {
		return
	}
	if isNull(want) {
		if got != nil {
			t.Errorf("不该有属性：%v", got.Fields)
		}
		return
	}
	var front struct {
		Span   string `json:"span"`
		Fields *[]struct {
			Key   string `json:"key"`
			Value any    `json:"value"`
			Span  string `json:"span"`
		} `json:"fields"`
	}
	if err := json.Unmarshal(want, &front); err != nil {
		t.Fatal(err)
	}
	if got == nil {
		t.Fatal("应该有属性")
	}
	if front.Fields == nil {
		return
	}
	same(t, "属性个数", len(got.Fields), len(*front.Fields))
	for i, it := range *front.Fields {
		field := got.Fields[i]
		same(t, "属性名", field.Key, it.Key)
		switch value := it.Value.(type) {
		case string:
			same(t, it.Key, [2]string{string(field.Kind), field.Text}, [2]string{"text", value})
		case bool:
			same(t, it.Key, field.Kind == BoolValue && (field.Text == "true") == value, true)
		case float64:
			number, _ := json.Marshal(value)
			same(t, it.Key, [2]string{string(field.Kind), field.Text}, [2]string{"number", string(number)})
		case []any:
			var items []string
			for _, item := range value {
				items = append(items, item.(string))
			}
			same(t, it.Key, field.Items, items)
		case map[string]any:
			same(t, it.Key, [2]string{string(field.Kind), strings.TrimSpace(field.Text)}, [2]string{"raw", strings.TrimSpace(value["raw"].(string))})
		default:
			t.Errorf("没想到的值 %v", value)
		}
	}
}

func Test锚点(t *testing.T) {
	var suite struct {
		About string `json:"about"`
		Cases []struct {
			Name     string   `json:"name"`
			Headings []string `json:"headings"`
			Anchors  []string `json:"anchors"`
		} `json:"cases"`
	}
	load(t, "../../../dialect/anchors.json", &suite)
	for _, one := range suite.Cases {
		anchors, got := &Anchors{}, []string{}
		for _, heading := range one.Headings {
			got = append(got, anchors.Assign(heading))
		}
		same(t, one.Name, got, one.Anchors)
	}
}

func Test链接指到哪里(t *testing.T) {
	var suite struct {
		About string `json:"about"`
		Cases []struct {
			Name    string              `json:"name"`
			Files   []string            `json:"files"`
			Aliases map[string][]string `json:"aliases"`
			From    string              `json:"from"`
			Targets map[string][]string `json:"targets"`
		} `json:"cases"`
	}
	load(t, "../../../dialect/resolve.json", &suite)
	for _, one := range suite.Cases {
		catalog := &Catalog{}
		for _, file := range one.Files {
			catalog.Add(file)
		}
		for path, aliases := range one.Aliases {
			for _, alias := range aliases {
				catalog.AddAlias(alias, path)
			}
		}
		for target, want := range one.Targets {
			got := append([]string{}, catalog.Resolve(target, one.From)...)
			same(t, one.Name+"："+target, got, want)
		}
	}
}

func Test编码(t *testing.T) {
	var suite struct {
		About string `json:"about"`
		Cases []struct {
			Name     string `json:"name"`
			Bytes    string `json:"bytes"`
			Text     string `json:"text"`
			Encoding string `json:"encoding"`
			Newline  string `json:"newline"`
			Error    string `json:"error"`
			Binary   bool   `json:"binary"`
		} `json:"cases"`
	}
	load(t, "../../../dialect/encoding.json", &suite)
	for _, one := range suite.Cases {
		data, err := hex.DecodeString(strings.ReplaceAll(one.Bytes, " ", ""))
		if err != nil {
			t.Fatal(err)
		}
		got, err := Decode(data)
		same(t, one.Name, got, one.Text)
		same(t, one.Name+"认不认", err != nil, one.Error != "")
	}
}
