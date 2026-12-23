// Package skin 把 design 里的主题和封面变成网页用的样式。代码里不出现主题的名字，加一套主题不用改这里。
package skin

import (
	"encoding/json"
	"fmt"
	"io/fs"
	"path"
	"slices"
	"strconv"
	"strings"

	"github.com/chenqi92/Markio/design"
)

// Skin 是一套主题。
type Skin struct {
	ID    string `json:"id"`
	Order int    `json:"order"`
	Name  string `json:"name"`
	Fonts struct {
		Text, Heading, UI, Mono []string
	} `json:"fonts"`
	Type struct {
		Size, Leading, Measure, HeadingWeight, TitleSize, Tracking, RowSize float64
	} `json:"type"`
	Chrome struct {
		Text, Small, Row, Icon, Line float64
	} `json:"chrome"`
	Shape struct {
		Radius, RadiusLarge, Control float64
	} `json:"shape"`
	Covers     []string          `json:"covers"`
	CoversDark []string          `json:"coversDark"`
	Slots      map[string]string `json:"slots"`
	Light      map[string]string `json:"light"`
	Dark       map[string]string `json:"dark"`
}

var all = load()

func load() []*Skin {
	files, err := fs.Glob(design.Files, "themes/*.json")
	if err != nil || len(files) == 0 {
		panic("没有打进主题")
	}
	var skins []*Skin
	for _, file := range files {
		data, err := design.Files.ReadFile(file)
		if err != nil {
			panic(err)
		}
		it := &Skin{}
		if err := json.Unmarshal(data, it); err != nil {
			panic(fmt.Sprintf("%s：%v", path.Base(file), err))
		}
		skins = append(skins, it)
	}
	slices.SortFunc(skins, func(a, b *Skin) int { return a.Order - b.Order })
	return skins
}

// All 是全部主题，按顺序。
func All() []*Skin { return all }

// Find 按名字找，没有就用第一套。
func Find(id string) *Skin {
	for _, it := range all {
		if it.ID == id {
			return it
		}
	}
	return all[0]
}

// Attributes 写在 `<html>` 上，每个位置用哪种画法。
func (s *Skin) Attributes() map[string]string {
	out := map[string]string{"data-skin": s.ID}
	for slot, value := range s.Slots {
		out["data-"+slot] = value
	}
	return out
}

// Styles 是这套主题的变量，明暗跟着系统走。scope 是写在哪个选择器上。
func (s *Skin) Styles(scope string) string {
	var out strings.Builder
	put := func(name, value string) { out.WriteString("--" + name + ":" + value + ";") }
	number := func(name string, value float64, unit string) {
		put(name, strconv.FormatFloat(value, 'f', -1, 64)+unit)
	}
	out.WriteString(scope + "{")
	put("f-text", families(s.Fonts.Text))
	put("f-heading", families(s.Fonts.Heading))
	put("f-ui", families(s.Fonts.UI))
	put("f-mono", families(s.Fonts.Mono))
	number("size", s.Type.Size, "px")
	number("lead", s.Type.Leading, "")
	number("measure", s.Type.Measure, "")
	number("hw", s.Type.HeadingWeight, "")
	number("title", s.Type.TitleSize, "px")
	number("track", s.Type.Tracking, "em")
	number("rt", s.Type.RowSize, "px")
	number("ui", s.Chrome.Text, "px")
	number("ui2", s.Chrome.Small, "px")
	number("lw", s.Chrome.Line, "px")
	number("r", s.Shape.Radius, "px")
	number("R", s.Shape.RadiusLarge, "px")
	out.WriteString("}")
	s.palette(&out, scope, s.Light, s.Covers, "light")
	out.WriteString("@media(prefers-color-scheme:dark){")
	s.palette(&out, scope, s.Dark, s.CoversDark, "dark")
	out.WriteString("}")
	return out.String()
}

