//! 从语法树走一遍，写出 HTML。

use std::collections::{BTreeMap, BTreeSet, HashMap};

use super::secret::Secret;
use super::writer::{Attributes, Writer};
use super::{Language, RenderOptions};
use crate::analyze::{headings, text};
use crate::chars::joins_without_space;
use crate::syntax::callout::chinese_title;
use crate::syntax::fence::CodeInfo;
use crate::syntax::html::{self, Chunk};
use crate::syntax::tree::{Doc, Kind};
use crate::{Heading, anchor};

pub(super) struct Walker<'d> {
    pub doc: &'d Doc<'d>,
    pub options: &'d RenderOptions<'d>,
    pub out: Writer,
    pub headings: Vec<Heading>,
    pub index: anchor::Index,
    /// 公开时改过锚点的标题：新锚点，和指向它的链接里不许照抄的字。
    pub censored_headings: HashMap<String, Secret>,
    /// 调用方给的地址用到的协议，净化时要放行。
    pub schemes: BTreeSet<String>,
    /// 每个标题、每个任务在节点里的下标，从小到大。
    heading_nodes: Vec<usize>,
    task_nodes: Vec<usize>,
    frames: Vec<Frame>,
    /// 正在表头里。
    in_header: bool,
}

/// 正在里面的节点，走到 `end` 时收尾。
#[derive(Default)]
struct Frame {
    end: usize,
    /// 要关几个标签。
    closes: u8,
    /// 成块的，关掉以后另起一行。
    block: bool,
    /// 紧凑的列表，里面的段落不加 `<p>`。
    tight: bool,
    /// 提示块的标题，关掉以后接着打开正文。
    opens_body: bool,
}

impl<'d> Walker<'d> {
    pub fn new(doc: &'d Doc<'d>, options: &'d RenderOptions<'d>) -> Self {
        let (headings, heading_nodes) = headings(doc);
        let tasks = doc.nodes.iter().enumerate().filter(|(_, node)| matches!(node.kind, Kind::Task { .. }));
        Self {
            doc,
            options,
            out: Writer::default(),
            index: anchor::Index::new(&headings),
            headings,
            censored_headings: HashMap::new(),
            schemes: BTreeSet::new(),
            heading_nodes,
            task_nodes: tasks.map(|(at, _)| at).collect(),
            frames: Vec::new(),
            in_header: false,
        }
    }

    /// 返回 HTML 和调用方用到的协议。
    pub fn run(mut self) -> (String, BTreeSet<String>) {
        if self.options.public {
            self.publish_anchors();
        }
        self.range(0, self.doc.nodes.len());
        self.footnotes();
        (self.out.finish(), self.schemes)
    }

    /// 标题里提到内部文档时，锚点会带出它的名字，所以公开时按显示出来的字另算。正文里指向
    /// 标题的链接仍然按原来的写法找，见 `index`。
    fn publish_anchors(&mut self) {
        let mut anchors = anchor::Anchors::new();
        for index in 0..self.headings.len() {
            let at = self.heading_nodes[index];
            let shown = self.plain(at, false);
            let anchor = anchors.assign(&shown);
            if shown != text::for_anchor(self.doc, at) {
                let public = self.plain(at, true);
                let secret = Secret::heading(&self.headings[index].text, public);
                self.censored_headings.insert(anchor.clone(), secret);
            }
            self.headings[index].anchor = anchor;
        }
    }

    fn range(&mut self, from: usize, to: usize) {
        let bottom = self.frames.len();
        let mut at = from;
        while at < to {
            self.leave(at, bottom);
            at = self.visit(at);
        }
        self.leave(to, bottom);
    }

    fn leave(&mut self, at: usize, bottom: usize) {
        while self.frames.len() > bottom {
            let Some(frame) = self.frames.pop_if(|frame| frame.end <= at) else { return };
            (0..frame.closes).for_each(|_| self.out.close());
            if frame.opens_body {
                self.out.open_block("div", Attributes::class("mk-callout-body"));
            } else if frame.block {
                self.out.fresh_line();
            }
        }
    }

