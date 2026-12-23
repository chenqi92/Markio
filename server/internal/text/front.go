package text

import (
	"strconv"
	"strings"
	"unicode"
)

// Front 是文档开头的 YAML 属性。只解释常用的写法：文字、数字、布尔、列表、多行文字，别的原样留着。
type Front struct {
	Fields []Field
	// body 是正文从哪里开始。
	body int
}

// ValueKind 是一个属性的值是哪一类。
type ValueKind string

const (
	TextValue   ValueKind = "text"
	NumberValue ValueKind = "number"
	BoolValue   ValueKind = "bool"
	ListValue   ValueKind = "list"
	RawValue    ValueKind = "raw"
)

// Field 是一个属性。Text 是原来写的字，去掉了引号。
type Field struct {
	Key   string
	Kind  ValueKind
	Text  string
	Items []string
}

// Find 找一个属性，重复的以第一个为准。
func (f *Front) Find(name string) *Field {
	if f == nil {
		return nil
	}
	for i := range f.Fields {
		if Fold(f.Fields[i].Key) == name {
			return &f.Fields[i]
		}
	}
	return nil
}

// String 是一个只有一行字的属性。
func (f *Front) String(name string) string {
	it := f.Find(name)
	if it == nil || it.Kind == ListValue || it.Kind == RawValue {
		return ""
	}
	return strings.TrimSpace(it.Text)
}

// Title 按原文取，`title: 2026` 也是题目。
func (f *Front) Title() string { return f.String("title") }

// Aliases 是别名。
func (f *Front) Aliases() []string {
	var out []string
	if f == nil {
		return nil
	}
	for _, it := range f.Fields {
		if name := Fold(it.Key); name != "aliases" && name != "alias" {
			continue
		}
		parts := it.Items
		if it.Kind == TextValue {
			parts = strings.FieldsFunc(it.Text, func(r rune) bool { return r == ',' || r == '，' })
		}
		for _, part := range parts {
			if part = strings.TrimSpace(part); part != "" {
				out = append(out, part)
			}
		}
	}
	return out
}

func isFrontFence(line string) bool {
	return strings.HasPrefix(line, "---") && strings.Trim(line[3:], " \t") == ""
}

// readFront：没有属性、没写完、或者两条 `---` 之间不像属性时是空的，整篇都是正文。
func readFront(s string) *Front {
	line := cursor{text: s}
	if strings.HasPrefix(s, "\uFEFF") {
		line.next = len("\uFEFF")
	}
	if at(s, line.next) != '-' {
		return nil
	}
	line.read()
	if !isFrontFence(s[line.start:line.end]) {
		return nil
	}
	var lines []string
	for {
		if line.next >= len(s) {
			return nil
		}
		line.read()
		one := s[line.start:line.end]
		if isFrontFence(one) {
			break
		}
		// 混着账号块的也是正文，当属性读会把密码带进搜索。
		if _, found := credentialOpener(s, line.start, line.end); found {
			return nil
		}
		lines = append(lines, one)
	}
	// 开头是分隔线的正文里，两条线之间是普通文字。
	for _, one := range lines {
		if strings.TrimSpace(one) == "" || one[0] == '#' {
			continue
		}
		if _, _, ok := frontKey(one); !ok {
			return nil
		}
		break
	}
	return &Front{Fields: frontFields(lines), body: line.next}
}

// frontKey：`key:` 后面跟空白或行尾才算；`https://…` 不算。返回键名，和冒号后面的字。
func frontKey(line string) (string, string, bool) {
	if line == "" || strings.IndexByte(" \t#[{", line[0]) >= 0 || isFrontItem(line) {
		return "", "", false
	}
	if name, end, ok := unquote(line); ok {
		rest := strings.TrimSpace(line[end:])
		if strings.HasPrefix(rest, ":") && (len(rest) == 1 || isBlank(rest[1])) {
			return name, rest[1:], true
		}
		return "", "", false
	}
	for i := range len(line) {
		if line[i] == ':' && (i+1 == len(line) || isBlank(line[i+1])) {
			name := strings.TrimSpace(line[:i])
			return name, line[i+1:], name != ""
		}
	}
	return "", "", false
}

func isFrontItem(line string) bool {
	return line != "" && line[0] == '-' && (len(line) == 1 || line[1] == ' ')
}

func isEmptyValue(s string) bool {
	s = strings.TrimSpace(s)
	return s == "" || s[0] == '#'
}

