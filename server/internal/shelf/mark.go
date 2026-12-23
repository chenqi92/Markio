package shelf

import (
	"hash/fnv"
	"slices"
	"unicode"
	"unicode/utf8"
)

const (
	// markSize 是一份指纹最多几个数。
	markSize = 64
	// markSpan 是几个字算一小段。
	markSpan = 8
	// alike 是像到几成就当成同一篇。
	alike = 0.5
)

// markOf 是一篇的指纹：每连着的 8 个字算一个数，留最小的 64 个。改几个字只动其中几个，从指纹也看不出写了什么。
func markOf(source string) []uint32 {
	runes := make([]rune, 0, len(source))
	for _, r := range source {
		if !unicode.IsSpace(r) {
			runes = append(runes, r)
		}
	}
	if len(runes) == 0 {
		return nil
	}
	var out []uint32
	var buffer []byte
	for at := 0; at == 0 || at+markSpan <= len(runes); at++ {
		buffer = buffer[:0]
		for _, r := range runes[at:min(at+markSpan, len(runes))] {
			buffer = utf8.AppendRune(buffer, r)
		}
		sum := fnv.New32a()
		sum.Write(buffer)
		out = append(out, sum.Sum32())
	}
	slices.Sort(out)
	out = slices.Compact(out)
	return slices.Clone(out[:min(len(out), markSize)])
}

// likeness 是两份指纹有几成一样，0 到 1。
func likeness(a, b []uint32) float64 {
	all := slices.Concat(a, b)
	slices.Sort(all)
	all = slices.Compact(all)
	all = all[:min(len(all), markSize)]
	if len(all) == 0 {
		return 0
	}
	both := 0
	for _, it := range all {
		_, inA := slices.BinarySearch(a, it)
		_, inB := slices.BinarySearch(b, it)
		if inA && inB {
			both++
		}
	}
	return float64(both) / float64(len(all))
}

// closest 是 marks 里最像的那一篇，都不像就是空的。
func closest(marks map[string][]uint32, mark []uint32) string {
	best, name := alike, ""
	for path, it := range marks {
		if like := likeness(it, mark); like > best || like == best && (name == "" || path < name) {
			best, name = like, path
		}
	}
	return name
}

// lostMarks 是每个文集里留着不公开、现在不在原来位置的几篇。挪到别的文集去的也要认得。
func (s *Shelf) lostMarks(files []File) map[string][]uint32 {
	out := map[string][]uint32{}
	for _, book := range s.Public() {
		for path, mark := range book.Marks {
			out[path] = mark
		}
	}
	for _, file := range files {
		delete(out, file.Path)
	}
	return out
}
