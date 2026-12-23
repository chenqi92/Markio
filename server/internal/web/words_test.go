package web

import (
	"net/http"
	"strings"
	"testing"
	"time"

	"github.com/chenqi92/Markio/server/internal/shelf"
)

func Test日子按时区写(t *testing.T) {
	at := func(name string) *time.Location {
		t.Helper()
		zone, err := time.LoadLocation(name)
		if err != nil {
			t.Fatal(err)
		}
		return zone
	}
	// 北京 12 月 23 日早上 5 点 10 分，洛杉矶还是 22 日下午。
	now := time.Date(2026, 12, 22, 21, 10, 0, 0, time.UTC)
	for _, it := range []struct {
		zone   string
		t      time.Time
		moment string
	}{
		{"UTC", now, "今天 21:10"},
		{"Asia/Shanghai", now, "今天 05:10"},
		{"Asia/Shanghai", now.Add(-6 * time.Hour), "昨天 23:10"},
		{"America/Los_Angeles", now.Add(-6 * time.Hour), "今天 07:10"},
		{"America/Los_Angeles", now.Add(-14 * time.Hour), "昨天 23:10"},
		{"Asia/Kolkata", now.AddDate(0, 0, -5), "12 月 18 日 02:40"},
		// 跨年的那几个小时，看的是当地是哪一年。
		{"Asia/Shanghai", time.Date(2025, 12, 31, 17, 0, 0, 0, time.UTC), "1 月 1 日 01:00"},
		{"America/Los_Angeles", time.Date(2025, 12, 31, 17, 0, 0, 0, time.UTC), "2025 年 12 月 31 日 09:00"},
	} {
		zone := at(it.zone)
		if got := moment(it.t.In(zone), now.In(zone)); got != it.moment {
			t.Errorf("%s 得到 %s，应为 %s", it.zone, got, it.moment)
		}
	}
	for name, want := range map[string]string{"UTC": "UTC+0", "Asia/Shanghai": "UTC+8", "Asia/Kolkata": "UTC+5:30", "America/St_Johns": "UTC-3:30", "America/Los_Angeles": "UTC-8"} {
		if got := offset(now.In(at(name))); got != want {
			t.Errorf("%s 得到 %s，应为 %s", name, got, want)
		}
	}
	for _, it := range zones {
		at(it.ID)
	}
}

func Test页面上的日子(t *testing.T) {
	p := open(t, map[string]string{"书/甲.md": "---\ndate: 2020-12-01\n---\n# 甲\n\n写了日子的。\n", "书/乙.md": "# 乙\n\n没写日子的，看文件。\n"})
	p.publish("书", "书/甲.md", "书/乙.md")
	pages := map[string]*shelf.Page{}
	for _, it := range p.server.site.Load().Volumes[0].Pages {
		pages[it.Title] = it
	}
	pages["乙"].Time = time.Date(2020, 11, 30, 20, 0, 0, 0, time.UTC)
	at := p.post(p.guest, "/ask", "text", "在吗").Header.Get("Location")
	for zone, want := range map[string]string{"Asia/Shanghai": "2020 年 12 月 1 日", "America/Los_Angeles": "2020 年 11 月 30 日"} {
		if got := p.post(p.owner, "/desk/look", "name", "书房", "loose", "散页", "skin", "", "open", "on", "zone", zone); got.StatusCode != http.StatusSeeOther {
			t.Fatal(got.StatusCode)
		}
		pages["乙"] = p.server.site.Load().At("书/乙.md")
		pages["乙"].Time = time.Date(2020, 11, 30, 20, 0, 0, 0, time.UTC)
		// 只写了日子的，在哪里看都是那一天，浏览器也不换算。
		if got := p.get(p.guest, pages["甲"].URL); !strings.Contains(got.body, `<time datetime="2020-12-01">2020 年 12 月 1 日</time>`) {
			t.Errorf("%s 写了日子的不对：%s", zone, got.body)
		}
		// 带钟点的按设的时区写，后面由浏览器换成访客自己的。
		if got := p.get(p.guest, pages["乙"].URL); !strings.Contains(got.body, `<time datetime="2020-11-30T20:00:00Z" data-as="day">`+want+`</time>`) {
			t.Errorf("%s 没写日子的不对：%s", zone, got.body)
		}
		if got := p.get(p.owner, "/desk/look"); !strings.Contains(got.body, `<option value="`+zone+`" selected>`) {
			t.Errorf("设置里看不出选了 %s", zone)
		}
	}
	if got := p.get(p.guest, at); !strings.Contains(got.body, `Z" data-as="moment">今天 `) {
		t.Errorf("问题的时间不对：%s", got.body)
	}
	// 乱写的不收，空的是跟服务器。
	p.post(p.owner, "/desk/look", "zone", "没有/这里", "open", "on")
	if got := p.server.current().Zone; got != "America/Los_Angeles" && got != "Asia/Shanghai" {
		t.Errorf("收下了 %q", got)
	}
	p.post(p.owner, "/desk/look", "zone", "", "open", "on")
	if got := p.server.current().Zone; got != "" || p.server.look.Load().zone != time.Local {
		t.Errorf("没跟着服务器：%q", got)
	}
}
