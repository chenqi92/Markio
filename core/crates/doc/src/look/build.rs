use std::ops::Range;

use super::units::Units;
use super::{Align, Bullet, BulletKind, Cell, Line, LineKind, Look, Mark, Run, RunKind};
use crate::analyze::tags;
use crate::syntax::tree::{Doc, Kind, LinkNode, Node};
use crate::{LinkKind, Span};

pub(super) struct Builder<'a> {
    doc: &'a Doc<'a>,
    text: &'a str,
    units: Units<'a>,
    rows: Vec<Row>,
    look: Look,
}

/// 一行，位置按字节算。
struct Row {
    start: usize,
    /// 不含换行符。
    end: usize,
    /// 引用和列表的记号过去以后，里面的内容从哪里开始。
    inner: usize,
}

impl<'a> Builder<'a> {
    pub fn new(doc: &'a Doc<'a>) -> Self {
        let text = doc.source;
        let units = Units::new(text);
        let rows = rows(text);
        let ends = rows.iter().skip(1).map(|row| row.start).chain([text.len()]);
        let lines = rows.iter().zip(ends).map(|(row, end)| Line {
            start: units.at(row.start),
            end: units.at(end),
            kind: if text[row.start..row.end].trim().is_empty() { LineKind::Blank } else { LineKind::Body },
            quote: 0,
            level: 0,
            bullet: None,
            runs: Vec::new(),
            hidden: Vec::new(),
            shown: Vec::new(),
            cells: Vec::new(),
        });
        let look = Look { lines: lines.collect(), ..Look::default() };
        Self { doc, text, units, rows, look }
    }

    pub fn run(mut self) -> Look {
        if let Some(front) = &self.doc.front {
            self.paint(front.span, &LineKind::Front);
        }
        for at in 0..self.doc.nodes.len() {
            self.node(at);
        }
        for line in &mut self.look.lines {
            line.runs.sort_by_key(|run| (run.start, std::cmp::Reverse(run.end)));
        }
        self.look.marks.sort_by_key(|mark| (mark.start, mark.end));
        self.look.inner = self.rows.iter().map(|row| self.units.at(row.inner)).collect();
        gaps(&mut self.look.lines);
        self.look
    }

    fn node(&mut self, at: usize) {
        let doc = self.doc;
        let Node { kind, span, .. } = &doc.nodes[at];
        let span = *span;
        match kind {
            Kind::Paragraph if doc.lone_formula(at).is_some() => self.paint(span, &LineKind::Math),
            Kind::Paragraph => self.paragraph(at, span),
            Kind::Heading { level } => {
                self.paint(span, &LineKind::Heading(*level));
                self.wrap(at, span);
            }
            Kind::Quote | Kind::Callout { .. } => self.quote(span),
            Kind::CalloutTitle => self.callout(at, span),
            Kind::List { .. } => {
                for line in &mut self.look.lines[lines(&self.rows, span)] {
                    line.level = line.level.saturating_add(1);
                }
            }
            Kind::Item => self.item(span, None),
            Kind::Task { done, mark } => self.item(span, Some((*done, *mark))),
            Kind::Table => self.table(at, span),
            Kind::CodeBlock { .. } | Kind::Diagram { .. } => self.fenced(span, &LineKind::Code),
            Kind::MathBlock(_) => self.fenced(span, &LineKind::Math),
            Kind::HtmlBlock(_) => self.paint(span, &LineKind::Html),
            Kind::Credential => {
                self.paint(span, &LineKind::Credential);
                self.hide(span, span);
            }
            Kind::Footnote { name } => self.footnote(span, name),
            Kind::Rule => {
                self.paint(span, &LineKind::Rule);
                self.hide(span, span);
            }
            Kind::Text(_) => self.tags(span),
            Kind::Code(_) => self.quoted(span, '`', RunKind::Code),
            Kind::Math { .. } => self.quoted(span, '$', RunKind::Math),
            Kind::Html(_) => self.mark(span, &RunKind::Html),
            Kind::Emphasis => self.inline(at, span, &RunKind::Emphasis),
            Kind::Strong => self.inline(at, span, &RunKind::Strong),
            Kind::Strike => self.inline(at, span, &RunKind::Strike),
            Kind::Highlight => self.inline(at, span, &RunKind::Highlight),
            Kind::Link(link) => self.link(at, span, link),
            Kind::FootnoteRef { .. } => self.mark(span, &RunKind::Footnote),
            Kind::Row { .. } | Kind::Cell { .. } | Kind::SoftBreak | Kind::HardBreak => {}
        }
    }

    // ---- 块 ----

