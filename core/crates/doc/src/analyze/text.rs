//! 去掉标记以后的纯文字，给搜索、标题、任务列表用。

use std::ops::Range;

use crate::LinkKind;
use crate::chars::joins_without_space;
use crate::syntax::tree::{Doc, Kind, LinkNode};
use crate::syntax::wiki;

/// `at` 这个节点里的文字，不含脚注编号和 HTML 标签。
pub(crate) fn plain(doc: &Doc<'_>, at: usize) -> String {
    collect(doc, at..doc.nodes[at].end, &mut |at| shown_link(doc, at))
}

/// 算锚点用的文字。GitHub 只看显示出来的字，图片的说明不算。
pub(crate) fn for_anchor(doc: &Doc<'_>, at: usize) -> String {
    collect(doc, at..doc.nodes[at].end, &mut |at| match &doc.nodes[at].kind {
        Kind::Link(link) if matches!(link.kind, LinkKind::Image | LinkKind::Embed) => {
            Some((String::new(), doc.nodes[at].end))
        }
        _ => shown_link(doc, at),
    })
}

/// 给 [`collect`] 用：双链显示成什么字，其余的照里面的来。
pub(crate) fn shown_link(doc: &Doc<'_>, at: usize) -> Option<(String, usize)> {
    match &doc.nodes[at].kind {
        Kind::Link(link) => link_text(link).map(|text| (text, doc.nodes[at].end)),
        _ => None,
    }
}

/// 双链没有子节点，显示文字从链接自己来。
fn link_text(link: &LinkNode) -> Option<String> {
    match link.kind {
        LinkKind::Wiki | LinkKind::Embed => {
            Some(link.label.clone().unwrap_or_else(|| wiki::display(&link.target.path, link.target.anchor.as_deref())))
        }
        _ => None,
    }
}

/// `nodes` 里的文字接起来。每遇到一个链接或者 HTML 标签，用它的下标问 `shown`：给出了字，
/// 就用这些字，再从给出的下标接着看；没给就照常往里看。
pub(crate) fn collect(
    doc: &Doc<'_>,
    nodes: Range<usize>,
    shown: &mut dyn FnMut(usize) -> Option<(String, usize)>,
) -> String {
    let mut out = Joined::default();
    let mut next = nodes.start;
    while next < nodes.end {
        let (at, node) = (next, &doc.nodes[next]);
        next += 1;
        if matches!(node.kind, Kind::Link(_) | Kind::Html(_))
            && let Some((text, end)) = shown(at)
        {
            out.push(&text);
            next = end;
            continue;
        }
        match &node.kind {
            Kind::Text(text) | Kind::Code(text) | Kind::MathBlock(text) | Kind::CodeBlock { text, .. } => {
                out.push(text)
            }
            Kind::Diagram { source, .. } => out.push(source),
            Kind::Math { tex, .. } => out.push(tex),
            Kind::SoftBreak => out.line_break(),
            Kind::HardBreak => out.separate(' '),
            Kind::Html(tag) if is_line_break(tag) => out.separate(' '),
            Kind::Row { .. } => out.separate('\n'),
            Kind::Cell { .. } => out.separate('\t'),
            _ => {}
        }
    }
    out.text
}

fn is_line_break(tag: &str) -> bool {
    tag.get(..3).is_some_and(|head| head.eq_ignore_ascii_case("<br"))
}

/// 一段一段接起来的文字。
#[derive(Default)]
struct Joined {
    text: String,
    soft_break: bool,
}

impl Joined {
    fn push(&mut self, text: &str) {
        let Some(first) = text.chars().next() else { return };
        // 原文里为了好编辑折的行，中文之间接回去不能留空格，否则一个词被拆成两半，
        // 搜不到也读不顺。
        if std::mem::take(&mut self.soft_break) {
            let last = self.text.chars().next_back();
            if !last.is_none_or(|last| joins_without_space(last) && joins_without_space(first)) {
                self.text.push(' ');
            }
        }
        self.text.push_str(text);
    }

    fn line_break(&mut self) {
        self.soft_break = true;
    }

    fn separate(&mut self, mark: char) {
        self.soft_break = false;
        // 第一行、每行第一格前面不用隔开。
        if !self.text.is_empty() && !(mark == '\t' && self.text.ends_with('\n')) {
            self.text.push(mark);
        }
    }
}
