package shelf

import (
	"html/template"
	"maps"
	"net/url"
	"os"
	"path"
	"slices"
	"strings"
	"time"

	"github.com/chenqi92/Markio/server/internal/find"
	"github.com/chenqi92/Markio/server/internal/render"
	"github.com/chenqi92/Markio/server/internal/text"
)

// Site 是访客看到的整个网站，建好以后不再变，换一版就整个换掉。
type Site struct {
	Volumes []*PublicBook
	// Torn 是坏了、少了，没能放上来的几份。
	Torn []Tear

	pages    map[string]*Page
	assets   map[string]*Asset
	passages []place
	finder   *find.Finder
	// catalog 是公开了的文章的名单，站主在回复里写 `[[名字]]` 时用。
	catalog *text.Catalog
}

// Tear 是公开的那几份里坏了的一份。
type Tear struct {
	Folder, Path string
}

// PublicBook 是网站上的一个文集。
type PublicBook struct {
	Folder, Name, Slug, URL string
	Color                   int
	// Intro 是文集开头的话，来自文件夹里的 README，没有是空的。
	Intro *Page
	// Pages 是全部文章，不含开头的话。
	Pages  []*Page
	Groups []Group
	bySlug map[string]*Page
}

// Group 是文集里的一组，来自小文件夹。
type Group struct {
	Name  string
	Pages []*Page
}

// Page 是网站上的一篇。
type Page struct {
	Book       *PublicBook
	Path, Slug string
	Title, URL string
	Group      string
	Time       time.Time
	// Day 是作者自己写的那一天，没写是空的，看 Time。
	Day         string
	HTML        template.HTML
	HasTitle    bool
	Contents    []text.Heading
	Summary     string
	Prev, Next  *Page
	redirection string
}

// HasDiagram 是里面有没有要画的图表。
func HasDiagram(html template.HTML) bool { return strings.Contains(string(html), `class="mk-diagram"`) }

type place struct {
	page   *Page
	anchor string
	it     find.Passage
}

// Options 是建网站要的。
type Options struct {
	// Base 是地址前面加什么，预览时用。
	Base string
	// Loose 是没放进文件夹的那些合成的文集叫什么。
	Loose string
	// IsPart 是只建其中几本，坏了的不拿来当准。
	IsPart bool
	Math   func(tex string, display bool) (string, bool)
	Code   func(language, source string) (string, bool)
}

// Build 用公开的那几份内容建网站。extra 是还没存下来的内容，预览时用。坏了、少了的跳过，不连累别的。
func (s *Shelf) Build(books []*Book, extra *Plan, options Options) *Site {
	site := &Site{pages: map[string]*Page{}, assets: map[string]*Asset{}, catalog: &text.Catalog{}}
	drafts, torn := map[*Page]*draft{}, map[string]bool{}
	for _, book := range books {
		public := &PublicBook{Folder: book.Folder, Name: book.Folder, Slug: book.Slug, URL: options.Base + "/" + url.PathEscape(book.Slug) + "/", Color: s.Color(book.Folder), bySlug: map[string]*Page{}}
		if public.Name == "" {
			public.Name = options.Loose
		}
		tear := func(path, hash string) {
			site.Torn = append(site.Torn, Tear{book.Folder, path})
			torn[hash] = true
		}
		for i := range book.Articles {
			it := &book.Articles[i]
			data, isFresh := extra.fresh(it.Hash)
			source := string(data)
			if !isFresh {
				var err error
				if source, err = s.Text(it.Hash); err != nil {
					tear(it.Path, it.Hash)
					continue
				}
			}
			page := &Page{Book: public, Path: it.Path, Slug: it.Slug, Title: it.Title, URL: public.URL + url.PathEscape(it.Slug), Group: groupOf(it.Path), Time: it.Time, Day: it.Day}
			// 以前公开的没有单独记，正好是零点的就是只写了日子的。
			if page.Day == "" && it.Time.Equal(it.Time.Truncate(24*time.Hour)) {
				page.Day = it.Time.UTC().Format(time.DateOnly)
			}
			drafts[page], site.pages[it.Path] = &draft{article: it, source: source}, page
			public.bySlug[it.Slug] = page
			for _, former := range it.Former {
				if public.bySlug[former] == nil {
					public.bySlug[former] = &Page{redirection: page.URL}
				}
			}
			if isIntro(it.Path) && public.Intro == nil {
				public.Intro = page
				page.URL = public.URL
				continue
			}
			public.Pages = append(public.Pages, page)
			if last := len(public.Groups) - 1; last < 0 || public.Groups[last].Name != page.Group {
				public.Groups = append(public.Groups, Group{Name: page.Group})
			}
			group := &public.Groups[len(public.Groups)-1]
			group.Pages = append(group.Pages, page)
		}
		for i, page := range public.Pages {
			if i > 0 {
				page.Prev, public.Pages[i-1].Next = public.Pages[i-1], page
			}
		}
		for i := range book.Assets {
			it := &book.Assets[i]
			if _, isFresh := extra.fresh(it.Hash); !isFresh {
				if info, err := os.Stat(s.blob(it.Hash)); err != nil || info.Size() != it.Size {
					tear(it.Path, it.Hash)
					continue
				}
			}
			site.assets[it.Path] = it
		}
		site.Volumes = append(site.Volumes, public)
	}
	if extra == nil && !options.IsPart {
		// 又坏了几份的，自动公开的要重新看一趟才补得上。
		s.mu.Lock()
		if !maps.Equal(s.torn, torn) {
			s.torn, s.seen = torn, nil
		}
		s.mu.Unlock()
	}
	for page, it := range drafts {
		it.open(site, page, options)
	}
	// 题目都定了，才能写别处指过来的链接。
	for _, book := range site.Volumes {
		for _, page := range book.all() {
			site.fill(page, drafts[page])
		}
	}
	for file, page := range site.pages {
		site.catalog.Add(file)
		site.catalog.AddAlias(page.Title, file)
	}
	passages := make([]find.Passage, len(site.passages))
	for i, it := range site.passages {
		passages[i] = it.it
	}
	site.finder = find.New(passages)
	return site
}

