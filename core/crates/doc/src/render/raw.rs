//! 用户直接写在 Markdown 里的 HTML。

use super::links::{Opening, Picture};
use super::walk::Walker;
use super::writer::Attributes;
use crate::LinkKind;
use crate::syntax::html::{self, Chunk, Tag};
use crate::syntax::target;

/// 能写在一行文字中间的标签。
pub(super) const INLINE: &[&str] = &[
    "a", "abbr", "b", "bdi", "bdo", "br", "cite", "code", "del", "dfn", "em", "font", "i", "img", "ins", "kbd", "mark",
    "q", "rp", "rt", "ruby", "s", "samp", "small", "span", "strike", "strong", "sub", "sup", "time", "tt", "u", "var",
    "wbr",
];

/// 只能自成一块的标签。
pub(super) const BLOCK: &[&str] = &[
    "address",
    "article",
    "aside",
    "blockquote",
    "caption",
    "center",
    "col",
    "colgroup",
    "dd",
    "details",
    "div",
    "dl",
    "dt",
    "figcaption",
    "figure",
    "footer",
    "h1",
    "h2",
    "h3",
    "h4",
    "h5",
    "h6",
    "header",
    "hr",
    "li",
    "main",
    "ol",
    "p",
    "pre",
    "section",
    "summary",
    "table",
    "tbody",
    "td",
    "tfoot",
    "th",
    "thead",
    "tr",
    "ul",
];

const VOID: &[&str] = &["br", "col", "hr", "wbr"];

const ALIGNED: &[&str] = &[
    "caption", "col", "colgroup", "div", "h1", "h2", "h3", "h4", "h5", "h6", "hr", "img", "p", "table", "tbody", "td",
    "tfoot", "th", "thead", "tr",
];

pub(super) fn is_block(tag: &str) -> bool {
    BLOCK.contains(&tag)
}

type Check = fn(&str) -> bool;

/// 属性、能用在哪些标签上（空的是都能）、值合不合适。`href` 和 `src` 另外处理。
const ATTRIBUTES: &[(&str, &[&str], Check)] = &[
    ("title", &[], |_| true),
    ("lang", &[], is_word),
    ("dir", &[], |v| matches!(v, "ltr" | "rtl" | "auto")),
    ("align", ALIGNED, is_word),
    ("valign", &["td", "th", "tr"], is_word),
    ("width", &["col", "hr", "table", "td", "th"], is_size),
    ("height", &["table", "td", "th"], is_size),
    ("colspan", &["td", "th"], is_count),
    ("rowspan", &["td", "th"], is_count),
    ("span", &["col", "colgroup"], is_count),
    ("start", &["ol"], is_count),
    ("value", &["li"], is_count),
    ("type", &["ol", "ul"], is_word),
    ("datetime", &["del", "ins", "time"], |v| v.len() <= 40),
    ("color", &["font"], |v| is_word(v.trim_start_matches('#'))),
    ("reversed", &["ol"], |_| true),
    ("open", &["details"], |_| true),
];

fn is_word(value: &str) -> bool {
    (1..=20).contains(&value.len()) && value.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-')
}

/// 最多四位数字，可以带 `%` 或 `px`。
pub(super) fn is_size(value: &str) -> bool {
    is_count(value.strip_suffix('%').or(value.strip_suffix("px")).unwrap_or(value))
}

fn is_count(value: &str) -> bool {
    (1..=4).contains(&value.len()) && value.bytes().all(|b| b.is_ascii_digit())
}

/// 能当 `id` 用的只有字母、数字、下划线和连字符。脚注的 `id` 里有冒号，撞不上。
pub(super) fn is_id(value: &str) -> bool {
    (1..=200).contains(&value.len()) && value.chars().all(|c| c.is_alphanumeric() || matches!(c, '-' | '_'))
}

impl Walker<'_> {
    /// `inline` 是夹在一行文字里的，那里放不下 `<div>` 这样的块。
    pub(super) fn html(&mut self, source: &str, inline: bool) {
        for chunk in html::chunks(source) {
            match chunk {
                Chunk::Text(text) => self.out.html_text(text),
                Chunk::Tag(tag) => self.tag(&tag, inline),
                Chunk::Hidden => {}
            }
        }
    }

    fn tag(&mut self, tag: &Tag<'_>, inline: bool) {
        let allowed = INLINE.iter().chain(if inline { &[] } else { BLOCK });
        let Some(&name) = allowed.into_iter().find(|&&name| name == tag.name) else { return };
        match name {
            _ if tag.closing => self.out.close_user(name),
            "a" => self.user_link(tag),
            "img" => self.user_image(tag),
            _ if VOID.contains(&name) => self.out.void(name, attributes(tag, name)),
            _ => {
                let attributes = attributes(tag, name).maybe("id", self.user_id(tag).as_deref());
                self.out.open_user(name, attributes);
            }
        }
    }

    /// 自己写的 `<a id="x">`、`<a name="x">`，给 `[…](#x)` 用。
    fn user_id(&self, tag: &Tag<'_>) -> Option<String> {
        let (_, raw) = tag.attribute("id").or_else(|| tag.attribute("name").filter(|_| tag.name == "a"))?;
        let id = html::decode_entities(raw);
        (self.options.anchors && is_id(&id)).then(|| format!("{}{id}", self.options.id_prefix))
    }

    fn user_link(&mut self, tag: &Tag<'_>) {
        // `<a>` 里不能再有 `<a>`，新的开始，上一个就结束了。
        self.out.end_implied("a");
        let id = self.user_id(tag);
        let named = Attributes::default().maybe("id", id.as_deref());
        let url = tag.attribute("href").map(|(_, raw)| html::decode_entities(raw.trim_ascii()));
        let Some(url) = url else {
            match self.out.is_in_link() {
                true => self.out.open_link("span", Some("a"), named, None),
                false => self.out.open_user("a", named),
            }
            return;
        };
        let title = tag.attribute("title").map(|(_, raw)| html::decode_entities(raw).into_owned());
        let target = target::split(&url);
        let place = self.place(LinkKind::Markdown, &target, &url);
        if !self.may_nest(&place) {
            self.out.open_link("span", Some("a"), named, None);
            return;
        }
        let opening = Opening {
            written: &target.path,
            title: title.as_deref(),
            id: id.as_deref(),
            by_user: true,
            ..Opening::default()
        };
        self.open_link(place, opening);
    }

    fn user_image(&mut self, tag: &Tag<'_>) {
        let value = |name| tag.attribute(name).map(|(_, raw)| html::decode_entities(raw).into_owned());
        let Some(url) = value("src").map(|url| url.trim_ascii().to_owned()) else { return };
        let size = |name| value(name).filter(|size| is_size(size));
        let target = target::split(&url);
        let place = self.place(LinkKind::Image, &target, &url);
        let shown = Picture {
            alt: value("alt").unwrap_or_default(),
            title: value("title"),
            width: size("width"),
            height: size("height"),
            align: value("align").filter(|align| is_word(align)),
        };
        self.picture(place, &target, &url, &shown);
    }
}

fn attributes(tag: &Tag<'_>, name: &str) -> Attributes {
    let rules = ATTRIBUTES.iter().filter(|(_, tags, _)| tags.is_empty() || tags.contains(&name));
    rules.fold(Attributes::default(), |out, (attribute, _, fits)| {
        let value = tag.attribute(attribute).map(|(_, raw)| html::decode_entities(raw));
        out.maybe(attribute, value.as_deref().filter(|value| fits(value)))
    })
}