func frontFields(lines []string) []Field {
	var fields []Field
	for i := 0; i < len(lines); {
		name, value, ok := frontKey(lines[i])
		if !ok {
			i++
			continue
		}
		// 缩进的行，以及和键对齐的 `- ` 列表，都属于这个字段。
		isOpen, next := isEmptyValue(value), i+1
		for j := i + 1; j < len(lines); j++ {
			one := lines[j]
			if strings.TrimSpace(one) == "" || one[0] == '#' {
				continue
			}
			if !isBlank(one[0]) && !(isOpen && isFrontItem(one)) {
				break
			}
			next = j + 1
		}
		more := lines[i+1 : next]
		field, ok := frontValue(strings.TrimSpace(value), more)
		if !ok {
			// 看不懂的原样留着。
			whole := append([]string{value}, more...)
			field = Field{Kind: RawValue, Text: strings.TrimSpace(strings.Join(whole, "\n"))}
		}
		field.Key = name
		fields = append(fields, field)
		i = next
	}
	return fields
}

func frontValue(value string, more []string) (Field, bool) {
	if isEmptyValue(value) {
		if len(more) == 0 {
			return Field{Kind: TextValue}, true
		}
		return blockList(more)
	}
	switch c := value[0]; {
	case c == '"' || c == '\'':
		if len(more) > 0 {
			return Field{}, false
		}
		return oneLine(value)
	case c == '[':
		return flowList(strings.Join(append([]string{value}, more...), "\n"))
	case c == '|' || c == '>':
		return blockText(value, more)
	case strings.IndexByte("{&*!%@`", c) >= 0, isFrontItem(value):
		return Field{}, false
	case len(more) == 0:
		return oneLine(value)
	}
	// 没有引号、直接折到下一行的文字。
	if strings.Contains(value, " #") {
		return Field{}, false
	}
	return Field{Kind: TextValue, Text: foldLines(append([]string{value}, trimAll(more)...))}, true
}

func trimAll(lines []string) []string {
	out := make([]string, len(lines))
	for i, one := range lines {
		out[i] = strings.TrimSpace(one)
	}
	return out
}

func oneLine(value string) (Field, bool) {
	text, quoted, ok := scalar(value)
	if !ok {
		return Field{}, false
	}
	if quoted {
		return Field{Kind: TextValue, Text: text}, true
	}
	return typed(text), true
}

// scalar 是写在一行里的一个值，去掉行尾注释。
func scalar(s string) (text string, quoted, ok bool) {
	if s != "" && (s[0] == '"' || s[0] == '\'') {
		text, end, ok := unquote(s)
		rest := s[min(end, len(s)):]
		if !ok || strings.TrimSpace(rest) != "" && (!isEmptyValue(rest) || rest[0] == '#') {
			return "", false, false
		}
		return text, true, true
	}
	for i := 1; i < len(s); i++ {
		if s[i] == '#' && isBlank(s[i-1]) {
			s = s[:i]
			break
		}
	}
	return strings.TrimSpace(s), false, true
}

// typed 看不带引号的值是什么类型。数字只认写回去还是同一串字的：`1.10`、`007`、`1e3` 都当文字。
func typed(s string) Field {
	switch s {
	case "true", "True", "TRUE", "false", "False", "FALSE":
		return Field{Kind: BoolValue, Text: strings.ToLower(s)}
	case "~", "null", "Null", "NULL":
		return Field{Kind: RawValue, Text: s}
	}
	if s != "" && strings.Trim(s, "0123456789-.") == "" {
		if value, err := strconv.ParseFloat(s, 64); err == nil && strconv.FormatFloat(value, 'f', -1, 64) == s {
			return Field{Kind: NumberValue, Text: s}
		}
	}
	return Field{Kind: TextValue, Text: s}
}

// unquote 是引号里的内容，和引号后面的位置。
func unquote(s string) (string, int, bool) {
	if s == "" || s[0] != '"' && s[0] != '\'' {
		return "", 0, false
	}
	var out strings.Builder
	quote := s[0]
	for i := 1; i < len(s); {
		c := s[i]
		i++
		switch {
		case c == quote:
			if quote == '"' || at(s, i) != quote {
				return out.String(), i, true
			}
			out.WriteByte(quote)
			i++
		case c == '\\' && quote == '"':
			if i >= len(s) {
				return "", 0, false
			}
			escape := s[i]
			i++
			digits := map[byte]int{'x': 2, 'u': 4, 'U': 8}[escape]
			if digits == 0 {
				if known, ok := map[byte]byte{'n': '\n', 't': '\t', 'r': '\r', '0': 0, 'e': 0x1b, 'a': 7, 'b': 8}[escape]; ok {
					escape = known
				}
				out.WriteByte(escape)
				continue
			}
			if i+digits > len(s) {
				return "", 0, false
			}
			code := number(s[i:i+digits], 16)
			if code < 0 || code > unicode.MaxRune {
				return "", 0, false
			}
			out.WriteRune(rune(code))
			i += digits
		default:
			out.WriteByte(c)
		}
	}
	return "", 0, false
}

