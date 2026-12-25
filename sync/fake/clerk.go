package main

import (
	"fmt"
	"net/http"
	"net/url"
	"strings"
)

const bearer = "Bearer T1"

// clerk 管令牌：接口用的是 T1、T2……，单位那台 SharePoint 用的是 S1、S2……，续期的是 R1、R2……。T1 和 R1 一开始就有。
type clerk struct {
	manner
	leak        func(string)
	issued      int
	graph, site map[string]bool
	refresh     map[string]bool
	scope       string
}

func newClerk(m manner, leak func(string), scope string) *clerk {
	return &clerk{manner: m, leak: leak, scope: scope, issued: 1, graph: map[string]bool{bearer: true}, site: map[string]bool{}, refresh: map[string]bool{"R1": true}}
}

func isToken(q *http.Request) bool {
	return strings.HasSuffix(q.URL.Path, "/oauth2/v2.0/token") || strings.HasSuffix(q.URL.Path, "/oauth2/token")
}

// exchange 换令牌。门口不对的换不成，还要记一笔：续期令牌是最要紧的一样，拿着它什么都换得到。
func (c *clerk) exchange(w http.ResponseWriter, q *http.Request, body []byte, isHere bool) {
	if !isHere {
		c.leak("续期令牌送错了地方：" + q.URL.Path)
		http.NotFound(w, q)
		return
	}
	c.renew(w, q, body)
}

// open 看接口的令牌对不对。
func (c *clerk) open(w http.ResponseWriter, q *http.Request) bool {
	key := q.Header.Get("Authorization")
	if c.graph[key] {
		return true
	}
	if c.site[key] {
		c.leak("SharePoint 的令牌送到了接口：" + q.Method + " " + q.URL.Path)
	}
	w.WriteHeader(http.StatusUnauthorized)
	return false
}

// bare 是地址自己就是凭据的：带了令牌的不认。
func (c *clerk) bare(w http.ResponseWriter, q *http.Request) bool {
	if q.Header.Get("Authorization") == "" {
		return true
	}
	c.leak("不该带令牌的带了：" + q.Method + " " + q.URL.Path)
	w.WriteHeader(http.StatusUnauthorized)
	return false
}

// inside 是单位那台主机：只认它自己的令牌。没带的不算错，头一次总要先问一下才知道。
func (c *clerk) inside(w http.ResponseWriter, q *http.Request) bool {
	key := q.Header.Get("Authorization")
	if c.site[key] {
		return true
	}
	if key != "" {
		c.leak("别处的令牌送到了 SharePoint：" + q.Method + " " + q.URL.Path)
	}
	w.WriteHeader(http.StatusUnauthorized)
	return false
}

// renew 只管续期那一种：公开的客户端，不带密钥。
func (c *clerk) renew(w http.ResponseWriter, q *http.Request, body []byte) {
	no := func(code string) {
		tell(w, http.StatusBadRequest, map[string]any{"error": code, "error_description": code})
	}
	form, err := url.ParseQuery(string(body))
	old := form.Get("refresh_token")
	switch {
	case q.Header.Get("Authorization") != "":
		c.leak("换令牌的时候又带了令牌")
		no("invalid_request")
		return
	case err != nil || q.Method != http.MethodPost || !strings.HasPrefix(q.Header.Get("Content-Type"), "application/x-www-form-urlencoded") || form.Get("grant_type") != "refresh_token":
		no("invalid_request")
		return
	case form.Get("client_id") == "" || form.Has("client_secret"):
		no("invalid_client")
		return
	case !c.refresh[old]:
		no("invalid_grant")
		return
	}
	scope, letter, table := form.Get("scope"), "T", c.graph
	if c.scope != "" && scope != c.scope {
		// 一次只能要一台主机的，写的是它自己的地址。
		if c.host == "" || scope != "https://"+c.host+"/.default offline_access" {
			no("invalid_scope")
			return
		}
		if c.refuse {
			tell(w, http.StatusBadRequest, map[string]any{"error": "invalid_grant", "suberror": "consent_required", "error_codes": []int{65001}, "error_description": "AADSTS65001"})
			return
		}
		letter, table = "S", c.site
	}
	c.issued++
	access := fmt.Sprintf("%s%d", letter, c.issued)
	table["Bearer "+access] = true
	out := map[string]any{"token_type": "Bearer", "expires_in": 3600, "access_token": access}
	// Dropbox 的续期令牌一直是那一个。
	if c.scope != "" {
		fresh := fmt.Sprintf("R%d", c.issued)
		c.refresh[fresh] = true
		out["refresh_token"], out["scope"] = fresh, scope
		if c.rotate {
			delete(c.refresh, old)
		}
	}
	tell(w, http.StatusOK, out)
}
