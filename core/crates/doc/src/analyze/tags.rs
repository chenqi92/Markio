//! 正文里的 `#标签`。
//!
//! 只在普通文字里找。代码、公式、网址、HTML、转义过的井号在语法树里是别的节点，
//! 到不了这里。

use finl_unicode::categories::CharacterCategories;

use crate::{Span, Tag};

/// `span` 是一段连续的普通文字，`source` 是整篇，前一个字要到整篇里看。
pub(crate) fn scan(source: &str, span: Span, found: &mut Vec<Tag>) {
    let text = span.of(source);
    let mut from = 0;
    while let Some(hash) = text[from..].find('#').map(|at| from + at) {
        from = hash + 1;
        let start = span.start + hash;
        if !may_start(&source[..start]) {
            continue;
        }
        let name = tag_name(&text[hash + 1..]);
        // 没有一个字的，例如 `#___`，多半是留着填的空。
        if !name.contains(char::is_alphabetic) || starts_with_number(name) || is_color(name) {
            continue;
        }
        from += name.len();
        found.push(Tag { name: name.to_owned(), span: Span::new(start, start + 1 + name.len()) });
    }
}

/// 属性里写的标签：去掉可能带着的井号和多余的斜杠。
pub(crate) fn normalize(text: &str) -> Option<String> {
    let name = text.trim().trim_start_matches('#').trim_matches('/').trim();
    (!name.is_empty()).then(|| name.to_owned())
}

/// 标签前面得是空白、标点或行首。跟在字、数字、`/`、`=`、`&` 后面的井号多半是
/// 网址锚点、颜色、编号或实体的一部分，`{#…}` 是别的软件给标题指定锚点的写法。
fn may_start(before: &str) -> bool {
    let Some(last) = before.chars().next_back() else { return true };
    if last.is_ascii_punctuation() {
        // `==#标签==` 是高亮里的标签，单个等号是 `color=#…`。
        return "([<>\"',;:!|*_~`)]}".contains(last) || before.ends_with("==");
    }
    !last.is_alphanumeric() && !last.is_mark()
}

/// 能写进标签的有字母（含汉字）、附标、数字、`_`、`-`，以及分层级的 `/`。
fn tag_name(text: &str) -> &str {
    let mut end = 0;
    let mut after_slash = true;
    for (at, c) in text.char_indices() {
        let allowed = c.is_alphanumeric() || c.is_mark() || matches!(c, '_' | '-') || (c == '/' && !after_slash);
        if !allowed {
            break;
        }
        after_slash = c == '/';
        end = at + c.len_utf8();
    }
    text[..end].trim_end_matches(['/', '-'])
}

/// `#123` 是编号。以数字开头的都不算，`#3号楼`、`#5条` 才不会混进标签里。
fn starts_with_number(name: &str) -> bool {
    name.starts_with(char::is_numeric)
}

/// `#fff`、`#ff8800`、带透明度的 4 位和 8 位。
fn is_color(name: &str) -> bool {
    matches!(name.len(), 3 | 4 | 6 | 8) && name.bytes().all(|b| b.is_ascii_hexdigit())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tags(text: &str) -> Vec<String> {
        let mut found = Vec::new();
        scan(text, Span::new(0, text.len()), &mut found);
        for tag in &found {
            assert_eq!(tag.span.of(text), format!("#{}", tag.name), "位置切出来正好是井号加名字");
        }
        found.into_iter().map(|tag| tag.name).collect()
    }

    #[test]
    fn 认得出的写法() {
        assert_eq!(tags("#茶 和 #读书/唐代 以及 #todo-list、#a_b"), ["茶", "读书/唐代", "todo-list", "a_b"]);
        assert_eq!(tags("（#括号里）“#引号里”，#逗号后。#句号后"), ["括号里", "引号里", "逗号后", "句号后"]);
        assert_eq!(tags("#话题# 后面"), ["话题"]);
        assert_eq!(tags("**#粗** ==#亮=="), ["粗", "亮"]);
        assert_eq!(tags("#v1.0"), ["v1"], "点不能写进标签");
        assert_eq!(tags("#tháng_12 #ไทย"), ["tháng_12", "ไทย"]);
    }

    #[test]
    fn 层级的边角() {
        assert_eq!(tags("#读书/ #读书//唐代 #/x #读书- #a/-"), ["读书", "读书", "读书", "a"]);
    }

    #[test]
    fn 不算标签的() {
        for text in [
            "#123",
            "#3号楼",
            "#fff",
            "#FF8800",
            "#ff8800cc",
            "#abcd",
            "C#",
            "茶#水",
            "a#b",
            "/#x",
            "?a=#x",
            "&#x41;",
            "##标题",
            "# 标题",
            "#",
            "#！",
            "#-",
            "a.#b",
            "\\#x",
            "标题 {#id}",
            "#___",
            "#_1",
        ] {
            assert!(tags(text).is_empty(), "{text} 不该有标签");
        }
        assert_eq!(tags("#fffff #abcde"), ["fffff", "abcde"], "5 位不是颜色");
    }

    #[test]
    fn 属性里的写法() {
        assert_eq!(normalize(" #读书/唐代/ ").as_deref(), Some("读书/唐代"));
        assert_eq!(normalize("machine learning").as_deref(), Some("machine learning"));
        assert_eq!((normalize("#"), normalize(" ")), (None, None));
    }
}
