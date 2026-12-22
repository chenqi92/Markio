//! 找出解析器认错、需要遮住重来的地方。
//!
//! 每条规则都只看原文里那一小段，不改别处。规则写在这里，不散在分析和渲染里，
//! 所以搜索、反向链接、发布页看到的是同一种结果。

use comrak::nodes::{Node, NodeValue};

use super::lines::Lines;
use super::mask::{Mask, MaskKind};
use super::url::{bare_url_len, next_plain_url};
use super::wiki;
use crate::Span;
use crate::chars::{is_cjk_punctuation, is_han_or_kana, is_hangul};

/// 判断高亮有没有在网址前面开始时，最多往前看多少字节。
const LOOK_BACK: usize = 256;

pub(crate) fn find(root: Node<'_>, text: &str, lines: &Lines<'_>) -> Vec<Mask> {
    let mut found = Vec::new();
    for node in root.descendants() {
        let data = node.data();
        let mut check = |rule: fn(&str, Span, &mut Vec<Mask>)| rule(text, lines.span(data.sourcepos), &mut found);
        match &data.value {
            NodeValue::Link(_) => check(bare_url),
            NodeValue::Math(math) if math.dollar_math && !math.display_math => check(money),
            NodeValue::MathBlock(block) if !block.closed => check(open_math_block),
            NodeValue::Strikethrough(_) => check(range_tilde),
            NodeValue::Highlight => check(comparison),
            NodeValue::WikiLink(_) => check(broken_wiki_link),
            NodeValue::CalloutTitle if node.first_child().is_some_and(is_indented_code) => check(indented_title),
            NodeValue::Text(t) if t.contains("[[") => check(extra_pipes),
            _ => {}
        }
    }
    found
}

fn is_indented_code(node: Node<'_>) -> bool {
    matches!(&node.data().value, NodeValue::CodeBlock(block) if !block.fenced)
}

/// `> [!note]     标题`：标题前面空得多不是代码。遮住第一个空格，这一行就是普通文字了。
fn indented_title(text: &str, span: Span, found: &mut Vec<Mask>) {
    if span.of(text).starts_with([' ', '\t']) {
        found.push(literal(span.start, 1));
    }
}

fn literal(start: usize, len: usize) -> Mask {
    Mask { span: Span::new(start, start + len), kind: MaskKind::Literal }
}

/// 裸网址把后面的中文也算进去了。
fn bare_url(text: &str, span: Span, found: &mut Vec<Mask>) {
    let mut at = span.start;
    while let Some(rest) = text.get(at..span.end) {
        // 方括号和尖括号的写法边界明确，不会多算；邮箱只认 ASCII，也不会。
        let Some(mut len) = bare_url_len(rest) else { return };
        if rest[..len].ends_with("==") && inside_highlight(text, at) {
            len -= 2;
        }
        if at == span.start && len == rest.len() {
            return;
        }
        found.push(Mask { span: Span::new(at, at + len), kind: MaskKind::Url });
        let Some(gap) = next_plain_url(&rest[len..]) else { return };
        at += len + gap;
    }
}

/// `==见 https://a.com==`：结尾的等号是高亮的，不是网址的。
fn inside_highlight(text: &str, at: usize) -> bool {
    let from = crate::chars::floor_boundary(text, at.saturating_sub(LOOK_BACK));
    let before = text[from..at].rsplit(['\n', '\r']).next().unwrap_or_default();
    before.matches("==").count() % 2 == 1
}

/// “$5，比 US$ 便宜”不是公式。只遮前一个 `$`，后一个可能是真公式的开头。
fn money(text: &str, span: Span, found: &mut Vec<Mask>) {
    if text[span.start..].starts_with('$') && is_prose(span.of(text).trim_matches('$')) {
        found.push(literal(span.start, 1));
    }
}

/// 两个 `$` 之间的是不是一句普通的话。
///
/// 有任何 TeX 记号就当公式；没有记号而夹着中文标点，或者以数字开头又含汉字的，
/// 当普通文字。`$速度$`、`$10 km$` 这类拿不准的仍算公式。
fn is_prose(content: &str) -> bool {
    // `\$5` 写的就是钱，不是 TeX 命令。
    let content = content.replace("\\$", "");
    if content.contains(['\\', '^', '_', '=', '{', '}', '<', '>']) {
        return false;
    }
    let starts_with_number = content.starts_with(|c: char| c.is_ascii_digit());
    let is_word = |c: char| is_han_or_kana(c) || is_hangul(c);
    content.contains(is_cjk_punctuation) || (starts_with_number && content.contains(is_word))
}

