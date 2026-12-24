package model

import (
	"bytes"
	"encoding/json"
	"fmt"
	"slices"
	"strings"
)

// Target 是跟谁说：哪一家、地址、密钥和模型。
type Target struct {
	Provider Provider
	// Base 是自己填的地址，空的用那一家本来的。
	Base, Key, Model string
}

func (t Target) base() string {
	base := t.Base
	if base == "" {
		base = t.Provider.Base
	}
	return strings.TrimRight(base, "/")
}

// Message 是来回里的一句。
type Message struct {
	// Role 是 user、assistant 或者 tool。
	Role string
	Text Cleaned
	// From 是这句话当时是哪一家哪个模型说的。同一家同一个模型才把思考和附带的东西带回去。
	From [2]string
	// Content 是 anthropic 那边原样的几块，Keep 是 openai 那边要原样带回的。
	Content []json.RawMessage
	Keep    map[string]json.RawMessage
	Calls   []Call
	Results []Result
}

// Call 是它要用的一个工具。
type Call struct {
	ID    string                     `json:"id"`
	Name  string                     `json:"name"`
	Input json.RawMessage            `json:"input"`
	Extra map[string]json.RawMessage `json:"extra"`
}

// Result 是工具给回去的。
type Result struct {
	ID      string
	Text    Cleaned
	IsError bool
}

// Tool 是它能用的一个工具。
type Tool struct {
	Name        string          `json:"name"`
	Description string          `json:"description"`
	Input       json.RawMessage `json:"input"`
}

// Talk 是要说的一整串。
type Talk struct {
	// System 是我们自己写的规矩，不带别人的字。
	System   string
	Messages []Message
	Tools    []Tool
	// Limit 是最多写多少，空的是 16000。
	Limit int
}

type object = map[string]any

// request 是写好的一次请求。
type request struct {
	url     string
	headers map[string]string
	body    []byte
}

func (t Target) request(talk Talk) (request, error) {
	if talk.Limit == 0 {
		talk.Limit = 16000
	}
	out := request{headers: map[string]string{"content-type": "application/json"}}
	var body object
	if t.Provider.Wire == Anthropic {
		out.url, body = t.base()+"/v1/messages", t.anthropic(talk)
	} else {
		out.url, body = t.base()+"/chat/completions", t.openai(talk)
	}
	for name, value := range t.credentials() {
		out.headers[name] = value
	}
	var data bytes.Buffer
	writer := json.NewEncoder(&data)
	writer.SetEscapeHTML(false)
	err := writer.Encode(body)
	out.body = data.Bytes()
	return out, err
}

// credentials 是带着密钥的那几个头。
func (t Target) credentials() map[string]string {
	out := map[string]string{}
	switch {
	case t.Provider.Wire == Anthropic:
		out["anthropic-version"] = "2026-10-21"
		if t.Key != "" {
			out["x-api-key"] = t.Key
		}
	case t.Key != "":
		out["authorization"] = "Bearer " + t.Key
	}
	return out
}

func (t Target) isFrom(it Message) bool { return it.From == [2]string{t.Provider.ID, t.Model} }

// block 是 anthropic 那边的一块里我们要看的。
type block struct {
	Type  string          `json:"type"`
	Text  string          `json:"text"`
	ID    string          `json:"id"`
	Name  string          `json:"name"`
	Input json.RawMessage `json:"input"`
}

func (t Target) anthropic(talk Talk) object {
	body := object{"model": t.Model, "max_tokens": talk.Limit, "stream": true}
	if talk.System != "" {
		body["system"] = []object{{"type": "text", "text": talk.System, "cache_control": object{"type": "ephemeral"}}}
	}
	if len(talk.Tools) > 0 {
		var tools []object
		for _, it := range talk.Tools {
			tools = append(tools, object{"name": it.Name, "description": it.Description, "input_schema": it.Input})
		}
		body["tools"] = tools
	}
	var messages []object
	for _, it := range talk.Messages {
		switch it.Role {
		case "tool":
			var results []object
			for _, one := range it.Results {
				result := object{"type": "tool_result", "tool_use_id": one.ID, "content": one.Text.words}
				if one.IsError {
					result["is_error"] = true
				}
				results = append(results, result)
			}
			messages = append(messages, object{"role": "user", "content": results})
		case "assistant":
			messages = append(messages, object{"role": "assistant", "content": t.blocks(it)})
		default:
			messages = append(messages, object{"role": it.Role, "content": it.Text.words})
		}
	}
	body["messages"] = messages
	return body
}

