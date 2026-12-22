//! 从排好的网页里取出可以引用的段落。
//!
//! 段落会变成自动回答里的原话，所以只从公开的网页上取，不从原文取：原文里的注释、属性、账号，
//! 还有内部链接指向哪里，网页上没有，段落里也就不会有。锚点直接用网页上的 `id`，一定跳得到。

use std::collections::HashSet;

use markio_desk::sentences;

use super::html::{Piece, Tag, is_void, pieces, unescape};
use crate::link::{Passage, Section};

/// 一段大约这么多字。太长，回答时不知道该看哪一句；太短，一个问题的字凑不齐。
const LENGTH: usize = 500;
/// 没有标点的一大片最多留这么多，再长就切开。
const LONGEST: usize = 1_000;

/// 读完一页得到的。
#[derive(Debug, Default)]
pub(super) struct Reading {
    pub passages: Vec<Passage>,
    /// 能跳过去的地方。
    pub ids: HashSet<String>,
    /// 第一个大标题，引用和列表里的不算。
    pub title: Option<String>,
}

pub(super) fn read(html: &str) -> Reading {
    let mut walker = Walker::default();
    for piece in pieces(html) {
        match piece {
            Piece::Open(tag) => walker.open(&tag),
            Piece::Close(name) => walker.close(name),
            Piece::Text(text) => walker.text(&unescape(text)),
        }
    }
    walker.finish()
}

/// 自己占一行的标签。表格的格子在同一行里，另外处理。
const LINES: &[&str] = &[
    "address",
    "article",
    "aside",
    "blockquote",
    "br",
    "caption",
    "center",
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
    "tfoot",
    "thead",
    "tr",
    "ul",
];

#[derive(Default)]
struct Walker {
    out: Reading,
    open: Vec<Element>,
    section: Option<Section>,
    line: String,
    /// 同一个小节里攒着的，还没有切成段。
    lines: Vec<String>,
}

struct Element {
    name: String,
    /// 里面的都不要。
    skip: bool,
    pre: bool,
    /// 有锚点的标题。
    anchor: Option<String>,
    /// 引用、列表里的标题只管到它们结束，出来以后回到原来的小节。
    before: Option<Option<Section>>,
}

impl Walker {
    fn open(&mut self, tag: &Tag<'_>) {
        if LINES.contains(&tag.name) {
            self.end_line();
        } else if matches!(tag.name, "td" | "th") && !self.line.is_empty() {
            self.line.truncate(self.line.trim_end().len());
            self.line.push('\t');
        }
        let id = tag.attribute("id");
        self.out.ids.extend(id.as_deref().map(str::to_owned));
        if tag.name == "img" {
            let shown = tag.attribute("alt").unwrap_or_default();
            self.text(&shown);
        }
        if is_void(tag.name) {
            return;
        }
        let is_heading = matches!(tag.name, "h1" | "h2" | "h3" | "h4" | "h5" | "h6");
        // 脚注写在哪一节都有可能，不能算在最后一节头上。
        let is_notes = tag.has_class("mk-footnotes");
        let is_container = matches!(tag.name, "blockquote" | "li") || tag.has_class("mk-callout") || is_notes;
        self.open.push(Element {
            name: tag.name.to_owned(),
            // 脚注的编号会粘在字后面；图表的源码念不通。
            skip: ["mk-footnote-ref", "mk-footnote-back", "mk-diagram"].iter().any(|class| tag.has_class(class)),
            pre: tag.name == "pre",
            anchor: id.filter(|_| is_heading).map(|id| id.into_owned()),
            before: is_container.then(|| self.section.clone()),
        });
        if is_notes {
            self.enter(None);
        }
    }

    fn close(&mut self, name: &str) {
        if !self.open.iter().any(|element| element.name == name) {
            return;
        }
        while let Some(element) = self.open.pop() {
            let done = element.name == name;
            if let Some(anchor) = element.anchor {
                self.heading(&element.name, anchor);
            } else if LINES.contains(&element.name.as_str()) {
                self.end_line();
            }
            if let Some(before) = element.before
                && before != self.section
            {
                self.enter(before);
            }
            if done {
                return;
            }
        }
    }

    fn heading(&mut self, name: &str, anchor: String) {
        let title = std::mem::take(&mut self.line).trim().to_owned();
        if title.is_empty() {
            return;
        }
        let is_top = self.open.iter().all(|element| element.before.is_none());
        if name == "h1" && is_top && self.out.title.is_none() {
            self.out.title = Some(title.clone());
        }
        self.enter(Some(Section { title, anchor }));
    }

    fn text(&mut self, text: &str) {
        if self.open.iter().any(|element| element.skip) {
            return;
        }
        if self.open.iter().any(|element| element.pre) {
            let mut lines = text.split('\n');
            self.line.push_str(lines.next().unwrap_or_default());
            for line in lines {
                self.end_line();
                self.line.push_str(line);
            }
            return;
        }
        // 网页里连着的空白显示出来只有一个。
        for c in text.chars() {
            let c = if c.is_whitespace() { ' ' } else { c };
            if c != ' ' || !(self.line.is_empty() || self.line.ends_with([' ', '\t'])) {
                self.line.push(c);
            }
        }
    }

    fn end_line(&mut self) {
        let line = std::mem::take(&mut self.line);
        if !line.trim().is_empty() {
            self.lines.push(line.trim_end().to_owned());
        }
    }

    /// 换到另一个小节，前面攒着的先切成段。
    fn enter(&mut self, section: Option<Section>) {
        self.end_line();
        let lines = std::mem::take(&mut self.lines);
        for text in pack(&lines) {
            self.out.passages.push(Passage { section: self.section.clone(), text });
        }
        self.section = section;
    }

    fn finish(mut self) -> Reading {
        self.enter(None);
        self.out
    }
}

/// 把一行一行的攒成长短合适的几段。
fn pack(lines: &[String]) -> Vec<String> {
    let mut passages: Vec<String> = vec![];
    let mut length = 0;
    for part in lines.iter().flat_map(|line| split(line)) {
        let count = part.chars().count();
        match passages.last_mut() {
            Some(last) if length + count <= LENGTH => {
                last.push('\n');
                last.push_str(part);
                length += count;
            }
            _ => {
                passages.push(part.to_owned());
                length = count;
            }
        }
    }
    passages
}

/// 太长的一行在句子之间切开，切不开的硬切。
fn split(line: &str) -> Vec<&str> {
    if line.chars().count() <= LENGTH {
        return vec![line];
    }
    let mut parts = vec![];
    let mut start = 0;
    let ends: Vec<usize> = sentences(line).into_iter().map(|sentence| sentence.end).chain([line.len()]).collect();
    for pair in ends.windows(2) {
        // 再加一句就太长了，到这里为止。
        if line[start..pair[1]].chars().count() > LENGTH {
            parts.push(&line[start..pair[0]]);
            start = pair[0];
        }
    }
    parts.push(&line[start..]);
    let parts = parts.into_iter().flat_map(cut).map(str::trim).filter(|part| !part.is_empty());
    parts.collect()
}

fn cut(mut text: &str) -> Vec<&str> {
    let mut parts = vec![];
    while let Some((at, _)) = text.char_indices().nth(LONGEST) {
        let (head, rest) = text.split_at(at);
        parts.push(head);
        text = rest;
    }
    parts.push(text);
    parts
}

#[cfg(test)]
mod tests;
