//! 冒号后面那一段怎么读。

use super::scalar::{self, Quote};
use super::{Entry, Head, Item, Line, Shape};
use crate::{Span, Value};

/// 读出来的值，还没拼上键。
struct Read {
    value: Value,
    shape: Shape,
    span: Span,
    items: Vec<Item>,
}

pub(super) fn read(text: &str, head: &Head<'_>, more: &[Line<'_>], next: usize) -> Entry {
    let line_end = head.line.end();
    let inline = &text[head.after..line_end];
    let start = line_end - inline.trim_start().len();
    let last = more.last().map_or(line_end, |line| line.start + line.text.trim_end().len());
    let read = read_inline(text, start, line_end, more)
        .unwrap_or_else(|| raw(text, Span::new(if is_empty(inline) { more_start(more, start) } else { start }, last)));
    // 空值的位置放在冒号后面，补值时好加空格。
    let span = if read.shape == Shape::Empty { Span::new(head.after, head.after) } else { read.span };
    Entry {
        key: head.key.clone(),
        value: read.value,
        shape: read.shape,
        span: Span::new(head.line.start, span.end),
        after_colon: head.after,
        value_span: span,
        items: read.items,
        lines: Span::new(head.line.start, next),
    }
}

fn is_empty(inline: &str) -> bool {
    let inline = inline.trim_start();
    inline.is_empty() || inline.starts_with('#')
}