func isIntro(file string) bool {
	switch strings.ToLower(text.Stem(file)) {
	case "readme", "index", "前言", "简介":
		return groupOf(file) == "" && strings.Count(file, "/") <= 1
	}
	return false
}

func (b *PublicBook) all() []*Page {
	if b.Intro == nil {
		return b.Pages
	}
	return append([]*Page{b.Intro}, b.Pages...)
}

// draft 是正在变成网页的一篇。
type draft struct {
	article  *Article
	source   string
	doc      *text.Document
	analysis *text.Analysis
	options  render.Options
}

func (d *draft) open(site *Site, page *Page, options Options) {
	d.doc = text.Parse(d.source)
	d.analysis = d.doc.Analyze()
	d.options = render.Options{
		Public: true, Scroll: true, Math: options.Math, Code: options.Code,
		Resolve: func(_ text.LinkKind, target, _ string) render.Address {
			return site.resolve(d.article, target, options.Base)
		},
	}
	// 正文自己有题目的，上面就不再写一遍。
	page.HasTitle = len(d.doc.Nodes) > 0 && d.doc.Nodes[0].Kind == text.HeadingBlock && d.doc.Nodes[0].Level == 1
	// 题目取自标题时，里面可能写着没公开的那篇的名字。
	if page.Title == strings.TrimSpace(d.analysis.Title) {
		at := slices.IndexFunc(d.analysis.Headings, func(it text.Heading) bool { return strings.TrimSpace(it.Text) == page.Title })
		if at >= 0 {
			page.Title = strings.TrimSpace(render.Words(d.doc, d.analysis, d.options)(d.analysis.Headings[at].Node))
		}
	}
}

func (site *Site) fill(page *Page, it *draft) {
	out := render.Render(it.doc, it.analysis, it.options)
	page.HTML = template.HTML(out.HTML)
	top := 0
	for _, it := range out.Headings {
		if it.Level <= 3 && !(it.Level == 1 && it.Node == 0) && strings.TrimSpace(it.Text) != "" {
			page.Contents = append(page.Contents, it)
			if top == 0 || it.Level < top {
				top = it.Level
			}
		}
	}
	for i := range page.Contents {
		page.Contents[i].Level -= top
	}
	blocks := it.shown()
	page.Summary = summary(blocks)
	site.addPassages(page, blocks, out.Headings)
}

