//! 公开时不许出现在显示文字里的名字。

use crate::anchor::slug;
use crate::chars::fold;
use crate::syntax::html::{Chunk, chunks, decode_entities, visible_text};
use crate::syntax::target::percent_decode;

#[derive(Clone)]
pub(super) struct Secret {
    /// 整段文字就是其中一个时换掉。
    names: Vec<String>,
    /// 文字里夹着它也换掉。
    whole: Option<String>,
    /// 换成什么。
    pub instead: String,
}

impl Secret {
    /// 一篇不能公开的文档。显示文字就是它的名字，或者带着完整的路径，都算。只是碰巧提到同样的
    /// 词，是作者自己写的，不算。
    pub fn document(target: &str, instead: &str) -> Self {
        let target = clean(target);
        let target = target.trim_start_matches(['.', '/']);
        let bare = target.rsplit_once('.').map_or(target, |(stem, _)| stem);
        let name = |path: &str| path.rsplit(['/', '\\']).next().unwrap_or_default().to_owned();
        Self {
            names: vec![target.to_owned(), name(target), name(bare)],
            whole: bare.contains(['/', '\\']).then(|| bare.to_owned()),
            instead: instead.to_owned(),
        }
    }

    /// 里面提到了内部文档的标题。目录里照抄标题或锚点的，要跟着换成公开的样子。
    pub fn heading(text: &str, instead: String) -> Self {
        Self { names: vec![slug(text)], whole: Some(clean(text)).filter(|text| !text.is_empty()), instead }
    }

    pub fn shows_in(&self, shown: &str) -> bool {
        let shown = clean(&percent_decode(shown));
        let within = || self.whole.as_ref().is_some_and(|whole| shown.contains(whole));
        // 只有一张图片的链接没有字，不能算和空名字一样。
        !shown.is_empty() && (self.names.contains(&shown) || within())
    }

    /// 看得见的文字，和图片、悬停的说明，都算显示出来的。
    pub fn shows_in_html(&self, html: &str) -> bool {
        let in_attributes = |chunk: Chunk<'_>| {
            let Chunk::Tag(tag) = chunk else { return false };
            let mut values = ["alt", "title"].into_iter().filter_map(|name| tag.attribute(name));
            values.any(|(_, value)| self.shows_in(&decode_entities(value)))
        };
        self.shows_in(&visible_text(html)) || chunks(html).any(in_attributes)
    }
}

/// 不分大小写，空白不论多少都算一个。
fn clean(text: &str) -> String {
    fold(text).split_whitespace().collect::<Vec<_>>().join(" ")
}
