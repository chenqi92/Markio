//! 文档开头的 YAML 属性。
//!
//! 只解释常用的写法：文字、数字、布尔、列表、多行文字。嵌套的、带锚点的等等一律
//! 原样留成 `Raw`，不丢也不改。每个值都记着自己在原文里的位置，编辑时只换那一段。

pub(crate) mod scalar;
mod value;

use crate::syntax::fence::credential_opener;
use crate::{Field, FrontMatter, Span, Value};
use scalar::Quote;

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Front {
    /// 含上下两条 `---`，不含最后的换行。
    pub span: Span,
    /// 结束那条 `---` 的行首，新字段加在这里。
    pub close: usize,
    /// 正文从哪里开始。
    pub body: usize,
    pub entries: Vec<Entry>,
    /// 字段以外还有注释或看不懂的行。
    pub has_other_lines: bool,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Entry {
    pub key: String,
    pub value: Value,
    pub shape: Shape,
    /// 从键名到值的末尾。
    pub span: Span,
    /// 冒号后面那个位置。
    pub after_colon: usize,
    /// 只有值。空着的时候是冒号后面那个位置。
    pub value_span: Span,
    /// 列表的每一项。
    pub items: Vec<Item>,
    /// 占的整行，含最后的换行。
    pub lines: Span,
}

/// 值是怎么写的，改的时候照着写。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Shape {
    Empty,
    Scalar(Quote),
    /// `[a, b]`
    FlowList,
    /// 每项一行，`- ` 前面空几格。
    BlockList {
        indent: usize,
    },
    /// 跨行的文字、嵌套和其他写法。
    Other,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Item {
    pub text: String,
    /// 含引号。
    pub span: Span,
    /// 不含引号。
    pub inner: Span,
}

/// 一行的起点和内容，不含换行符。
#[derive(Debug, Clone, Copy)]
struct Line<'a> {
    start: usize,
    text: &'a str,
}

impl Line<'_> {
    fn end(&self) -> usize {
        self.start + self.text.len()
    }

    fn is_blank(&self) -> bool {
        self.text.trim().is_empty()
    }
}

/// 没有属性、没写完、或者两条 `---` 之间不像属性时是 `None`，整篇都是正文。
pub(crate) fn parse(text: &str) -> Option<Front> {
    let start = if text.starts_with('\u{FEFF}') { '\u{FEFF}'.len_utf8() } else { 0 };
    let mut lines = split_lines(text, start);
    let open = lines.next().filter(|line| is_fence(line.text))?;
    let mut inner = Vec::new();
    let close = loop {
        let line = lines.next()?;
        if is_fence(line.text) {
            break line;
        }
        inner.push(line);
    };
    // 开头是分隔线的正文里，两条线之间是普通文字。
    let first = inner.iter().find(|line| !line.is_blank() && !line.text.starts_with('#'));
    if first.is_some_and(|line| split_key(*line).is_none()) {
        return None;
    }
    // 混着账号块的也是正文，当属性读会把密码带进索引。
    if inner.iter().any(|line| credential_opener(line.text).is_some()) {
        return None;
    }
    let (entries, has_other_lines) = read_entries(text, &inner, close.start);
    let body = lines.next().map_or(text.len(), |line| line.start);
    Some(Front { span: Span::new(open.start, close.end()), close: close.start, body, entries, has_other_lines })
}

impl Front {
    pub fn to_public(&self) -> FrontMatter {
        let field = |e: &Entry| Field { key: e.key.clone(), value: e.value.clone(), span: e.span };
        FrontMatter { span: self.span, fields: self.entries.iter().map(field).collect() }
    }

    /// 和 `FrontMatter::get` 一样，重复的键以第一个为准。
    pub fn entry(&self, key: &str) -> Option<&Entry> {
        self.entries.iter().find(|e| e.key == key)
    }

    /// 标签写在 `tags` 或 `tag` 里，可以是列表，也可以是逗号、空格隔开的一行。
    pub fn tags(&self, text: &str) -> Vec<Item> {
        let named = |e: &&Entry| ["tags", "tag"].iter().any(|name| e.key.eq_ignore_ascii_case(name));
        self.entries.iter().filter(named).flat_map(|entry| entry.words(text)).collect()
    }
}

