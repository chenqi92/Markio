//! 从一篇文档里取出标题、链接、标签、任务和内容块。

pub(crate) mod tags;
pub(crate) mod text;

use crate::anchor::Anchors;
use crate::front::Front;
use crate::syntax::html::{self, Chunk, Tag as HtmlTag};
use crate::syntax::target;
use crate::syntax::tree::{Doc, Kind, LinkNode};
use crate::{Analysis, Block, BlockKind, Heading, Link, LinkKind, Span, Tag, Task, syntax};

/// 解析一篇文档。所有位置都是 `text` 里的字节，切出来正好是那段文字。
///
/// 账号块只留下位置，内容不会出现在结果的任何地方。
pub fn analyze(text: &str) -> Analysis {
    of_doc(&syntax::parse(text))
}

/// 每个标题，连同它在节点里的下标。锚点编号要数全篇，所以一次算完。
pub(crate) fn headings(doc: &Doc<'_>) -> (Vec<Heading>, Vec<usize>) {
    let mut anchors = Anchors::new();
    let nodes = doc.nodes.iter().enumerate();
    nodes
        .filter_map(|(at, node)| {
            let Kind::Heading { level } = node.kind else { return None };
            let anchor = anchors.assign(&text::for_anchor(doc, at));
            Some((Heading { level, text: text::plain(doc, at), anchor, span: trimmed(doc, node.span) }, at))
        })
        .unzip()
}

/// 解析器给的块包括结尾的空白，这里去掉。
fn trimmed(doc: &Doc<'_>, span: Span) -> Span {
    Span::new(span.start, span.start + span.of(doc.source).trim_end().len())
}

fn of_doc(doc: &Doc<'_>) -> Analysis {
    let mut walker = Walker::new(doc);
    for at in 0..doc.nodes.len() {
        walker.leave(at);
        walker.visit(at);
    }
    walker.out
}

struct Walker<'d> {
    doc: &'d Doc<'d>,
    out: Analysis,
    /// 正在哪个小节里。
    section: Option<usize>,
    /// 走过了几个标题。
    headings: usize,
    /// 离得最近的容器决定段落算哪一类。
    container: Option<BlockKind>,
    /// 进容器之前的状态，出来时还原。
    frames: Vec<Frame>,
    /// 到这个下标为止都在链接的显示文字里，那里的井号不算标签。
    link_end: usize,
    /// 到这个下标为止都在图片的说明里。
    image_end: usize,
}

struct Frame {
    end: usize,
    section: Option<usize>,
    container: Option<BlockKind>,
}

impl<'d> Walker<'d> {
    fn new(doc: &'d Doc<'d>) -> Self {
        let mut out = Analysis { headings: headings(doc).0, ..Analysis::default() };
        if let Some(front) = &doc.front {
            out.title = front_title(front, doc.source);
            out.front = Some(front.to_public());
            let tag = |item: crate::front::Item| Some(Tag { name: tags::normalize(&item.text)?, span: item.inner });
            out.tags = front.tags(doc.source).into_iter().filter_map(tag).collect();
        }
        Self { doc, out, section: None, headings: 0, container: None, frames: Vec::new(), link_end: 0, image_end: 0 }
    }

    /// 走到 `at` 时，把已经结束的容器退出来。
    fn leave(&mut self, at: usize) {
        while let Some(frame) = self.frames.pop_if(|frame| frame.end <= at) {
            self.section = frame.section;
            self.container = frame.container;
        }
    }

    fn enter(&mut self, at: usize, container: BlockKind) {
        let end = self.doc.nodes[at].end;
        self.frames.push(Frame { end, section: self.section, container: self.container });
        self.container = Some(container);
    }

    fn visit(&mut self, at: usize) {
        let node = &self.doc.nodes[at];
        match &node.kind {
            Kind::Quote => self.enter(at, BlockKind::Quote),
            Kind::Callout { .. } => self.enter(at, BlockKind::Callout),
            Kind::Footnote { .. } => self.enter(at, BlockKind::Footnote),
            Kind::Item => self.enter(at, BlockKind::ListItem),
            Kind::Task { done, mark } => {
                self.enter(at, BlockKind::ListItem);
                self.task(at, *done, *mark);
            }
            Kind::Heading { .. } => {
                self.heading();
                self.block(at);
            }
            Kind::Link(link) => {
                self.link(at, link);
                self.link_end = self.link_end.max(node.end);
            }
            Kind::Text(_) if at >= self.link_end => tags::scan(self.doc.source, node.span, &mut self.out.tags),
            Kind::Html(_) => self.html_links(node.span),
            Kind::HtmlBlock(_) => {
                self.block(at);
                self.html_links(node.span);
            }
            kind if kind.is_leaf_block() => self.block(at),
            _ => {}
        }
    }

