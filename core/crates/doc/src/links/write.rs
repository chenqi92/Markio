//! 把一个目标写成链接里的样子，照着原来的写法。

use std::collections::{HashMap, HashSet};

use markio_base::{Error, Result};

use crate::edit::{Edit, apply};
use crate::syntax::target::percent_decode;
use crate::syntax::url;
use crate::{Link, LinkKind, Span, analyze};

/// 改几个链接的目标。`links` 是 `text` 里的全部链接，`wanted` 是要改的位置和没有编码的
/// 新目标。
///
/// 换成网址时，原来的 `#标题` 是另一篇里的，跟着一起换掉；网址可以带自己的 `#…`。
///
/// 写完要重新解析一遍核对：名字里的 `$`、反引号可能和前面的配成一对，把整个链接变成
/// 公式或代码。遇到这种情况，把有风险的字都编码再试。
pub(crate) fn retarget(text: &str, links: &[Link], wanted: &HashMap<Span, String>) -> Result<Vec<Edit>> {
    for careful in [false, true] {
        let mut done = HashSet::new();
        let mut edits = Vec::new();
        for link in links {
            let Some(new) = wanted.get(&link.target_span) else { continue };
            // 几个引用式链接共用一处定义，只改一次。
            if done.insert(link.target_span) {
                let place = Place::of(text, link);
                let end = match place.is_external(new) {
                    true => place.anchor_end(text, link.target_span.end),
                    false => link.target_span.end,
                };
                let old = link.target_span.of(text);
                let new = place.write(new, old, careful);
                edits.push(Edit::new(Span::new(link.target_span.start, end), new));
            }
        }
        if reads_back(text, links, wanted, &edits)? {
            edits.retain(|edit| edit.text != edit.span.of(text));
            return Ok(edits);
        }
    }
    Err(Error::invalid("这个目标写进这里以后就不是链接了"))
}

/// 要改的都改对了，其余的链接一个没变。
fn reads_back(text: &str, links: &[Link], wanted: &HashMap<Span, String>, edits: &[Edit]) -> Result<bool> {
    let after = analyze(&apply(text, edits)?).links;
    let same = |(old, new): (&Link, &Link)| {
        let (mut target, mut anchor) = (old.target.as_str(), old.anchor.as_deref());
        if let Some(want) = wanted.get(&old.target_span) {
            target = want;
            if new.is_external() {
                (target, anchor) = match want.split_once('#') {
                    Some((target, anchor)) => (target, Some(anchor)),
                    None => (want.as_str(), None),
                };
            }
        }
        // 双链和裸网址读出来是编码过的，查找时会解开。
        let same_target = new.target == target || percent_decode(&new.target) == target;
        same_target && new.kind == old.kind && new.anchor.as_deref() == anchor
    };
    Ok(after.len() == links.len() && links.iter().zip(&after).all(same))
}

/// 目标写在哪里，决定哪些字符不能直接写。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Place {
    Wiki,
    /// `<…>` 里，空格可以直接写。
    Angle,
    Bare,
    Html,
    /// 网址本身，后面没有东西把它和正文隔开。
    Auto,
}

impl Place {
    fn of(text: &str, link: &Link) -> Self {
        match link.kind {
            LinkKind::Wiki | LinkKind::Embed => Place::Wiki,
            LinkKind::Auto => Place::Auto,
            _ if link.span.of(text).starts_with('<') => Place::Html,
            _ if text.get(..link.target_span.start).is_some_and(|before| before.ends_with('<')) => Place::Angle,
            _ => Place::Bare,
        }
    }

    fn is_external(self, target: &str) -> bool {
        if self == Place::Wiki { url::is_full(target) } else { url::has_scheme(target) }
    }

    /// 目标后面跟着的 `#标题` 到哪里为止，没有就是 `from`。
    fn anchor_end(self, text: &str, from: usize) -> usize {
        let rest = &text[from..];
        if !rest.starts_with(['#', '?', '\\', '&']) {
            return from;
        }
        let ends = |(at, c): &(usize, char)| match self {
            Place::Wiki => *c == '|' || rest[*at..].starts_with("]]"),
            Place::Angle => *c == '>',
            _ => c.is_ascii_whitespace() || matches!(c, ')' | '>' | '"' | '\''),
        };
        from + rest.char_indices().find(ends).map_or(rest.len(), |(at, _)| at)
    }

