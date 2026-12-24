package shelf

import (
	"errors"
	"fmt"
	"io/fs"
	"maps"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode"

	"golang.org/x/text/unicode/norm"

	"github.com/chenqi92/Markio/server/internal/text"
)

// State 是一篇现在和公开的那一版比，怎么样了。
type State string

const (
	Same    State = "same"
	Fresh   State = "fresh"
	Changed State = "changed"
	// Torn 是文档没变，公开的那一份坏了或者少了，更新一次就好。
	Torn State = "torn"
	// Gone 是库里已经没有了，更新以后网页上也没有。
	Gone State = "gone"
	// Held 是自己留着不公开的。
	Held State = "held"
	// Draft 是属性里写着不公开的。
	Draft State = "draft"
	// Broken 是认不出编码的。
	Broken State = "broken"
)

// Item 是文集里的一篇。
type Item struct {
	Path, Title, Group string
	State              State
}

// Lost 是一篇里去不了的链接：指到的那篇没有公开。
type Lost struct {
	Title string
	Count int
}

// Plan 是公开以后会变成什么样。
type Plan struct {
	Folder string
	Items  []Item
	Lost   []Lost
	// Next 是公开以后的样子。
	Next  *Book
	blobs map[string][]byte
	// dropped 是现在公开着、更新以后没有了的，mended 是坏了、更新以后就好的附件。
	dropped, mended int
	// isPartial 是有的文件列得出来却没读到。
	isPartial bool
}

// Count 是有几篇是这种情况。
func (p *Plan) Count(state State) (count int) {
	for _, it := range p.Items {
		if it.State == state {
			count++
		}
	}
	return count
}

// Changes 是更新以后会有几篇不一样。
func (p *Plan) Changes() int {
	return p.Count(Fresh) + p.Count(Changed) + p.Count(Torn) + p.dropped + p.mended
}

// Data 是还没存下来的一份内容，已经存下来的是空的。
func (p *Plan) Data(hash string) []byte { return p.blobs[hash] }

func (p *Plan) fresh(hash string) ([]byte, bool) {
	if p == nil {
		return nil, false
	}
	data, there := p.blobs[hash]
	return data, there
}

// Pictures 是跟着公开的图片。
func (p *Plan) Pictures() []Asset {
	return slices.DeleteFunc(slices.Clone(p.Next.Assets), func(it Asset) bool { return !isPicture(it.Path) })
}

// Attachments 是跟着公开的别的文件。
func (p *Plan) Attachments() []Asset {
	return slices.DeleteFunc(slices.Clone(p.Next.Assets), func(it Asset) bool { return isPicture(it.Path) })
}

