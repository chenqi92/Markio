package wechat

import (
	"bytes"
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"image"
	"image/color"
	"image/draw"
	"image/png"
	"io"
	"mime/multipart"
	"net/http"
	"net/textproto"
	"net/url"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode/utf8"
)

const (
	DefaultBaseURL   = "https://api.weixin.qq.com"
	BackendURL       = "https://mp.weixin.qq.com/"
	MaxInlineImage   = 1 << 20        // 1 MB
	MaxCoverImage    = 10 << 20       // 10 MB
	MaxDraftChars    = 20000          // 少于 2 万字符
	MaxDraftBytes    = 1 << 20        // 小于 1 MB
	MaxSourceURLByte = 1024           // 1 KB
)

// Problem 是微信接口返回的错，Code 给客户端程序认，Message 给人直接看。
type Problem struct {
	Errcode int
	Code    string
	Message string
}

func (p *Problem) Error() string { return p.Message }

var (
	ipPattern      = regexp.MustCompile(`\b(?:\d{1,3}\.){3}\d{1,3}\b|(?:[0-9a-fA-F]{0,4}:){2,7}[0-9a-fA-F]{0,4}`)
	dataImgPattern = regexp.MustCompile(`src="(data:image/(?:png|jpeg|jpg);base64,([^"]+))"`)
)

// DraftRequest 是客户端送来的一篇公众号草稿请求。
type DraftRequest struct {
	Title        string `json:"title"`
	Author       string `json:"author,omitempty"`
	Digest       string `json:"digest,omitempty"`
	Content      string `json:"content"`
	SourceURL    string `json:"sourceUrl,omitempty"`
	CoverDataURL string `json:"coverDataUrl,omitempty"`
	MediaID      string `json:"mediaId,omitempty"`
}

// DraftResult 是存进公众号草稿箱后的回执。
type DraftResult struct {
	MediaID    string `json:"mediaId"`
	Recreated  bool   `json:"recreated,omitempty"`
	BackendURL string `json:"backendUrl"`
}

// Client 管一个公众号的凭据缓存、传图与草稿箱读写。
type Client struct {
	BaseURL string
	HTTP    *http.Client

	mu      sync.Mutex
	appID   string
	secret  string
	token   string
	expires time.Time
}

func NewClient() *Client {
	return &Client{
		BaseURL: DefaultBaseURL,
		HTTP:    &http.Client{Timeout: 30 * time.Second},
	}
}

func (c *Client) base() string {
	if c.BaseURL != "" {
		return strings.TrimRight(c.BaseURL, "/")
	}
	return DefaultBaseURL
}

func (c *Client) client() *http.Client {
	if c.HTTP != nil {
		return c.HTTP
	}
	return http.DefaultClient
}

// Verify 主动拿一次 stable_token，给管理页“试一试”核对 AppID、密钥和 IP 白名单。
func (c *Client) Verify(ctx context.Context, appID, secret string) error {
	_, err := c.fetchToken(ctx, strings.TrimSpace(appID), strings.TrimSpace(secret), true)
	return err
}

func (c *Client) accessToken(ctx context.Context, appID, secret string, invalidate bool) (string, error) {
	appID, secret = strings.TrimSpace(appID), strings.TrimSpace(secret)
	if appID == "" || secret == "" {
		return "", &Problem{Code: "unconfigured", Message: "服务端还没有填公众号的 AppID 和 AppSecret"}
	}
	c.mu.Lock()
	if c.appID != appID || c.secret != secret || invalidate {
		c.appID, c.secret, c.token, c.expires = appID, secret, "", time.Time{}
	}
	if c.token != "" && time.Now().Before(c.expires) {
		tok := c.token
		c.mu.Unlock()
		return tok, nil
	}
	c.mu.Unlock()
	return c.fetchToken(ctx, appID, secret, false)
}