// shown 是每一块在网页上显示的字。
func (d *draft) shown() []text.Block {
	words := render.Words(d.doc, d.analysis, d.options)
	var out []text.Block
	for _, it := range d.analysis.Blocks {
		switch node := &d.doc.Nodes[it.Node]; {
		case it.Kind == "heading" || it.Kind == "credential" || it.Kind == "diagram":
			continue
		// 直接写的 HTML 里有链接的，可能写着没公开的名字，不拿来当段落。
		case node.Kind == text.HTML:
			if strings.Contains(strings.ToLower(node.Text), "<a") || strings.Contains(strings.ToLower(node.Text), "<img") {
				continue
			}
		default:
			it.Text = words(it.Node)
		}
		if it.Text = strings.TrimSpace(strings.ReplaceAll(it.Text, "\t", "　")); it.Text != "" {
			out = append(out, it)
		}
	}
	return out
}

func (site *Site) resolve(article *Article, target, base string) render.Address {
	to, known := article.Links[target]
	if !known {
		return render.Address{Status: render.Missing}
	}
	if page := site.pages[to]; page != nil {
		return render.Address{URL: page.URL, Title: page.Title}
	}
	if it := site.assets[to]; it != nil {
		return render.Address{URL: AssetURL(base, it), Title: text.Stem(to), Width: it.Width, Height: it.Height}
	}
	return render.Address{Status: render.Hidden}
}

// Named 按名字找公开了的文章，不限在哪个文集。
func (site *Site) Named(_ text.LinkKind, target, _ string) render.Address {
	if strings.HasPrefix(target, "/") {
		for _, page := range site.pages {
			if page.URL == target || text.PercentDecode(page.URL) == target {
				return render.Address{URL: page.URL, Title: page.Title}
			}
		}
		return render.Address{Status: render.Missing}
	}
	if found := site.catalog.Resolve(target, ""); len(found) > 0 {
		page := site.pages[found[0]]
		return render.Address{URL: page.URL, Title: page.Title}
	}
	return render.Address{Status: render.Missing}
}

// Link 是在回复里指到一篇的写法。名字认得准就写名字，有同名的写地址。
func (site *Site) Link(page *Page) string {
	if !strings.ContainsAny(page.Title, "[]|#\\\n") && site.Named(text.Wiki, page.Title, "").URL == page.URL {
		return "[[" + page.Title + "]]"
	}
	return "[" + strings.NewReplacer("[", `\[`, "]", `\]`).Replace(page.Title) + "](" + page.URL + ")"
}

// AssetURL 是一个附件的地址。图片只写内容的编号，附件要带着名字，下载下来才认得。
func AssetURL(base string, it *Asset) string {
	extension := strings.ToLower(path.Ext(it.Path))
	if isPicture(it.Path) {
		return base + "/files/" + it.Hash[:32] + extension
	}
	return base + "/files/" + it.Hash[:32] + "/" + url.PathEscape(path.Base(it.Path))
}

// Asset 按编号找附件。
func (site *Site) Asset(id string) *Asset {
	for _, it := range site.assets {
		if len(id) == 32 && strings.HasPrefix(it.Hash, id) {
			return it
		}
	}
	return nil
}

// Book 按地址找文集。
func (site *Site) Book(slug string) *PublicBook {
	for _, it := range site.Volumes {
		if it.Slug == slug {
			return it
		}
	}
	return nil
}

// At 是一个文件在网站上的那一页，没公开是空的。
func (site *Site) At(file string) *Page { return site.pages[file] }

// Page 按地址找文章。换过地址的返回要转去哪里。
func (b *PublicBook) Page(slug string) (page *Page, redirection string) {
	page = b.bySlug[slug]
	switch {
	case page == nil:
		return nil, ""
	case page.redirection != "":
		return nil, page.redirection
	case page == b.Intro:
		return nil, b.URL
	}
	return page, ""
}

func summary(blocks []text.Block) string {
	for _, it := range blocks {
		if (it.Kind == "paragraph" || it.Kind == "quote") && len([]rune(it.Text)) > 8 {
			words := []rune(strings.Join(strings.Fields(it.Text), " "))
			if len(words) > 120 {
				return string(words[:118]) + "…"
			}
			return string(words)
		}
	}
	return ""
}