impl Entry {
    fn words(&self, text: &str) -> Vec<Item> {
        if matches!(self.value, Value::List(_)) {
            return self.items.clone();
        }
        let inner = match self.shape {
            Shape::Scalar(Quote::None) => self.value_span,
            Shape::Scalar(_) => Span::new(self.value_span.start + 1, self.value_span.end - 1),
            _ => return Vec::new(),
        };
        let separates = |c: char| c.is_whitespace() || matches!(c, ',' | '，' | '、');
        let mut start = inner.start;
        let mut words = Vec::new();
        for piece in inner.of(text).split_inclusive(separates) {
            let word = piece.trim_end_matches(separates);
            let span = Span::new(start, start + word.len());
            start += piece.len();
            if !word.is_empty() {
                words.push(Item { text: word.to_owned(), span, inner: span });
            }
        }
        words
    }
}

fn is_fence(line: &str) -> bool {
    line.trim_end_matches([' ', '\t']) == "---"
}

fn split_lines(text: &str, start: usize) -> impl Iterator<Item = Line<'_>> {
    let bytes = text.as_bytes();
    let mut at = Some(start);
    std::iter::from_fn(move || {
        let start = at?;
        let len = bytes[start..].iter().position(|b| matches!(b, b'\n' | b'\r'));
        let end = len.map_or(text.len(), |len| start + len);
        at = len.map(|_| end + if bytes[end..].starts_with(b"\r\n") { 2 } else { 1 });
        Some(Line { start, text: &text[start..end] })
    })
}

/// `key:` 后面跟空白或行尾才算；`https://…` 不算。
struct Head<'a> {
    key: String,
    line: Line<'a>,
    /// 冒号之后。
    after: usize,
}

fn split_key(line: Line<'_>) -> Option<Head<'_>> {
    let text = line.text;
    if text.starts_with([' ', '\t', '#', '[', '{']) || text.starts_with("- ") || text == "-" {
        return None;
    }
    let ends_key = |rest: &str| rest.is_empty() || rest.starts_with([' ', '\t']);
    if let Some((key, len, _)) = scalar::unquote(text) {
        let gap = text[len..].len() - text[len..].trim_start().len();
        let after = text[len + gap..].strip_prefix(':').filter(|rest| ends_key(rest))?;
        return Some(Head { key, line, after: line.end() - after.len() });
    }
    let (at, _) = text.match_indices(':').find(|&(at, _)| ends_key(&text[at + 1..]))?;
    let key = text[..at].trim_end();
    (!key.is_empty()).then(|| Head { key: key.to_owned(), line, after: line.start + at + 1 })
}

/// 返回字段，以及有没有字段以外的内容。`end` 是结束那条 `---` 的行首。
fn read_entries(text: &str, lines: &[Line<'_>], end: usize) -> (Vec<Entry>, bool) {
    let mut entries = Vec::new();
    let mut has_other_lines = false;
    let mut at = 0;
    while at < lines.len() {
        let Some(head) = split_key(lines[at]) else {
            has_other_lines |= !lines[at].is_blank();
            at += 1;
            continue;
        };
        let count = 1 + continuation(&head, &lines[at + 1..]);
        let next = lines.get(at + count).map_or(end, |line| line.start);
        entries.push(value::read(text, &head, &lines[at + 1..at + count], next));
        at += count;
    }
    (entries, has_other_lines)
}

/// 后面有几行属于这个字段：缩进的行，以及和键对齐的 `- ` 列表。
fn continuation(head: &Head<'_>, rest: &[Line<'_>]) -> usize {
    let inline = head.line.text[head.after - head.line.start..].trim_start();
    let open = inline.is_empty() || inline.starts_with('#');
    let mut count = 0;
    for (at, line) in rest.iter().enumerate() {
        let is_item = line.text.starts_with("- ") || line.text == "-";
        if line.is_blank() || line.text.starts_with('#') {
            continue;
        }
        if !line.text.starts_with([' ', '\t']) && !(open && is_item) {
            break;
        }
        count = at + 1;
    }
    count
}

#[cfg(test)]
mod tests;