    fn heading(&mut self) {
        let heading = &self.out.headings[self.headings];
        // 引用、列表里的标题不是这篇的结构，不拿来当题目。
        let title = heading.text.trim();
        if heading.level == 1 && self.frames.is_empty() && self.out.title.is_none() && !title.is_empty() {
            self.out.title = Some(title.to_owned());
        }
        self.section = Some(self.headings);
        self.headings += 1;
    }

    fn block(&mut self, at: usize) {
        let node = &self.doc.nodes[at];
        let kind = match &node.kind {
            Kind::Heading { .. } => BlockKind::Heading,
            Kind::Table => BlockKind::Table,
            Kind::CodeBlock { .. } => BlockKind::Code,
            Kind::MathBlock(_) => BlockKind::Math,
            Kind::Diagram { .. } => BlockKind::Diagram,
            Kind::HtmlBlock(_) => BlockKind::Html,
            Kind::Credential => BlockKind::Credential,
            _ if self.doc.lone_formula(at).is_some() => BlockKind::Math,
            _ => self.container.unwrap_or(BlockKind::Paragraph),
        };
        let text = match &node.kind {
            Kind::HtmlBlock(source) => html::visible_text(source),
            _ => text::plain(self.doc, at),
        };
        self.out.blocks.push(Block { kind, text, section: self.section, span: trimmed(self.doc, node.span) });
    }

    /// 任务的文字只取它自己那一段，不含下面的子任务。
    fn task(&mut self, at: usize, done: bool, mark: Span) {
        let first = self
            .doc
            .children(at)
            .next()
            .filter(|&child| matches!(self.doc.nodes[child].kind, Kind::Paragraph | Kind::Heading { .. }));
        let (text, end) = match first {
            Some(child) => (text::plain(self.doc, child), self.doc.nodes[child].span.end),
            // 方括号后面什么都没写。
            None => (String::new(), mark.end + 1),
        };
        let span = trimmed(self.doc, Span::new(self.doc.nodes[at].span.start, end));
        self.out.tasks.push(Task { done, text, span, mark });
    }

    fn link(&mut self, at: usize, link: &LinkNode) {
        let nested = at < self.image_end;
        if link.kind == LinkKind::Image {
            self.image_end = self.image_end.max(self.doc.nodes[at].end);
        }
        let label = match link.kind {
            LinkKind::Wiki | LinkKind::Embed => link.label.clone(),
            LinkKind::Auto => None,
            // 图片说明里再套图片，里面的不会显示。一层套一层时每层都取一遍文字会越来越慢。
            LinkKind::Image if nested => None,
            LinkKind::Markdown | LinkKind::Image => {
                Some(text::plain(self.doc, at)).filter(|label| !label.trim().is_empty())
            }
        };
        self.out.links.push(Link {
            kind: link.kind,
            target: link.target.path.clone(),
            anchor: link.target.anchor.clone(),
            label,
            span: self.doc.nodes[at].span,
            target_span: link.target_span,
        });
    }

    /// 直接写的 `<a href>` 和 `<img src>` 也是链接：改名时不跟着改，图就断了。
    fn html_links(&mut self, span: Span) {
        for chunk in html::chunks(span.of(self.doc.source)) {
            let Chunk::Tag(tag) = chunk else { continue };
            self.out.links.extend(html_link(self.doc.source, span.start, &tag));
        }
    }
}

/// 属性里的题目按原文取，`title: 2026` 也是题目。
fn front_title(front: &Front, source: &str) -> Option<String> {
    let entry = front.entry("title")?;
    let title = match &entry.value {
        crate::Value::Text(text) => text.trim(),
        crate::Value::Number(_) | crate::Value::Bool(_) => entry.value_span.of(source),
        _ => "",
    };
    (!title.is_empty()).then(|| title.to_owned())
}

fn html_link(source: &str, base: usize, tag: &HtmlTag<'_>) -> Option<Link> {
    let (kind, attribute) = match tag.name.as_str() {
        "a" if !tag.closing => (LinkKind::Markdown, "href"),
        "img" if !tag.closing => (LinkKind::Image, "src"),
        _ => return None,
    };
    let (at, raw) = tag.attribute(attribute)?;
    let at = base + at + raw.len() - raw.trim_ascii_start().len();
    let raw = raw.trim_ascii();
    if raw.is_empty() {
        return None;
    }
    let url = html::decode_entities(raw);
    let target = target::split(&url);
    let written = Span::new(at, at + raw.len());
    let label = tag.attribute("alt").map(|(_, alt)| html::decode_entities(alt).into_owned());
    Some(Link {
        kind,
        target_span: target::path_span(source, written, &url),
        target: target.path,
        anchor: target.anchor,
        label: label.filter(|alt| !alt.trim().is_empty()),
        span: Span::new(base + tag.at, base + tag.at + tag.source.len()),
    })
}

#[cfg(test)]
mod tests;