func (s *Skin) palette(out *strings.Builder, scope string, colors map[string]string, covers []string, mode string) {
	out.WriteString(scope + "{color-scheme:" + mode + ";")
	names := make([]string, 0, len(colors))
	for name := range colors {
		names = append(names, name)
	}
	slices.Sort(names)
	for _, name := range names {
		out.WriteString("--" + name + ":" + colors[name] + ";")
	}
	for i, color := range covers {
		fmt.Fprintf(out, "--cover%d:%s;", i, color)
	}
	out.WriteString("}")
	if s.Slots["tint"] != "book" {
		return
	}
	// 整页跟着正在看的那本书的封皮走。
	for i, color := range covers {
		c, white, dark := parseColor(color), parseColor("#fff"), parseColor("#161616")
		bar := map[string]rgb{"bar": c, "barInk": white, "barInk2": white.mixed(c, .12), "sideWash": c, "sideWashInk": white}
		if mode == "light" {
			bar["link"], bar["accent"], bar["onAccent"] = c.mixed(dark, .18), c, white
			bar["wash"], bar["washInk"] = parseColor(colors["page"]).mixed(c, .13), c.mixed(dark, .55)
		} else {
			bar["link"], bar["accent"], bar["onAccent"] = c.mixed(white, .55), c.mixed(white, .6), dark
			bar["wash"], bar["washInk"] = c.mixed(parseColor(colors["page"]), .4), white
		}
		names := make([]string, 0, len(bar))
		for name := range bar {
			names = append(names, name)
		}
		slices.Sort(names)
		fmt.Fprintf(out, "%s[data-book=\"%d\"]{", scope, i)
		for _, name := range names {
			out.WriteString("--" + name + ":" + bar[name].String() + ";")
		}
		out.WriteString("}")
	}
}

func families(names []string) string {
	var out []string
	for _, name := range names {
		// 老一些的 Mac 上没有苹方。
		if name == "sans-serif" {
			out = append(out, `"Hiragino Sans GB"`)
		}
		if strings.Contains(name, " ") {
			name = strconv.Quote(name)
		}
		out = append(out, name)
	}
	return strings.Join(out, ",")
}

type rgb [3]float64

func parseColor(hex string) rgb {
	hex = strings.TrimPrefix(hex, "#")
	if len(hex) == 3 {
		hex = string([]byte{hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]})
	}
	var out rgb
	for i := range out {
		value, err := strconv.ParseUint(hex[2*i:2*i+2], 16, 8)
		if err != nil {
			panic("颜色写错了：" + hex)
		}
		out[i] = float64(value)
	}
	return out
}

// mixed 掺进 share 这么多的另一种颜色。
func (c rgb) mixed(other rgb, share float64) rgb {
	for i := range c {
		c[i] += (other[i] - c[i]) * share
	}
	return c
}

func (c rgb) String() string {
	return fmt.Sprintf("#%02x%02x%02x", int(c[0]+.5), int(c[1]+.5), int(c[2]+.5))
}

func (c rgb) isLight() bool { return 0.2126*c[0]+0.7152*c[1]+0.0722*c[2] > 118 }

// FontFaces 是西文字体。中文用系统自己的，一套中文字体有好几兆，不值得让访客等。
func FontFaces(base string) string {
	faces := []struct{ family, file, weights string }{
		{"Markio Serif", "markio-serif", "400 700"}, {"Newsreader", "newsreader", "400 700"}, {"Inter", "inter", "400 800"}, {"Archivo", "archivo", "400 700"},
		{"Figtree", "figtree", "400 800"}, {"Chivo Mono", "chivo-mono", "400 600"}, {"JetBrains Mono", "jetbrains-mono", "400 600"},
	}
	var out strings.Builder
	for _, it := range faces {
		fmt.Fprintf(&out, `@font-face{font-family:%q;src:url(%s%s.woff2) format("woff2");font-weight:%s;font-display:swap;unicode-range:U+0020-007E,U+00A0-024F,U+2013,U+2190-2193,U+2212,U+2248,U+2264,U+2265,U+20AC}`,
			it.family, base, it.file, it.weights)
	}
	// 数学字体只有页面上有公式时才会去取。
	fmt.Fprintf(&out, `@font-face{font-family:"Markio Math";src:url(%smarkio-math.woff2) format("woff2");font-display:swap}`, base)
	return out.String()
}

// Font 是一个字体文件。
func Font(name string) ([]byte, error) {
	return design.Files.ReadFile("fonts/" + path.Base(name))
}

// Icon 是 Markio 的图标。
func Icon() []byte {
	data, err := design.Files.ReadFile("brand/icon-light-256.png")
	if err != nil {
		panic(err)
	}
	return data
}
