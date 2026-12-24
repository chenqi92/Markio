package model

import (
	"bytes"
	"encoding/json"
	"fmt"
	"maps"
	"slices"
	"strings"
)

// Kind 是收到的一件事。
type Kind string

const (
	Text     Kind = "text"
	Thinking Kind = "thinking"
	// ToolUse 攒齐了参数才给。
	ToolUse Kind = "tool"
	Usage   Kind = "usage"
	End     Kind = "end"
)

// Ending 是怎么停下来的。
type Ending string

const (
	Done    Ending = "done"
	Long    Ending = "long"
	WantsTo Ending = "tool"
	Refused Ending = "refused"
	Failed  Ending = "failed"
	Cut     Ending = "cut"
	// Pause 是要把说过的原样发回去接着说。
	Pause Ending = "pause"
)

// endings 是两种说话方式里的停法。不认识的当说完了。
var endings = map[string]Ending{
	"end_turn": Done, "stop": Done, "stop_sequence": Done, "max_tokens": Long, "length": Long, "model_context_window_exceeded": Long,
	"tool_use": WantsTo, "tool_calls": WantsTo, "function_call": WantsTo, "refusal": Refused, "content_filter": Refused, "pause_turn": Pause,
}

func endingOf(reason string) Ending {
	if it, known := endings[reason]; known {
		return it
	}
	return Done
}

// Event 是收到的一件事。
type Event struct {
	Kind Kind
	Text string
	Tool Call
	// In 是读进去多少，连同用缓存的；Out 是写出来多少。
	In, Out int
	End     Ending
	// Code、Message 是 Failed 时对面说的。
	Code, Message string
}

// maxLine 是一行最长多少，再长的不是正经的流。
const maxLine = 8 << 20

// Reader 把一次回答的字节变成一件件事。字节怎么断开都行，一个汉字断在两包之间也不要紧。
type Reader struct {
	wire string
	line []byte
	// whole 是还没见过 data 时收到的全部，有的家不管要不要流都一次给完。
	whole    []byte
	isStream bool
	isOver   bool
	reason   string
	in, out  int
	hasUsage bool

	blocks []*streamBlock
	calls  []*streamCall
	head   think
	keep   map[string]json.RawMessage
	events []Event
}

type streamBlock struct {
	raw          map[string]json.RawMessage
	kind         string
	text, sign   strings.Builder
	input        strings.Builder
	isWhole, bad bool
}

type streamCall struct {
	index     int
	id, name  string
	arguments strings.Builder
	extra     map[string]json.RawMessage
}

// NewReader 按说话的方式读。
func NewReader(wire string) *Reader { return &Reader{wire: wire} }

// Feed 收一包，返回读出来的几件事。
func (r *Reader) Feed(data []byte) []Event {
	if !r.isStream && !r.isOver {
		r.whole = append(r.whole, data[:min(len(data), maxLine-min(maxLine, len(r.whole)))]...)
	}
	for len(data) > 0 && !r.isOver {
		at := bytes.IndexByte(data, '\n')
		if at < 0 {
			r.line = append(r.line, data...)
			if len(r.line) > maxLine {
				r.fail("", "一行太长")
			}
			break
		}
		r.line = append(r.line, data[:at]...)
		data = data[at+1:]
		r.take(bytes.TrimSuffix(r.line, []byte("\r")))
		r.line = r.line[:0]
	}
	return r.given()
}

// Close 是连接关了：说过停的算说完，没说过的是断了。
func (r *Reader) Close() []Event {
	if !r.isOver {
		r.take(bytes.TrimSuffix(r.line, []byte("\r")))
	}
	if !r.isOver && !r.isStream {
		r.readWhole()
	}
	if !r.isOver {
		if r.reason != "" {
			r.finish()
		} else {
			r.end(Cut)
		}
	}
	return r.given()
}

func (r *Reader) given() []Event {
	out := r.events
	r.events = nil
	return out
}

// take 读一行。只看 data，事件的名字里面也写着；冒号开头的是保活。
func (r *Reader) take(line []byte) {
	data, found := bytes.CutPrefix(line, []byte("data:"))
	if !found {
		return
	}
	r.isStream, r.whole = true, nil
	if data = bytes.TrimSpace(data); len(data) == 0 {
		return
	}
	if string(data) == "[DONE]" {
		r.finish()
		return
	}
	if r.wire == Anthropic {
		r.anthropic(data)
	} else {
		r.openai(data)
	}
}

func (r *Reader) tell(it Event) { r.events = append(r.events, it) }

func (r *Reader) say(kind Kind, words string) {
	if words != "" {
		r.tell(Event{Kind: kind, Text: words})
	}
}

