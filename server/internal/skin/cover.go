package skin

import (
	"encoding/json"
	"fmt"
	"html"
	"strconv"
	"strings"
	"unicode"

	"github.com/chenqi92/Markio/design"
)

// mark 是封面上的一笔。路径是数据，和主题放在一起，各平台画出来一个样。
type mark struct {
	D           string   `json:"d"`
	Clip        string   `json:"clip"`
	EvenOdd     bool     `json:"evenOdd"`
	Fill        string   `json:"fill"`
	FillAlpha   *float64 `json:"fillAlpha"`
	Stroke      string   `json:"stroke"`
	StrokeAlpha *float64 `json:"strokeAlpha"`
	Width       float64  `json:"width"`
	Round       bool     `json:"round"`
}

var covers = loadCovers()

func loadCovers() map[string][][]mark {
	data, err := design.Files.ReadFile("covers.json")
	if err != nil {
		panic(err)
	}
	var all struct {
		Styles map[string][][]mark `json:"styles"`
	}
	if err := json.Unmarshal(data, &all); err != nil {
		panic(err)
	}
	return all.Styles
}

// Glyph 是封面上的大字：名字里第一个字母、汉字或数字。
func Glyph(name string) string {
	for _, r := range name {
		if unicode.IsLetter(r) || unicode.IsDigit(r) {
			return string(unicode.ToUpper(r))
		}
	}
	return "记"
}

func paint(name string, color int) string {
	c := fmt.Sprintf("var(--cover%d)", color)
	switch name {
	case "c":
		return c
	case "paper":
		return "var(--coverPaper)"
	case "ink":
		return "var(--coverInk)"
	case "lamp":
		return "var(--lamp)"
	case "glaze":
		return "color-mix(in srgb,var(--coverPaper) 62%," + c + ")"
	case "paperLight":
		return "color-mix(in srgb,var(--coverPaper) 78%,#fff)"
	}
	return name
}

// Cover 是一本书的封面，画法跟着主题，颜色跟着书。id 在一页里不能重复，图里要靠它引用裁切的形状。
func (s *Skin) Cover(id, name string, index, count int) string {
	style := s.Slots["cover"]
	variants := covers[style]
	color := index % len(s.Covers)
	var out strings.Builder
	out.WriteString(`<svg class="cover" viewBox="0 0 150 204" aria-hidden="true">`)
	for i, it := range variants[index%len(variants)] {
		var shape strings.Builder
		alpha := func(value *float64) string {
			if value == nil || *value == 1 {
				return ""
			}
			return strconv.FormatFloat(*value, 'f', -1, 64)
		}
		put := func(name, value string) {
			if value != "" {
				shape.WriteString(" " + name + `="` + value + `"`)
			}
		}
		switch {
		case it.Fill == "burn":
			// 晒印四角压暗，中间保持原色。
			fmt.Fprintf(&out, `<radialGradient id="%s-b" gradientUnits="userSpaceOnUse" cx="75" cy="92" r="143"><stop offset=".62" stop-opacity="0"/><stop offset="1" stop-opacity=".26"/></radialGradient>`, id)
			put("fill", "url(#"+id+"-b)")
		case it.Fill == "":
			put("fill", "none")
		default:
			put("fill", paint(it.Fill, color))
			put("fill-opacity", alpha(it.FillAlpha))
		}
		if it.EvenOdd {
			put("fill-rule", "evenodd")
		}
		if it.Stroke != "" {
			put("stroke", paint(it.Stroke, color))
			put("stroke-opacity", alpha(it.StrokeAlpha))
			if it.Width > 0 && it.Width != 1 {
				put("stroke-width", strconv.FormatFloat(it.Width, 'f', -1, 64))
			}
			if it.Round {
				put("stroke-linecap", "round")
			}
		}
		if it.Clip != "" {
			fmt.Fprintf(&out, `<clipPath id="%s-%d"><path d="%s"/></clipPath>`, id, i, it.Clip)
			put("clip-path", fmt.Sprintf("url(#%s-%d)", id, i))
		}
		fmt.Fprintf(&out, `<path d="%s"%s/>`, it.D, shape.String())
	}
	s.print(&out, name, color, count)
	out.WriteString("</svg>")
	return out.String()
}

// line 是印在封面上的一行字。位置和字号都是封面宽度的百分之一，和客户端的一样。
type line struct {
	x, y, size float64
	weight     int
	fill       string
	middle     bool
	spacing    float64
	mono       bool
}

