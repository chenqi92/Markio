//! 链接目标：在原文里的位置，以及拆成路径和标题两段。
//!
//! 解析器只给出解码后的地址，不给位置。改链接时只许动目标那几个字，所以要在
//! 链接自己的那段原文里再找一遍，规则和 CommonMark 的 link destination 相同。

use percent_encoding::percent_decode_str;

use super::html::entity;
use super::url::{has_scheme, scheme};
use crate::Span;

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Target {
    /// 站内的已经解码；站外的保持原样，解码会改变网址的意思。
    pub path: String,
    pub anchor: Option<String>,
    pub external: bool,
}

impl Target {
    /// 邮箱里的 `#` 是名字的一部分，不是标题。
    fn has_no_anchor(url: &str) -> bool {
        scheme(url).is_some_and(|name| name.eq_ignore_ascii_case("mailto"))
    }
}

/// `url` 是去掉 Markdown 转义以后的完整地址。
pub(crate) fn split(url: &str) -> Target {
    let external = has_scheme(url);
    let (place, anchor) = match url.split_once('#') {
        Some((place, anchor)) if !Target::has_no_anchor(url) => (place, Some(anchor).filter(|a| !a.is_empty())),
        _ => (url, None),
    };
    if external {
        return Target { path: place.to_owned(), anchor: anchor.map(str::to_owned), external };
    }
    let path = percent_decode(place.split('?').next().unwrap_or_default());
    // `a%3Ab.md` 解码以后像是有协议名，补上 `./` 才不会被当成站外地址。
    let path = if has_scheme(&path) { format!("./{path}") } else { path };
    Target { path, anchor: anchor.map(percent_decode), external }
}

/// 解出来不是 UTF-8 就保持原样。
pub(crate) fn percent_decode(text: &str) -> String {
    percent_decode_str(text).decode_utf8().map_or_else(|_| text.to_owned(), |decoded| decoded.into_owned())
}

/// 目标里能替换的那一段：站内链接到 `?` 或 `#` 为止，站外链接只去掉 `#` 以后的。
/// `url` 是解码以后的完整地址，`destination` 是它在原文里的位置。
pub(crate) fn path_span(text: &str, destination: Span, url: &str) -> Span {
    if Target::has_no_anchor(url) {
        return destination;
    }
    let external = has_scheme(url);
    let raw = destination.of(text);
    let mut at = 0;
    while at < raw.len() {
        let (c, len) = read_char(&raw[at..]);
        if c == '#' || (c == '?' && !external) {
            break;
        }
        at += len;
    }
    Span::new(destination.start, destination.start + at)
}

/// `\#` 和 `&#35;` 解码后就是 `#`，也是路径的结尾，所以要按解码后的字看。
fn read_char(raw: &str) -> (char, usize) {
    let mut chars = raw.chars();
    let first = chars.next().unwrap_or_default();
    match first {
        '\\' => chars.next().filter(char::is_ascii_punctuation).map_or((first, 1), |c| (c, 2)),
        '&' => entity(raw).unwrap_or((first, 1)),
        c => (c, c.len_utf8()),
    }
}

/// `[文字](目标 "标题")` 里目标的位置，不含尖括号。`from` 是文字部分的结尾。
pub(crate) fn locate_inline(text: &str, from: usize, end: usize) -> Option<Span> {
    let open = text.get(from..end)?.find("](")? + from + 2;
    scan(text, open, end)
}

/// `[名字]: 目标 '标题'` 里目标的位置。
pub(crate) fn locate_definition(text: &str, span: Span) -> Option<Span> {
    let bytes = text.as_bytes();
    let mut at = span.start + 1;
    while at < span.end && bytes[at] != b']' {
        at += if bytes[at] == b'\\' { 2 } else { 1 };
    }
    if at + 1 >= span.end || bytes[at + 1] != b':' {
        return None;
    }
    scan(text, at + 2, span.end)
}

fn scan(text: &str, from: usize, end: usize) -> Option<Span> {
    let bytes = text.as_bytes().get(..end)?;
    let start = skip_blank(bytes, from);
    let (start, end) = match bytes.get(start) {
        Some(b'<') => (start + 1, angle_end(bytes, start + 1)?),
        _ => (start, bare_end(bytes, start)),
    };
    // 尖括号里两头的空格不算目标的一部分。只算 ASCII 的空白，和解析器一致。
    let blank = |c: char| c.is_ascii_whitespace() || c == '\u{B}';
    let raw = text.get(start..end)?;
    let start = start + raw.len() - raw.trim_start_matches(blank).len();
    Some(Span::new(start, start + raw.trim_matches(blank).len()))
}