func (r *Reader) end(how Ending) {
	if r.isOver {
		return
	}
	r.isOver = true
	for _, it := range r.head.rest() {
		r.say(it.kind, it.words)
	}
	if r.hasUsage {
		r.tell(Event{Kind: Usage, In: r.in, Out: r.out})
	}
	r.tell(Event{Kind: End, End: how})
}

func (r *Reader) fail(code, message string) {
	r.end(Failed)
	last := &r.events[len(r.events)-1]
	last.Code, last.Message = code, message
}

// finish 是对面说完了：工具攒齐的给出去，再说是怎么停的。
func (r *Reader) finish() {
	if r.isOver {
		return
	}
	how := endingOf(r.reason)
	given := 0
	give := func(it Call) {
		r.tell(Event{Kind: ToolUse, Tool: it})
		given++
	}
	for _, it := range r.blocks {
		if it.kind == "tool_use" && it.isWhole && !it.bad {
			give(Call{ID: str(it.raw["id"]), Name: str(it.raw["name"]), Input: it.raw["input"]})
		}
	}
	for _, it := range r.calls {
		if input, ok := inputOf(it.arguments.String()); ok {
			id := it.id
			if id == "" {
				id = fmt.Sprintf("call_%d", it.index)
			}
			give(Call{ID: id, Name: it.name, Input: input, Extra: it.extra})
		}
	}
	switch {
	case how == Done && given > 0:
		how = WantsTo
	// 说要用工具，参数却是半截的，只能当没说完。
	case how == WantsTo && given == 0:
		how = Cut
	}
	r.end(how)
}

// inputOf 是工具的参数，空的算 {}，读不懂的不算。
func inputOf(written string) (json.RawMessage, bool) {
	if strings.TrimSpace(written) == "" {
		return json.RawMessage("{}"), true
	}
	var it map[string]any
	return json.RawMessage(written), json.Unmarshal([]byte(written), &it) == nil
}

func str(raw json.RawMessage) (out string) {
	_ = json.Unmarshal(raw, &out)
	return out
}

func rawOf(value any) json.RawMessage {
	var out bytes.Buffer
	writer := json.NewEncoder(&out)
	writer.SetEscapeHTML(false)
	_ = writer.Encode(value)
	return json.RawMessage(bytes.TrimSpace(out.Bytes()))
}

// ---------- anthropic ----------

func (r *Reader) anthropic(data []byte) {
	type usage struct {
		Input  *int `json:"input_tokens"`
		Read   int  `json:"cache_read_input_tokens"`
		Write  int  `json:"cache_creation_input_tokens"`
		Output *int `json:"output_tokens"`
	}
	var it struct {
		Type    string `json:"type"`
		Index   int    `json:"index"`
		Message struct {
			Usage *usage `json:"usage"`
		} `json:"message"`
		Block map[string]json.RawMessage `json:"content_block"`
		Delta struct {
			Type       string `json:"type"`
			Text       string `json:"text"`
			Thinking   string `json:"thinking"`
			Signature  string `json:"signature"`
			Partial    string `json:"partial_json"`
			StopReason string `json:"stop_reason"`
		} `json:"delta"`
		Usage *usage          `json:"usage"`
		Error json.RawMessage `json:"error"`
	}
	if json.Unmarshal(data, &it) != nil {
		return
	}
	count := func(it *usage) {
		if it == nil {
			return
		}
		r.hasUsage = true
		if it.Input != nil {
			r.in = *it.Input + it.Read + it.Write
		}
		if it.Output != nil {
			r.out = *it.Output
		}
	}
	at := func() *streamBlock {
		if it.Index < 0 || it.Index >= len(r.blocks) {
			return &streamBlock{raw: map[string]json.RawMessage{}}
		}
		return r.blocks[it.Index]
	}
	switch it.Type {
	case "message_start":
		count(it.Message.Usage)
	case "content_block_start":
		one := &streamBlock{raw: it.Block, kind: str(it.Block["type"])}
		if one.raw == nil {
			one.raw = map[string]json.RawMessage{}
		}
		// 编号中间空着的补上，免得对错了地方。
		for len(r.blocks) < it.Index && it.Index < 1<<12 {
			r.blocks = append(r.blocks, &streamBlock{raw: map[string]json.RawMessage{}})
		}
		r.blocks = append(r.blocks, one)
		switch one.kind {
		case "text":
			words := str(one.raw["text"])
			one.text.WriteString(words)
			r.say(Text, words)
		case "thinking":
			words := str(one.raw["thinking"])
			one.text.WriteString(words)
			one.sign.WriteString(str(one.raw["signature"]))
			r.say(Thinking, words)
		}
	case "content_block_delta":
		one := at()
		switch it.Delta.Type {
		case "text_delta":
			one.text.WriteString(it.Delta.Text)
			r.say(Text, it.Delta.Text)
		case "thinking_delta":
			one.text.WriteString(it.Delta.Thinking)
			r.say(Thinking, it.Delta.Thinking)
		case "signature_delta":
			one.sign.WriteString(it.Delta.Signature)
		case "input_json_delta":
			one.input.WriteString(it.Delta.Partial)
		}
	case "content_block_stop":
		at().close()
	case "message_delta":
		count(it.Usage)
		if it.Delta.StopReason != "" {
			r.reason = it.Delta.StopReason
		}
	case "message_stop":
		r.finish()
	case "error":
		r.fail(failureOf(it.Error))
	}
}