// blocks 是它说过的一句变成的几块。
func (t Target) blocks(it Message) []any {
	var out []any
	for _, raw := range it.Content {
		var one block
		_ = json.Unmarshal(raw, &one)
		if t.isFrom(it) || one.Type != "thinking" && one.Type != "redacted_thinking" {
			out = append(out, raw)
		}
	}
	if len(it.Content) > 0 {
		return out
	}
	if it.Text.words != "" {
		out = append(out, object{"type": "text", "text": it.Text.words})
	}
	for _, call := range it.Calls {
		out = append(out, object{"type": "tool_use", "id": call.ID, "name": call.Name, "input": call.Input})
	}
	return out
}

func (t Target) openai(talk Talk) object {
	limit := t.Provider.LimitKey
	if limit == "" {
		limit = "max_tokens"
	}
	body := object{"model": t.Model, limit: talk.Limit, "stream": true}
	if t.Provider.Usage == nil || *t.Provider.Usage {
		body["stream_options"] = object{"include_usage": true}
	}
	if len(talk.Tools) > 0 {
		var tools []object
		for _, it := range talk.Tools {
			tools = append(tools, object{"type": "function", "function": object{"name": it.Name, "description": it.Description, "parameters": it.Input}})
		}
		body["tools"] = tools
	}
	var messages []object
	if talk.System != "" {
		messages = append(messages, object{"role": "system", "content": talk.System})
	}
	for _, it := range talk.Messages {
		switch it.Role {
		case "tool":
			for _, one := range it.Results {
				messages = append(messages, object{"role": "tool", "tool_call_id": one.ID, "content": one.Text.words})
			}
		case "assistant":
			messages = append(messages, t.said(it))
		default:
			messages = append(messages, object{"role": it.Role, "content": it.Text.words})
		}
	}
	body["messages"] = messages
	return body
}

// said 是它说过的一句，别家来的只带文字和工具。
func (t Target) said(it Message) object {
	words, calls := it.Text.words, slices.Clone(it.Calls)
	for _, raw := range it.Content {
		var one block
		_ = json.Unmarshal(raw, &one)
		switch one.Type {
		case "text":
			words += one.Text
		case "tool_use":
			calls = append(calls, Call{ID: one.ID, Name: one.Name, Input: one.Input})
		}
	}
	out := object{"role": "assistant", "content": words}
	var tools []object
	for _, call := range calls {
		var input bytes.Buffer
		if json.Compact(&input, call.Input) != nil {
			input.Reset()
			input.WriteString("{}")
		}
		tool := object{"id": call.ID, "type": "function", "function": object{"name": call.Name, "arguments": input.String()}}
		if t.isFrom(it) {
			for name, value := range call.Extra {
				tool[name] = value
			}
		}
		tools = append(tools, tool)
	}
	if len(tools) > 0 {
		out["tool_calls"] = tools
		// 只有工具没有话的写 null：有的家不认空的一串，有的家不许省。
		if words == "" {
			out["content"] = nil
		}
	}
	if t.isFrom(it) {
		for name, value := range it.Keep {
			out[name] = value
		}
	}
	return out
}

// modelsURL 是去哪里拿名单。
func (t Target) modelsURL() string {
	if t.Provider.Wire == Anthropic {
		return t.base() + "/v1/models?limit=1000"
	}
	return t.base() + "/models"
}

func (t Target) String() string { return fmt.Sprintf("%s %s", t.Provider.Name, t.Model) }