/// 目标可以写在下一行，引用里的下一行前面还有 `>`。
fn skip_blank(bytes: &[u8], from: usize) -> usize {
    let mut new_line = false;
    let mut at = from;
    while let Some(&byte) = bytes.get(at) {
        match byte {
            b'\n' | b'\r' => new_line = true,
            b' ' | b'\t' => {}
            b'>' if new_line => {}
            _ => break,
        }
        at += 1;
    }
    at
}

fn angle_end(bytes: &[u8], from: usize) -> Option<usize> {
    let mut at = from;
    while let Some(&byte) = bytes.get(at) {
        match byte {
            b'>' => return Some(at),
            b'\\' => at += 2,
            b'\n' => return None,
            _ => at += 1,
        }
    }
    None
}

fn bare_end(bytes: &[u8], from: usize) -> usize {
    let (mut at, mut depth) = (from, 0usize);
    while let Some(&byte) = bytes.get(at) {
        match byte {
            b'\\' if bytes.get(at + 1).is_some_and(u8::is_ascii_punctuation) => at += 1,
            b'(' => depth += 1,
            b')' if depth == 0 => break,
            b')' => depth -= 1,
            1..=0x20 | 0x7F => break,
            _ => {}
        }
        at += 1;
    }
    at.min(bytes.len())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn inline(text: &str) -> Option<&str> {
        locate_inline(text, 0, text.len()).map(|span| span.of(text))
    }

    #[test]
    fn 找到目标的位置() {
        for (text, want) in [
            ("[x](茶.md)", "茶.md"),
            ("[x](  茶.md  \"题\")", "茶.md"),
            ("[x](<a b.md> '题')", "a b.md"),
            ("[x](a(b)c.md)", "a(b)c.md"),
            (r"[x](a\)b.md)", r"a\)b.md"),
            ("[x](\n> 茶.md)", "茶.md"),
            ("[]()", ""),
            ("[x](<>)", ""),
            ("[x](< 茶.md >)", "茶.md"),
        ] {
            assert_eq!(inline(text), Some(want), "{text}");
        }
        assert_eq!(inline("[x][y]"), None);
    }

    #[test]
    fn 找到定义里的目标() {
        let find = |text: &str| locate_definition(text, Span::new(0, text.len())).map(|s| s.of(text).to_owned());
        assert_eq!(find("[a]: ./茶.md '题'").as_deref(), Some("./茶.md"));
        assert_eq!(find("[a\\]b]:\n  <茶 经.md>").as_deref(), Some("茶 经.md"));
        assert_eq!(find("[a] 茶"), None);
        assert_eq!(find("[a"), None);
    }

    #[test]
    fn 只取路径那一段() {
        let cut = |raw: &str, url: &str| path_span(raw, Span::new(0, raw.len()), url).of(raw).to_owned();
        for (raw, want) in [
            ("茶.md#源", "茶.md"),
            ("图.png?raw=1#x", "图.png"),
            ("https://a.com/x?y=1#z", "https://a.com/x?y=1"),
            (r"a\#b", "a"),
            ("a&#35;b.md", "a"),
            ("&#x8336;&amp;.md#b", "&#x8336;&amp;.md"),
            (r"a\b.md", r"a\b.md"),
            ("#源", ""),
        ] {
            assert_eq!(cut(raw, raw), want);
        }
        assert_eq!(cut("a#b@c.com", "mailto:a#b@c.com"), "a#b@c.com");
    }

    #[test]
    fn 拆成路径和标题() {
        let target = split("%E8%8C%B6%20%E7%BB%8F.md?x#%E6%BA%90");
        assert_eq!((target.path.as_str(), target.anchor.as_deref(), target.external), ("茶 经.md", Some("源"), false));
        let target = split("https://a.com/a%2Fb?q=%20#top");
        assert_eq!((target.path.as_str(), target.anchor.as_deref()), ("https://a.com/a%2Fb?q=%20", Some("top")));
        assert_eq!(split("a%FFb.md#").path, "a%FFb.md");
        assert_eq!(split("a.md#").anchor, None);
        let mail = split("mailto:a#b@c.com");
        assert_eq!((mail.path.as_str(), mail.anchor), ("mailto:a#b@c.com", None));
        let colon = split("note%3A1.md");
        assert_eq!((colon.path.as_str(), colon.external), ("./note:1.md", false));
    }
}
