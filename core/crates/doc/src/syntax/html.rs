//! 原样写在 Markdown 里的 HTML：只认标签的边界和属性，不建树。
//!
//! 分析用它找 `<a href>` 和 `<img src>`，渲染用它去掉注释、脚本和不许出现的标签。
//! 安全不靠这里，渲染的结果最后还要整个过一遍净化。

use std::borrow::Cow;

/// 这些标签里面是别的语言，或者内容不该显示，连同内容一起略过。
const OPAQUE: &[&str] = &[
    "script",
    "style",
    "textarea",
    "title",
    "xmp",
    "iframe",
    "noembed",
    "noframes",
    "noscript",
    "template",
    "plaintext",
];

/// 断行的标签，取纯文字时换成空白，免得前后两个词连起来。
const BREAKING: &[&str] = &[
    "br",
    "p",
    "div",
    "li",
    "tr",
    "td",
    "th",
    "h1",
    "h2",
    "h3",
    "h4",
    "h5",
    "h6",
    "blockquote",
    "summary",
    "section",
    "article",
    "table",
    "ul",
    "ol",
    "dl",
    "dt",
    "dd",
    "hr",
    "pre",
    "figcaption",
];

#[derive(Debug, PartialEq)]
pub(crate) enum Chunk<'a> {
    Text(&'a str),
    Tag(Tag<'a>),
    /// 注释、声明、脚本的内容、没写完的标签：不显示的东西。
    Hidden,
}

#[derive(Debug, PartialEq)]
pub(crate) struct Tag<'a> {
    /// 小写的标签名。
    pub name: String,
    pub closing: bool,
    pub source: &'a str,
    /// 在整段里的起点。
    pub at: usize,
}

impl<'a> Tag<'a> {
    /// 属性的原文和它在整段里的位置，不含引号，没有解实体。重复的以第一个为准。
    pub fn attribute(&self, name: &str) -> Option<(usize, &'a str)> {
        let bytes = self.source.as_bytes();
        let mut at = 1 + self.name.len();
        while at < bytes.len() {
            if matches!(bytes[at], b' ' | b'\t' | b'\n' | b'\r' | 0x0C | b'/' | b'>') {
                at += 1;
                continue;
            }
            let from = at;
            at += bytes[at..].iter().take_while(|b| !is_space(**b) && !matches!(b, b'=' | b'/' | b'>')).count().max(1);
            let found = self.source[from..at].eq_ignore_ascii_case(name);
            let after_name = skip_space(bytes, at);
            if bytes.get(after_name) != Some(&b'=') {
                if found {
                    return Some((self.at + at, ""));
                }
                continue;
            }
            let (start, end, next) = value_bounds(bytes, skip_space(bytes, after_name + 1));
            if found {
                return Some((self.at + start, &self.source[start..end]));
            }
            at = next;
        }
        None
    }
}

/// 属性值的起止，以及之后从哪里接着看。
fn value_bounds(bytes: &[u8], at: usize) -> (usize, usize, usize) {
    match bytes.get(at) {
        Some(&quote @ (b'"' | b'\'')) => {
            let len = bytes[at + 1..].iter().take_while(|&&b| b != quote).count();
            (at + 1, at + 1 + len, at + 2 + len)
        }
        _ => {
            let len = bytes[at.min(bytes.len())..].iter().take_while(|b| !is_space(**b) && **b != b'>').count();
            (at, at + len, at + len)
        }
    }
}

fn is_space(byte: u8) -> bool {
    matches!(byte, b' ' | b'\t' | b'\n' | b'\r' | 0x0C)
}

fn skip_space(bytes: &[u8], from: usize) -> usize {
    from + bytes.get(from..).unwrap_or_default().iter().take_while(|b| is_space(**b)).count()
}

/// 内容不显示的标签。
pub(crate) fn is_opaque(name: &str) -> bool {
    OPAQUE.contains(&name)
}

pub(crate) fn chunks(source: &str) -> Chunks<'_> {
    Chunks { source, at: 0, inside: None }
}

