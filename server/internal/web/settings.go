package web

import (
	"net/http"
	"path/filepath"
	"strings"

	"github.com/chenqi92/Markio/server/internal/backup"
	"github.com/chenqi92/Markio/server/internal/bell"
	"github.com/chenqi92/Markio/server/internal/disk"
)

// Secrets 是交给别人用的几把钥匙，单独放一个文件，网页上只说有没有，不再显示。
type Secrets struct {
	// Model 是模型的密钥，ModelAt 是它只能发去的地方。
	Model   string `json:"model,omitempty"`
	ModelAt string `json:"modelAt,omitempty"`
	// Ways 里的网址带着密钥，整个算。
	Ways bell.Ways `json:"ways,omitzero"`
	// Seal 是锁备份里密码和密钥用的，从口令算出来，口令自己不存。
	Seal *backup.Seal `json:"seal,omitempty"`
	// 公众号草稿箱用的开发者凭据，不带出服务端。
	WeChatAppID  string `json:"wechatAppId,omitempty"`
	WeChatSecret string `json:"wechatSecret,omitempty"`
}

func (s *Server) secretsFile() string { return filepath.Join(s.folder, "secrets.json") }

func (s *Server) hidden() Secrets {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.secrets
}

// hide 改那几把钥匙。
func (s *Server) hide(how func(*Secrets)) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.secrets
	how(&next)
	if next == s.secrets {
		return nil
	}
	err := disk.Save(s.secretsFile(), next)
	if err == nil {
		s.secrets = next
	}
	return err
}

// sections 是设置里的几页。
var sections = []choice{{ID: "answers", Name: "回答"}, {ID: "alerts", Name: "提醒"}, {ID: "people", Name: "来的人"}, {ID: "wechat", Name: "公众号"}, {ID: "backup", Name: "备份"}, {ID: "state", Name: "运行情况"}}

func (s *Server) routeSettings(owner func(string, http.HandlerFunc)) {
	owner("GET /desk/set", func(w http.ResponseWriter, r *http.Request) { back(w, r, "/desk/set/"+sections[0].ID) })
	s.routeModel(owner)
	s.routeAlerts(owner)
	s.routePeople(owner)
	s.routeWeChat(owner)
	s.routeKeeping(owner)
	owner("GET /desk/set/state", s.serveState)
}

func (s *Server) setPanel(section, title string) panel {
	it := s.panel("set", title)
	it.Section = section
	return it
}

// learnAddress 第一次登录时记下网站的地址，后来换成加密的也跟着换。填过的不动。
func (s *Server) learnAddress(at string) {
	so := s.current().Address
	if so != "" && (!strings.HasPrefix(so, "http://") || !strings.HasPrefix(at, "https://")) || so == at {
		return
	}
	if err := s.adjust(func(it *Settings) { it.Address = at }); err != nil {
		s.note("设置", "网站的地址没存下来", err)
	}
}
