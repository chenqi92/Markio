package web

import (
	"context"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/chenqi92/Markio/server/internal/bell"
	"github.com/chenqi92/Markio/server/internal/talk"
)

// 有问题一直没回、有人留了联系方式时告诉站主。一批只说一次。

// Alerts 是什么时候说、说到什么份上。
type Alerts struct {
	// Wait 是问了多少分钟还没回就说，空的是十分钟。
	Wait int `json:"wait,omitempty"`
	// ShowContact 是把联系方式也写进去。平常遮掉：提醒要经过别人的服务器。
	ShowContact bool `json:"showContact,omitempty"`
}

// waits 是能选的几种。
var waits = []struct {
	minutes int
	name    string
}{{10, "十分钟"}, {60, "一小时"}, {240, "四小时"}, {1440, "一天"}}

const (
	// breath 是留了联系方式的等多久再说，免得对方正一句一句地写。
	breath = time.Minute
	// between 是两次提醒之间最少隔多久。
	between = 10 * time.Minute
	// maxItems 是一次最多带几个问题。
	maxItems = 50
)

// ringer 是提醒走到哪一步了。
type ringer struct {
	mu sync.Mutex
	// after 之前先不说，failed 是连着几次一样都没说成。
	after  time.Time
	failed int
	// troubles 是哪几种办法上次没说成，和为什么。
	troubles map[bell.Way]string
}

func (r *ringer) trouble(way bell.Way) string {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.troubles[way]
}

func (r *ringer) say(way bell.Way, err error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.troubles == nil {
		r.troubles = map[bell.Way]string{}
	}
	delete(r.troubles, way)
	if err != nil {
		r.troubles[way] = err.Error()
	}
}

func (s *Server) ring(ctx context.Context, now time.Time) {
	set, ways := s.current().Alerts, s.hidden().Ways
	if len(ways.Set()) == 0 {
		return
	}
	s.ringer.mu.Lock()
	isEarly := now.Before(s.ringer.after)
	s.ringer.mu.Unlock()
	if isEarly {
		return
	}
	wait := set.Wait
	if wait <= 0 {
		wait = waits[0].minutes
	}
	due := s.talk.Due(now.Add(-time.Duration(wait)*time.Minute), now.Add(-breath))
	if len(due) == 0 {
		return
	}
	it := s.alert(due, set.ShowContact)
	isHeard := false
	for _, way := range ways.Set() {
		err := s.bell.Ring(ctx, ways, way, it)
		s.ringer.say(way, err)
		if err != nil {
			s.notes.add("提醒", bell.Names[way]+"没说成："+err.Error())
		}
		isHeard = isHeard || err == nil
	}
	s.ringer.mu.Lock()
	defer s.ringer.mu.Unlock()
	// 一样都没说成的过一会儿再来，越等越久。
	if !isHeard {
		s.ringer.failed++
		s.ringer.after = now.Add(min(time.Hour, time.Minute<<min(s.ringer.failed, 6)))
		return
	}
	s.ringer.failed, s.ringer.after = 0, now.Add(between)
	if err := s.talk.MarkTold(due); err != nil {
		s.note("提醒", "说过了没记下来", err)
	}
}

// alert 把等着的几个问题写成一次提醒。
func (s *Server) alert(due []talk.Asked, showsContact bool) bell.Message {
	it := bell.Message{Site: s.current().Name, Title: strconv.Itoa(len(due)) + " 个问题等你回"}
	base := s.current().Address
	if base != "" {
		it.URL = base + "/desk/questions"
		if len(due) == 1 {
			it.URL += "/" + due[0].ID
		}
	}
	for i, one := range due {
		if i == maxItems {
			it.More = len(due) - maxItems
			break
		}
		item := bell.Item{ID: one.ID, Question: talk.Redact(one.Question), HasContact: one.HasContact, Time: one.Last.Time}
		if showsContact {
			item.Question = one.Question
			if one.HasContact && one.Last.Text != one.Question {
				item.Question += " / " + cut(strings.Join(strings.Fields(one.Last.Text), " "), 200)
			}
		}
		if base != "" {
			item.URL = base + "/desk/questions/" + one.ID
		}
		it.Items = append(it.Items, item)
	}
	return it
}

// ---------- 设置里的那一页 ----------

// wayPanel 是一种办法。
type wayPanel struct {
	ID, Name string
	IsSet    bool
	// Host 是填的网址在哪里，不带后面的密钥。
	Host    string
	Trouble string
	Mail    bell.Mail
	// HasSecret 是签名的密钥填过了。
	HasSecret bool
}

func (s *Server) routeAlerts(owner func(string, http.HandlerFunc)) {
	owner("GET /desk/set/alerts", func(w http.ResponseWriter, r *http.Request) { s.alertPage(w, http.StatusOK, r, func(*panel) {}) })
	owner("POST /desk/set/alerts", s.takeAlerts)
}