fn more_start(more: &[Line<'_>], fallback: usize) -> usize {
    more.iter().find(|line| !line.is_blank()).map_or(fallback, |line| line.start)
}

fn raw(text: &str, span: Span) -> Read {
    Read { value: Value::Raw { raw: span.of(text).to_owned() }, shape: Shape::Other, span, items: Vec::new() }
}

/// 看不懂时是 `None`，由外面原样留着。
fn read_inline(text: &str, start: usize, line_end: usize, more: &[Line<'_>]) -> Option<Read> {
    let inline = &text[start..line_end];
    if is_empty(inline) {
        if more.is_empty() {
            let span = Span::new(start, start);
            return Some(Read { value: Value::Text(String::new()), shape: Shape::Empty, span, items: Vec::new() });
        }
        return block_list(text, more);
    }
    match inline.as_bytes()[0] {
        b'"' | b'\'' => single_line(text, start, line_end).filter(|_| more.is_empty()),
        b'[' => flow_list(text, start, more.last().map_or(line_end, Line::end)),
        b'|' | b'>' => block_text(inline, start, more),
        b'{' | b'&' | b'*' | b'!' | b'%' | b'@' | b'`' => None,
        b'-' if inline.len() == 1 || inline.starts_with("- ") => None,
        _ if more.is_empty() => single_line(text, start, line_end),
        _ => folded_plain(text, start, line_end, more),
    }
}

/// 一行里写完的文字、数字、布尔。
fn single_line(text: &str, start: usize, line_end: usize) -> Option<Read> {
    let item = read_scalar(text, start, line_end)?;
    let quote = quote_of(text, &item);
    let value = if quote == Quote::None { scalar::typed(&item.text) } else { Value::Text(item.text) };
    Some(Read { value, shape: Shape::Scalar(quote), span: item.span, items: Vec::new() })
}

fn quote_of(text: &str, item: &Item) -> Quote {
    match text.as_bytes().get(item.span.start) {
        Some(b'"') if item.span != item.inner => Quote::Double,
        Some(b'\'') if item.span != item.inner => Quote::Single,
        _ => Quote::None,
    }
}

/// 从 `start` 到行尾的一个标量，去掉行尾注释。
fn read_scalar(text: &str, start: usize, end: usize) -> Option<Item> {
    let source = &text[start..end];
    if source.starts_with(['"', '\'']) {
        let (value, len, _) = scalar::unquote(source)?;
        let rest = source[len..].trim_start();
        let clean = rest.is_empty() || (rest.starts_with('#') && rest.len() < source.len() - len);
        return clean.then(|| quoted_item(value, start, len));
    }
    let comment = source.match_indices('#').find(|&(at, _)| source[..at].ends_with([' ', '\t']));
    let plain = source[..comment.map_or(source.len(), |(at, _)| at)].trim_end();
    let span = Span::new(start, start + plain.len());
    Some(Item { text: plain.to_owned(), span, inner: span })
}

fn quoted_item(text: String, start: usize, len: usize) -> Item {
    Item { text, span: Span::new(start, start + len), inner: Span::new(start + 1, start + len - 1) }
}

/// `[a, "b", c]`，可以跨行。里面再套列表或映射的不读。
fn flow_list(text: &str, start: usize, limit: usize) -> Option<Read> {
    let mut items = Vec::new();
    let mut at = start + 1;
    let end = loop {
        at += text[at..limit].len() - text[at..limit].trim_start().len();
        let rest = &text[at..limit];
        match rest.as_bytes().first()? {
            b']' => break at + 1,
            b',' => at += 1,
            b'[' | b'{' | b'&' | b'*' | b'!' => return None,
            b'"' | b'\'' => {
                let (value, len, _) = scalar::unquote(rest)?;
                items.push(quoted_item(value, at, len));
                at += len;
            }
            _ => {
                let plain = rest[..rest.find([',', ']'])?].trim_end();
                if plain.contains(": ") || plain.ends_with(':') || plain.contains(['\n', '\r']) {
                    return None;
                }
                let span = Span::new(at, at + plain.len());
                items.push(Item { text: plain.to_owned(), span, inner: span });
                at += plain.len();
            }
        }
    };
    // 后面只能是注释。还有别的内容就是没写对，整个原样留着。
    let is_comment = |line: &str| line.trim().is_empty() || line.trim_start().starts_with('#');
    text[end..limit].split(['\n', '\r']).all(is_comment).then(|| list(items, Shape::FlowList, Span::new(start, end)))
}

fn list(items: Vec<Item>, shape: Shape, span: Span) -> Read {
    let value = Value::List(items.iter().map(|item| item.text.clone()).collect());
    Read { value, shape, span, items }
}

/// 每项一行。缩进要一致，每项只能是一个标量，否则不读。
fn block_list(text: &str, more: &[Line<'_>]) -> Option<Read> {
    let mut items: Vec<Item> = Vec::new();
    let mut indent = None;
    for line in more.iter().filter(|line| !line.is_blank()) {
        let body = line.text.trim_start_matches(' ');
        if body.starts_with('#') {
            continue;
        }
        let width = line.text.len() - body.len();
        if *indent.get_or_insert(width) != width {
            return None;
        }
        let rest = body.strip_prefix('-')?;
        if !rest.is_empty() && !rest.starts_with([' ', '\t']) {
            return None;
        }
        let start = line.end() - rest.trim_start().len();
        let item = read_scalar(text, start, line.end())?;
        let bare = item.span == item.inner;
        // `- # 说明` 整个是注释；`- #茶` 不合 YAML，但很多人这样写标签，当文字。
        let item = if bare && (item.text == "#" || item.text.starts_with("# ")) { empty_item(start) } else { item };
        let nested = item.text.starts_with(['[', '{', '&', '*', '!', '|', '>']) || item.text.starts_with("- ");
        if bare && (nested || item.text.contains(": ") || item.text.ends_with(':')) {
            return None;
        }
        items.push(item);
    }
    let span = Span::new(more_start(more, 0), items.last()?.span.end);
    Some(list(items, Shape::BlockList { indent: indent.unwrap_or(0) }, span))
}

fn empty_item(at: usize) -> Item {
    Item { text: String::new(), span: Span::new(at, at), inner: Span::new(at, at) }
}

/// `|` 保留换行，`>` 把连着的行接起来。结尾的空行不要。
fn block_text(header: &str, start: usize, more: &[Line<'_>]) -> Option<Read> {
    let marks = header[1..].split([' ', '\t']).next().unwrap_or_default();
    let valid = marks.len() <= 2 && marks.bytes().all(|b| matches!(b, b'+' | b'-' | b'1'..=b'9'));
    let rest = header[1 + marks.len()..].trim_start();
    if !valid || !(rest.is_empty() || rest.starts_with('#')) || more.is_empty() {
        return None;
    }
    let indent_of = |line: &Line<'_>| line.text.len() - line.text.trim_start_matches(' ').len();
    let explicit = marks.bytes().find(u8::is_ascii_digit).map(|b| usize::from(b - b'0'));
    let indent = explicit.or_else(|| more.iter().find(|l| !l.is_blank()).map(indent_of))?;
    let lines = more.iter().map(|line| line.text.get(indent.min(indent_of(line))..).unwrap_or_default());
    let content = if header.starts_with('|') { lines.collect::<Vec<_>>().join("\n") } else { fold(lines) };
    let last = more.last()?;
    Some(Read {
        value: Value::Text(content.trim_end().to_owned()),
        shape: Shape::Other,
        span: Span::new(start, last.start + last.text.trim_end().len()),
        items: Vec::new(),
    })
}

/// 没有引号、直接折到下一行的文字。
fn folded_plain(text: &str, start: usize, line_end: usize, more: &[Line<'_>]) -> Option<Read> {
    let first = text[start..line_end].trim_end();
    if first.contains(" #") {
        return None;
    }
    let content = fold(std::iter::once(first).chain(more.iter().map(|line| line.text.trim())));
    let last = more.last()?;
    let span = Span::new(start, last.start + last.text.trim_end().len());
    Some(Read { value: Value::Text(content), shape: Shape::Other, span, items: Vec::new() })
}

fn fold<'a>(lines: impl Iterator<Item = &'a str>) -> String {
    let mut out = String::new();
    for line in lines {
        if line.trim().is_empty() {
            out.push('\n');
            continue;
        }
        if !out.is_empty() && !out.ends_with('\n') {
            out.push(' ');
        }
        out.push_str(line.trim_end());
    }
    out
}