    fn paragraph(&mut self, at: usize, span: Span) {
        let mut children = self.doc.children(at).map(|child| &self.doc.nodes[child]);
        let picture = match (children.next(), children.next()) {
            (Some(Node { kind: Kind::Link(link), span: whole, .. }), None) if *whole == span => picture(link),
            _ => None,
        };
        let Some((target, label)) = picture else { return self.escapes(at) };
        let label = label.unwrap_or_else(|| self.words(at));
        self.paint(span, &LineKind::Picture { target, label });
        self.hide(span, span);
    }

    /// 节点里面的文字连起来。
    fn words(&self, at: usize) -> String {
        let nodes = &self.doc.nodes[at..self.doc.nodes[at].end];
        let words = nodes.iter().filter_map(|node| match &node.kind {
            Kind::Text(text) | Kind::Code(text) => Some(text.as_str()),
            _ => None,
        });
        words.collect()
    }

    fn quote(&mut self, span: Span) {
        for at in lines(&self.rows, span) {
            let Row { inner, end, .. } = self.rows[at];
            self.look.lines[at].quote = self.look.lines[at].quote.saturating_add(1);
            let rest = &self.text[inner..end];
            let blank = indent(rest);
            // 段落的后几行可以省掉 `>`。
            let Some(after) = rest[blank..].strip_prefix('>') else { continue };
            let mark = Span::new(inner, inner + blank + 1 + usize::from(after.starts_with([' ', '\t'])));
            self.rows[at].inner = mark.end;
            // 左边画了竖线，记号不用再露出来。
            self.bury(mark);
            if self.text[mark.end..end].trim().is_empty() {
                self.look.lines[at].kind = LineKind::Blank;
            }
        }
    }

    fn callout(&mut self, at: usize, span: Span) {
        let kind = self.doc.nodes[..at].iter().rev().find_map(|node| match &node.kind {
            Kind::Callout { kind, .. } => Some(kind.clone()),
            _ => None,
        });
        let row = self.row_at(span.start);
        self.look.lines[row].kind = LineKind::Callout(kind.unwrap_or_default());
        // `[!tip]-` 在标题前面，引用的记号后面。
        let Row { start, inner, end } = self.rows[row];
        let head = &self.text[inner..end];
        if let Some(close) = head.starts_with("[!").then(|| head.find(']')).flatten() {
            let title = head[close + 1..].trim_start_matches(['+', '-']).trim_start_matches(' ');
            self.hide(Span::new(inner, end - title.len()), Span::new(start, end));
        }
    }

    fn item(&mut self, span: Span, task: Option<(bool, Span)>) {
        let row = self.row_at(span.start);
        let Row { inner, end, .. } = self.rows[row];
        let start = span.start.min(end);
        let source = &self.text[start..end];
        let digits = source.len() - source.trim_start_matches(|c: char| c.is_ascii_digit()).len();
        let sign = (digits + 1).min(source.len());
        let content = sign + indent(source.get(sign..).unwrap_or_default());
        let mut kind = if digits == 0 { BulletKind::Dot } else { BulletKind::Number };
        let mut after = start + content;
        if let Some((done, mark)) = task {
            kind = BulletKind::Task { done, mark: self.units.at(mark.start) };
            let close = (mark.end + 1).min(end);
            after = close + indent(&self.text[close..end]);
        }
        self.look.lines[row].bullet = Some(Bullet { kind, start: self.units.at(start), end: self.units.at(after) });
        self.rows[row].inner = after;
        // 缩进由界面按层级画，原文里那几个空格一直收着。
        self.bury(Span::new(inner.min(start), start));
        let own = start.saturating_sub(inner) + content;
        for at in lines(&self.rows, span).skip(1) {
            let Row { inner, end, .. } = self.rows[at];
            let own = indent(&self.text[inner..end]).min(own);
            self.rows[at].inner = inner + own;
            self.bury(Span::new(inner, inner + own));
        }
    }

    fn table(&mut self, at: usize, span: Span) {
        self.paint(span, &LineKind::Table);
        let doc = self.doc;
        for row in doc.children(at) {
            let Node { kind: Kind::Row { header }, span, .. } = &doc.nodes[row] else { continue };
            let line = self.row_at(span.start);
            if *header {
                self.look.lines[line].kind = LineKind::TableHead;
                if let Some(rule) = self.rows.get(line + 1) {
                    let rule = Span::new(rule.inner, rule.end);
                    self.look.lines[line + 1].kind = LineKind::TableRule;
                    self.hide(rule, rule);
                }
            }
            let Row { inner, end, .. } = self.rows[line];
            let mut from = inner;
            for cell in doc.children(row) {
                let Node { kind: Kind::Cell { align }, span, .. } = &doc.nodes[cell] else { continue };
                let (start, stop) = (span.start.clamp(from, end), span.end.clamp(from, end));
                let words = &self.text[start..stop];
                let start = start + indent(words);
                let stop = (start + words.trim().len()).max(start);
                self.bury(Span::new(from, start));
                from = stop;
                // 格子里的竖线一定要转义，写在代码里也一样。
                for (at, _) in self.text[start..stop].match_indices("\\|") {
                    let sign = Span::new(start + at, start + at + 1);
                    self.hide(sign, Span::new(sign.start, sign.end + 1));
                }
                let align = match *align {
                    Some("center") => Align::Center,
                    Some("right") => Align::End,
                    _ => Align::Start,
                };
                let cell = Cell { start: self.units.at(start), end: self.units.at(stop), align };
                self.look.lines[line].cells.push(cell);
            }
            self.bury(Span::new(from, end));
        }
    }