func (c *Client) fetchToken(ctx context.Context, appID, secret string, bypassCache bool) (string, error) {
	payload := map[string]any{
		"grant_type":    "client_credential",
		"appid":         appID,
		"secret":        secret,
		"force_refresh": false,
	}
	var resp struct {
		AccessToken string `json:"access_token"`
		ExpiresIn   int    `json:"expires_in"`
		Errcode     int    `json:"errcode"`
		Errmsg      string `json:"errmsg"`
	}
	if err := c.postJSON(ctx, c.base()+"/cgi-bin/stable_token", payload, &resp); err != nil {
		return "", err
	}
	if resp.Errcode != 0 || resp.AccessToken == "" {
		return "", mapProblem(resp.Errcode, resp.Errmsg, "")
	}
	ttl := max(resp.ExpiresIn-60, 30)
	if !bypassCache {
		c.mu.Lock()
		c.appID, c.secret, c.token = appID, secret, resp.AccessToken
		c.expires = time.Now().Add(time.Duration(ttl) * time.Second)
		c.mu.Unlock()
	}
	return resp.AccessToken, nil
}

// SaveDraft 上传正文内联图与封面，再新建或更新公众号草稿。绝不调用群发或自动发表。
func (c *Client) SaveDraft(ctx context.Context, appID, secret string, req DraftRequest) (DraftResult, error) {
	title := truncateRunes(strings.TrimSpace(req.Title), 32)
	if title == "" {
		title = "未命名文章"
	}
	content := strings.TrimSpace(req.Content)
	if content == "" {
		return DraftResult{}, &Problem{Code: "empty_content", Message: "正文是空的"}
	}
	author := truncateRunes(strings.TrimSpace(req.Author), 16)
	digest := truncateRunes(strings.TrimSpace(req.Digest), 120)
	sourceURL := strings.TrimSpace(req.SourceURL)
	if len(sourceURL) > MaxSourceURLByte {
		sourceURL = ""
	}

	// 1. 把正文里的 data:image/(png|jpeg);base64,... 上传到 media/uploadimg 换成 mmbiz 地址
	replacedContent, err := c.uploadInlineDataImages(ctx, appID, secret, content)
	if err != nil {
		return DraftResult{}, err
	}
	if utf8.RuneCountInString(replacedContent) >= MaxDraftChars || len(replacedContent) >= MaxDraftBytes {
		return DraftResult{}, &Problem{
			Errcode: 45002,
			Code:    "too_long",
			Message: "文章太长，微信不收。请用“拷到公众号”",
		}
	}

	// 2. 上传封面（没给封面时自动生成一张 900×383 的干净浅色封面 PNG）
	coverBytes, coverMime, coverName, err := resolveCoverBytes(req.CoverDataURL)
	if err != nil {
		return DraftResult{}, err
	}
	thumbMediaID, err := c.uploadMaterialImage(ctx, appID, secret, coverName, coverMime, coverBytes)
	if err != nil {
		return DraftResult{}, err
	}

	article := map[string]any{
		"article_type":          "news",
		"title":                 title,
		"author":                author,
		"digest":                digest,
		"content":               replacedContent,
		"content_source_url":    sourceURL,
		"thumb_media_id":        thumbMediaID,
		"need_open_comment":     0,
		"only_fans_can_comment": 0,
	}

	// 3. 有旧 media_id 先试 draft/update（articles 是单个对象）；40007 说明草稿已删或已发，自动改走 draft/add
	recreated := false
	if existing := strings.TrimSpace(req.MediaID); existing != "" {
		err := c.callWithTokenRetry(ctx, appID, secret, func(tok string) (int, string, error) {
			u := c.base() + "/cgi-bin/draft/update?access_token=" + url.QueryEscape(tok)
			var out struct {
				Errcode int    `json:"errcode"`
				Errmsg  string `json:"errmsg"`
			}
			body := map[string]any{
				"media_id": existing,
				"index":    0,
				"articles": article,
			}
			if err := c.postJSON(ctx, u, body, &out); err != nil {
				return 0, "", err
			}
			return out.Errcode, out.Errmsg, nil
		}, "")
		if err == nil {
			return DraftResult{MediaID: existing, BackendURL: BackendURL}, nil
		}
		var prob *Problem
		if errors.As(err, &prob) && prob.Errcode == 40007 {
			recreated = true
		} else {
			return DraftResult{}, err
		}
	}

	var newMediaID string
	err = c.callWithTokenRetry(ctx, appID, secret, func(tok string) (int, string, error) {
		u := c.base() + "/cgi-bin/draft/add?access_token=" + url.QueryEscape(tok)
		var out struct {
			MediaID string `json:"media_id"`
			Errcode int    `json:"errcode"`
			Errmsg  string `json:"errmsg"`
		}
		body := map[string]any{"articles": []any{article}}
		if err := c.postJSON(ctx, u, body, &out); err != nil {
			return 0, "", err
		}
		newMediaID = out.MediaID
		return out.Errcode, out.Errmsg, nil
	}, "")
	if err != nil {
		return DraftResult{}, err
	}
	if newMediaID == "" {
		return DraftResult{}, &Problem{Code: "empty_media_id", Message: "微信没有返回草稿编号"}
	}
	return DraftResult{MediaID: newMediaID, Recreated: recreated, BackendURL: BackendURL}, nil
}

