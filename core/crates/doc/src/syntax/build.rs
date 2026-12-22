//! 从解析器的树整理成 [`Doc`]。

use std::collections::HashMap;

use comrak::nodes::{CalloutFold, ListType, Node as Ast, NodeLink, NodeValue, TableAlignment};

use super::credential::Strays;
use super::fence::{self, Fence};
use super::lines::Lines;
use super::mask::{Masks, Piece};
use super::tree::{Kind, LinkNode, Node};
use super::{callout, target, url, wiki};
use crate::{LinkKind, Span};

pub(crate) struct Builder<'s, 'm> {
    /// 去掉属性以后的正文。
    text: &'s str,
    /// 正文在整篇里的起点。
    base: usize,
    lines: &'m Lines<'s>,
    masks: &'m Masks<'s>,
    /// 引用式链接的名字对应的目标位置。
    definitions: HashMap<String, Span>,
    strays: Strays<'s, 'm>,
    nodes: Vec<Node>,
    /// 正在几层链接里面。链接的文字里不再认网址。
    links: usize,
    /// 正在提示块的标题里。
    in_title: bool,
    columns: Vec<Option<&'static str>>,
    column: usize,
}

enum Step<'t> {
    Open(Ast<'t>),
    Close(usize),
}

/// 打开一个节点以后怎么走。
enum Next {
    /// 进去，结束时回来记下后代到哪里为止。
    Into(usize),
    /// 自己不留，只要里面的。
    Through,
    Skip,
}

impl<'s, 'm> Builder<'s, 'm> {
    pub fn new(text: &'s str, base: usize, lines: &'m Lines<'s>, masks: &'m Masks<'s>) -> Self {
        Self {
            text,
            base,
            lines,
            masks,
            definitions: HashMap::new(),
            strays: Strays::new(lines),
            nodes: Vec::new(),
            links: 0,
            in_title: false,
            columns: Vec::new(),
            column: 0,
        }
    }

    pub fn build(mut self, root: Ast<'_>) -> Vec<Node> {
        self.collect_definitions(root);
        let mut steps = vec![Step::Open(root)];
        while let Some(step) = steps.pop() {
            match step {
                Step::Close(at) => {
                    self.nodes[at].end = self.nodes.len();
                    match self.nodes[at].kind {
                        Kind::Link(_) => self.links -= 1,
                        Kind::CalloutTitle => self.in_title = false,
                        _ => {}
                    }
                }
                Step::Open(node) => {
                    match self.open(node) {
                        Next::Skip => continue,
                        Next::Into(at) => steps.push(Step::Close(at)),
                        Next::Through => {}
                    }
                    steps.extend(node.reverse_children().map(Step::Open));
                }
            }
        }
        self.nodes
    }

    /// 定义可以写在用它的地方后面，所以要先走一遍。同名的以第一个为准。
    fn collect_definitions(&mut self, root: Ast<'_>) {
        for node in root.descendants() {
            let data = node.data();
            if let NodeValue::LinkReferenceDefinition(definition) = &data.value {
                let span = self.lines.span(data.sourcepos);
                if let Some(found) = target::locate_definition(self.text, span) {
                    self.definitions.entry(definition.normalized_label.clone()).or_insert(found);
                }
            }
        }
    }

