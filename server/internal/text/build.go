package text

import "strings"

// builder 把块结构变成语法树：认每一块里面的文字，定下代码块是代码、图表还是公式。
type builder struct {
	*sketch
	text   string
	hidden [][2]int
	out    []Node
	fence  int
}

func build(text string, s *sketch, hidden [][2]int) []Node {
	b := builder{sketch: s, text: text, hidden: hidden, out: make([]Node, 0, len(s.nodes)*2)}
	// moved 是块在结果里的下标，kept 是留下来的那些块。
	moved, kept := make([]int, 0, len(s.nodes)+1), make([]int, 0, len(s.nodes))
	for i := 0; i < len(s.nodes); i++ {
		node := &s.nodes[i]
		if node.Kind == Table && b.isHidden(node) {
			for range node.Stop - i {
				moved = append(moved, len(b.out))
			}
			b.credential(node)
			kept = append(kept, i)
			i = node.Stop - 1
			continue
		}
		moved = append(moved, len(b.out))
		if b.add(i, i > 0 && s.nodes[i-1].Kind == Item) {
			kept = append(kept, i)
		}
	}
	moved = append(moved, len(b.out))
	for _, i := range kept {
		b.out[moved[i]].Stop = moved[s.nodes[i].Stop]
	}
	for i := range s.nodes {
		if s.nodes[i].Kind == List {
			b.out[moved[i]].Tight = !b.isLoose(i)
		}
	}
	return b.out
}

// isLoose 看列表里有没有空行：项和项之间，或者一项里的两块之间。
func (b *builder) isLoose(list int) bool {
	last := -1
	for item := list + 1; item < b.nodes[list].Stop; item = b.nodes[item].Stop {
		if last >= 0 && b.isApart(last, item) {
			return true
		}
		inner := -1
		for child := item + 1; child < b.nodes[item].Stop; child = b.nodes[child].Stop {
			if inner >= 0 && b.isApart(inner, child) {
				return true
			}
			inner = child
		}
		last = item
	}
	return false
}

// isApart 看两块之间有没有空行。引用里的空行只有一个 `>`。
func (b *builder) isApart(one, other int) bool {
	from, to := b.nodes[one].End, b.nodes[other].Start
	if from >= to {
		return false
	}
	lines := strings.Split(strings.ReplaceAll(b.text[from:to], "\r\n", "\n"), "\n")
	for _, line := range lines[1:max(1, len(lines)-1)] {
		if strings.Trim(line, "> \t") == "" {
			return true
		}
	}
	return false
}

func (b *builder) isHidden(node *block) bool {
	for _, span := range b.hidden {
		if span[0] < node.End && span[1] > node.Start {
			return true
		}
	}
	return false
}

func (b *builder) credential(node *block) {
	b.out = append(b.out, Node{Kind: Credential, Start: node.Start, End: node.End})
}

func (b *builder) add(index int, isFirst bool) bool {
	node := &b.nodes[index]
	if node.Kind.isLeaf() && b.isHidden(node) {
		b.credential(node)
		return true
	}
	segments := b.segments[node.from:node.to]
	switch node.Kind {
	case Code:
		b.addCode(index, segments)
		return true
	case Math, HTML:
		node.Text = join(b.text, segments)
		if node.Kind == Math {
			node.Text = strings.TrimRight(node.Text, " \t\n\v\f\r")
		}
	case Paragraph, HeadingBlock, CalloutTitle, Cell:
		if isFirst && node.Kind == Paragraph {
			if done, rest, ok := b.taskIn(segments); ok {
				item := &b.out[len(b.out)-1]
				item.Kind, item.Done = Task, done
				if segments = rest; len(segments) == 0 {
					return false
				}
			}
		}
		b.out = append(b.out, node.Node)
		b.parseInline(join(b.text, segments))
		return true
	}
	b.out = append(b.out, node.Node)
	return true
}

// taskIn 认 `[ ] 任务`，返回勾上没有、剩下的几行。
func (b *builder) taskIn(segments []segment) (bool, []segment, bool) {
	if len(segments) == 0 {
		return false, nil, false
	}
	line := b.text[segments[0].from:segments[0].to]
	if len(line) < 3 || line[0] != '[' || line[2] != ']' || len(line) > 3 && !isBlank(line[3]) {
		return false, nil, false
	}
	done := line[1] == 'x' || line[1] == 'X'
	if !done && !isBlank(line[1]) {
		return false, nil, false
	}
	// 真有一个叫 x 的定义时，`[x]` 是链接。
	if _, known := b.links["x"]; done && known {
		return false, nil, false
	}
	from := skipBlanks(line, 3, len(line))
	if from == len(line) {
		return done, segments[1:], true
	}
	rest := append([]segment(nil), segments...)
	rest[0].from += from
	return done, rest, true
}

func (b *builder) addCode(index int, segments []segment) {
	node := b.nodes[index].Node
	// 藏起来的代码块不会走到这里，它们的围栏要跳过去，后面的才对得上。
	for b.fence < len(b.fences) && b.fences[b.fence].node < index {
		b.fence++
	}
	if b.fence >= len(b.fences) || b.fences[b.fence].node != index {
		// 缩进出来的代码，结尾的空行不算。
		for len(segments) > 0 {
			last := segments[len(segments)-1]
			if strings.Trim(b.text[last.from:last.to], " \t") != "" {
				break
			}
			segments = segments[:len(segments)-1]
		}
		node.Kind, node.Text = Indented, join(b.text, segments)
		b.out = append(b.out, node)
		return
	}
	node.Info, node.Text = unescape(b.fences[b.fence].info), join(b.text, segments)
	if isCredential(node.Info) {
		b.credential(&b.nodes[index])
		return
	}
	if end := strings.IndexAny(node.Info, " \t{"); end >= 0 {
		node.Name = node.Info[:end]
	} else {
		node.Name = node.Info
	}
	switch strings.ToLower(node.Name) {
	case "mermaid":
		node.Kind, node.Name = Diagram, "mermaid"
	case "chart", "charts", "markio-chart":
		node.Kind, node.Name = Diagram, "chart"
	case "dot", "graphviz":
		node.Kind, node.Name = Diagram, "graphviz"
	case "plantuml", "puml":
		node.Kind, node.Name = Diagram, "plantuml"
	case "math":
		node.Kind, node.Text = Math, strings.TrimRight(node.Text, " \t\n\v\f\r")
	}
	b.out = append(b.out, node)
}
