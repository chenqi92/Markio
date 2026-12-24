package model

import (
	"cmp"
	_ "embed"
	"regexp"
	"slices"
	"strings"

	"github.com/chenqi92/Markio/server/internal/text"
)

// Cleaned 是洗过、能发出去的字。只有 Clean 造得出来。
type Cleaned struct{ words string }

func (c Cleaned) String() string { return c.words }

const (
	noAccount = "［这里有一段账号信息，没有发送］"
	noSecret  = "［像是密钥，没有发送］"
)

//go:embed secrets.json
var hidden []byte

// secrets 是什么算密钥，抄自 ai/secrets.json，几端同一张表。
var secrets = func() (all struct {
	About string `json:"about"`
	Rules []struct {
		Name    string `json:"name"`
		Pattern string `json:"pattern"`
		Hide    int    `json:"hide"`
		Needs   struct {
			Digit int `json:"digit"`
			Upper int `json:"upper"`
			Lower int `json:"lower"`
		} `json:"needs"`
		Stop string `json:"stop"`
		is   *regexp.Regexp
	} `json:"rules"`
	Columns []string `json:"columns"`
}) {
	if err := decode(hidden, &all); err != nil {
		panic(err)
	}
	for i := range all.Rules {
		all.Rules[i].is = regexp.MustCompile(all.Rules[i].Pattern)
	}
	return all
}()

// hole 是不能发的一处。
type hole struct {
	from, to  int
	isAccount bool
}

// Clean 把账号块和像密钥的字换掉，返回能发的字和换掉了几处。
func Clean(words string) (Cleaned, int) {
	holes := holesIn(words)
	var out strings.Builder
	from := 0
	for _, it := range holes {
		out.WriteString(words[from:it.from])
		if it.isAccount {
			out.WriteString(noAccount)
		} else {
			out.WriteString(noSecret)
		}
		from = it.to
	}
	out.WriteString(words[from:])
	return Cleaned{out.String()}, len(holes)
}

// holesIn 从前往后，叠着的并成一处。
func holesIn(words string) []hole {
	all := append(accounts(words), columns(words)...)
	for _, it := range secrets.Rules {
		for _, at := range it.is.FindAllStringSubmatchIndex(words, -1) {
			from, to := at[2*it.Hide], at[2*it.Hide+1]
			if from < 0 || to < len(words) && strings.IndexByte(it.Stop, words[to]) >= 0 {
				continue
			}
			digit, upper, lower := kinds(words[from:to])
			if digit >= it.Needs.Digit && upper >= it.Needs.Upper && lower >= it.Needs.Lower {
				all = append(all, hole{from: from, to: to})
			}
		}
	}
	slices.SortFunc(all, func(a, b hole) int { return cmp.Or(a.from-b.from, b.to-a.to) })
	var out []hole
	for _, it := range all {
		if last := len(out) - 1; last >= 0 && it.from < out[last].to {
			out[last].to = max(out[last].to, it.to)
			out[last].isAccount = out[last].isAccount || it.isAccount
			continue
		}
		out = append(out, it)
	}
	return out
}

func kinds(words string) (digit, upper, lower int) {
	for i := range len(words) {
		switch c := words[i]; {
		case '0' <= c && c <= '9':
			digit++
		case 'A' <= c && c <= 'Z':
			upper++
		case 'a' <= c && c <= 'z':
			lower++
		}
	}
	return digit, upper, lower
}

func accounts(words string) []hole {
	if !strings.Contains(words, "```") && !strings.Contains(words, "~~~") {
		return nil
	}
	var out []hole
	for _, it := range text.Parse(words).Nodes {
		if it.Kind != text.Credential {
			continue
		}
		end := min(it.End, len(words))
		// 块后面的换行留着，没写结尾的一直藏到文末。
		if tail := strings.TrimRight(words[it.Start:end], "\r\n"); isClosed(tail) {
			end = it.Start + len(tail)
		} else if strings.Trim(words[end:], "\r\n") == "" {
			end = len(words)
		}
		out = append(out, hole{it.Start, end, true})
	}
	return out
}

var divider = regexp.MustCompile(`^[ \t>]*\|?[ \t]*:?-+:?[ \t]*(?:\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$`)

// columns 是表格里“密码”那一列。
func columns(words string) []hole {
	if !strings.Contains(words, "|") {
		return nil
	}
	var out []hole
	var head []cell
	var secret []int
	at, isInside := 0, false
	for line := range strings.Lines(words) {
		row := cells(strings.TrimRight(line, "\r\n"), at)
		at += len(line)
		switch {
		case len(row) == 0:
			head, isInside = nil, false
			continue
		case !isInside && head != nil && divider.MatchString(strings.TrimRight(line, "\r\n")):
			isInside, secret = true, nil
			for i, it := range head {
				name := strings.ToLower(words[it.from:it.to])
				if slices.ContainsFunc(secrets.Columns, func(one string) bool { return strings.Contains(name, one) }) {
					secret = append(secret, i)
				}
			}
			continue
		case !isInside:
			head = row
			continue
		}
		for _, i := range secret {
			if i < len(row) && visible(words[row[i].from:row[i].to]) >= 4 {
				out = append(out, hole{from: row[i].from, to: row[i].to})
			}
		}
	}
	return out
}

type cell struct{ from, to int }

// cells 把一行按竖线切开，头尾的空白不算。没有竖线的不是表格。
func cells(line string, base int) []cell {
	if !strings.Contains(line, "|") {
		return nil
	}
	var out []cell
	from := 0
	add := func(to int) {
		left, right := from, to
		for left < right && (line[left] == ' ' || line[left] == '\t') {
			left++
		}
		for right > left && (line[right-1] == ' ' || line[right-1] == '\t') {
			right--
		}
		out = append(out, cell{base + left, base + right})
	}
	for i := range len(line) {
		if line[i] == '|' && (i == 0 || line[i-1] != '\\') {
			add(i)
			from = i + 1
		}
	}
	add(len(line))
	// 最前面那根竖线左边只有空白和引用的记号，不算一格。
	if first := line[out[0].from-base : out[0].to-base]; strings.Trim(first, "> \t") == "" {
		out = out[1:]
	}
	return out
}

func visible(words string) (count int) {
	for i := range len(words) {
		if '!' <= words[i] && words[i] <= '~' {
			count++
		}
	}
	return count
}

func isClosed(block string) bool {
	_, last, found := strings.Cut(block, "\n")
	if !found {
		return false
	}
	last = strings.TrimSpace(last[strings.LastIndexByte(last, '\n')+1:])
	return len(last) >= 3 && (strings.Trim(last, "`") == "" || strings.Trim(last, "~") == "")
}