    /// 接着往 `at` 里面走，出来时关掉 `closes` 个标签。
    pub fn enter(&mut self, at: usize, closes: u8) {
        self.frames.push(Frame { end: self.doc.nodes[at].end, closes, ..Frame::default() });
    }

    fn enter_block(&mut self, at: usize, closes: u8, tight: bool) {
        self.frames.push(Frame { end: self.doc.nodes[at].end, closes, block: true, tight, opens_body: false });
    }

    fn container(&mut self, at: usize, tag: &'static str, attributes: Attributes, tight: bool) {
        self.out.open_block(tag, attributes);
        self.enter_block(at, 1, tight);
    }

    fn inline(&mut self, at: usize, tag: &'static str) {
        self.out.open(tag, Attributes::default());
        self.enter(at, 1);
    }

    fn is_tight(&self) -> bool {
        self.frames.last().is_some_and(|frame| frame.tight)
    }

    /// 返回接下来看哪个节点：下一个，或者跳过里面的。
    fn visit(&mut self, at: usize) -> usize {
        let doc = self.doc;
        let node = &doc.nodes[at];
        let none = Attributes::default;
        match &node.kind {
            Kind::Paragraph => match doc.lone_formula(at) {
                Some(tex) => {
                    self.formula_block(tex);
                    return node.end;
                }
                None if self.is_tight() => self.enter(at, 0),
                None => self.container(at, "p", none(), false),
            },
            Kind::Heading { level } => self.heading(at, *level),
            Kind::Quote => self.container(at, "blockquote", none(), false),
            Kind::Callout { kind, folded } => self.callout(at, kind, *folded),
            Kind::CalloutTitle => {
                self.open_callout_title(at - 1);
                self.enter(at, 1);
                self.frames.last_mut().into_iter().for_each(|frame| frame.opens_body = true);
            }
            Kind::List { start: Some(start), tight } => {
                let start = Some(start.to_string()).filter(|start| start != "1");
                self.container(at, "ol", none().maybe("start", start.as_deref()), *tight);
            }
            Kind::List { start: None, tight } => self.container(at, "ul", none(), *tight),
            Kind::Item => self.container(at, "li", none(), self.is_tight()),
            Kind::Task { done, .. } => self.task(at, *done),
            Kind::Table => self.container(at, "table", none(), false),
            Kind::Row { header } => self.row(at, *header),
            Kind::Cell { align } => {
                let tag = if self.in_header { "th" } else { "td" };
                self.container(at, tag, none().maybe("align", *align), false);
            }
            Kind::CodeBlock { info, text } => self.code_block(info, text),
            Kind::MathBlock(tex) => self.formula_block(tex),
            Kind::Diagram { engine, source } => self.diagram(engine, source),
            Kind::HtmlBlock(source) => {
                self.out.fresh_line();
                self.html(source.trim_end_matches(['\n', '\r']), false);
            }
            Kind::Credential => self.credential(),
            // 脚注集中放到末尾。
            Kind::Footnote { .. } => return node.end,
            Kind::Rule => {
                self.out.fresh_line();
                self.out.void("hr", none());
                self.out.fresh_line();
            }
            Kind::Text(text) => self.out.text(text),
            Kind::SoftBreak if self.joins(at) => {}
            Kind::SoftBreak => self.out.fresh_line(),
            Kind::HardBreak => {
                self.out.void("br", none());
                self.out.fresh_line();
            }
            Kind::Code(text) => {
                self.out.open("code", none());
                self.out.text(text);
                self.out.close();
            }
            Kind::Html(source) => return self.inline_html(at, source),
            Kind::Emphasis => self.inline(at, "em"),
            Kind::Strong => self.inline(at, "strong"),
            Kind::Strike => self.inline(at, "del"),
            Kind::Highlight => self.inline(at, "mark"),
            Kind::Link(link) => return self.link(at, link),
            Kind::FootnoteRef { number, nth, .. } => self.footnote_ref(*number, *nth),
            Kind::Math { tex, display } => {
                let class = if *display { "mk-math mk-math-display" } else { "mk-math" };
                self.out.open("span", Attributes::class(class).set("data-tex", tex));
                self.out.text(tex);
                self.out.close();
            }
        }
        at + 1
    }