// addPassages 把一篇切成能拿来回答的段落：一小节里挨着的几块凑到差不多长。
func (site *Site) addPassages(page *Page, blocks []text.Block, headings []text.Heading) {
	const room = 260
	section, size, words := -1, 0, []string{}
	flush := func() {
		if size == 0 {
			return
		}
		it := place{page: page, it: find.Passage{Title: page.Title, Text: strings.Join(words, "\n")}}
		if section >= 0 {
			it.anchor = headings[section].Anchor
			if name := strings.TrimSpace(headings[section].Text); name != page.Title {
				it.it.Section = name
			}
		}
		site.passages = append(site.passages, it)
		size, words = 0, words[:0]
	}
	for _, it := range blocks {
		long := len([]rune(it.Text))
		if it.Section != section || size+long > room {
			flush()
			section = it.Section
		}
		size += long
		words = append(words, it.Text)
	}
	flush()
	// 只有题目没有正文的也要找得到。
	if len(blocks) == 0 {
		site.passages = append(site.passages, place{page: page, it: find.Passage{Title: page.Title}})
	}
}

// Quote 是从一篇里引出来的一小截。
type Quote struct {
	Page    *Page
	Section string
	URL     string
	Parts   []find.Part
}

// Answer 是对一个问题找到的东西。
type Answer struct {
	Match  find.Match
	Quotes []Quote
	// More 是别的可能有关的文章。
	More []*Page
}

// Ask 从文章里找能回答的几段，每篇最多引一段。
func (site *Site) Ask(question string) Answer {
	found := site.finder.Find(question, 40)
	out := Answer{Match: find.Judge(found)}
	if out.Match == find.Nothing {
		return out
	}
	best, seen := found[0].Score, map[*Page]bool{}
	for _, it := range found {
		at := site.passages[it.Passage]
		if seen[at.page] {
			continue
		}
		// 差得太远的只列个题目。
		if len(out.Quotes) < 3 && it.Score >= best*.6 && it.Cover >= .2 && at.it.Text != "" {
			quote := Quote{Page: at.page, Section: at.it.Section, URL: at.page.URL, Parts: find.Quote(at.it.Text, question, 150)}
			if at.anchor != "" && at.it.Section != "" {
				quote.URL += "#" + url.PathEscape(at.anchor)
			}
			out.Quotes = append(out.Quotes, quote)
		} else if len(out.More) < 6 && it.Score >= best*.3 {
			out.More = append(out.More, at.page)
		} else {
			continue
		}
		seen[at.page] = true
	}
	return out
}

// Passage 是拿给模型看的一段，URL 指到那一小节。
type Passage struct {
	Page                *Page
	Title, Section, URL string
	Text                string
}

// longPassage 是一段最多给多少字。
const longPassage = 1200

// Passages 是和问题最有关的几段，一篇里可以有好几段。没找到像样的就是空的。
func (site *Site) Passages(question string, most int) []Passage {
	found := site.finder.Find(question, most)
	if find.Judge(found) == find.Nothing {
		return nil
	}
	var out []Passage
	for _, it := range found {
		at := site.passages[it.Passage]
		if at.it.Text == "" || it.Score < found[0].Score*.25 {
			continue
		}
		one := Passage{Page: at.page, Title: at.it.Title, Section: at.it.Section, URL: at.page.URL}
		if at.anchor != "" && at.it.Section != "" {
			one.URL += "#" + url.PathEscape(at.anchor)
		}
		for _, part := range find.Quote(at.it.Text, question, longPassage) {
			one.Text += part.Text
		}
		out = append(out, one)
	}
	return out
}

// Suggest 是边打字边给的几篇：题目里有这些字的在前面。
func (site *Site) Suggest(typed string, most int) []*Page {
	typed = strings.ToLower(strings.TrimSpace(typed))
	if typed == "" {
		return nil
	}
	var out []*Page
	add := func(page *Page) {
		if len(out) < most && !slices.Contains(out, page) {
			out = append(out, page)
		}
	}
	for _, book := range site.Volumes {
		for _, page := range book.all() {
			if strings.Contains(strings.ToLower(page.Title), typed) {
				add(page)
			}
		}
	}
	for _, it := range site.finder.Find(typed, 20) {
		if it.Cover >= .3 {
			add(site.passages[it.Passage].page)
		}
	}
	return out
}
