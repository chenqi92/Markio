package web

import (
	"errors"
	"net/http"
	"strings"

	"github.com/chenqi92/Markio/server/internal/wechat"
)

type wechatPanel struct {
	AppID     string
	HasSecret bool
}

func (s *Server) hasWeChat() bool {
	sec := s.hidden()
	return strings.TrimSpace(sec.WeChatAppID) != "" && strings.TrimSpace(sec.WeChatSecret) != ""
}

func (s *Server) routeWeChat(owner func(string, http.HandlerFunc)) {
	owner("GET /desk/set/wechat", func(w http.ResponseWriter, _ *http.Request) {
		s.wechatPage(w, http.StatusOK, func(*panel) {})
	})
	owner("POST /desk/set/wechat", s.takeWeChat)
}

func (s *Server) wechatPage(w http.ResponseWriter, status int, how func(*panel)) {
	it := s.setPanel("wechat", "公众号")
	sec := s.hidden()
	it.WeChat = wechatPanel{
		AppID:     sec.WeChatAppID,
		HasSecret: sec.WeChatSecret != "",
	}
	how(&it)
	s.show(w, status, "wechat", it)
}

func (s *Server) takeWeChat(w http.ResponseWriter, r *http.Request) {
	do := r.PostFormValue("do")
	if do == "forget" {
		if err := s.hide(func(it *Secrets) {
			it.WeChatAppID = ""
			it.WeChatSecret = ""
		}); err != nil {
			s.broken(w, err)
			return
		}
		back(w, r, "/desk/set/wechat")
		return
	}
	appID := strings.TrimSpace(r.PostFormValue("appid"))
	secret := strings.TrimSpace(r.PostFormValue("secret"))
	cur := s.hidden()
	if secret == "" {
		secret = cur.WeChatSecret
	}
	if appID == "" || secret == "" {
		s.wechatPage(w, http.StatusBadRequest, func(it *panel) {
			it.WeChat.AppID = appID
			it.Problem = "AppID 和 AppSecret 都要填。"
		})
		return
	}
	if err := s.hide(func(it *Secrets) {
		it.WeChatAppID = appID
		it.WeChatSecret = secret
	}); err != nil {
		s.broken(w, err)
		return
	}
	if do == "try" {
		if err := s.wechat.Verify(r.Context(), appID, secret); err != nil {
			s.wechatPage(w, http.StatusOK, func(it *panel) { it.Problem = err.Error() + "。" })
			return
		}
		s.wechatPage(w, http.StatusOK, func(it *panel) { it.Done = "连上了，凭据和 IP 白名单都对。" })
		return
	}
	s.wechatPage(w, http.StatusOK, func(it *panel) { it.Done = "存好了。" })
}

// ---------- 客户端 /api/v1/wechat ----------

func (s *Server) apiWeChat(*http.Request) (any, error) {
	return struct {
		Configured bool   `json:"configured"`
		BackendURL string `json:"backendUrl"`
	}{s.hasWeChat(), wechat.BackendURL}, nil
}

func (s *Server) apiWeChatDraft(r *http.Request) (any, error) {
	var req wechat.DraftRequest
	if err := take(r, &req); err != nil {
		return nil, err
	}
	sec := s.hidden()
	res, err := s.wechat.SaveDraft(r.Context(), sec.WeChatAppID, sec.WeChatSecret, req)
	if err != nil {
		var prob *wechat.Problem
		if errors.As(err, &prob) {
			status := http.StatusBadGateway
			switch prob.Code {
			case "unconfigured", "empty_content", "too_long", "bad_image", "bad_image_type", "image_too_large", "cover_too_large", "invalid_content":
				status = http.StatusBadRequest
			case "bad_credentials", "secret_frozen", "ip_not_whitelisted", "no_permission":
				status = http.StatusForbidden
			}
			return nil, &apiError{status: status, Code: prob.Code, Message: prob.Message}
		}
		return nil, err
	}
	return res, nil
}
