package skin

import (
	"encoding/json"
	"fmt"
	"math"
	"slices"
	"strconv"
	"strings"
)

// 图表照主题的颜色和字体来。几个客户端用的是同一份设置，改这里要一起改。

// roles 是图表里的哪几种颜色，用我们的哪一个。
var roles = map[string]string{
	"sunk":    "primaryColor mainBkg actorBkg labelBoxBkgColor sectionBkgColor sectionBkgColor2",
	"ink":     "primaryTextColor tertiaryTextColor nodeTextColor textColor titleColor labelTextColor actorTextColor signalTextColor loopTextColor taskTextOutsideColor taskTextDarkColor pieTitleTextColor pieLegendTextColor",
	"ink2":    "lineColor signalColor",
	"edge":    "primaryBorderColor secondaryBorderColor nodeBorder clusterBorder noteBorderColor actorBorder actorLineColor labelBoxBorderColor activationBorderColor doneTaskBorderColor",
	"wash":    "secondaryColor noteBkgColor activationBkgColor",
	"washInk": "secondaryTextColor noteTextColor",
	"page":    "tertiaryColor clusterBkg edgeLabelBackground altSectionBkgColor pieStrokeColor pieOuterStrokeColor",
	"line":    "tertiaryBorderColor gridColor doneTaskBkgColor",
	"need":    "todayLineColor",
	"bad":     "critBkgColor critBorderColor",
}

// clear 是字和底色差多少才看得清。
const clear = 4.5

func (c rgb) luminance() float64 {
	part := func(value float64) float64 {
		if value /= 255; value <= .04045 {
			return value / 12.92
		}
		return math.Pow((value+.055)/1.055, 2.4)
	}
	return .2126*part(c[0]) + .7152*part(c[1]) + .0722*part(c[2])
}

func (c rgb) contrast(other rgb) float64 {
	one, two := c.luminance()+.05, other.luminance()+.05
	return max(one, two) / min(one, two)
}

// Diagram 是画图表的程序要的设置，写成 JSON。
func (s *Skin) Diagram(isDark bool) string {
	colors, covers := s.Light, s.Covers
	if isDark {
		colors, covers = s.Dark, s.CoversDark
	}
	color := func(name string) rgb { return parseColor(colors[name]) }
	hex := func(name string) string { return color(name).String() }
	cover := func(at int) rgb { return parseColor(covers[at%len(covers)]) }
	// 写在颜色块上的字：纸和墨里挑看得清的那一个。
	inks := []rgb{color("page"), color("ink")}
	better := func(score func(rgb) float64) rgb {
		if score(inks[1]) > score(inks[0]) {
			return inks[1]
		}
		return inks[0]
	}
	// 不深不浅的颜色，纸和墨都看不太清，就离字远一点。
	block := func(at int) (back, ink rgb) {
		so := cover(at)
		ink = better(so.contrast)
		far := inks[0]
		if ink == inks[0] {
			far = inks[1]
		}
		back = so
		for share := .05; ink.contrast(back) < clear && share < 1; share += .05 {
			back = so.mixed(far, share)
		}
		return back, ink
	}
	// 饼图、甘特图里几块共用一种字的颜色：挑合得来的颜色多的那种字，合不来的颜色不用。
	ink := better(func(one rgb) (count float64) {
		for at := range 12 {
			if one.contrast(cover(at)) >= clear {
				count++
			}
		}
		return count
	})
	var fits []string
	add := func(it rgb) {
		if ink.contrast(it) >= clear && !slices.Contains(fits, it.String()) {
			fits = append(fits, it.String())
		}
	}
	for at := range 12 {
		add(cover(at))
	}
	// 颜色少的主题，几块要分得开，再添几种淡一点的。
	if own := slices.Clone(fits); len(own) < 4 {
		for _, it := range own {
			add(parseColor(it).mixed(ink, .2))
			add(parseColor(it).mixed(ink, .35))
		}
	}
	if len(fits) == 0 {
		fits = []string{hex("sunk")}
	}
	px := func(share float64) string { return strconv.Itoa(int(math.Round(s.Type.Size*share))) + "px" }
	var backs, distinct []string
	for at := range 12 {
		back, _ := block(at)
		backs = append(backs, back.String())
		if !slices.Contains(distinct, back.String()) {
			distinct = append(distinct, back.String())
		}
	}
	fonts := families(s.Fonts.UI)
	if !strings.HasSuffix(fonts, "sans-serif") {
		fonts += ",sans-serif"
	}
	theme := map[string]any{
		"darkMode": isDark, "background": hex("page"), "fontFamily": fonts, "fontSize": px(.88),
		"taskBkgColor": fits[0], "taskBorderColor": fits[0], "activeTaskBkgColor": fits[1%len(fits)], "activeTaskBorderColor": fits[1%len(fits)],
		"taskTextColor": ink.String(), "taskTextLightColor": ink.String(), "pieSectionTextColor": ink.String(),
		"pieOpacity": "1", "pieTitleTextSize": px(1), "pieSectionTextSize": px(.85), "pieLegendTextSize": px(.85),
		"xyChart": map[string]any{
			"backgroundColor": hex("page"), "titleColor": hex("ink"), "xAxisLabelColor": hex("ink2"), "yAxisLabelColor": hex("ink2"), "xAxisTitleColor": hex("ink"), "yAxisTitleColor": hex("ink"),
			"xAxisLineColor": hex("edge"), "yAxisLineColor": hex("edge"), "xAxisTickColor": hex("edge"), "yAxisTickColor": hex("edge"), "plotColorPalette": strings.Join(distinct, ","),
		},
	}
	for role, names := range roles {
		for _, name := range strings.Fields(names) {
			theme[name] = hex(role)
		}
	}
	for at := range 12 {
		back, on := block(at)
		theme[fmt.Sprintf("pie%d", at+1)], theme[fmt.Sprintf("cScale%d", at)], theme[fmt.Sprintf("cScaleLabel%d", at)] = fits[at%len(fits)], back.String(), on.String()
		if at < 8 {
			theme[fmt.Sprintf("git%d", at)], theme[fmt.Sprintf("gitBranchLabel%d", at)], theme[fmt.Sprintf("fillType%d", at)] = back.String(), on.String(), back.String()
		}
	}
	look := map[string]any{
		"startOnLoad": false, "securityLevel": "strict", "suppressErrorRendering": true, "theme": "base", "themeVariables": theme, "fontFamily": fonts, "htmlLabels": false,
		// 时间线的轴用的是块里那种字的颜色，画在纸上看不见；下面那一排还会自己调亮，字就看不清了。
		"themeCSS": ".lineWrapper line{stroke:" + hex("ink2") + "}.eventWrapper{filter:none}",
	}
	for _, kind := range []string{"flowchart", "class", "state"} {
		look[kind] = map[string]any{"htmlLabels": false, "useMaxWidth": false}
	}
	for _, kind := range []string{"sequence", "gantt", "er", "pie", "mindmap", "timeline", "journey", "gitGraph"} {
		look[kind] = map[string]any{"useMaxWidth": false}
	}
	look["gantt"] = map[string]any{"useMaxWidth": false, "useWidth": 720}
	out, err := json.Marshal(look)
	if err != nil {
		panic(err)
	}
	return string(out)
}
