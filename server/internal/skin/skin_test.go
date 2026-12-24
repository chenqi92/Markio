package skin

import (
	"encoding/json"
	"encoding/xml"
	"io"
	"regexp"
	"strings"
	"testing"
)

func Test封面怎么起名都画得出来(t *testing.T) {
	names := []string{"茶", "帮助中心", "一个特别特别长的文集名字，长到封面上放不下", "Notes from the river", "<b>&\"'", "", "   ", "👨‍👩‍👧 家", "第二代设计"}
	for _, it := range All() {
		for i, name := range names {
			for _, count := range []int{0, 7, 12345} {
				cover := it.Cover("c", name, i, count)
				decoder := xml.NewDecoder(strings.NewReader(cover))
				for {
					_, err := decoder.Token()
					if err == io.EOF {
						break
					}
					if err != nil {
						t.Fatalf("%s 的封面 %q 写坏了：%v", it.ID, name, err)
					}
				}
				if strings.Contains(cover, "<b>") || strings.Contains(cover, "style=") {
					t.Errorf("%s 的封面 %q 里混进了别的", it.ID, name)
				}
			}
		}
	}
}

func Test书名分行差不多长(t *testing.T) {
	for name, want := range map[string]string{"帮助中心": "帮助/中心", "茶与水": "茶与水", "家里的网络": "家里的/网络", "川西环线": "川西/环线"} {
		if got := strings.Join(balanced(name, 19, 74, 3), "/"); got != want {
			t.Errorf("%s 分成了 %s", name, got)
		}
	}
}

func Test每套主题的颜色和字都齐(t *testing.T) {
	used := regexp.MustCompile(`var\((--[a-zA-Z0-9]+)`)
	for _, it := range All() {
		styles := it.Styles(":root")
		for _, name := range used.FindAllStringSubmatch(it.Cover("c", "茶与水", 0, 3), -1) {
			if !strings.Contains(styles, name[1]+":") {
				t.Errorf("%s 的封面用到 %s，样式里没有", it.ID, name[1])
			}
		}
		if len(it.Attributes()) < 14 {
			t.Errorf("%s 只挑了 %d 处画法", it.ID, len(it.Attributes()))
		}
	}
}

func Test图表的颜色看得清(t *testing.T) {
	for _, one := range All() {
		for _, isDark := range []bool{false, true} {
			var look struct {
				Security string         `json:"securityLevel"`
				Theme    map[string]any `json:"themeVariables"`
			}
			if err := json.Unmarshal([]byte(one.Diagram(isDark)), &look); err != nil {
				t.Fatal(one.ID, err)
			}
			if look.Security != "strict" {
				t.Errorf("%s 不是 strict", one.ID)
			}
			color := func(name string) rgb { return parseColor(look.Theme[name].(string)) }
			for back, ink := range map[string]string{"primaryColor": "primaryTextColor", "background": "textColor", "noteBkgColor": "noteTextColor", "cScale0": "cScaleLabel0", "cScale5": "cScaleLabel5", "pie1": "pieSectionTextColor", "git3": "gitBranchLabel3", "taskBkgColor": "taskTextColor"} {
				if got := color(back).contrast(color(ink)); got < clear {
					t.Errorf("%s（夜里 %v）%s 上的字只有 %.1f", one.ID, isDark, back, got)
				}
			}
		}
	}
}