func (s *Server) alertPage(w http.ResponseWriter, status int, r *http.Request, how func(*panel)) {
	it := s.setPanel("alerts", "提醒")
	it.Address = s.address(r)
	ways := s.hidden().Ways
	set := map[bell.Way]bool{}
	for _, way := range ways.Set() {
		set[way] = true
	}
	for _, one := range []wayPanel{
		{ID: string(bell.Bark), Host: hostOf(ways.Bark)}, {ID: string(bell.Feishu), Host: hostOf(ways.Feishu), HasSecret: ways.FeishuSecret != ""}, {ID: string(bell.WeCom), Host: hostOf(ways.WeCom)},
		{ID: string(bell.Email), Host: ways.Mail.To, Mail: ways.Mail, HasSecret: ways.Mail.Password != ""}, {ID: string(bell.Webhook), Host: hostOf(ways.Webhook), HasSecret: ways.Secret != ""},
	} {
		way := bell.Way(one.ID)
		one.Name, one.IsSet, one.Trouble, one.Mail.Password = bell.Names[way], set[way], s.ringer.trouble(way), ""
		it.Ways = append(it.Ways, one)
	}
	now := s.current().Alerts.Wait
	for i, one := range waits {
		it.Zones = append(it.Zones, choice{strconv.Itoa(one.minutes), one.name, one.minutes == now || i == 0 && now == 0})
	}
	how(&it)
	s.show(w, status, "alerts", it)
}

// hostOf 是一个网址在哪里。
func hostOf(address string) string {
	_, rest, _ := strings.Cut(address, "://")
	host, _, _ := strings.Cut(rest, "/")
	return host
}

func (s *Server) takeAlerts(w http.ResponseWriter, r *http.Request) {
	do := r.PostFormValue("do")
	fail := func(why string) { s.alertPage(w, http.StatusBadRequest, r, func(it *panel) { it.Problem = why }) }
	if way, found := strings.CutPrefix(do, "drop-"); found {
		if err := s.hide(func(it *Secrets) {
			switch bell.Way(way) {
			case bell.Webhook:
				it.Ways.Webhook, it.Ways.Secret = "", ""
			case bell.Bark:
				it.Ways.Bark = ""
			case bell.Feishu:
				it.Ways.Feishu, it.Ways.FeishuSecret = "", ""
			case bell.WeCom:
				it.Ways.WeCom = ""
			case bell.Email:
				it.Ways.Mail = bell.Mail{}
			}
		}); err != nil {
			s.broken(w, err)
			return
		}
		s.ringer.say(bell.Way(way), nil)
		back(w, r, "/desk/set/alerts")
		return
	}
	address, ok := cleanAddress(r.PostFormValue("address"))
	if !ok {
		fail("网站的地址要以 https:// 或 http:// 开头。")
		return
	}
	field := func(name string) string { return strings.TrimSpace(r.PostFormValue(name)) }
	for _, name := range []string{"webhook", "bark", "feishu", "wecom"} {
		if at := field(name); at != "" {
			if _, ok := cleanAddress(at); !ok {
				fail(bell.Names[bell.Way(name)] + "的网址要以 https:// 或 http:// 开头。")
				return
			}
		}
	}
	port := 0
	if written := field("port"); written != "" {
		number, err := strconv.Atoi(written)
		if err != nil || number < 1 || number > 65535 {
			fail("端口是 1 到 65535 之间的数。")
			return
		}
		port = number
	}
	wait, _ := strconv.Atoi(field("wait"))
	err := s.adjust(func(it *Settings) {
		it.Address = address
		it.Alerts = Alerts{Wait: wait, ShowContact: r.PostFormValue("contact") == "on"}
	})
	if err == nil {
		err = s.hide(func(it *Secrets) {
			// 空着的是不换。网址换了，签名的密钥和邮箱的密码不能跟着交给新的地方。
			swap := func(to *string, name string) bool {
				value := field(name)
				isNew := value != "" && value != *to
				if isNew {
					*to = value
				}
				return isNew
			}
			if swap(&it.Ways.Webhook, "webhook") {
				it.Ways.Secret = ""
			}
			swap(&it.Ways.Secret, "secret")
			swap(&it.Ways.Bark, "bark")
			if swap(&it.Ways.Feishu, "feishu") {
				it.Ways.FeishuSecret = ""
			}
			swap(&it.Ways.FeishuSecret, "feishu-secret")
			swap(&it.Ways.WeCom, "wecom")
			if r.PostForm.Has("host") {
				mail := &it.Ways.Mail
				if host := field("host"); host != mail.Host {
					mail.Host, mail.Password = host, ""
				}
				mail.Port, mail.User, mail.From, mail.To = port, field("user"), field("from"), field("to")
				swap(&mail.Password, "mail-password")
			}
		})
	}
	if err != nil {
		s.broken(w, err)
		return
	}
	way, isTry := strings.CutPrefix(do, "try-")
	if !isTry {
		back(w, r, "/desk/set/alerts")
		return
	}
	ways := s.hidden().Ways
	ctx, stop := context.WithTimeout(r.Context(), 45*time.Second)
	defer stop()
	name := bell.Names[bell.Way(way)]
	if name == "" || !containsWay(ways.Set(), bell.Way(way)) {
		fail(name + "还没有填好。")
		return
	}
	err = s.bell.Ring(ctx, ways, bell.Way(way), bell.Message{Site: s.current().Name, Title: "试一试，收到就是通了", URL: s.address(r) + "/desk/", IsTest: true})
	s.ringer.say(bell.Way(way), err)
	s.alertPage(w, http.StatusOK, r, func(it *panel) {
		if err != nil {
			it.Problem = name + "没说成：" + err.Error()
			return
		}
		it.Done = name + "发出去了，去看看收到没有。"
	})
}

func containsWay(all []bell.Way, way bell.Way) bool {
	for _, it := range all {
		if it == way {
			return true
		}
	}
	return false
}