func (c *Client) uploadInlineDataImages(ctx context.Context, appID, secret, html string) (string, error) {
	matches := dataImgPattern.FindAllStringSubmatchIndex(html, -1)
	if len(matches) == 0 {
		return html, nil
	}
	uploaded := map[string]string{}
	var out strings.Builder
	cursor := 0
	imgIdx := 0
	for _, m := range matches {
		imgIdx++
		dataURL := html[m[2]:m[3]]
		out.WriteString(html[cursor:m[2]])
		if remote, ok := uploaded[dataURL]; ok {
			out.WriteString(remote)
			cursor = m[3]
			continue
		}
		rawBytes, mimeType, fileName, err := decodeDataImage(dataURL, imgIdx)
		if err != nil {
			return "", err
		}
		if len(rawBytes) >= MaxInlineImage {
			return "", &Problem{
				Errcode: 40009,
				Code:    "image_too_large",
				Message: fmt.Sprintf("第 %d 张图片超过 1 MB，微信正文图片不收", imgIdx),
			}
		}
		remoteURL, err := c.uploadInlineBytes(ctx, appID, secret, fileName, mimeType, rawBytes, fmt.Sprintf("第 %d 张图片", imgIdx))
		if err != nil {
			return "", err
		}
		uploaded[dataURL] = remoteURL
		out.WriteString(remoteURL)
		cursor = m[3]
	}
	out.WriteString(html[cursor:])
	return out.String(), nil
}

func (c *Client) uploadInlineBytes(ctx context.Context, appID, secret, fileName, mimeType string, data []byte, label string) (string, error) {
	var remoteURL string
	err := c.callWithTokenRetry(ctx, appID, secret, func(tok string) (int, string, error) {
		u := c.base() + "/cgi-bin/media/uploadimg?access_token=" + url.QueryEscape(tok)
		var out struct {
			URL     string `json:"url"`
			Errcode int    `json:"errcode"`
			Errmsg  string `json:"errmsg"`
		}
		if err := c.postMultipart(ctx, u, "media", fileName, mimeType, data, &out); err != nil {
			return 0, "", err
		}
		remoteURL = out.URL
		return out.Errcode, out.Errmsg, nil
	}, label)
	return remoteURL, err
}

func (c *Client) uploadMaterialImage(ctx context.Context, appID, secret, fileName, mimeType string, data []byte) (string, error) {
	if len(data) > MaxCoverImage {
		return "", &Problem{Errcode: 40009, Code: "cover_too_large", Message: "封面图超过 10 MB"}
	}
	var mediaID string
	err := c.callWithTokenRetry(ctx, appID, secret, func(tok string) (int, string, error) {
		u := c.base() + "/cgi-bin/material/add_material?access_token=" + url.QueryEscape(tok) + "&type=image"
		var out struct {
			MediaID string `json:"media_id"`
			Errcode int    `json:"errcode"`
			Errmsg  string `json:"errmsg"`
		}
		if err := c.postMultipart(ctx, u, "media", fileName, mimeType, data, &out); err != nil {
			return 0, "", err
		}
		mediaID = out.MediaID
		return out.Errcode, out.Errmsg, nil
	}, "封面图")
	return mediaID, err
}

