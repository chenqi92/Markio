package text

import (
	"slices"
	"strings"
)

// Catalog 是全部文件的名单，按名字找链接指到哪里。文档和附件都要放进来才找得到。
type Catalog struct {
	paths, names, aliases map[string][]string
}

var docExtensions = []string{"md", "markdown", "mdown", "mkd"}

// IsDoc 看文件名是不是一篇文档。
func IsDoc(path string) bool {
	dot := strings.LastIndexByte(path, '.')
	return dot >= 0 && slices.Contains(docExtensions, strings.ToLower(path[dot+1:]))
}

func nameOf(path string) string { return path[strings.LastIndexByte(path, '/')+1:] }

// Stem 是去掉文件夹和扩展名的名字。
func Stem(path string) string {
	name := nameOf(path)
	if dot := strings.LastIndexByte(name, '.'); dot > 0 && IsDoc(name) {
		return name[:dot]
	}
	return name
}

func (c *Catalog) Add(path string) {
	if c.paths == nil {
		c.paths, c.names, c.aliases = map[string][]string{}, map[string][]string{}, map[string][]string{}
	}
	if slices.Contains(c.paths[Fold(path)], path) {
		return
	}
	c.paths[Fold(path)] = append(c.paths[Fold(path)], path)
	c.names[Fold(nameOf(path))] = append(c.names[Fold(nameOf(path))], path)
}

func (c *Catalog) AddAlias(alias, path string) {
	name := Fold(strings.TrimSpace(alias))
	c.aliases[name] = append(c.aliases[name], path)
}

// Resolve 找链接指到哪里，近的在前。一个是唯一，几个是有歧义，空的是找不到。
func (c *Catalog) Resolve(target, from string) []string {
	target = strings.TrimSpace(target)
	if target == "" {
		return []string{from}
	}
	found := c.asWritten(target, from)
	if len(found) == 0 {
		// 双链不解码，但名字里有 `#`、`|` 时只能这样写。
		if decoded := PercentDecode(target); decoded != target {
			found = c.asWritten(decoded, from)
		}
	}
	if len(found) > 1 {
		found = slices.Clone(found)
		slices.SortFunc(found, func(a, b string) int {
			if by := distance(from, a) - distance(from, b); by != 0 {
				return by
			}
			return strings.Compare(a, b)
		})
	}
	return found
}

func distance(path, other string) int {
	from, to := strings.Split(path, "/"), strings.Split(other, "/")
	shared := 0
	for shared < min(len(from), len(to)) && Fold(from[shared]) == Fold(to[shared]) {
		shared++
	}
	return len(from) + len(to) - 2*shared
}

func (c *Catalog) asWritten(target, from string) []string {
	// 写成反斜杠的都是 Windows 上的习惯。
	place := strings.ReplaceAll(target, `\`, "/")
	if rest, isRoot := strings.CutPrefix(place, "/"); isRoot {
		return c.at("", rest)
	}
	folder := from[:max(0, strings.LastIndexByte(from, '/'))]
	if strings.HasPrefix(place, "./") || strings.HasPrefix(place, "../") {
		return c.at(folder, place)
	}
	if found := c.at(folder, place); len(found) > 0 {
		return found
	}
	if found := c.at("", place); len(found) > 0 {
		return found
	}
	if found := c.tail(place); len(found) > 0 {
		return found
	}
	found := slices.Clone(c.aliases[Fold(target)])
	slices.Sort(found)
	return slices.Compact(found)
}

func (c *Catalog) at(folder, place string) []string {
	path, ok := joinPath(folder, place)
	if !ok {
		return nil
	}
	for _, written := range withExtensions(path) {
		if found := closest(c.paths[Fold(written)], written); len(found) > 0 {
			return found
		}
	}
	return nil
}

func (c *Catalog) tail(place string) []string {
	if slices.Contains(strings.Split(place, "/"), "..") {
		return nil
	}
	tail, ok := joinPath("", place)
	if !ok {
		return nil
	}
	for _, written := range withExtensions(tail) {
		if found := closest(c.names[Fold(nameOf(written))], written); len(found) > 0 {
			return found
		}
	}
	return nil
}

// closest 在结尾相同的几个里挑写法最接近的：一模一样，再是只差大小写。
func closest(found []string, written string) []string {
	count := strings.Count(written, "/") + 1
	var exact, folded []string
	for _, path := range found {
		parts := strings.Split(path, "/")
		if len(parts) < count {
			continue
		}
		switch tail := strings.Join(parts[len(parts)-count:], "/"); {
		case tail == written:
			exact = append(exact, path)
		case Fold(tail) == Fold(written):
			folded = append(folded, path)
		}
	}
	if len(exact) > 0 {
		return exact
	}
	return folded
}

func withExtensions(path string) []string {
	if IsDoc(path) {
		return []string{path}
	}
	out := []string{path}
	for _, extension := range docExtensions {
		out = append(out, path+"."+extension)
	}
	return out
}

func joinPath(folder, place string) (string, bool) {
	steps := strings.Split(place, "/")
	if last := steps[len(steps)-1]; last == "" || last == "." || last == ".." {
		return "", false
	}
	parts := strings.FieldsFunc(folder, func(r rune) bool { return r == '/' })
	for _, step := range steps {
		switch step {
		case "", ".":
		case "..":
			if len(parts) == 0 {
				return "", false
			}
			parts = parts[:len(parts)-1]
		default:
			parts = append(parts, step)
		}
	}
	return strings.Join(parts, "/"), true
}
