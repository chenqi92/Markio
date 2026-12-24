package web

import (
	"cmp"
	"fmt"
	"html/template"
	"slices"
	"time"
	// 精简的系统里没有时区的数据，自己带着。
	_ "time/tzdata"

	"github.com/chenqi92/Markio/server/internal/shelf"
)

// 日期、大小和图标的写法。

// zones 是设置里能选的时区。
var zones = []struct{ ID, Name string }{
	{"Pacific/Honolulu", "檀香山"}, {"America/Anchorage", "安克雷奇"}, {"America/Los_Angeles", "洛杉矶、温哥华"}, {"America/Denver", "丹佛"}, {"America/Chicago", "芝加哥"},
	{"America/New_York", "纽约、多伦多"}, {"America/Halifax", "哈利法克斯"}, {"America/St_Johns", "圣约翰斯"}, {"America/Sao_Paulo", "圣保罗"}, {"Atlantic/Azores", "亚速尔"},
	{"UTC", "世界时"}, {"Europe/London", "伦敦"}, {"Europe/Paris", "巴黎、柏林"}, {"Africa/Johannesburg", "约翰内斯堡"}, {"Europe/Athens", "雅典"}, {"Africa/Cairo", "开罗"},
	{"Europe/Moscow", "莫斯科"}, {"Asia/Tehran", "德黑兰"}, {"Asia/Dubai", "迪拜"}, {"Asia/Karachi", "卡拉奇"}, {"Asia/Kolkata", "新德里"}, {"Asia/Kathmandu", "加德满都"},
	{"Asia/Dhaka", "达卡"}, {"Asia/Yangon", "仰光"}, {"Asia/Bangkok", "曼谷、河内"}, {"Asia/Shanghai", "北京、香港、台北"}, {"Asia/Singapore", "新加坡、吉隆坡"}, {"Asia/Tokyo", "东京、首尔"},
	{"Australia/Perth", "珀斯"}, {"Australia/Adelaide", "阿德莱德"}, {"Australia/Sydney", "悉尼"}, {"Pacific/Auckland", "奥克兰"},
}

// choice 是下拉里的一样。
type choice struct {
	ID, Name string
	IsOn     bool
}

// zoneChoices 是设置里那个下拉，按现在差几个小时排。
func zoneChoices(now string) []choice {
	name := func(id, name string) string { return name + "（" + offset(time.Now().In(zoneOf(id))) + "）" }
	out := []choice{{"", name("", "跟服务器"), now == ""}}
	isListed := now == ""
	for _, it := range zones {
		out = append(out, choice{it.ID, name(it.ID, it.Name), it.ID == now})
		isListed = isListed || it.ID == now
	}
	// 自己在设置文件里写了别的，也要看得到。
	if !isListed {
		out = append(out, choice{now, name(now, now), true})
	}
	seconds := func(it choice) int {
		_, east := time.Now().In(zoneOf(it.ID)).Zone()
		return east
	}
	slices.SortStableFunc(out[1:], func(a, b choice) int { return cmp.Compare(seconds(a), seconds(b)) })
	return out
}

// zoneOf 找一个时区，空的和认不出来的跟服务器。
func zoneOf(name string) *time.Location {
	if zone, err := time.LoadLocation(name); err == nil && name != "" {
		return zone
	}
	return time.Local
}

// offset 是比世界时早几个小时。
func offset(t time.Time) string {
	_, east := t.Zone()
	sign := '+'
	if east < 0 {
		sign, east = '-', -east
	}
	if minutes := east / 60 % 60; minutes > 0 {
		return fmt.Sprintf("UTC%c%d:%02d", sign, east/3600, minutes)
	}
	return fmt.Sprintf("UTC%c%d", sign, east/3600)
}

// 下面几个写法里 t 和 now 都已经换到要按着写的那个时区。site.js 里有一样的一份，两边要一起改。

// day 是只写到哪一天，今年的不写年份。
func day(t, now time.Time) string {
	if t.Year() == now.Year() {
		return fmt.Sprintf("%d 月 %d 日", t.Month(), t.Day())
	}
	return fmt.Sprintf("%d 年 %d 月 %d 日", t.Year(), t.Month(), t.Day())
}

// moment 是写到哪一分。
func moment(t, now time.Time) string {
	clock := t.Format("15:04")
	switch daysAgo(t, now) {
	case 0:
		return "今天 " + clock
	case 1:
		return "昨天 " + clock
	}
	return day(t, now) + " " + clock
}

func daysAgo(t, now time.Time) int {
	start := func(t time.Time) time.Time {
		year, month, day := t.Date()
		return time.Date(year, month, day, 12, 0, 0, 0, time.UTC)
	}
	return int(start(now).Sub(start(t)).Hours()) / 24
}

// ago 是过了多久。
func ago(t, now time.Time) string {
	switch past := now.Sub(t); {
	case past < time.Minute:
		return "刚刚"
	case past < time.Hour:
		return fmt.Sprintf("%d 分钟前", int(past.Minutes()))
	case past < 24*time.Hour:
		return fmt.Sprintf("%d 小时前", int(past.Hours()))
	case past < 30*24*time.Hour:
		return fmt.Sprintf("%d 天前", int(past.Hours())/24)
	}
	return day(t, now)
}

// here 把时间换到设置里的时区，再给出现在。
func (s *Server) here(t time.Time) (there, now time.Time) {
	zone := s.look.Load().zone
	return t.In(zone), time.Now().In(zone)
}

func (s *Server) agoOf(t time.Time) string { return ago(s.here(t)) }

// stamp 是带钟点的时间，标着准确的时刻，浏览器会换成看的人自己的时区。
func stamp(t time.Time, as, words string) template.HTML {
	return template.HTML(`<time datetime="` + t.UTC().Format(time.RFC3339) + `" data-as="` + as + `">` + words + `</time>`)
}

func (s *Server) momentOf(t time.Time) template.HTML { return stamp(t, "moment", moment(s.here(t))) }

// dayOf 是一篇写在网页上的日子。作者自己写的那一天原样放，不换算。
func (s *Server) dayOf(page *shelf.Page) template.HTML {
	if date, err := time.Parse(time.DateOnly, page.Day); err == nil {
		_, now := s.here(date)
		return template.HTML(`<time datetime="` + page.Day + `">` + day(date, now) + `</time>`)
	}
	return stamp(page.Time, "day", day(s.here(page.Time)))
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
	"set":    `<path d="M3 5.500h7M13.500 5.500H15M3 12.500h1.500M8 12.500h7"/><circle cx="11.700" cy="5.500" r="1.800"/><circle cx="6.200" cy="12.500" r="1.800"/>`,
	"gap":    `<path d="M6.700 7a2.300 2.300 0 1 1 3.300 2.100c-.7.400-1 .8-1 1.600M9 13.200h.01"/><circle cx="9" cy="9" r="6.300"/>`,
}

func icon(name string) template.HTML {
	return template.HTML(`<svg class="ic" viewBox="0 0 18 18" aria-hidden="true">` + icons[name] + `</svg>`)
}