// callWithTokenRetry 自动处理 -1（微信忙，重试两次）和 40001/42001（凭据失效，静默换一次再试）。
func (c *Client) callWithTokenRetry(
	ctx context.Context,
	appID, secret string,
	call func(token string) (errcode int, errmsg string, err error),
	subject string,
) error {
	invalidate := false
	refreshedOnce := false
	busyTries := 0
	for {
		tok, err := c.accessToken(ctx, appID, secret, invalidate)
		if err != nil {
			return err
		}
		invalidate = false
		code, msg, err := call(tok)
		if err != nil {
			return err
		}
		if code == 0 {
			return nil
		}
		if code == -1 && busyTries < 2 {
			busyTries++
			continue
		}
		if (code == 40001 || code == 42001) && !refreshedOnce {
			refreshedOnce = true
			invalidate = true
			continue
		}
		return mapProblem(code, msg, subject)
	}
}

// postJSON 关掉 SetEscapeHTML，保证中文和 HTML 标签不写成 \uXXXX。
func (c *Client) postJSON(ctx context.Context, endpoint string, body any, into any) error {
	var buf bytes.Buffer
	enc := json.NewEncoder(&buf)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(body); err != nil {
		return err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, endpoint, &buf)
	if err != nil {
		return err
	}
	req.Header.Set("Content-Type", "application/json; charset=utf-8")
	resp, err := c.client().Do(req)
	if err != nil {
		return &Problem{Code: "network_error", Message: "连不上微信接口"}
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(io.LimitReader(resp.Body, 4<<20))
	if err != nil {
		return &Problem{Code: "network_error", Message: "读微信返回失败"}
	}
	if err := json.Unmarshal(raw, into); err != nil {
		return &Problem{Code: "bad_upstream", Message: "微信返回的不是 JSON"}
	}
	return nil
}

func (c *Client) postMultipart(ctx context.Context, endpoint, field, fileName, mimeType string, data []byte, into any) error {
	var buf bytes.Buffer
	mw := multipart.NewWriter(&buf)
	hdr := make(textproto.MIMEHeader)
	hdr.Set("Content-Disposition", fmt.Sprintf(`form-data; name=%q; filename=%q`, field, fileName))
	hdr.Set("Content-Type", mimeType)
	part, err := mw.CreatePart(hdr)
	if err != nil {
		return err
	}
	if _, err := part.Write(data); err != nil {
		return err
	}
	if err := mw.Close(); err != nil {
		return err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, endpoint, &buf)
	if err != nil {
		return err
	}
	req.Header.Set("Content-Type", mw.FormDataContentType())
	resp, err := c.client().Do(req)
	if err != nil {
		return &Problem{Code: "network_error", Message: "传图片时连不上微信接口"}
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(io.LimitReader(resp.Body, 4<<20))
	if err != nil {
		return &Problem{Code: "network_error", Message: "读传图结果失败"}
	}
	if err := json.Unmarshal(raw, into); err != nil {
		return &Problem{Code: "bad_upstream", Message: "微信传图返回的不是 JSON"}
	}
	return nil
}

func decodeDataImage(dataURL string, idx int) ([]byte, string, string, error) {
	rest, ok := strings.CutPrefix(dataURL, "data:")
	if !ok {
		return nil, "", "", &Problem{Code: "bad_image", Message: "图片不是 data URL"}
	}
	meta, b64, ok := strings.Cut(rest, ";base64,")
	if !ok {
		return nil, "", "", &Problem{Code: "bad_image", Message: "图片不是 base64 编码"}
	}
	raw, err := base64.StdEncoding.DecodeString(strings.TrimSpace(b64))
	if err != nil {
		return nil, "", "", &Problem{Code: "bad_image", Message: "图片 base64 解码失败"}
	}
	ext := "png"
	mimeType := "image/png"
	if strings.Contains(strings.ToLower(meta), "jpeg") || strings.Contains(strings.ToLower(meta), "jpg") {
		ext = "jpg"
		mimeType = "image/jpeg"
	}
	return raw, mimeType, "img-" + strconv.Itoa(idx) + "." + ext, nil
}

func resolveCoverBytes(coverDataURL string) ([]byte, string, string, error) {
	if strings.TrimSpace(coverDataURL) != "" {
		return decodeDataImage(strings.TrimSpace(coverDataURL), 0)
	}
	// 自动生成 900×383（2.35:1）简洁浅色封面 PNG
	img := image.NewRGBA(image.Rect(0, 0, 900, 383))
	draw.Draw(img, img.Bounds(), &image.Uniform{C: color.RGBA{R: 247, G: 245, B: 240, A: 255}}, image.Point{}, draw.Src)
	bar := image.Rect(64, 156, 72, 227)
	draw.Draw(img, bar, &image.Uniform{C: color.RGBA{R: 29, G: 29, B: 31, A: 255}}, image.Point{}, draw.Src)
	var buf bytes.Buffer
	if err := png.Encode(&buf, img); err != nil {
		return nil, "", "", err
	}
	return buf.Bytes(), "image/png", "cover.png", nil
}

func truncateRunes(s string, maxRunes int) string {
	if utf8.RuneCountInString(s) <= maxRunes {
		return s
	}
	runes := []rune(s)
	return string(runes[:maxRunes])
}

func mapProblem(errcode int, errmsg, subject string) *Problem {
	prefix := ""
	if subject != "" {
		prefix = subject + "："
	}
	switch errcode {
	case -1:
		return &Problem{Errcode: errcode, Code: "wechat_busy", Message: "微信忙，等一下再试"}
	case 40013, 40125:
		return &Problem{Errcode: errcode, Code: "bad_credentials", Message: "请核对 AppID 和 AppSecret"}
	case 40243:
		return &Problem{Errcode: errcode, Code: "secret_frozen", Message: "AppSecret 被冻结，请到微信开发者平台解冻"}
	case 40164, 61004:
		if ip := ipPattern.FindString(errmsg); ip != "" {
			return &Problem{Errcode: errcode, Code: "ip_not_whitelisted", Message: "请把 " + ip + " 加进公众号的 IP 白名单"}
		}
		return &Problem{Errcode: errcode, Code: "ip_not_whitelisted", Message: "请把服务器公网 IP 加进公众号的 IP 白名单"}
	case 89503:
		return &Problem{Errcode: errcode, Code: "confirm_needed", Message: "管理员的微信上有一条确认消息，请先确认"}
	case 89506:
		return &Problem{Errcode: errcode, Code: "confirm_rejected", Message: "管理员拒绝了这次调用，24 小时后再试"}
	case 89507:
		return &Problem{Errcode: errcode, Code: "confirm_rejected", Message: "管理员拒绝了这次调用，1 小时后再试"}
	case 48001:
		return &Problem{Errcode: errcode, Code: "no_permission", Message: "这个公众号没有接口权限，可以改用“拷到公众号”"}
	case 40005:
		return &Problem{Errcode: errcode, Code: "bad_image_type", Message: prefix + "图片格式微信不收（只收 JPG 和 PNG）"}
	case 40009:
		return &Problem{Errcode: errcode, Code: "image_too_large", Message: prefix + "图片太大，微信不收"}
	case 40007:
		return &Problem{Errcode: errcode, Code: "draft_gone", Message: "草稿已经不在"}
	case 45002:
		return &Problem{Errcode: errcode, Code: "too_long", Message: "文章太长，微信不收。请用“拷到公众号”"}
	case 45009:
		return &Problem{Errcode: errcode, Code: "quota_exceeded", Message: "今天次数用完了，明天再试"}
	case 45166:
		return &Problem{Errcode: errcode, Code: "invalid_content", Message: "正文里有微信不收的内容（多半是链接或没传成的图片）"}
	case 53503, 53504, 53505:
		return &Problem{Errcode: errcode, Code: "draft_check_failed", Message: "草稿没过微信检查，请到公众号后台打开草稿处理"}
	default:
		return &Problem{Errcode: errcode, Code: "wechat_" + strconv.Itoa(errcode), Message: fmt.Sprintf("微信返回错误（%d）", errcode)}
	}
}
