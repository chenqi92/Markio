package model

import (
	"bytes"
	"cmp"
	"encoding/json"
	"net/url"
	"slices"
	"strings"
)

// Choice 是名单里的一个模型。
type Choice struct {
	ID, Name string
	// Room 是上下文多长，没说是 0。
	Room int
}

// readList 读一页名单。不是拿来聊天的不列。next 是接着要的地址，没有下一页是空的。
func readList(from string, data []byte) (out []Choice, next string, err error) {
	type model struct {
		ID          string `json:"id"`
		Name        string `json:"name"`
		DisplayName string `json:"display_name"`
		Type        string `json:"type"`
		Created     any    `json:"created"`
		MaxInput    int    `json:"max_input_tokens"`
		Context     int    `json:"context_length"`
		Window      int    `json:"context_window"`
		MaxLength   int    `json:"max_model_len"`
	}
	var page struct {
		Data    []model `json:"data"`
		HasMore bool    `json:"has_more"`
		LastID  string  `json:"last_id"`
	}
	// 有的家直接给一个数组。
	if data = bytes.TrimSpace(data); len(data) > 0 && data[0] == '[' {
		err = json.Unmarshal(data, &page.Data)
	} else {
		err = json.Unmarshal(data, &page)
	}
	if err != nil {
		return nil, "", err
	}
	created := func(it model) float64 { number, _ := it.Created.(float64); return number }
	slices.SortStableFunc(page.Data, func(a, b model) int { return cmp.Compare(created(b), created(a)) })
	for _, it := range page.Data {
		kind := strings.ToLower(it.ID + " " + it.Type)
		if it.ID == "" || slices.ContainsFunc(catalog.Hides, func(word string) bool { return strings.Contains(kind, word) }) {
			continue
		}
		id := strings.TrimPrefix(it.ID, "models/")
		out = append(out, Choice{ID: id, Name: cmp.Or(it.DisplayName, it.Name, id), Room: cmp.Or(it.MaxInput, it.Context, it.Window, it.MaxLength)})
	}
	if page.HasMore && page.LastID != "" {
		if at, err := url.Parse(from); err == nil {
			query := at.Query()
			query.Del("after_id")
			at.RawQuery = query.Encode() + "&after_id=" + url.QueryEscape(page.LastID)
			next = at.String()
		}
	}
	return out, next, nil
}