pub(crate) struct Chunks<'a> {
    source: &'a str,
    at: usize,
    /// 正在某个内容要略过的标签里。
    inside: Option<String>,
}

impl<'a> Iterator for Chunks<'a> {
    type Item = Chunk<'a>;

    fn next(&mut self) -> Option<Chunk<'a>> {
        let rest = self.source.get(self.at..).filter(|rest| !rest.is_empty())?;
        if let Some(name) = self.inside.take() {
            self.at += closing_tag(rest, &name).unwrap_or(rest.len());
            return Some(Chunk::Hidden);
        }
        if !rest.starts_with('<') {
            let len = rest.find('<').unwrap_or(rest.len());
            self.at += len;
            return Some(Chunk::Text(&rest[..len]));
        }
        let (chunk, len) = self.markup(rest);
        self.at += len;
        Some(chunk)
    }
}

impl<'a> Chunks<'a> {
    /// `rest` 以 `<` 开头。
    fn markup(&mut self, rest: &'a str) -> (Chunk<'a>, usize) {
        if let Some(comment) = rest.strip_prefix("<!--") {
            let empty = [">", "->"].into_iter().find(|end| comment.starts_with(end)).map(str::len);
            let len = empty.or_else(|| comment.find("-->").map(|at| at + 3)).unwrap_or(comment.len());
            return (Chunk::Hidden, 4 + len);
        }
        if rest.starts_with("<!") || rest.starts_with("<?") {
            return (Chunk::Hidden, rest.find('>').map_or(rest.len(), |at| at + 1));
        }
        let closing = rest.starts_with("</");
        let from = 1 + usize::from(closing);
        let name_len = rest.as_bytes()[from..].iter().take_while(|b| b.is_ascii_alphanumeric() || **b == b'-').count();
        if !rest[from..].starts_with(|c: char| c.is_ascii_alphabetic()) {
            return (Chunk::Text(&rest[..1]), 1);
        }
        let name = rest[from..from + name_len].to_ascii_lowercase();
        let Some(len) = tag_end(rest.as_bytes(), from + name_len) else {
            return (Chunk::Hidden, rest.len());
        };
        if !closing && is_opaque(&name) {
            self.inside = Some(name.clone());
        }
        (Chunk::Tag(Tag { name, closing, source: &rest[..len], at: self.at }), len)
    }
}

/// 标签到哪个 `>` 为止，引号里的不算。
fn tag_end(bytes: &[u8], from: usize) -> Option<usize> {
    let mut quote = None;
    let mut after_equals = false;
    for (at, &byte) in bytes.iter().enumerate().skip(from) {
        match quote {
            Some(open) if byte == open => quote = None,
            Some(_) => {}
            None if byte == b'>' => return Some(at + 1),
            None if after_equals && matches!(byte, b'"' | b'\'') => quote = Some(byte),
            None => {}
        }
        after_equals = byte == b'=' || (after_equals && is_space(byte));
    }
    None
}

fn closing_tag(rest: &str, name: &str) -> Option<usize> {
    rest.match_indices("</").map(|(at, _)| at).find(|&at| {
        rest.as_bytes().get(at + 2..at + 2 + name.len()).is_some_and(|n| n.eq_ignore_ascii_case(name.as_bytes()))
    })
}

/// 去掉标签以后看得见的文字，给搜索用。
pub(crate) fn visible_text(source: &str) -> String {
    let mut raw = String::new();
    for chunk in chunks(source) {
        match chunk {
            Chunk::Text(text) => raw.push_str(&decode_entities(text)),
            Chunk::Tag(tag) if BREAKING.contains(&tag.name.as_str()) => raw.push(' '),
            _ => {}
        }
    }
    raw.split_whitespace().collect::<Vec<_>>().join(" ")
}