    /// `target` 是没有编码过的路径或完整网址，`old` 是原来写的目标。
    ///
    /// 该编码的才编码：原来写的是 `%E8%8C%B6` 就继续这样写，原来写的是“茶”就还写“茶”。
    /// `careful` 时除了字母、数字和路径里常见的几个符号，全部编码。
    fn write(self, target: &str, old: &str, careful: bool) -> String {
        if self == Place::Wiki {
            return wiki(target, careful);
        }
        let external = self.is_external(target);
        let escapes_all = self == Place::Auto || (old.is_ascii() && has_encoded_letters(old));
        let keeps_spaces = self == Place::Angle && !old.contains("%20");
        let keeps_brackets = brackets_match(target);
        let last = target.len() - target.chars().next_back().map_or(0, char::len_utf8);
        let mut out = String::with_capacity(target.len());
        for (at, c) in target.char_indices() {
            let plain = match c {
                c if careful && !external && is_risky(c) => false,
                ' ' => keeps_spaces && at > 0 && at < last,
                '(' | ')' => keeps_brackets,
                '<' | '>' | '"' | '`' | '\\' | '|' | '$' => false,
                '\'' => self != Place::Html,
                '#' | '?' => external,
                '%' => external || !starts_escape(&target[at..]),
                '&' if starts_entity(&target[at..]) => {
                    out.push_str("&amp;");
                    continue;
                }
                c if c.is_ascii() => !c.is_control(),
                c => !escapes_all && !c.is_control(),
            };
            push(&mut out, c, plain);
        }
        out
    }
}

fn is_risky(c: char) -> bool {
    !c.is_alphanumeric() && !matches!(c, '/' | '.' | '-')
}

/// 双链里不解码，能直接写的都直接写。写不了的编码，解析时原样找不到会再解码一次。
fn wiki(target: &str, careful: bool) -> String {
    let external = Place::Wiki.is_external(target);
    let blank = |c: char| c.is_whitespace();
    let (from, to) = (target.len() - target.trim_start().len(), target.trim_end().len());
    let plain = |at: usize, c: char| {
        let breaks = matches!(c, '|' | '[' | ']')
            || c.is_control()
            || (c == '#' && !external)
            || (careful && !external && is_risky(c));
        !breaks && !(blank(c) && !(from..to).contains(&at))
    };
    if target.char_indices().all(|(at, c)| plain(at, c)) {
        return target.to_owned();
    }
    let mut out = String::with_capacity(target.len());
    for (at, c) in target.char_indices() {
        push(&mut out, c, plain(at, c) && !(c == '%' && starts_escape(&target[at..])));
    }
    out
}

fn push(out: &mut String, c: char, plain: bool) {
    if plain {
        out.push(c);
        return;
    }
    let mut buffer = [0; 4];
    for byte in c.encode_utf8(&mut buffer).bytes() {
        out.push_str(&format!("%{byte:02X}"));
    }
}

/// `%E8` 这样编码过的非 ASCII 字符。`%20` 不算，那只是不得不编码。
fn has_encoded_letters(raw: &str) -> bool {
    raw.match_indices('%').any(|(at, _)| starts_escape(&raw[at..]) && raw.as_bytes()[at + 1] >= b'8')
}

fn starts_escape(text: &str) -> bool {
    text.as_bytes().get(1..3).is_some_and(|hex| hex.iter().all(u8::is_ascii_hexdigit))
}

/// 直接写会被读成实体的 `&…;`。
fn starts_entity(text: &str) -> bool {
    let name = text[1..].trim_start_matches(|c: char| c == '#' || c.is_ascii_alphanumeric());
    name.len() < text.len() - 1 && name.starts_with(';')
}

