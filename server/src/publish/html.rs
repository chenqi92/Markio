//! 读排好的网页。只读我们自己排出来的那一种：标签成对，属性都带双引号，符号都转义过。

use std::borrow::Cow;
use std::ops::Range;

#[derive(Debug, PartialEq, Eq)]
pub(super) enum Piece<'a> {
    Open(Tag<'a>),
    Close(&'a str),
    Text(&'a str),
}

#[derive(Debug, PartialEq, Eq)]
pub(super) struct Tag<'a> {
    pub name: &'a str,
    /// 名字后面、`>` 前面的那一段。
    rest: &'a str,
    /// 那一段在整页里从哪开始。
    start: usize,
}

impl<'a> Tag<'a> {
    /// 属性的值，没有转义还原。连同它在整页里的位置，要换掉时用。
    pub fn raw(&self, wanted: &str) -> Option<(Range<usize>, &'a str)> {
        let mut at = 0;
        while let Some(equals) = self.rest[at..].find("=\"").map(|found| at + found) {
            let start = equals + 2;
            let end = start + self.rest[start..].find('"')?;
            if self.rest[at..equals].trim() == wanted {
                return Some((self.start + start..self.start + end, &self.rest[start..end]));
            }
            at = end + 1;
        }
        None
    }

    pub fn attribute(&self, wanted: &str) -> Option<Cow<'a, str>> {
        self.raw(wanted).map(|(_, value)| unescape(value))
    }

    pub fn has_class(&self, wanted: &str) -> bool {
        self.raw("class").is_some_and(|(_, classes)| classes.split(' ').any(|class| class == wanted))
    }
}

pub(super) fn pieces(html: &str) -> impl Iterator<Item = Piece<'_>> {
    let mut at = 0;
    std::iter::from_fn(move || {
        let rest = html.get(at..).filter(|rest| !rest.is_empty())?;
        let Some(inside) = rest.strip_prefix('<') else {
            let length = rest.find('<').unwrap_or(rest.len());
            at += length;
            return Some(Piece::Text(&rest[..length]));
        };
        let length = tag_length(inside);
        let start = at + 1;
        // 连同两边的尖括号。
        at = start + length + 1;
        let inside = &inside[..length];
        if let Some(name) = inside.strip_prefix('/') {
            return Some(Piece::Close(name.trim()));
        }
        let name = inside.split([' ', '\n']).next().unwrap_or_default();
        Some(Piece::Open(Tag { name, rest: &inside[name.len()..], start: start + name.len() }))
    })
}

/// 到 `>` 为止有多长。引号里的 `>` 是属性的值。
fn tag_length(inside: &str) -> usize {
    let mut quoted = false;
    let end = inside.bytes().position(|b| {
        quoted ^= b == b'"';
        b == b'>' && !quoted
    });
    end.unwrap_or(inside.len())
}

/// 没有结尾标签的。
pub(super) fn is_void(name: &str) -> bool {
    matches!(name, "br" | "col" | "hr" | "img" | "input" | "wbr")
}

pub(super) fn unescape(text: &str) -> Cow<'_, str> {
    if !text.contains('&') {
        return text.into();
    }
    let known = [("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&nbsp;", "\u{A0}"), ("&amp;", "&")];
    // `&` 自己放最后，否则 `&amp;lt;` 会多还原一层。
    known.iter().fold(text.to_owned(), |text, (escaped, plain)| text.replace(escaped, plain)).into()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 拆成标签和文字() {
        let html = "<p class=\"a b\" title=\"x &gt; > y\">甲&amp;乙<br>丙</p>";
        let mut all = pieces(html);
        let Some(Piece::Open(tag)) = all.next() else { panic!() };
        assert_eq!((tag.name, tag.attribute("title").as_deref()), ("p", Some("x > > y")));
        assert!(tag.has_class("b") && !tag.has_class("a b") && tag.attribute("id").is_none());
        let (place, raw) = tag.raw("title").unwrap();
        assert_eq!(&html[place], raw, "位置切出来正好是原来的值");
        assert_eq!(all.next(), Some(Piece::Text("甲&amp;乙")));
        assert!(matches!(all.next(), Some(Piece::Open(tag)) if tag.name == "br" && is_void(tag.name)));
        assert_eq!((all.next(), all.next()), (Some(Piece::Text("丙")), Some(Piece::Close("p"))));
        assert_eq!(all.next(), None);
    }

    #[test]
    fn 符号只还原一层() {
        assert_eq!(unescape("&amp;lt; &lt;b&gt; &quot;&nbsp;"), "&lt; <b> \"\u{A0}");
    }

    #[test]
    fn 写坏的也走得到头() {
        for html in ["<", "<p", "<p a=\"", "</", "a<b", "<p a=\">\">", "<>"] {
            assert!(pieces(html).count() <= 3, "{html}");
        }
    }
}
