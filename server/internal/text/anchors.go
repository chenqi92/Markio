package text

import (
	"strconv"
	"strings"
	"unicode"
)

// Anchors 给同一篇文档的标题依次发锚点，重复的加 `-1`、`-2`。
type Anchors struct {
	used map[string]bool
	next map[string]int
}

func (a *Anchors) Assign(heading string) string {
	if a.used == nil {
		a.used, a.next = map[string]bool{}, map[string]int{}
	}
	name := Slug(heading)
	serial, known := a.next[name]
	// 只有表情或标点的标题算出来是空的，空锚点跳不过去，也从 -1 开始编。
	if !known && name == "" {
		serial = 1
	}
	for {
		anchor := name
		if serial > 0 {
			anchor += "-" + strconv.Itoa(serial)
		}
		serial++
		if !a.used[anchor] {
			a.used[anchor], a.next[name] = true, serial
			return anchor
		}
	}
}

// Slug 和 GitHub 一致：转小写，只留字母（含汉字）、附标、数字、连接符、连字符，空格变成连字符。
func Slug(s string) string {
	return strings.Map(func(r rune) rune {
		switch {
		case r == ' ' || r == '-':
			return '-'
		case isAlphabet(r) || unicode.In(r, unicode.M, unicode.Nd, unicode.Pc):
			return r
		}
		return -1
	}, strings.ToLower(s))
}

// Heading 是一个标题。
type Heading struct {
	Level  int
	Text   string
	Anchor string
	// Node 是它在语法树里的下标。
	Node int
}

// HeadingIndex 是一篇文档的标题表。写锚点和写标题的原文都认。
type HeadingIndex struct {
	anchors map[string]int
	texts   map[string][]int
}

func NewHeadingIndex(headings []Heading) *HeadingIndex {
	index := &HeadingIndex{map[string]int{}, map[string][]int{}}
	for i, it := range headings {
		if _, known := index.anchors[Fold(it.Anchor)]; !known {
			index.anchors[Fold(it.Anchor)] = i
		}
		name := Fold(strings.TrimSpace(it.Text))
		index.texts[name] = append(index.texts[name], i)
	}
	return index
}

// Find：`第二章#小结` 先找到“第二章”，再从那里往后找“小结”。没有是 -1。
func (x *HeadingIndex) Find(wanted string) int {
	// 标题里可能本来就有井号，例如“C# 入门”，所以先当一整个找。
	if whole := x.after(0, wanted); whole >= 0 {
		return whole
	}
	found := -1
	for _, part := range strings.Split(wanted, "#") {
		if strings.TrimSpace(part) == "" {
			continue
		}
		if found = x.after(found+1, part); found < 0 {
			return -1
		}
	}
	return found
}

func (x *HeadingIndex) after(from int, wanted string) int {
	wanted = strings.TrimSpace(wanted)
	if wanted == "" {
		return -1
	}
	if i, known := x.anchors[Fold(wanted)]; known && i >= from {
		return i
	}
	for _, i := range x.texts[Fold(wanted)] {
		if i >= from {
			return i
		}
	}
	if i, known := x.anchors[Slug(wanted)]; known && i >= from {
		return i
	}
	return -1
}