/// 常见的几个实体和数字写法，其余原样留着。
pub(crate) fn decode_entities(text: &str) -> Cow<'_, str> {
    if !text.contains('&') {
        return Cow::Borrowed(text);
    }
    let mut out = String::with_capacity(text.len());
    let mut rest = text;
    while let Some(at) = rest.find('&') {
        out.push_str(&rest[..at]);
        rest = &rest[at..];
        match entity(rest) {
            Some((c, len)) => {
                out.push(c);
                rest = &rest[len..];
            }
            None => {
                out.push('&');
                rest = &rest[1..];
            }
        }
    }
    out.push_str(rest);
    Cow::Owned(out)
}

/// 开头的 `&…;` 是哪个字，占几个字节。
pub(crate) fn entity(text: &str) -> Option<(char, usize)> {
    let name_len = text.as_bytes()[1..].iter().take(10).position(|&b| b == b';')?;
    let name = text.get(1..1 + name_len)?;
    let c = match name {
        "amp" => '&',
        "lt" => '<',
        "gt" => '>',
        "quot" => '"',
        "apos" => '\'',
        "nbsp" => ' ',
        "num" => '#',
        "quest" => '?',
        _ => {
            let digits = name.strip_prefix('#')?;
            let code = match digits.strip_prefix(['x', 'X']) {
                Some(hex) => u32::from_str_radix(hex, 16).ok()?,
                None => digits.parse().ok()?,
            };
            char::from_u32(code).filter(|c| *c != '\0')?
        }
    };
    Some((c, name_len + 2))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tags(source: &str) -> Vec<Tag<'_>> {
        chunks(source)
            .filter_map(|c| match c {
                Chunk::Tag(tag) => Some(tag),
                _ => None,
            })
            .collect()
    }

    #[test]
    fn 取出属性和它的位置() {
        let source = r#"文 <IMG alt='a > b' SRC = "图 1.png" width=30 src=x checked>"#;
        let tag = &tags(source)[0];
        assert_eq!((tag.name.as_str(), tag.source.ends_with("checked>")), ("img", true));
        let (at, value) = tag.attribute("src").unwrap();
        assert_eq!((value, &source[at..at + value.len()]), ("图 1.png", "图 1.png"));
        assert_eq!(tag.attribute("alt").unwrap().1, "a > b");
        assert_eq!(tag.attribute("width").unwrap().1, "30");
        assert_eq!(tag.attribute("checked").unwrap().1, "");
        assert_eq!(tag.attribute("title"), None);
        assert_eq!(tags("<a/href=x>")[0].attribute("href").unwrap().1, "x");
    }

    #[test]
    fn 注释和脚本都看不见() {
        let source = "甲<!-- [[假]] <b> -->乙<script>if (a<b) '</b>'</script>丙<style>p{}</style>丁<!-->戊";
        assert_eq!(visible_text(source), "甲乙丙丁戊");
        assert_eq!(visible_text("甲<!-- 没写完 <b>乙"), "甲");
        assert_eq!(visible_text("甲<script>没写完"), "甲");
        assert_eq!(visible_text("甲<a href=\"没写完>乙"), "甲");
    }

    #[test]
    fn 断行的标签隔开文字() {
        assert_eq!(visible_text("<p>一</p><p>二 &amp; 三&nbsp;四</p>\n<b>五</b>六"), "一 二 & 三 四 五六");
        assert_eq!(visible_text("1 < 2 <3> &#33;&#x4e00;&bogus;&#0;"), "1 < 2 <3> !一&bogus;&#0;");
    }

    #[test]
    fn 奇怪的输入走得完() {
        for source in
            ["<", "</", "<a", "<a =", "<a ==\"", "<a b=", "<!", "<?", "<!--", "</script", "&", "&;", "&#;", "<a b='"]
        {
            for tag in tags(source) {
                tag.attribute("b");
            }
            visible_text(source);
        }
        assert_eq!(tags("<a b=>")[0].attribute("b"), Some((5, "")));
    }

    #[test]
    fn 大量没写完的标签不会越来越慢() {
        for unit in ["<a ", "<!--", "<script>", "&#", "</"] {
            visible_text(&unit.repeat(100_000));
        }
    }
}