    fn heading(&mut self, at: usize, level: u8) {
        let anchor = self.heading_nodes.binary_search(&at).ok().map(|index| &self.headings[index].anchor);
        let id = anchor.filter(|_| self.options.anchors).map(|anchor| format!("{}{anchor}", self.options.id_prefix));
        let tag = ["h1", "h2", "h3", "h4", "h5", "h6"][usize::from(level.clamp(1, 6)) - 1];
        self.container(at, tag, Attributes::default().maybe("id", id.as_deref()), false);
    }

    fn callout(&mut self, at: usize, kind: &str, folded: Option<bool>) {
        let attributes = Attributes::class("mk-callout").set("data-callout", kind);
        match folded {
            Some(folded) => self.out.open_block("details", attributes.flag("open", !folded)),
            None => self.out.open_block("div", attributes),
        }
        // 外框和正文，两层。
        self.enter_block(at, 2, false);
        if self.doc.nodes.get(at + 1).is_some_and(|child| matches!(child.kind, Kind::CalloutTitle)) {
            return;
        }
        self.open_callout_title(at);
        let mut letters = kind.chars();
        let english = || letters.next().map(|c| c.to_uppercase().chain(letters).collect()).unwrap_or_default();
        let title: String = match self.options.language {
            Language::Chinese => chinese_title(kind).to_owned(),
            Language::English => english(),
        };
        self.out.text(&title);
        self.out.close();
        self.out.open_block("div", Attributes::class("mk-callout-body"));
    }

    fn open_callout_title(&mut self, callout: usize) {
        let folds = matches!(self.doc.nodes[callout].kind, Kind::Callout { folded: Some(_), .. });
        self.out.open_block(if folds { "summary" } else { "div" }, Attributes::class("mk-callout-title"));
    }

    fn task(&mut self, at: usize, done: bool) {
        self.container(at, "li", Attributes::class("mk-task"), self.is_tight());
        let index = self.task_nodes.binary_search(&at).ok().filter(|_| !self.options.public);
        let box_ = Attributes::default()
            .set("type", "checkbox")
            .maybe("data-task", index.map(|index| index.to_string()).as_deref())
            .flag("checked", done)
            .flag("disabled", true);
        self.out.void("input", box_);
        self.out.text(" ");
    }

    fn row(&mut self, at: usize, header: bool) {
        // 表体等到第一行才打开，只有表头的表就没有空的表体。
        if self.in_header || header {
            self.out.open_block(if header { "thead" } else { "tbody" }, Attributes::default());
            if !header && let Some(table) = self.frames.last_mut() {
                table.closes += 1;
            }
        }
        self.in_header = header;
        self.out.open_block("tr", Attributes::default());
        self.enter_block(at, if header { 2 } else { 1 }, false);
    }

    fn code_block(&mut self, info: &CodeInfo, text: &str) {
        let known = |c: char| c.is_alphanumeric() || "+-_#.".contains(c);
        let has_name = !info.lang.is_empty() && info.lang.chars().all(known);
        let class = has_name.then(|| format!("language-{}", info.lang));
        let frame = Attributes::default()
            .maybe("data-title", info.title.as_deref())
            .maybe("data-lines", info.marked_lines.as_deref());
        self.out.open_block("pre", frame);
        self.out.open("code", Attributes::default().maybe("class", class.as_deref()));
        self.out.text(text);
        self.out.text("\n");
        self.out.close();
        self.out.close();
        self.out.fresh_line();
    }

    fn formula_block(&mut self, tex: &str) {
        self.out.open_block("div", Attributes::class("mk-math mk-math-display").set("data-tex", tex));
        self.out.text(tex);
        self.out.close();
        self.out.fresh_line();
    }

    fn diagram(&mut self, engine: &str, source: &str) {
        let attributes = Attributes::class("mk-diagram").set("data-diagram", engine).set("data-source", source);
        self.out.open_block("div", attributes);
        self.out.open("pre", Attributes::default());
        self.out.text(source);
        self.out.close();
        self.out.close();
        self.out.fresh_line();
    }

    /// 自己看的时候留个位置，知道这里有东西没显示；公开的连位置都不留。
    fn credential(&mut self) {
        if !self.options.public {
            self.out.open_block("div", Attributes::class("mk-credential"));
            self.out.close();
            self.out.fresh_line();
        }
    }