    /// 代码块、公式块。有围栏的，头尾两行收起来；缩进写的没有围栏。
    fn fenced(&mut self, span: Span, kind: &LineKind) {
        self.paint(span, kind);
        let rows = lines(&self.rows, span);
        let is_fence = |at: usize| {
            let line = self.text[self.rows[at].inner..self.rows[at].end].trim_start();
            ["```", "~~~", "$$"].iter().any(|fence| line.starts_with(fence))
        };
        let (first, last) = (rows.start, rows.end - 1);
        if !is_fence(first) {
            return;
        }
        let closed = last > first && is_fence(last);
        for at in [Some(first), closed.then_some(last)].into_iter().flatten() {
            self.look.lines[at].kind = LineKind::Fence;
            self.hide(Span::new(self.rows[at].inner, self.rows[at].end), span);
        }
    }

    fn footnote(&mut self, span: Span, name: &str) {
        let row = self.row_at(span.start);
        self.look.lines[row].kind = LineKind::Footnote;
        let end = (span.start + "[^]:".len() + name.len()).min(self.rows[row].end);
        if self.text.is_char_boundary(end) {
            self.mark(Span::new(span.start, end), &RunKind::Footnote);
        }
    }

    // ---- 行内 ----

    fn inline(&mut self, at: usize, span: Span, kind: &RunKind) {
        self.mark(span, kind);
        self.wrap(at, span);
    }

    /// 子节点没有盖住的头和尾就是标记：`**`、`# `、`](地址)`。
    fn wrap(&mut self, at: usize, span: Span) {
        let mut children = self.doc.children(at).map(|child| self.doc.nodes[child].span);
        let Some(first) = children.next() else { return };
        let last = children.last().unwrap_or(first);
        self.hide(Span::new(span.start, first.start), span);
        self.hide(Span::new(last.end, span.end), span);
        self.escapes(at);
    }

    /// 转义用的反斜杠夹在两段文字中间。
    fn escapes(&mut self, at: usize) {
        let doc = self.doc;
        let mut from = None;
        for child in doc.children(at) {
            let span = doc.nodes[child].span;
            let gap = Span::new(from.unwrap_or(span.start), span.start);
            if gap.of(self.text) == "\\" {
                self.hide(gap, Span::new(gap.start, gap.end + 1));
            }
            from = Some(span.end);
        }
    }

    /// 行内代码和公式：两头一样多的记号。
    fn quoted(&mut self, span: Span, sign: char, kind: RunKind) {
        self.mark(span, &kind);
        let source = span.of(self.text);
        let width = source.len() - source.trim_start_matches(sign).len();
        if width > 0 && source.len() > width * 2 {
            self.hide(Span::new(span.start, span.start + width), span);
            self.hide(Span::new(span.end - width, span.end), span);
        }
    }

    fn tags(&mut self, span: Span) {
        let mut found = Vec::new();
        tags::scan(self.text, span, &mut found);
        for tag in found {
            self.mark(tag.span, &RunKind::Tag);
        }
    }

    fn link(&mut self, at: usize, span: Span, link: &LinkNode) {
        if let Some((target, _)) = picture(link) {
            return self.mark(span, &RunKind::Image { target });
        }
        let external = link.target.external;
        let target = if external { link.url.clone() } else { link.target.path.clone() };
        let anchor = link.target.anchor.clone().filter(|_| !external);
        self.mark(span, &RunKind::Link { target, anchor, external });
        let source = span.of(self.text);
        match link.kind {
            LinkKind::Wiki | LinkKind::Embed => {
                let open = source.find("[[").map_or(0, |at| at + 2);
                // 写了显示文字的，前面的目标也收起来。
                let shown = link.label.as_ref().and_then(|_| source.find('|')).map_or(open, |at| at + 1);
                self.hide(Span::new(span.start, span.start + shown), span);
                self.hide(Span::new(span.end - 2, span.end), span);
            }
            LinkKind::Auto if source.starts_with('<') => {
                self.hide(Span::new(span.start, span.start + 1), span);
                self.hide(Span::new(span.end - 1, span.end), span);
            }
            LinkKind::Auto => {}
            LinkKind::Markdown | LinkKind::Image => self.wrap(at, span),
        }
    }