    fn open(&mut self, node: Ast<'_>) -> Next {
        let data = node.data();
        let span = self.lines.span(data.sourcepos);
        let kind = match &data.value {
            NodeValue::Document | NodeValue::Escaped => return Next::Through,
            NodeValue::LinkReferenceDefinition(_) => return Next::Skip,
            // 前面的记号已经当成文字写好了。
            value if self.in_title && value.block() => return Next::Through,
            NodeValue::Paragraph => Kind::Paragraph,
            NodeValue::Heading(heading) => Kind::Heading { level: heading.level },
            NodeValue::BlockQuote => Kind::Quote,
            NodeValue::Callout(callout) => Kind::Callout {
                kind: callout::canonical(&self.masks.restore(&callout.callout_type)),
                folded: match callout.fold {
                    CalloutFold::None => None,
                    CalloutFold::Expanded => Some(false),
                    CalloutFold::Collapsed => Some(true),
                },
            },
            NodeValue::CalloutTitle => Kind::CalloutTitle,
            NodeValue::List(list) => {
                Kind::List { start: (list.list_type == ListType::Ordered).then_some(list.start), tight: list.tight }
            }
            NodeValue::Item(_) => Kind::Item,
            NodeValue::TaskItem(task) => {
                Kind::Task { done: task.symbol.is_some(), mark: self.whole(self.lines.span(task.symbol_sourcepos)) }
            }
            NodeValue::Table(table) => {
                self.columns = table.alignments.iter().map(|&a| align_name(a)).collect();
                Kind::Table
            }
            NodeValue::TableRow(row) => {
                self.column = 0;
                Kind::Row { header: row.header }
            }
            NodeValue::TableCell => {
                self.column += 1;
                Kind::Cell { align: self.columns.get(self.column - 1).copied().flatten() }
            }
            NodeValue::CodeBlock(block) => self.code_block(&block.info, &block.literal),
            NodeValue::MathBlock(block) => Kind::MathBlock(self.masks.restore(&block.literal).trim_end().to_owned()),
            NodeValue::HtmlBlock(block) => Kind::HtmlBlock(self.masks.restore(&block.literal).into_owned()),
            NodeValue::FootnoteDefinition(note) => Kind::Footnote { name: self.masks.restore(&note.name).into_owned() },
            NodeValue::ThematicBreak(_) => Kind::Rule,
            NodeValue::Text(text) => return self.text(text, span),
            NodeValue::SoftBreak => Kind::SoftBreak,
            NodeValue::LineBreak => Kind::HardBreak,
            NodeValue::Code(code) => Kind::Code(self.masks.restore(&code.literal).into_owned()),
            NodeValue::HtmlInline(html) => Kind::Html(self.masks.restore(html).into_owned()),
            NodeValue::Emph(_) => Kind::Emphasis,
            NodeValue::Strong(_) => Kind::Strong,
            NodeValue::Strikethrough(_) => Kind::Strike,
            NodeValue::Highlight => Kind::Highlight,
            NodeValue::Math(math) => {
                Kind::Math { tex: self.masks.restore(&math.literal).into_owned(), display: math.display_math }
            }
            NodeValue::FootnoteReference(note) => Kind::FootnoteRef {
                name: self.masks.restore(&note.name).into_owned(),
                number: note.ix,
                nth: note.ref_num,
            },
            NodeValue::Link(link) => self.link(node, link, span, false),
            NodeValue::Image(link) => self.link(node, link, span, true),
            NodeValue::WikiLink(_) => return self.wiki_link(span),
            // 其余是没有打开的扩展，解析器不会给出来。
            _ => return Next::Through,
        };
        let code = match &data.value {
            NodeValue::CodeBlock(block) if block.fenced => Some(&**block),
            _ => None,
        };
        if kind.is_leaf_block() && self.strays.cover(span, code) {
            self.push(Kind::Credential, span);
            return Next::Skip;
        }
        if matches!(kind, Kind::CalloutTitle) {
            return self.callout_title(node, span);
        }
        self.links += usize::from(matches!(kind, Kind::Link(_)));
        Next::Into(self.push(kind, span))
    }

    fn push(&mut self, kind: Kind, span: Span) -> usize {
        let at = self.nodes.len();
        self.nodes.push(Node { kind, span: self.whole(span), end: at + 1 });
        at
    }

    /// 正文里的位置换成整篇里的。
    fn whole(&self, span: Span) -> Span {
        Span::new(self.base + span.start, self.base + span.end)
    }

    fn code_block(&self, info: &str, literal: &str) -> Kind {
        let text = self.masks.restore(literal);
        let text = text.strip_suffix('\n').unwrap_or(&text).to_owned();
        match fence::classify(&self.masks.restore(info)) {
            Fence::Credential => Kind::Credential,
            Fence::Math => Kind::MathBlock(text),
            Fence::Diagram(engine) => Kind::Diagram { engine, source: text },
            Fence::Code(info) => Kind::CodeBlock { info, text },
        }
    }

    /// 标题写在提示块的第一行，解析器把它当成一小段正文。写成 `1. 准备`、`# 准备` 的样子时，
    /// 前面的记号也是标题里的文字，后面的链接、强调照常认。
    fn callout_title(&mut self, node: Ast<'_>, span: Span) -> Next {
        let at = self.push(Kind::CalloutTitle, span);
        let mut leaf = node;
        while let Some(child) = leaf.first_child().filter(|child| child.data().value.block()) {
            leaf = child;
        }
        let start = self.lines.span(leaf.data().sourcepos).start;
        let raw = Span::new(start, span.end).of(self.text);
        let (marks, more) = match leaf.data().value {
            NodeValue::Paragraph => (start, true),
            NodeValue::Heading(_) => (span.end - raw.trim_start_matches('#').trim_start().len(), true),
            NodeValue::LinkReferenceDefinition(_) => (start, false),
            // 分隔线、代码这些，整行照原样显示。
            _ => (span.end, false),
        };
        let before = Span::new(span.start, marks).of(self.text);
        let start = marks - before.trim_start().len();
        let shown = if more { before.trim_start() } else { before.trim() };
        if !shown.is_empty() {
            self.push(Kind::Text(shown.to_owned()), Span::new(start, start + shown.len()));
        }
        self.in_title = more;
        if more {
            return Next::Into(at);
        }
        self.nodes[at].end = self.nodes.len();
        Next::Skip
    }

