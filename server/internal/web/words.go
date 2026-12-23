package web

import (
	"fmt"
	"html/template"
	"time"
)

// 日期、大小和图标的写法。

// day 是只写到哪一天，今年的不写年份。
func day(t time.Time) string {
	t = t.Local()
	if t.Year() == time.Now().Year() {
		return fmt.Sprintf("%d 月 %d 日", t.Month(), t.Day())
	}
	return fmt.Sprintf("%d 年 %d 月 %d 日", t.Year(), t.Month(), t.Day())
}

// moment 是写到哪一分。
func moment(t time.Time) string {
	clock := t.Local().Format("15:04")
	switch days := daysAgo(t); days {
	case 0:
		return "今天 " + clock
	case 1:
		return "昨天 " + clock
	}
	return day(t) + " " + clock
}

func daysAgo(t time.Time) int {
	start := func(t time.Time) time.Time {
		year, month, day := t.Local().Date()
		return time.Date(year, month, day, 12, 0, 0, 0, time.UTC)
	}
	return int(start(time.Now()).Sub(start(t)).Hours()) / 24
}

// ago 是过了多久。
func ago(t time.Time) string {
	switch past := time.Since(t); {
	case past < time.Minute:
		return "刚刚"
	case past < time.Hour:
		return fmt.Sprintf("%d 分钟前", int(past.Minutes()))
	case past < 24*time.Hour:
		return fmt.Sprintf("%d 小时前", int(past.Hours()))
	case past < 30*24*time.Hour:
		return fmt.Sprintf("%d 天前", int(past.Hours())/24)
	}
	return day(t)
}

func sizeOf(bytes int64) string {
	switch {
	case bytes < 1000:
		return fmt.Sprintf("%d 字节", bytes)
	case bytes < 1_000_000:
		return fmt.Sprintf("%.0f KB", float64(bytes)/1000)
	}
	return fmt.Sprintf("%.1f MB", float64(bytes)/1_000_000)
}

var icons = map[string]string{
	"arrow":  `<path d="M3.5 9h11M10 4.5 14.5 9 10 13.5"/>`,
	"back":   `<path d="M14.5 9h-11M8 4.5 3.5 9 8 13.5"/>`,
	"find":   `<circle cx="8" cy="8" r="4.7"/><path d="m11.6 11.6 3.4 3.4"/>`,
	"list":   `<path d="M3 5h12M3 9h12M3 13h7"/>`,
	"check":  `<path d="m3.5 9.5 3.6 3.5 7.4-8"/>`,
	"copy":   `<rect x="6" y="6" width="9" height="9" rx="2"/><path d="M12 6V4.5A1.5 1.5 0 0 0 10.500 3h-6A1.5 1.5 0 0 0 3 4.500v6A1.5 1.5 0 0 0 4.500 12H6"/>`,
	"out":    `<path d="M7.500 4H5a1.500 1.500 0 0 0-1.500 1.500V13A1.500 1.500 0 0 0 5 14.500h7.500A1.500 1.500 0 0 0 14 13v-2.500M10 3.500h4.500V8M14.500 3.500 8.500 9.500"/>`,
	"chat":   `<path d="M3 5.500A1.500 1.500 0 0 1 4.500 4h9A1.500 1.500 0 0 1 15 5.500v6a1.500 1.500 0 0 1-1.500 1.500H8l-3.500 2.500V13A1.500 1.500 0 0 1 3 11.500z"/>`,
	"book":   `<path d="M4 4.500A1.500 1.500 0 0 1 5.500 3H14v9.500H5.500A1.500 1.500 0 0 0 4 14zM4 14a1.500 1.500 0 0 0 1.500 1.500H14v-3"/>`,
	"look":   `<path d="M9 3a6 6 0 1 0 0 12c1.200 0 1.500-.8 1.200-1.600-.4-1 .2-1.900 1.300-1.900H13a2 2 0 0 0 2-2C15 5.900 12.300 3 9 3z"/><path d="M6.200 8.500h.01M8.500 6h.01M11.500 6.800h.01"/>`,
	"device": `<rect x="5" y="2.500" width="8" height="13" rx="1.800"/><path d="M8.300 13h1.400"/>`,
	"plus":   `<path d="M9 4v10M4 9h10"/>`,
	"gap":    `<path d="M6.700 7a2.300 2.300 0 1 1 3.300 2.100c-.7.400-1 .8-1 1.600M9 13.200h.01"/><circle cx="9" cy="9" r="6.300"/>`,
}

func icon(name string) template.HTML {
	return template.HTML(`<svg class="ic" viewBox="0 0 18 18" aria-hidden="true">` + icons[name] + `</svg>`)
}