/// 括号成对、嵌套不太深时才能直接写在 `(…)` 里。
fn brackets_match(target: &str) -> bool {
    let mut depth = 0usize;
    for byte in target.bytes() {
        match byte {
            b'(' if depth == 30 => return false,
            b'(' => depth += 1,
            b')' if depth == 0 => return false,
            b')' => depth -= 1,
            _ => {}
        }
    }
    depth == 0
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 把 `text` 里第一个链接的目标换成 `to`，返回替换进去的那几个字。
    fn write(text: &str, to: &str) -> String {
        let links = analyze(text).links;
        let edits = retarget(text, &links, &HashMap::from([(links[0].target_span, to.to_owned())])).unwrap();
        assert_eq!((edits.len(), edits[0].span), (1, links[0].target_span));
        edits[0].text.clone()
    }

    #[test]
    fn 照原来的写法编码() {
        assert_eq!(write("[x](tea.md)", "茶 经.md"), "茶%20经.md");
        assert_eq!(write("[x](%E8%8C%B6.md#a)", "水 a.md"), "%E6%B0%B4%20a.md");
        assert_eq!(write("[x](茶%20经.md)", "水 经.md"), "水%20经.md");
        assert_eq!(write("[x](<茶 经.md>)", "水 经.md"), "水 经.md");
        assert_eq!(write("[x](<茶%20经.md>)", "水 经.md"), "水%20经.md");
        assert_eq!(write("[x][r]\n\n[r]: <a b.md> '题'", "c d.md"), "c d.md");
    }

    #[test]
    fn 会读错的字符都编码() {
        for (to, want) in [
            ("a#b?.md", "a%23b%3F.md"),
            ("100%.md", "100%.md"),
            ("100%25.md", "100%2525.md"),
            ("a(b).md", "a(b).md"),
            ("a(b.md", "a%28b.md"),
            (")a(.md", "%29a%28.md"),
            ("a&copy;b.md", "a&amp;copy;b.md"),
            ("AT&T.md", "AT&T.md"),
            ("a`b$c|d.md", "a%60b%24c%7Cd.md"),
            ("https://a.com/x?y=1&z=茶", "https://a.com/x?y=1&z=茶"),
        ] {
            assert_eq!(write("[x](y.md)", to), want);
        }
    }

    #[test]
    fn 换成网址时原来的标题不留() {
        let write = |text: &str, to: &str| {
            let links = analyze(text).links;
            let edits = retarget(text, &links, &HashMap::from([(links[0].target_span, to.to_owned())])).unwrap();
            apply(text, &edits).unwrap()
        };
        let url = "https://a.com/x#top";
        assert_eq!(write("[x](茶.md#源 '题') y", url), "[x](https://a.com/x#top '题') y");
        assert_eq!(write("[x](<茶 经.md?a#源 流>) y", url), "[x](<https://a.com/x#top>) y");
        assert_eq!(write("[[茶#源|x]] y", url), "[[https://a.com/x#top|x]] y");
        assert_eq!(write("[[茶#源]] y", "https://a.com"), "[[https://a.com]] y");
        assert_eq!(write("<a href=\"茶.md#源\">x</a>", url), "<a href=\"https://a.com/x#top\">x</a>");
        assert_eq!(write("[x](茶.md)", url), "[x](https://a.com/x#top)");
    }

    #[test]
    fn 双链里尽量直接写() {
        assert_eq!(write("[[a#b|c]]", "茶 100%25 (1)"), "茶 100%25 (1)");
        assert_eq!(write("[[a]]", "C# 100%25"), "C%23 100%2525");
        assert_eq!(write("[[a]]", "a|b [c] "), "a%7Cb %5Bc%5D%20");
    }

    #[test]
    fn 会和前文配成一对的才全部编码() {
        assert_eq!(write("[[x]] $", "US$ (1)"), "US$ (1)");
        assert_eq!(write("cost $5, see [[x]]", "US$ (1)"), "US%24%20%281%29");
        assert_eq!(write("a ` b [[x]]", "a`b/茶.md"), "a%60b/茶.md");
    }

    #[test]
    fn 标签和网址里的写法() {
        assert_eq!(write("<img src='a.png'>", "it's \"a\".png"), "it%27s%20%22a%22.png");
        assert_eq!(write("<a href=x.md>", "a b>.md"), "a%20b%3E.md");
        assert_eq!(write("<https://a.com/x>", "https://b.com/茶 y"), "https://b.com/%E8%8C%B6%20y");
        assert_eq!(write("见 https://a.com/x，好", "https://b.com/茶"), "https://b.com/%E8%8C%B6");
    }
}