func isNested(s string) bool { return strings.Contains(s, ": ") || strings.HasSuffix(s, ":") }

// flowList 读 `[a, "b", c]`，可以跨行。里面再套列表或映射的不读。
func flowList(s string) (Field, bool) {
	field := Field{Kind: ListValue}
	for i := 1; ; {
		for i < len(s) && isSpace(s[i]) {
			i++
		}
		if i >= len(s) {
			return field, false
		}
		switch c := s[i]; {
		case c == ']':
			// 后面只能是注释。
			for _, line := range strings.Split(s[i+1:], "\n") {
				if !isEmptyValue(line) {
					return field, false
				}
			}
			return field, true
		case c == ',':
			i++
		case strings.IndexByte("[{&*!", c) >= 0:
			return field, false
		case c == '"' || c == '\'':
			text, end, ok := unquote(s[i:])
			if !ok {
				return field, false
			}
			field.Items = append(field.Items, text)
			i += end
		default:
			end := strings.IndexAny(s[i:], ",]")
			if end < 0 {
				return field, false
			}
			text := strings.TrimSpace(s[i : i+end])
			if isNested(text) || strings.ContainsAny(text, "\n\r") {
				return field, false
			}
			field.Items = append(field.Items, text)
			i += end
		}
	}
}

// blockList 读每项一行的列表。缩进要一致，每项只能是一个值，否则不读。
func blockList(lines []string) (Field, bool) {
	field, indent := Field{Kind: ListValue}, -1
	for _, line := range lines {
		if strings.TrimSpace(line) == "" {
			continue
		}
		width := run(line, ' ', 0)
		if at(line, width) == '#' {
			continue
		}
		if indent >= 0 && indent != width || !isFrontItem(strings.ReplaceAll(line[width:], "\t", " ")) {
			return field, false
		}
		indent = width
		text, quoted, ok := scalar(strings.TrimSpace(line[width+1:]))
		if !ok {
			return field, false
		}
		if !quoted {
			// `- # 说明` 整个是注释；`- #茶` 不合 YAML，但很多人这样写标签，当文字。
			if text == "#" || strings.HasPrefix(text, "# ") {
				text = ""
			}
			if text != "" && strings.IndexByte("[{&*!|>", text[0]) >= 0 || strings.HasPrefix(text, "- ") || isNested(text) {
				return field, false
			}
		}
		field.Items = append(field.Items, text)
	}
	return field, len(field.Items) > 0
}

// blockText：`|` 保留换行，`>` 把连着的行接起来。结尾的空行不要。
func blockText(head string, more []string) (Field, bool) {
	i, indent := 1, -1
	for ; i < len(head) && !isBlank(head[i]); i++ {
		if head[i] != '+' && head[i] != '-' && (head[i] < '1' || head[i] > '9') || i > 2 {
			return Field{}, false
		}
		if isDigit(head[i]) && indent < 0 {
			indent = int(head[i] - '0')
		}
	}
	if !isEmptyValue(head[i:]) || len(more) == 0 {
		return Field{}, false
	}
	for _, line := range more {
		if indent < 0 && strings.TrimSpace(line) != "" {
			indent = run(line, ' ', 0)
		}
	}
	if indent < 0 {
		return Field{}, false
	}
	lines := make([]string, len(more))
	for i, line := range more {
		lines[i] = line[min(indent, run(line, ' ', 0)):]
	}
	text := strings.Join(lines, "\n")
	if head[0] == '>' {
		text = foldLines(lines)
	}
	return Field{Kind: TextValue, Text: strings.TrimRightFunc(text, unicode.IsSpace)}, true
}

func foldLines(lines []string) string {
	var out strings.Builder
	for _, line := range lines {
		line = strings.TrimRightFunc(line, unicode.IsSpace)
		if line == "" {
			out.WriteByte('\n')
			continue
		}
		if so := out.String(); so != "" && so[len(so)-1] != '\n' {
			out.WriteByte(' ')
		}
		out.WriteString(line)
	}
	return out.String()
}

// End 是正文从哪里开始。
func (f *Front) End() int { return f.body }
