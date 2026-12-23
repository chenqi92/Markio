package find

import (
	"cmp"
	"math"
	"slices"
	"strings"
	"unicode"
)

// Passage 是一段能拿来回答的文字。
type Passage struct {
	Title, Section, Text string
}

// Found 是找到的一段。Cover 是问题里要紧的词，这一段里有几成。
type Found struct {
	Passage      int
	Score, Cover float64
}

// Match 是找到的东西能不能当答案。
//
// 按字面找，问法和写法差得远时覆盖率就低，所以中间留一档：可能有关，摆出来让人自己看，不说“这就是答案”，也不说“没写过”。
type Match int

const (
	Nothing Match = iota
	Maybe
	Clear
)

// Judge 看找到的能不能当答案。
func Judge(found []Found) Match {
	best := 0.0
	for _, it := range found {
		best = max(best, it.Cover)
	}
	switch {
	case best >= 0.45:
		return Clear
	case best >= 0.2:
		return Maybe
	}
	return Nothing
}

type place struct {
	passage int
	weight  float64
}

// Finder 是建好的索引。
type Finder struct {
	places  map[string][]place
	lengths []float64
	average float64
}

// New 建索引。标题里的词更重。
func New(passages []Passage) *Finder {
	all := &Finder{places: map[string][]place{}, average: 1}
	total := 0.0
	for i, it := range passages {
		weights := map[string]float64{}
		for _, part := range []struct {
			text   string
			weight float64
		}{{it.Text, 1}, {it.Section, 1.2}, {it.Title, 1.6}} {
			for _, word := range Terms(part.text) {
				weights[word] += part.weight
			}
		}
		for word, weight := range weights {
			all.places[word] = append(all.places[word], place{i, weight})
		}
		all.lengths = append(all.lengths, float64(len(weights)))
		total += float64(len(weights))
	}
	if total > 0 {
		all.average = total / float64(len(passages))
	}
	return all
}

// Find 找最合适的几段。
func (f *Finder) Find(question string, most int) []Found {
	asked := Terms(question)
	total := 0.0
	sums := map[int]*Found{}
	for _, word := range asked {
		rare := f.rarity(word)
		total += rare
		for _, at := range f.places[word] {
			long := f.lengths[at.passage] / f.average
			sum := sums[at.passage]
			if sum == nil {
				sum = &Found{Passage: at.passage}
				sums[at.passage] = sum
			}
			sum.Score += rare * at.weight * 2.2 / (at.weight + 1.2*(0.4+0.6*long))
			sum.Cover += rare
		}
	}
	found := make([]Found, 0, len(sums))
	for _, it := range sums {
		it.Cover /= total
		found = append(found, *it)
	}
	slices.SortFunc(found, func(a, b Found) int {
		if by := cmp.Compare(b.Score, a.Score); by != 0 {
			return by
		}
		return a.Passage - b.Passage
	})
	return found[:min(most, len(found))]
}

// rarity：越少见的词越说明问题。哪里都没有的词最少见，正说明没写过。
func (f *Finder) rarity(word string) float64 {
	here := float64(len(f.places[word]))
	return math.Log(1 + (float64(len(f.lengths))-here+0.5)/(here+0.5))
}

// Part 是引出来的一小截，IsHit 是问题里问到的字。
type Part struct {
	Text  string
	IsHit bool
}

// Quote 从一段里截出最相关的一两句，标出问到的字。most 是最多多少字。
func Quote(text, question string, most int) []Part {
	asked := Terms(question)
	chars := []rune(text)
	folded := []rune(fold(text))
	hits := make([]bool, len(chars))
	for _, it := range split(folded) {
		if _, found := slices.BinarySearch(asked, it.word); found {
			for i := it.from; i < it.to; i++ {
				hits[i] = true
			}
		}
	}
	from, to := window(chars, hits, most)
	var out []Part
	if from > 0 {
		out = append(out, Part{Text: "…"})
	}
	for i := from; i < to; {
		end := i + 1
		for end < to && hits[end] == hits[i] {
			end++
		}
		out = append(out, Part{string(chars[i:end]), hits[i]})
		i = end
	}
	if to < len(chars) {
		out = append(out, Part{Text: "…"})
	}
	return out
}

// window 选问到的字最多的一截，头尾落在句子边上。
func window(chars []rune, hits []bool, most int) (int, int) {
	if len(chars) <= most {
		return 0, len(chars)
	}
	starts := []int{0}
	for i, r := range chars {
		if endsSentence(chars, i, r) && i+1 < len(chars) {
			starts = append(starts, i+1)
		}
	}
	count := func(from, to int) (total int) {
		for _, hit := range hits[from:to] {
			if hit {
				total++
			}
		}
		return total
	}
	// 一样多时取靠后的，问到的字离开头近。
	best, highest := 0, 0
	for _, from := range starts {
		if total := count(from, min(len(chars), from+most)); total > 0 && total >= highest {
			best, highest = from, total
		}
	}
	end := min(len(chars), best+most)
	// 截在最后一个句子结束的地方，一句都放不下才从中间断。
	for _, start := range starts {
		if start > best+most/3 && start <= end {
			if end < len(chars) && count(best, start) == count(best, end) {
				end = start
				break
			}
		}
	}
	for best < end && unicode.IsSpace(chars[best]) {
		best++
	}
	return best, end
}

func endsSentence(chars []rune, i int, r rune) bool {
	if strings.ContainsRune("。！？；!?;\n", r) {
		return true
	}
	return r == '.' && i+1 < len(chars) && unicode.IsSpace(chars[i+1])
}