/// 没有结尾的 `$$` 会把后面整篇都吞进公式，正在输入时尤其明显。当普通文字。
fn open_math_block(text: &str, span: Span, found: &mut Vec<Mask>) {
    if text[span.start..].starts_with("$$") {
        found.push(literal(span.start, 2));
    }
}

/// “3~5 天，8~10 天”是范围，不是删除线。GFM 允许单个波浪线，所以只在它前面
/// 紧挨着字或数字时才否掉，`~删掉~` 仍然有效。
fn range_tilde(text: &str, span: Span, found: &mut Vec<Mask>) {
    let source = span.of(text);
    if source.starts_with("~~") || !source.starts_with('~') || !follows_word(text, span.start) {
        return;
    }
    found.push(literal(span.start, 1));
    let close = span.end - 1;
    if close > span.start && follows_word(text, close) && precedes(text, span.end, char::is_alphanumeric) {
        found.push(literal(close, 1));
    }
}

/// “x==1 且 y==2”是比较，不是高亮。两边都是英文或数字才否掉，
/// “这是==重点==内容”照常高亮。
fn comparison(text: &str, span: Span, found: &mut Vec<Mask>) {
    let between_ascii = |at: usize| {
        text[..at].ends_with(|c: char| c.is_ascii_alphanumeric())
            && precedes(text, at + 2, |c| c.is_ascii_alphanumeric())
    };
    if span.len() < 4 || !between_ascii(span.start) {
        return;
    }
    found.push(literal(span.start, 2));
    if between_ascii(span.end - 2) {
        found.push(literal(span.end - 2, 2));
    }
}

/// 跨行的、里面是空的，都不是双链。
fn broken_wiki_link(text: &str, span: Span, found: &mut Vec<Mask>) {
    if wiki::parse(span.of(text)).is_none() {
        let bang = usize::from(text[span.start..].starts_with('!'));
        found.push(literal(span.start + bang, 2));
    }
}

/// `![[图.png|说明|300]]`：解析器只许有一条竖线，把后面的遮住。
fn extra_pipes(text: &str, span: Span, found: &mut Vec<Mask>) {
    let source = span.of(text);
    let mut from = 0;
    while let Some(open) = source[from..].find("[[").map(|at| from + at) {
        let Some(len) = source[open..].find("]]").map(|at| at + 2) else { return };
        // `[[a [[b|c|d]]`：以离结尾最近的开头为准。
        let open = source[..open + len].rfind("[[").unwrap_or(open);
        let end = source[open..].find("]]").map_or(source.len(), |at| open + at + 2);
        let link = &source[open..end];
        if wiki::parse(link).is_some() {
            let pipes = link.match_indices('|').skip(1);
            found.extend(pipes.map(|(at, _)| literal(span.start + open + at, 1)));
        }
        from = end;
    }
}

fn follows_word(text: &str, at: usize) -> bool {
    text[..at].ends_with(char::is_alphanumeric)
}

fn precedes(text: &str, at: usize, class: impl Fn(char) -> bool) -> bool {
    text.get(at..).is_some_and(|rest| rest.starts_with(class))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 钱和公式分得开() {
        for prose in ["5 和 10", "5，比 US", "10，", "，约 3", "3~5 元一两", r"4；\$5 和 \$10；5"] {
            assert!(is_prose(prose), "{prose}");
        }
        for math in ["x", "10 km", "速度", r"v_{平均}", "x=5，y=6", r"\text{当 }x，y", "a<b，c", "5 + 3", r"\$5"]
        {
            assert!(!is_prose(math), "{math}");
        }
    }

    #[test]
    fn 多出来的竖线() {
        let hidden = |text: &str| {
            let mut found = Vec::new();
            extra_pipes(text, Span::new(0, text.len()), &mut found);
            let mut shown = text.to_owned();
            found.iter().for_each(|m| shown.replace_range(m.span.start..m.span.end, "."));
            shown
        };
        assert_eq!(hidden("![[a.png|b|300]]"), "![[a.png|b.300]]");
        assert_eq!(hidden("[[a|b|c]] 和 [[x [[d|e|f|g]]"), "[[a|b.c]] 和 [[x [[d|e.f.g]]");
        assert_eq!(hidden("[[a|b]] [[|]] [[a|b|c"), "[[a|b]] [[|]] [[a|b|c");
    }
}