    /// 折行两边都是中文时直接接起来，浏览器会把换行显示成空格。
    fn joins(&self, at: usize) -> bool {
        let text = |node: Option<&'d crate::syntax::tree::Node>| match node.map(|node| &node.kind) {
            Some(Kind::Text(text)) => Some(text.as_str()),
            _ => None,
        };
        let marks = |kind: &Kind| matches!(kind, Kind::Emphasis | Kind::Strong | Kind::Strike | Kind::Highlight);
        let before = text(self.doc.nodes[..at].last()).and_then(|text| text.chars().next_back());
        let after =
            text(self.doc.nodes[at + 1..].iter().find(|node| !marks(&node.kind))).and_then(|t| t.chars().next());
        before.is_some_and(joins_without_space) && after.is_some_and(joins_without_space)
    }

    /// `<script>` 这类标签连内容一起略过。没写结尾的只影响这一段，不会吞掉后面的正文。
    fn inline_html(&mut self, at: usize, source: &str) -> usize {
        let opaque = html::chunks(source).find_map(|chunk| match chunk {
            Chunk::Tag(tag) if !tag.closing && html::is_opaque(&tag.name) => Some(tag.name),
            _ => None,
        });
        let Some(name) = opaque else {
            self.html(source, true);
            return at + 1;
        };
        let end = self.frames.last().map_or(self.doc.nodes.len(), |frame| frame.end);
        let closes = |node: usize| match &self.doc.nodes[node].kind {
            Kind::Html(source) => {
                html::chunks(source).any(|c| matches!(c, Chunk::Tag(t) if t.closing && t.name == name))
            }
            _ => false,
        };
        (at + 1..end).find(|&node| closes(node)).map_or(end, |node| node + 1)
    }

    fn footnote_ref(&mut self, number: u32, nth: u32) {
        self.out.open("sup", Attributes::class("mk-footnote-ref"));
        let prefix = self.options.id_prefix;
        let nested = self.out.is_in_link();
        if !nested {
            let id = if nth > 1 { format!("{prefix}fnref:{number}:{nth}") } else { format!("{prefix}fnref:{number}") };
            let link = Attributes::default().set("href", &format!("#{prefix}fn:{number}")).set("id", &id);
            self.out.open_link("a", None, link, None);
        }
        self.out.text(&number.to_string());
        (0..if nested { 1 } else { 2 }).for_each(|_| self.out.close());
    }

    /// 用到的脚注按编号列在末尾。
    fn footnotes(&mut self) {
        let doc = self.doc;
        let mut contents = HashMap::new();
        let mut used = BTreeMap::new();
        for (at, node) in doc.nodes.iter().enumerate() {
            match &node.kind {
                Kind::Footnote { name } => _ = contents.entry(crate::chars::fold(name)).or_insert(at),
                Kind::FootnoteRef { name, number, .. } => _ = used.entry(*number).or_insert(crate::chars::fold(name)),
                _ => {}
            }
        }
        let used: Vec<_> = used.iter().filter_map(|(number, name)| Some((*number, *contents.get(name)?))).collect();
        if used.is_empty() {
            return;
        }
        let prefix = self.options.id_prefix;
        self.out.open_block("section", Attributes::class("mk-footnotes"));
        self.out.open_block("ol", Attributes::default());
        for (number, at) in used {
            self.out.open_block("li", Attributes::default().set("id", &format!("{prefix}fn:{number}")));
            // 只有一段时，返回的箭头接在文字后面。
            let tight = doc.children(at).count() == 1;
            self.frames.push(Frame { end: doc.nodes[at].end, tight, ..Frame::default() });
            self.range(at + 1, doc.nodes[at].end);
            self.frames.pop();
            self.out.text(" ");
            let back = Attributes::class("mk-footnote-back").set("href", &format!("#{prefix}fnref:{number}"));
            self.out.open_link("a", None, back, None);
            // 不加后面这个字，手机上会显示成彩色表情。
            self.out.text("\u{21A9}\u{FE0E}");
            self.out.close();
            self.out.close();
        }
        self.out.close();
        self.out.close();
        self.out.fresh_line();
    }
}