func (b *streamBlock) close() {
	b.isWhole = true
	switch b.kind {
	case "text":
		b.raw["text"] = rawOf(b.text.String())
	case "thinking":
		b.raw["thinking"], b.raw["signature"] = rawOf(b.text.String()), rawOf(b.sign.String())
	case "tool_use":
		if b.input.Len() == 0 {
			// 有的家把整个参数写在开头。
			if len(b.raw["input"]) == 0 {
				b.raw["input"] = json.RawMessage("{}")
			}
			return
		}
		input, ok := inputOf(b.input.String())
		b.raw["input"], b.bad = input, !ok
	}
}

// Content 是 anthropic 那边原样的几块，下一轮要带回去。
func (r *Reader) Content() []json.RawMessage {
	var out []json.RawMessage
	for _, it := range r.blocks {
		if it.isWhole && !it.bad {
			out = append(out, rawOf(it.raw))
		}
	}
	return out
}

// ---------- openai ----------

type openaiDelta struct {
	Content    *string           `json:"content"`
	Reasoning  *string           `json:"reasoning"`
	Reasoning2 *string           `json:"reasoning_content"`
	Details    []json.RawMessage `json:"reasoning_details"`
	Refusal    *string           `json:"refusal"`
	Calls      []struct {
		Index    *int   `json:"index"`
		ID       string `json:"id"`
		Function struct {
			Name      string `json:"name"`
			Arguments string `json:"arguments"`
		} `json:"function"`
		Extra json.RawMessage `json:"extra_content"`
	} `json:"tool_calls"`
}

func (r *Reader) openai(data []byte) {
	var it struct {
		Choices []struct {
			Delta   *openaiDelta `json:"delta"`
			Message *openaiDelta `json:"message"`
			Reason  string       `json:"finish_reason"`
		} `json:"choices"`
		Usage *struct {
			In  int `json:"prompt_tokens"`
			Out int `json:"completion_tokens"`
		} `json:"usage"`
		Error json.RawMessage `json:"error"`
	}
	if json.Unmarshal(data, &it) != nil {
		return
	}
	if len(it.Error) > 0 && string(it.Error) != "null" {
		r.fail(failureOf(it.Error))
		return
	}
	if it.Usage != nil {
		r.in, r.out, r.hasUsage = it.Usage.In, it.Usage.Out, true
	}
	if len(it.Choices) == 0 {
		return
	}
	one := it.Choices[0]
	for _, delta := range []*openaiDelta{one.Delta, one.Message} {
		if delta != nil {
			r.delta(delta)
		}
	}
	if one.Reason != "" {
		r.reason = one.Reason
	}
}

func (r *Reader) delta(it *openaiDelta) {
	// 两个名字说的是同一件事，都给的只算一份。
	if it.Reasoning2 != nil && *it.Reasoning2 != "" {
		r.say(Thinking, *it.Reasoning2)
	} else if it.Reasoning != nil {
		r.say(Thinking, *it.Reasoning)
	}
	r.addDetails(it.Details)
	if it.Content != nil {
		for _, part := range r.head.take(*it.Content) {
			r.say(part.kind, part.words)
		}
	}
	if it.Refusal != nil && *it.Refusal != "" {
		r.say(Text, *it.Refusal)
		r.reason = "refusal"
	}
	for i, one := range it.Calls {
		index := i
		if one.Index != nil {
			index = *one.Index
		}
		at := slices.IndexFunc(r.calls, func(it *streamCall) bool { return it.index == index })
		if at < 0 {
			at = len(r.calls)
			r.calls = append(r.calls, &streamCall{index: index})
		}
		call := r.calls[at]
		if one.ID != "" {
			call.id = one.ID
		}
		if one.Function.Name != "" {
			call.name = one.Function.Name
		}
		call.arguments.WriteString(one.Function.Arguments)
		if len(one.Extra) > 0 && string(one.Extra) != "null" {
			call.extra = map[string]json.RawMessage{"extra_content": slices.Clone(one.Extra)}
		}
	}
}