func (s *Skin) print(out *strings.Builder, name string, color, count int) {
	const high = 136
	put := func(words string, it line) {
		const unit = 1.5
		class := "ct"
		if it.mono {
			class = "ct cm"
		}
		anchor := ""
		if it.middle {
			anchor = ` text-anchor="middle"`
		}
		if it.spacing > 0 {
			anchor += fmt.Sprintf(` letter-spacing="%.2f"`, it.spacing*it.size*unit)
		}
		// 基线在行框顶下面约 0.95 个字高的地方。
		fmt.Fprintf(out, `<text class="%s" x="%.1f" y="%.1f" font-size="%.1f" font-weight="%d" fill="%s"%s>%s</text>`,
			class, it.x*unit, (it.y+it.size*.97)*unit, it.size*unit, it.weight, it.fill, anchor, html.EscapeString(words))
	}
	const ink, paper = "var(--coverInk)", "var(--coverPaper)"
	switch s.Slots["cover"] {
	case "thread":
		// 每个字一格，不管哪种字体都不会撑出书签。
		letters := firstLetters(name, 8)
		size := min(12.5, 78/(float64(len(letters))*1.18))
		top := 8.67 + (89.33-float64(len(letters))*size*1.18)/2
		for i, letter := range letters {
			put(letter, line{x: 8.67 + 11.33, y: top + float64(i)*size*1.18, size: size, weight: 600, fill: ink, middle: true})
		}
	case "exercise":
		for i, letter := range firstLetters(name, 5) {
			put(letter, line{x: 15 + (float64(i)+.5)*14.27, y: 40, size: 12, weight: 400, fill: ink, middle: true})
		}
	case "glaze":
		put(fit(name, 11, 88), line{x: 50, y: high - 9.4 - 11*1.18, size: 11, weight: 500, fill: ink, middle: true, spacing: .06})
	case "photogram":
		put(fit(name, 10.5, 82), line{x: 7, y: high - 3.6 - 10.5*1.18, size: 10.5, weight: 500, fill: paper, spacing: .06})
	case "plate":
		// 深色的铝板上印浅色的字，这里明暗两种封皮的深浅是一致的。
		on := paper
		if parseColor(s.Covers[color]).isLight() {
			on = ink
		}
		put(fmt.Sprintf("%03d", count), line{x: 11.3, y: 16.5, size: 9.3, weight: 500, fill: on, mono: true})
		put(fit(name, 13.5, 78), line{x: 11.5, y: high - 14 - 13.5*1.18, size: 13.5, weight: 650, fill: on})
	case "cloth":
		size := 19.0
		if len([]rune(name)) > 8 {
			size = 14
		}
		for i, words := range balanced(name, size, 74, 3) {
			put(words, line{x: 16, y: 13 + float64(i)*size*1.18, size: size, weight: 800, fill: paper})
		}
	case "block":
		put(Glyph(name), line{x: 9, y: 6, size: 52, weight: 800, fill: ink})
		put(fit(name, 15, 80), line{x: 11, y: high - 10 - 15*1.18, size: 15, weight: 700, fill: ink})
	default:
		put(Glyph(name), line{x: 12, y: 15, size: 50, weight: 800, fill: fmt.Sprintf("var(--cover%d)", color)})
		put(fit(name, 11.5, 76), line{x: 13, y: high - 12 - 11.5*1.18, size: 11.5, weight: 600, fill: ink})
	}
}

func firstLetters(name string, most int) []string {
	var out []string
	for _, r := range name {
		if len(out) == most {
			break
		}
		if !unicode.IsSpace(r) {
			out = append(out, string(r))
		}
	}
	return out
}

func width(r rune) float64 {
	switch {
	case r >= 0x2E80:
		return 1
	case unicode.IsUpper(r):
		return .68
	case r == ' ' || r == 'i' || r == 'l' || r == '.':
		return .3
	}
	return .56
}

// fit 把放不下的截掉，结尾加省略号。
func fit(name string, size, room float64) string {
	lines := wrap(name, size, room, 1)
	return lines[0]
}

// balanced 让几行差不多长，“帮助中心”分成两个两个，不把最后一个字单独留下。
func balanced(name string, size, room float64, most int) []string {
	out := wrap(name, size, room, most)
	for narrower := room; len(out) > 1; {
		narrower -= size / 4
		next := wrap(name, size, narrower, most+1)
		if narrower < size || len(next) > len(out) {
			break
		}
		if len(next) == len(out) && !strings.HasSuffix(out[len(out)-1], "…") {
			out = next
		}
	}
	return out
}

func wrap(name string, size, room float64, most int) []string {
	out, used, letters := []string{""}, 0.0, []rune(strings.TrimSpace(name))
	for i, r := range letters {
		wide := width(r) * size
		if used+wide > room {
			if len(out) == most {
				last := []rune(out[most-1])
				if used+size > room && len(last) > 1 {
					last = last[:len(last)-1]
				}
				out[most-1] = strings.TrimSpace(string(last)) + "…"
				return out
			}
			// 西文整个词换行。
			if at := strings.LastIndexByte(out[len(out)-1], ' '); at > 0 && r < 0x2E80 && r != ' ' {
				so := out[len(out)-1]
				out[len(out)-1] = so[:at]
				out = append(out, so[at+1:])
				used = 0
				for _, one := range so[at+1:] {
					used += width(one) * size
				}
			} else {
				out, used = append(out, ""), 0
			}
		}
		out[len(out)-1] += string(letters[i])
		used += wide
	}
	return out
}