    /// 文字里遮住的裸网址在这里换回链接。
    fn text(&mut self, text: &str, span: Span) -> Next {
        if self.links > 0 {
            self.push(Kind::Text(self.masks.restore(text).into_owned()), span);
            return Next::Skip;
        }
        let mut from = span.start;
        let pieces = self.masks.pieces(text);
        for (at, piece) in pieces.iter().enumerate() {
            match piece {
                Piece::Url(url) => {
                    self.bare_link(*url);
                    from = url.end;
                }
                Piece::Text(plain) => {
                    let next = pieces[at + 1..].iter().find_map(|p| match p {
                        Piece::Url(url) => Some(url.start),
                        Piece::Text(_) => None,
                    });
                    let end = next.unwrap_or(span.end).max(from);
                    // 标题前面用来对齐的空格不要。
                    let opens_title = self.nodes.last().is_some_and(|node| matches!(node.kind, Kind::CalloutTitle));
                    let shown = if opens_title { plain.trim_start_matches([' ', '\t']) } else { plain };
                    self.push(
                        Kind::Text(shown.to_owned()),
                        Span::new((from + plain.len() - shown.len()).min(end), end),
                    );
                    from = end;
                }
            }
        }
        Next::Skip
    }

    fn bare_link(&mut self, span: Span) {
        let shown = span.of(self.text);
        let url = if shown.get(..4).is_some_and(|s| s.eq_ignore_ascii_case("www.")) {
            format!("http://{shown}")
        } else {
            shown.to_owned()
        };
        let at = self.push(Kind::Link(Box::new(self.link_node(LinkKind::Auto, url, "", span))), span);
        self.push(Kind::Text(shown.to_owned()), span);
        self.nodes[at].end = self.nodes.len();
    }

    fn link(&self, node: Ast<'_>, link: &NodeLink, span: Span, image: bool) -> Kind {
        let source = span.of(self.text);
        let url = self.masks.restore(&link.url).into_owned();
        let title = self.masks.restore(&link.title);
        let kind = match source.as_bytes().first() {
            _ if image => LinkKind::Image,
            Some(b'[') => LinkKind::Markdown,
            _ => LinkKind::Auto,
        };
        let destination = match (&link.reference, kind) {
            (Some(name), _) => self.definitions.get(name.as_str()).copied(),
            (None, LinkKind::Auto) if source.starts_with('<') => Some(Span::new(span.start + 1, span.end - 1)),
            (None, LinkKind::Auto) => Some(span),
            (None, _) => {
                let from = node.last_child().map_or(span.start, |last| self.lines.span(last.data().sourcepos).end);
                target::locate_inline(self.text, from, span.end)
            }
        };
        // 找不到时给一个空位置，编辑那边见到会拒绝，不会改错地方。
        let destination = destination.unwrap_or(Span::new(span.end, span.end));
        Kind::Link(Box::new(self.link_node(kind, url, &title, destination)))
    }

    fn link_node(&self, kind: LinkKind, url: String, title: &str, destination: Span) -> LinkNode {
        let target = target::split(&url);
        let target_span = self.whole(target::path_span(self.text, destination, &url));
        LinkNode { kind, target, url, title: title.to_owned(), label: None, target_span }
    }

    fn wiki_link(&mut self, span: Span) -> Next {
        let source = span.of(self.text);
        let Some(link) = wiki::parse(source) else {
            // 遮盖的次数用完了才会走到这里，当普通文字。
            self.push(Kind::Text(source.to_owned()), span);
            return Next::Skip;
        };
        let start = span.start + link.target_at;
        let node = LinkNode {
            kind: if link.embed { LinkKind::Embed } else { LinkKind::Wiki },
            target: target::Target {
                path: link.target.to_owned(),
                anchor: link.anchor.map(str::to_owned),
                external: url::is_full(link.target),
            },
            url: link.target.to_owned(),
            title: String::new(),
            label: link.label,
            target_span: self.whole(Span::new(start, start + link.target.len())),
        };
        self.push(Kind::Link(Box::new(node)), span);
        Next::Skip
    }
}

fn align_name(align: TableAlignment) -> Option<&'static str> {
    match align {
        TableAlignment::None => None,
        TableAlignment::Left => Some("left"),
        TableAlignment::Center => Some("center"),
        TableAlignment::Right => Some("right"),
    }
}
