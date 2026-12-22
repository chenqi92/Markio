//! 写进 `alt`、`id` 这些属性的纯文字。

use super::links::{Place, is_shown_as_picture};
use super::walk::Walker;
use crate::LinkKind;
use crate::analyze::text;
use crate::syntax::html::{self, Chunk, Tag};
use crate::syntax::target;
use crate::syntax::tree::{Kind, LinkNode};

impl Walker<'_> {
    /// `root` 里的纯文字。公开时和页面上显示的一样，不带出内部文档的名字。`images` 是要不要
    /// 图片的说明。
    pub(super) fn plain(&mut self, root: usize, images: bool) -> String {
        let doc = self.doc;
        if !self.options.public {
            return if images { text::plain(doc, root) } else { text::for_anchor(doc, root) };
        }
        let end = doc.nodes[root].end;
        text::collect(doc, root..end, &mut |at| match &doc.nodes[at].kind {
            // 要的就是这张图片的说明。
            _ if at == root => None,
            Kind::Link(link) => self.link_text(at, link, images).map(|text| (text, doc.nodes[at].end)),
            Kind::Html(source) => self.user_link_text(at, source, end),
            _ => None,
        })
    }

    fn link_text(&mut self, at: usize, link: &LinkNode, images: bool) -> Option<String> {
        let mut place = self.place(link.kind, &link.target, &link.url);
        // 锚点不跟着那篇的题目变，别处写好的 `#…` 才还对得上。
        if let (false, Place::Inside { title, .. }) = (images, &mut place) {
            *title = None;
        }
        let picture = is_shown_as_picture(link.kind, &link.target);
        match link.kind {
            LinkKind::Image | LinkKind::Embed if !images => Some(String::new()),
            // 看不到的图片，说明里也可能写着它的名字。
            _ if picture && matches!(place, Place::Nowhere(_)) => Some(String::new()),
            LinkKind::Image => None,
            LinkKind::Embed if picture => Some(link.label.clone().unwrap_or_default()),
            LinkKind::Wiki | LinkKind::Embed => Some(self.name(link, &place)),
            LinkKind::Markdown | LinkKind::Auto => self.censored(&link.target, &place, &text::plain(self.doc, at)),
        }
    }

    /// 自己写的 `<a href>`，到 `</a>`、下一个 `<a>` 或者 `end` 为止。
    fn user_link_text(&mut self, at: usize, source: &str, end: usize) -> Option<(String, usize)> {
        let doc = self.doc;
        let (_, raw) = anchor_tag(source).filter(|tag| !tag.closing)?.attribute("href")?;
        let url = html::decode_entities(raw.trim_ascii());
        let target = target::split(&url);
        let place = self.place(LinkKind::Markdown, &target, &url);
        let ends = |node: &usize| matches!(&doc.nodes[*node].kind, Kind::Html(source) if anchor_tag(source).is_some());
        let close = (at + 1..end).find(ends).unwrap_or(end);
        let shown = text::collect(doc, at + 1..close, &mut |at| text::shown_link(doc, at));
        self.censored(&target, &place, &shown).map(|text| (text, close))
    }
}

fn anchor_tag(source: &str) -> Option<Tag<'_>> {
    html::chunks(source).find_map(|chunk| match chunk {
        Chunk::Tag(tag) if tag.name == "a" => Some(tag),
        _ => None,
    })
}