    // ---- 记下来 ----

    fn paint(&mut self, span: Span, kind: &LineKind) {
        for line in &mut self.look.lines[lines(&self.rows, span)] {
            line.kind = kind.clone();
        }
    }

    fn mark(&mut self, span: Span, kind: &RunKind) {
        for (at, start, end) in self.cut(span) {
            self.look.lines[at].runs.push(Run { start, end, kind: kind.clone() });
        }
    }

    /// 光标不在 `zone` 里就收起来。
    fn hide(&mut self, span: Span, zone: Span) {
        let (from, to) = (self.units.at(zone.start), self.units.at(zone.end));
        self.put_away(span, from, to);
    }

    /// 一直收着。
    fn bury(&mut self, span: Span) {
        self.put_away(span, 1, 0);
    }

    fn put_away(&mut self, span: Span, from: u32, to: u32) {
        for (at, start, end) in self.cut(span) {
            let line = u32::try_from(at).unwrap_or(u32::MAX);
            self.look.marks.push(Mark { line, start, end, from, to });
        }
    }

    /// 按行切开，换行符不算：收起来以后两行会并成一行。
    fn cut(&self, span: Span) -> Vec<(usize, u32, u32)> {
        if span.is_empty() {
            return Vec::new();
        }
        let piece = |at: usize| {
            let (start, end) = (span.start.max(self.rows[at].start), span.end.min(self.rows[at].end));
            (start < end).then(|| (at, self.units.at(start), self.units.at(end)))
        };
        lines(&self.rows, span).filter_map(piece).collect()
    }

    fn row_at(&self, at: usize) -> usize {
        row_at(&self.rows, at)
    }
}

/// 连着的空行里，挨着上一段和下一段的那两行只是间隔。文档开头和末尾的不算，光标要能停。
fn gaps(lines: &mut [Line]) {
    let mut at = 0;
    while at < lines.len() {
        let blank = lines[at..].iter().take_while(|line| line.kind == LineKind::Blank).count();
        let (first, after) = (at, at + blank);
        at = after + 1;
        if blank == 0 {
            continue;
        }
        if first > 0 && (blank > 1 || after < lines.len()) {
            lines[first].kind = LineKind::Gap;
        }
        if after < lines.len() && (blank > 1 || first > 0) {
            lines[after - 1].kind = LineKind::Gap;
        }
    }
}

fn row_at(rows: &[Row], at: usize) -> usize {
    rows.partition_point(|row| row.start <= at).saturating_sub(1)
}

/// 碰到的几行，至少一行。
fn lines(rows: &[Row], span: Span) -> Range<usize> {
    let last = if span.is_empty() { span.start } else { span.end - 1 };
    row_at(rows, span.start)..row_at(rows, last) + 1
}

fn indent(text: &str) -> usize {
    text.len() - text.trim_start_matches([' ', '\t']).len()
}

/// 图片，或者嵌进来的图片文件。返回目标和说明。
fn picture(link: &LinkNode) -> Option<(String, Option<String>)> {
    const PICTURES: [&str; 9] = ["png", "jpg", "jpeg", "gif", "webp", "avif", "heic", "svg", "bmp"];
    let target = if link.target.external { link.url.clone() } else { link.target.path.clone() };
    match link.kind {
        LinkKind::Image => Some((target, None)),
        LinkKind::Embed => {
            let extension = target.rsplit_once('.')?.1.to_ascii_lowercase();
            PICTURES.contains(&extension.as_str()).then(|| (target, Some(link.label.clone().unwrap_or_default())))
        }
        _ => None,
    }
}

/// 行的切法要和解析器一样：`\n`、`\r\n`、单独的 `\r` 都算换行。
fn rows(text: &str) -> Vec<Row> {
    let bytes = text.as_bytes();
    let mut starts = vec![0];
    for (at, &byte) in bytes.iter().enumerate() {
        if byte == b'\n' || (byte == b'\r' && bytes.get(at + 1) != Some(&b'\n')) {
            starts.push(at + 1);
        }
    }
    let ends = starts.iter().skip(1).copied().chain([text.len()]);
    let row = |(&start, end): (&usize, usize)| {
        let end = start + text[start..end].trim_end_matches(['\r', '\n']).len();
        Row { start, end, inner: start }
    };
    starts.iter().zip(ends).map(row).collect()
}