// addDetails 把碎着来的 reasoning_details 按编号拼起来，原样留着带回去。
func (r *Reader) addDetails(fresh []json.RawMessage) {
	if len(fresh) == 0 {
		return
	}
	var all []map[string]any
	_ = json.Unmarshal(r.keep["reasoning_details"], &all)
	for _, raw := range fresh {
		var it map[string]any
		if json.Unmarshal(raw, &it) != nil {
			continue
		}
		at := slices.IndexFunc(all, func(one map[string]any) bool {
			return it["index"] != nil && one["index"] == it["index"] && (it["type"] == nil || one["type"] == it["type"])
		})
		if at < 0 {
			all = append(all, it)
			continue
		}
		so := maps.Clone(all[at])
		for name, value := range it {
			before, isText := so[name].(string)
			more, isMore := value.(string)
			switch {
			case value == nil:
			case isText && isMore && (name == "text" || name == "summary" || name == "data"):
				so[name] = before + more
			default:
				so[name] = value
			}
		}
		all[at] = so
	}
	if r.keep == nil {
		r.keep = map[string]json.RawMessage{}
	}
	r.keep["reasoning_details"] = rawOf(all)
}

// Keep 是 openai 那边要原样带回去的。
func (r *Reader) Keep() map[string]json.RawMessage { return r.keep }

// readWhole 读一次给完的，不是流。
func (r *Reader) readWhole() {
	data := bytes.TrimSpace(r.whole)
	if len(data) == 0 || data[0] != '{' {
		return
	}
	if r.wire != Anthropic {
		r.openai(data)
		return
	}
	var it struct {
		Type       string                       `json:"type"`
		Content    []map[string]json.RawMessage `json:"content"`
		StopReason string                       `json:"stop_reason"`
		Usage      json.RawMessage              `json:"usage"`
	}
	if json.Unmarshal(data, &it) != nil {
		return
	}
	if it.Type != "message" {
		r.anthropic(data)
		return
	}
	// 拆成流的样子再走一遍，写法只有一处。
	r.anthropic(rawOf(object{"type": "message_start", "message": object{"usage": it.Usage}}))
	for i, one := range it.Content {
		r.anthropic(rawOf(object{"type": "content_block_start", "index": i, "content_block": one}))
		r.anthropic(rawOf(object{"type": "content_block_stop", "index": i}))
	}
	r.reason = it.StopReason
}

// ---------- 写在正文开头的思考 ----------

// think 把开头的 `<think>…</think>` 从正文里分出来。标签可能断在两包之间。
type think struct {
	stage stage
	held  string
}

type stage int

const (
	atStart stage = iota
	inThought
	// afterThought 是思考完了，正文前面的空行不要。
	afterThought
	inText
)

type part struct {
	kind  Kind
	words string
}

const opens, closes = "<think>", "</think>"

func (t *think) take(words string) (out []part) {
	t.held += words
	for {
		switch t.stage {
		case atStart:
			bare := strings.TrimLeft(t.held, " \t\r\n")
			rest, found := strings.CutPrefix(bare, opens)
			switch {
			case found:
				t.stage, t.held = inThought, strings.TrimLeft(rest, " \t\r\n")
				continue
			case len(bare) < len(opens) && strings.HasPrefix(opens, bare):
				return out
			}
			t.stage = inText
		case inThought:
			thought, rest, found := strings.Cut(t.held, closes)
			if found {
				t.stage, t.held = afterThought, rest
				if thought = strings.TrimRight(thought, " \t\r\n"); thought != "" {
					out = append(out, part{Thinking, thought})
				}
				continue
			}
			// 末尾可能是半个标签，也可能是最后的空行，先留着。
			keep := len(t.held)
			for size := min(len(closes)-1, len(t.held)); size > 0; size-- {
				if strings.HasSuffix(t.held, closes[:size]) {
					keep = len(t.held) - size
					break
				}
			}
			keep = len(strings.TrimRight(t.held[:keep], " \t\r\n"))
			if keep > 0 {
				out = append(out, part{Thinking, t.held[:keep]})
				t.held = t.held[keep:]
			}
			return out
		case afterThought:
			if t.held = strings.TrimLeft(t.held, " \t\r\n"); t.held == "" {
				return out
			}
			t.stage = inText
		case inText:
			if t.held != "" {
				out = append(out, part{Text, t.held})
				t.held = ""
			}
			return out
		}
	}
}

// rest 是还留着没给的。
func (t *think) rest() (out []part) {
	kind := Text
	if t.stage == inThought {
		kind = Thinking
	}
	if t.stage != afterThought && t.held != "" {
		out = append(out, part{kind, t.held})
	}
	t.held = ""
	return out
}
