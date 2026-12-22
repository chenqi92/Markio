//! 裸网址到哪里为止，以及一个目标是不是站外地址。

use crate::chars::{is_cjk_punctuation, is_han_or_kana, is_hangul};

const SCHEMES: &[&str] = &["https://", "http://", "ftp://"];

/// 解析器只在空格处结束裸网址，中文后面不打空格，会把整句话都算进去。
///
/// 规则：遇到汉字、假名、韩文或中文标点就结束。标准里网址本来只有 ASCII，浏览器
/// 复制出来的也是编码过的；要写带中文的网址，用 `<…>` 或 `[](…)`。只有域名本身
/// 就是中文时例外，那时到中文标点才结束。
///
/// `text` 从网址开头算起，返回它的长度；一个字都不剩时是 `None`。
pub(crate) fn bare_url_len(text: &str) -> Option<usize> {
    let head = SCHEMES.iter().copied().chain(["www."]).find(|s| starts_with(text, s))?.len();
    let native_host = text.get(head..)?.chars().next().is_some_and(is_native_letter);
    let stops = |c: char| c.is_whitespace() || is_cjk_punctuation(c) || (!native_host && is_native_letter(c));
    let end = text.char_indices().skip_while(|&(at, _)| at < head).find(|&(_, c)| stops(c));
    let len = trim_tail(&text[..end.map_or(text.len(), |(at, _)| at)]);
    (len > head).then_some(len)
}

/// 后面紧接着的文字里还有没有网址，中间只能隔着普通文字。
///
/// 只是为了少解析几遍；隔着标记字符时宁可不找，留给下一遍按正常规则认。
pub(crate) fn next_plain_url(text: &str) -> Option<usize> {
    // 先找 `://`：找三个协议名要各扫到底，一长串网址时会越来越慢。
    let (colon, name) = text.match_indices("://").find_map(|(at, _)| {
        let name = ["https", "http", "ftp"].into_iter().find(|name| text[..at].ends_with(name))?;
        Some((at, name))
    })?;
    let at = colon - name.len();
    let plain = |b: u8| !b.is_ascii_punctuation() || matches!(b, b',' | b'.' | b';' | b':' | b'"' | b'\'');
    text.as_bytes()[..at].iter().all(|&b| plain(b)).then_some(at)
}

/// 有协议名，或者以 `//` 开头：这样的地址不归链接解析规则管。
pub(crate) fn has_scheme(url: &str) -> bool {
    url.starts_with("//") || scheme(url).is_some()
}

/// `https://…` 这样写全了的网址。双链里写的是名字，`note:1` 不能算。
pub(crate) fn is_full(url: &str) -> bool {
    scheme(url).is_some_and(|name| url[name.len()..].starts_with("://"))
}

/// 协议名。只有一个字母的不算，那多半是 Windows 的盘符。
pub(crate) fn scheme(url: &str) -> Option<&str> {
    let name = &url[..url.find(':')?];
    let mut bytes = name.bytes();
    let ok = bytes.next().is_some_and(|b| b.is_ascii_alphabetic())
        && bytes.all(|b| b.is_ascii_alphanumeric() || matches!(b, b'+' | b'-' | b'.'));
    (ok && name.len() > 1).then_some(name)
}

fn starts_with(text: &str, prefix: &str) -> bool {
    text.as_bytes().get(..prefix.len()).is_some_and(|head| head.eq_ignore_ascii_case(prefix.as_bytes()))
}

fn is_native_letter(c: char) -> bool {
    is_han_or_kana(c)
        || is_hangul(c)
        || matches!(c, '\u{FF10}'..='\u{FF19}' | '\u{FF21}'..='\u{FF3A}' | '\u{FF41}'..='\u{FF5A}')
}

/// 结尾的标点不算网址，规则照 GFM：句末标点去掉，多出来的右括号去掉，
/// 像 `&amp;` 这样的整个去掉。
fn trim_tail(url: &str) -> usize {
    let bytes = url.as_bytes();
    let opened = bytes.iter().filter(|&&b| b == b'(').count();
    let mut closed = bytes.iter().filter(|&&b| b == b')').count();
    let mut end = bytes.len();
    while let Some(&last) = bytes[..end].last() {
        match last {
            b'?' | b'!' | b'.' | b',' | b':' | b'*' | b'_' | b'~' | b'\'' | b'"' => end -= 1,
            b')' if closed > opened => {
                closed -= 1;
                end -= 1;
            }
            b';' => match entity_start(&bytes[..end]) {
                Some(start) => end = start,
                None => break,
            },
            _ => break,
        }
    }
    end
}

fn entity_start(bytes: &[u8]) -> Option<usize> {
    let name = bytes[..bytes.len() - 1].iter().rev().take_while(|b| b.is_ascii_alphanumeric()).count();
    let start = bytes.len().checked_sub(name + 2)?;
    (name > 0 && bytes[start] == b'&').then_some(start)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn bare(text: &str) -> &str {
        bare_url_len(text).map_or("", |len| &text[..len])
    }

    #[test]
    fn 中文前面就结束() {
        for (text, want) in [
            ("https://example.com，**重点**", "https://example.com"),
            ("https://example.com/a查看", "https://example.com/a"),
            ("https://example.com。", "https://example.com"),
            ("https://example.com/b)。", "https://example.com/b"),
            ("https://a.com/x(y)，z", "https://a.com/x(y)"),
            ("https://a.com/**重点", "https://a.com/"),
            ("www.example.com、", "www.example.com"),
            ("https://a.com/a?x=1&amp;、", "https://a.com/a?x=1"),
            ("HTTPS://A.com…", "HTTPS://A.com"),
            ("https://a.com에서", "https://a.com"),
            ("https://de.wikipedia.org/wiki/Käse ist", "https://de.wikipedia.org/wiki/Käse"),
        ] {
            assert_eq!(bare(text), want, "{text}");
        }
    }

    #[test]
    fn 中文域名到标点为止() {
        assert_eq!(bare("https://例子.中国/路径，后面"), "https://例子.中国/路径");
        assert_eq!(bare("https://，后面"), "");
        assert_eq!(bare("https://"), "");
    }

    #[test]
    fn 后面的网址隔着标记就不找() {
        assert_eq!(next_plain_url("、https://b.com"), Some("、".len()));
        assert_eq!(next_plain_url("，见 [x](https://b.com)"), None);
        assert_eq!(next_plain_url("，没有了"), None);
    }

    #[test]
    fn 协议名() {
        assert_eq!(scheme("https://a"), Some("https"));
        assert_eq!(scheme("mailto:a@b"), Some("mailto"));
        for none in ["C:/a.md", "茶:经", "a/b:c", "图 1: x.md", ":x", "a"] {
            assert_eq!(scheme(none), None, "{none}");
        }
        assert!(has_scheme("//cdn.example.com/a.js") && !has_scheme("/a.md"));
        assert!(is_full("https://a") && !is_full("note:1") && !is_full("a#://b"));
    }

    #[test]
    fn 很长的结尾不会越来越慢() {
        let url = format!("https://a.com/{}", ")".repeat(200_000));
        assert_eq!(bare_url_len(&url), Some("https://a.com/".len()));
        let entities = format!("https://a.com/{}", "&amp;".repeat(50_000));
        assert_eq!(bare_url_len(&entities), Some("https://a.com/".len()));
    }
}