func isPicture(name string) bool {
	lower := strings.ToLower(name)
	return slices.ContainsFunc([]string{".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".avif", ".bmp", ".ico"}, func(it string) bool { return strings.HasSuffix(lower, it) })
}

// Plan 看一个文集公开以后会是什么样，不改任何东西。
func (s *Shelf) Plan(folder string) (*Plan, error) {
	files, err := s.library.Files()
	if err != nil {
		return nil, err
	}
	return s.plan(files, folder)
}

// PlanWith 换掉留着不公开的几篇，再看会是什么样。
func (s *Shelf) PlanWith(folder string, held []string) (*Plan, error) {
	files, err := s.library.Files()
	if err != nil {
		return nil, err
	}
	return s.planWith(files, folder, held, nil, "")
}

// ErrNoDoc 是没有这一篇，或者它自己写着不公开。
var ErrNoDoc = errors.New("没有能公开的这一篇")

// PlanNote 只公开或者只收回一篇，别的照现在公开着的样子。文集还没公开时，别的都留着不公开。
func (s *Shelf) PlanNote(path string, isPublic bool) (*Plan, error) {
	files, err := s.library.Files()
	if err != nil {
		return nil, err
	}
	folder := topOf(path)
	so := s.Book(folder)
	var held []string
	if so != nil {
		held = so.Held
	} else if isPublic {
		for _, it := range files {
			if topOf(it.Path) == folder && text.IsDoc(it.Path) {
				held = append(held, it.Path)
			}
		}
	}
	held = slices.DeleteFunc(slices.Clone(held), func(it string) bool { return it == path })
	if !isPublic {
		held = append(held, path)
	}
	plan, err := s.planWith(files, folder, held, s.lostMarks(files), path)
	if err != nil {
		return nil, err
	}
	at := slices.IndexFunc(plan.Items, func(it Item) bool { return it.Path == path })
	if at < 0 || isPublic && (plan.Items[at].State == Draft || plan.Items[at].State == Broken) || so == nil && !isPublic {
		return nil, ErrNoDoc
	}
	return plan, nil
}

func (s *Shelf) plan(files []File, folder string) (*Plan, error) {
	var held []string
	if so := s.Book(folder); so != nil {
		held = so.Held
	}
	return s.planWith(files, folder, held, s.lostMarks(files), "")
}

// maxAsset 是一个附件最大多大，再大的不跟着公开。
const maxAsset = 100 << 20

// planWith 里的 lost 是原来留着、现在找不到了的几篇，新冒出来的和它们像，就接着留。only 不空时只看这一篇，别的照现在公开着的样子。
func (s *Shelf) planWith(files []File, folder string, held []string, lost map[string][]uint32, only string) (*Plan, error) {
	so := s.Book(folder)
	// 留着的整张名单照抄，眼下不在的也记着：回来的时候少记了一篇，自动公开就把它放出去了。
	plan := &Plan{Folder: folder, Next: &Book{Folder: folder, Held: slices.Clone(held), Marks: map[string][]uint32{}}, blobs: map[string][]byte{}}
	former := map[string]*Article{}
	var shown []Asset
	if so != nil {
		plan.Next.Slug, plan.Next.Auto, plan.Next.Few = so.Slug, so.Auto, so.Few
		shown = so.Assets
		for path, mark := range so.Marks {
			if slices.Contains(held, path) {
				plan.Next.Marks[path] = mark
			}
		}
		for i := range so.Articles {
			former[so.Articles[i].Path] = &so.Articles[i]
		}
	} else {
		plan.Next.Slug = s.bookSlug(folder)
	}
	catalog, sizes := &text.Catalog{}, map[string]File{}
	for _, file := range files {
		catalog.Add(file.Path)
		sizes[file.Path] = file
	}
	public := s.publicPaths(folder)
	type draft struct {
		article Article
		wanted  string
		targets []string
		// isKept 是照公开着的样子，图片也不换新的。
		isKept bool
	}
	var drafts []draft
	// found 是认出来了的，原来的名字不用再记。
	var found []string
	for _, file := range files {
		if topOf(file.Path) != folder || !text.IsDoc(file.Path) {
			continue
		}
		item := Item{Path: file.Path, Title: text.Stem(file.Path), Group: groupOf(file.Path)}
		was, isHeld := former[file.Path], slices.Contains(held, file.Path)
		if only != "" && file.Path != only {
			switch {
			case isHeld:
				item.State = Held
				// 没有指纹，改了名就认不出来是留着的。
				if plan.Next.Marks[file.Path] == nil {
					if data, err := s.library.read(file.Path); err == nil {
						if source, err := text.Decode(data); err == nil {
							plan.Next.Marks[file.Path] = markOf(source)
						}
					}
				}
			case was != nil:
				item.Title, item.State = was.Title, Same
				drafts = append(drafts, draft{article: *was, targets: slices.Sorted(maps.Values(was.Links)), isKept: true})
			default:
				item.State = Fresh
			}
			plan.Items = append(plan.Items, item)
			continue
		}
		data, err := s.library.read(file.Path)
		if err != nil {
			// 刚被别处删了，或者硬盘一时不听使唤，下次再看。还在却读不出来的先照公开着的样子，不然地址也跟着丢。
			plan.isPartial = true
			switch {
			case isHeld:
				item.State = Held
				plan.Items = append(plan.Items, item)
			case was != nil && !errors.Is(err, fs.ErrNotExist):
				item.Title, item.State = was.Title, Same
				plan.Items = append(plan.Items, item)
				drafts = append(drafts, draft{article: *was, targets: slices.Sorted(maps.Values(was.Links))})
			}
			continue
		}
		source, err := text.Decode(data)
		if err != nil {
			item.State = Broken
			plan.Items = append(plan.Items, item)
			continue
		}
		doc := text.Parse(source)
		analysis := doc.Analyze()
		if analysis.Title != "" {
			item.Title = analysis.Title
		}
		body := []byte(cleanDoc(doc))
		if was == nil && !isHeld && len(lost) > 0 && renamed(former, sizes, hashOf(body)) == nil {
			if old := closest(lost, markOf(source)); old != "" {
				isHeld = true
				plan.Next.Held = append(plan.Next.Held, file.Path)
				found = append(found, old)
			}
		}
		if isHeld {
			plan.Next.Marks[file.Path] = markOf(source)
		}
		switch {
		case isWithheld(doc.Front):
			item.State = Draft
		case isHeld:
			item.State = Held
		}
		if item.State != "" {
			if was != nil {
				plan.dropped++
			}
			plan.Items = append(plan.Items, item)
			continue
		}
		one := draft{article: Article{Path: file.Path, Title: item.Title, Hash: hashOf(body), Time: file.Time.UTC().Truncate(time.Second), Links: map[string]string{}}, wanted: doc.Front.String("slug")}
		plan.blobs[one.article.Hash] = body
		if value, err := strconv.ParseFloat(doc.Front.String("order"), 64); err == nil {
			one.article.Order = &value
		}
		for _, link := range analysis.Links {
			if link.Target.External || link.Target.Path == "" {
				continue
			}
			if found := catalog.Resolve(link.Target.Path, file.Path); len(found) > 0 {
				one.article.Links[link.Target.Path] = found[0]
				one.targets = append(one.targets, found[0])
			}
		}
		if was == nil {
			was = renamed(former, sizes, one.article.Hash)
		}
		if was != nil {
			one.article.Slug, one.article.Former = was.Slug, slices.Clone(was.Former)
		}
		item.State = Fresh
		if was != nil {
			item.State = Changed
			if was.Hash == one.article.Hash {
				one.article.Time, one.article.Day = was.Time, was.Day
				switch {
				case s.isTorn(was.Hash):
					item.State = Torn
				case was.Title == one.article.Title && was.Path == file.Path:
					item.State = Same
				}
			}
		} else if date, day, ok := dateOf(doc.Front); ok {
			one.article.Time, one.article.Day = date, day
		}
		plan.Items = append(plan.Items, item)
		drafts = append(drafts, one)
	}
	plan.Next.Held = slices.DeleteFunc(plan.Next.Held, func(path string) bool { return slices.Contains(found, path) })
	for _, path := range found {
		delete(plan.Next.Marks, path)
	}
	for path, was := range former {
		_, there := sizes[path]
		if there || slices.ContainsFunc(drafts, func(it draft) bool { return it.article.Slug == was.Slug }) {
			continue
		}
		if only != "" && path != only {
			plan.Items = append(plan.Items, Item{Path: path, Title: was.Title, Group: groupOf(path), State: Gone})
			drafts = append(drafts, draft{article: *was, targets: slices.Sorted(maps.Values(was.Links)), isKept: true})
			continue
		}
		plan.Items = append(plan.Items, Item{Path: path, Title: was.Title, Group: groupOf(path), State: Gone})
		plan.dropped++
	}
	for _, it := range drafts {
		public[it.article.Path] = true
	}
	taken := map[string]bool{}
	for _, it := range drafts {
		if it.wanted == "" && it.article.Slug != "" {
			taken[it.article.Slug] = true
		}
	}
	for i := range drafts {
		it := &drafts[i]
		giveSlug(&it.article, it.wanted, taken)
		lost := 0
		for _, target := range it.targets {
			switch {
			case text.IsDoc(target):
				if !public[target] {
					lost++
				}
			case !slices.ContainsFunc(plan.Next.Assets, func(it Asset) bool { return it.Path == target }):
				if sizes[target].Size > maxAsset {
					lost++
					continue
				}
				if at := slices.IndexFunc(shown, func(it Asset) bool { return it.Path == target }); it.isKept && at >= 0 {
					plan.Next.Assets = append(plan.Next.Assets, shown[at])
					continue
				}
				s.addAsset(plan, target, shown)
			}
		}
		if lost > 0 {
			plan.Lost = append(plan.Lost, Lost{it.article.Title, lost})
		}
		plan.Next.Articles = append(plan.Next.Articles, it.article)
	}
	arrange(plan)
	return plan, nil
}

// addAsset 带上一个附件。shown 是现在公开着的那些，读不到的先照旧。
func (s *Shelf) addAsset(plan *Plan, path string, shown []Asset) {
	data, err := s.library.read(path)
	if err != nil {
		plan.isPartial = true
		if i := slices.IndexFunc(shown, func(it Asset) bool { return it.Path == path }); i >= 0 {
			plan.Next.Assets = append(plan.Next.Assets, shown[i])
		}
		return
	}
	if isPicture(path) {
		data = cleanPicture(data)
	}
	it := Asset{Path: path, Hash: hashOf(data), Size: int64(len(data))}
	if isPicture(path) {
		it.Width, it.Height = pictureSize(data)
	}
	if s.isTorn(it.Hash) {
		plan.mended++
	}
	plan.blobs[it.Hash] = data
	plan.Next.Assets = append(plan.Next.Assets, it)
}

// publicPaths 是别的文集里公开了的文章。
func (s *Shelf) publicPaths(except string) map[string]bool {
	out := map[string]bool{}
	for _, book := range s.Public() {
		for _, it := range book.Articles {
			if book.Folder != except {
				out[it.Path] = true
			}
		}
	}
	return out
}

// renamed：原来的位置没有了，内容一样的出现在别处，就是改了名，地址接着用。
func renamed(former map[string]*Article, now map[string]File, hash string) *Article {
	for path, it := range former {
		if _, there := now[path]; !there && it.Hash == hash {
			return it
		}
	}
	return nil
}

// arrange 按书里的先后排好。
func arrange(plan *Plan) {
	compare := byName()
	order := map[string]*float64{}
	for _, it := range plan.Next.Articles {
		order[it.Path] = it.Order
	}
	less := func(a, b string) int {
		if by := compare(groupOf(a), groupOf(b)); by != 0 {
			return by
		}
		one, two := order[a], order[b]
		switch {
		case one != nil && two != nil && *one != *two:
			if *one < *two {
				return -1
			}
			return 1
		case one != nil && two == nil:
			return -1
		case one == nil && two != nil:
			return 1
		}
		return compare(text.Stem(a), text.Stem(b))
	}
	slices.SortStableFunc(plan.Next.Articles, func(a, b Article) int { return less(a.Path, b.Path) })
	slices.SortStableFunc(plan.Items, func(a, b Item) int { return less(a.Path, b.Path) })
}

// isWithheld 是属性里写明不公开的。
func isWithheld(front *text.Front) bool {
	switch strings.ToLower(front.String("publish")) {
	case "false", "no", "private", "不公开", "私有":
		return true
	}
	return front.String("draft") == "true"
}

// dateOf 是作者写在开头的时间。没写时区的只当成那一天，day 就是它。
func dateOf(front *text.Front) (date time.Time, day string, ok bool) {
	for _, name := range []string{"updated", "date"} {
		value := front.String(name)
		if date, err := time.Parse(time.RFC3339, value); err == nil {
			return date.UTC(), "", true
		}
		for _, layout := range []string{"2006-01-02 15:04:05", "2006-01-02 15:04", time.DateOnly, "2006/1/2", "2006-1-2"} {
			if date, err := time.Parse(layout, value); err == nil {
				return date, date.Format(time.DateOnly), true
			}
		}
	}
	return time.Time{}, "", false
}

// Slug 是写在网址里的名字：汉字照用，空格换成连字符，网址里有别的意思的符号去掉。
func Slug(name string) string {
	var out strings.Builder
	for _, r := range norm.NFC.String(strings.ToLower(name)) {
		switch {
		case unicode.IsLetter(r) || unicode.IsNumber(r) || unicode.Is(unicode.M, r) || r == '_' || r == '.':
			out.WriteRune(r)
		case out.Len() > 0 && !strings.HasSuffix(out.String(), "-"):
			out.WriteByte('-')
		}
	}
	return strings.Trim(out.String(), "-.")
}

func giveSlug(it *Article, wanted string, taken map[string]bool) {
	if wanted = Slug(wanted); wanted == "" && it.Slug != "" {
		return
	}
	base := wanted
	if base == "" {
		base = Slug(text.Stem(it.Path))
	}
	if base == "" {
		base = "p"
	}
	slug := base
	// 几个文件夹里有同名的，前面带上文件夹的名字。
	if group := Slug(groupOf(it.Path)); taken[slug] && group != "" {
		slug = group + "-" + base
	}
	for n := 2; taken[slug]; n++ {
		slug = fmt.Sprintf("%s-%d", base, n)
	}
	if it.Slug != "" && it.Slug != slug && !slices.Contains(it.Former, it.Slug) {
		it.Former = append(it.Former, it.Slug)
	}
	it.Slug = slug
	taken[slug] = true
}

// reserved 是网站自己用的地址，文集不能叫这些。
var reserved = []string{"ask", "q", "desk", "dav", "files", "look", "feed", "robots.txt", "sitemap.xml", "favicon.ico", "api", "in"}

func (s *Shelf) bookSlug(folder string) string {
	base := Slug(folder)
	if base == "" {
		base = "notes"
	}
	slug := base
	for n := 2; slices.Contains(reserved, slug) || slices.ContainsFunc(s.Public(), func(it *Book) bool { return it.Slug == slug }); n++ {
		slug = fmt.Sprintf("%s-%d", base, n)
	}
	return slug
}
