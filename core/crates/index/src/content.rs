//! 一篇文档的内容怎么存。

use std::borrow::Cow;
use std::collections::BTreeSet;

use markio_base::Result;
use markio_doc::links::key;
use markio_doc::{Analysis, Block, BlockKind, FrontMatter, Link, LinkKind, Span};
use rusqlite::{Connection, params};

use crate::Document;
use crate::cut::fold;
use crate::field::Field;
use crate::links::Changes;
use crate::model::int;
use crate::put::run;
use crate::store::{db, to_text};

/// 把内容写进各张表。`doc` 是登记时给的编号。
pub(crate) fn write(tx: &Connection, doc: i64, title: &str, document: &Document, changes: &mut Changes) -> Result<()> {
    let analysis = &document.analysis;
    let writer = Writer { tx, doc, hidden: hidden(&analysis.blocks) };
    let aliases = analysis.front.as_ref().map(FrontMatter::aliases).unwrap_or_default();
    for alias in &aliases {
        let key = key(alias);
        run(tx, "INSERT OR IGNORE INTO alias (key, doc, name) VALUES (?1, ?2, ?3)", params![key, doc, alias])?;
        changes.names.insert(key);
    }
    let tags = writer.tags(analysis)?;
    writer.tasks(analysis)?;

    let names: Vec<&str> = [title].into_iter().chain(aliases.iter().map(String::as_str)).collect();
    let mut words = String::new();
    Field::Title.write(names.iter().copied(), &mut words);
    Field::Tag.write(tags, &mut words);
    Field::Path.write([without_extension(document)], &mut words);
    let names = names.join("\n");
    let blocks: Vec<(usize, &Block)> =
        analysis.blocks.iter().enumerate().filter(|(_, block)| !writer.is_hidden(block.span)).collect();
    let links = writer.locate(analysis, &blocks);
    let first = writer.blocks(analysis, &blocks, &links, &names, &words)?;
    writer.links(&links, first)?;

    blocks.iter().map(|(_, block)| block.text.as_str()).chain([&*names]).for_each(|text| changes.traces.keep(text));
    if writer.is_hiding()? {
        changes.traces.hide();
    }
    Ok(())
}

fn without_extension(document: &Document) -> &str {
    let path = document.path.as_str();
    if document.path.is_markdown() { path.rsplit_once('.').map_or(path, |(path, _)| path) } else { path }
}

/// 账号块占着的位置。和它沾边的一切都不存，一个字也不行。
fn hidden(blocks: &[Block]) -> Vec<Span> {
    blocks.iter().filter(|block| block.kind == BlockKind::Credential).map(|block| block.span).collect()
}

struct Writer<'t> {
    tx: &'t Connection,
    doc: i64,
    hidden: Vec<Span>,
}

/// 写在哪里已经找到的链接。
struct Located<'d> {
    link: &'d Link,
    /// 在存下来的第几块里。
    block: Option<usize>,
    /// 显示的字在这一块的哪里。
    shown: Option<Span>,
}

impl Writer<'_> {
    fn is_hidden(&self, span: Span) -> bool {
        self.hidden.iter().any(|hidden| hidden.start < span.end && span.start < hidden.end)
    }

    /// 有账号块，而且占的地方和上一版不一样。
    fn is_hiding(&self) -> Result<bool> {
        let hidden = int(self.hidden.iter().map(Span::len).sum());
        let sql = "UPDATE doc SET hidden = ?2 WHERE no = ?1 AND hidden <> ?2";
        Ok(run(self.tx, sql, [self.doc, hidden])? > 0 && hidden > 0)
    }

    /// 上一级的标签也记一笔：点“读书”要能看到标着“读书/唐代”的。
    fn tags<'d>(&self, analysis: &'d Analysis) -> Result<BTreeSet<&'d str>> {
        let shown = analysis.tags.iter().filter(|tag| !self.is_hidden(tag.span));
        let names: BTreeSet<&str> = shown.map(|tag| tag.name.as_str()).collect();
        let parents = names.iter().flat_map(|name| name.match_indices('/').map(|(at, _)| &name[..at]));
        for name in names.iter().copied().chain(parents) {
            let sql = "INSERT OR IGNORE INTO tag (key, doc, name) VALUES (?1, ?2, ?3)";
            run(self.tx, sql, params![fold(name), self.doc, name])?;
        }
        Ok(names)
    }

    fn tasks(&self, analysis: &Analysis) -> Result<()> {
        let open = analysis.tasks.iter().filter(|task| !task.done && !self.is_hidden(task.span));
        for (at, task) in open.enumerate() {
            let sql = "INSERT INTO task (doc, at, text, start, stop, mark, mark_stop)
                       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)";
            let [start, stop, mark, mark_stop] =
                [task.span.start, task.span.end, task.mark.start, task.mark.end].map(int);
            run(self.tx, sql, params![self.doc, int(at), task.text, start, stop, mark, mark_stop])?;
        }
        Ok(())
    }

    /// 返回每个标题的上一级是哪个。
    fn headings(&self, analysis: &Analysis) -> Result<Vec<Option<usize>>> {
        let headings = &analysis.headings;
        let mut open: Vec<usize> = Vec::new();
        let mut parents = Vec::with_capacity(headings.len());
        for (at, heading) in headings.iter().enumerate() {
            while open.pop_if(|last| headings[*last].level >= heading.level).is_some() {}
            let parent = open.last().copied();
            let text = if self.is_hidden(heading.span) { "" } else { heading.text.trim() };
            let sql = "INSERT INTO heading (doc, at, parent, text) VALUES (?1, ?2, ?3, ?4)";
            run(self.tx, sql, params![self.doc, int(at), parent.map(int), text])?;
            parents.push(parent);
            open.push(at);
        }
        Ok(parents)
    }

    /// 题目占第一行，管着整篇；标题管着它下面的小节。`names` 是题目和别名，`words` 是记在
    /// 这一行的词。返回题目的行号，后面依次是 `blocks` 里的每一块。
    fn blocks(
        &self,
        analysis: &Analysis,
        blocks: &[(usize, &Block)],
        links: &[Located<'_>],
        names: &str,
        words: &str,
    ) -> Result<i64> {
        let first: i64 = self
            .tx
            .prepare_cached("SELECT coalesce(max(no), 0) + 1 FROM block")
            .and_then(|mut query| query.query_row([], |r| r.get(0)))
            .map_err(db)?;
        let last = first + int(blocks.len());
        let parents = self.headings(analysis)?;
        let section = |block: &Block| block.section.filter(|at| *at < parents.len());
        let mut ends = vec![first; parents.len()];
        for (no, (_, block)) in (first + 1..).zip(blocks) {
            let mut section = section(block);
            while let Some(at) = section {
                ends[at] = no;
                section = parents[at];
            }
        }
        let mut linked = vec![Vec::new(); blocks.len()];
        for link in links {
            if let Some((linked, shown)) = link.block.and_then(|at| linked.get_mut(at)).zip(link.shown) {
                linked.push((shown.start, shown.end));
            }
        }

        self.save(&Row { no: first, at: None, last: Some(last), words, ..Row::of(names) })?;
        for ((no, (at, block)), linked) in (first + 1..).zip(blocks).zip(&linked) {
            let is_heading = block.kind == BlockKind::Heading;
            let mut words = String::new();
            let field = if is_heading { Field::Heading } else { Field::Body };
            field.write([block.text.as_str()], &mut words);
            let section = section(block);
            let last = section.filter(|_| is_heading).map(|section| ends[section]);
            let row =
                Row { no, at: Some(*at), kind: block.kind, section, last, span: block.span, ..Row::of(&block.text) };
            self.save(&Row { words: &words, linked, ..row })?;
        }
        let size = int(blocks.iter().map(|(_, block)| block.text.len()).sum());
        run(self.tx, "UPDATE doc SET first = ?2, last = ?3, size = ?4 WHERE no = ?1", [self.doc, first, last, size])?;
        Ok(first)
    }

    fn save(&self, row: &Row<'_>) -> Result<()> {
        let sql = "INSERT INTO block (no, doc, at, kind, section, last, start, stop, text, linked)
                   VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)";
        let (at, section) = (row.at.map(int), row.section.map(int));
        let (start, stop) = (int(row.span.start), int(row.span.end));
        let linked = if row.linked.is_empty() { None } else { Some(to_text(&row.linked)?) };
        let kind = to_text(&row.kind)?;
        let values = params![row.no, self.doc, at, kind, section, row.last, start, stop, row.text, linked];
        run(self.tx, sql, values)?;
        run(self.tx, "INSERT INTO piece (rowid, words) VALUES (?1, ?2)", params![row.no, row.words]).map(drop)
    }

    /// 每个链接写在哪一块，按出现的先后。
    fn locate<'d>(&self, analysis: &'d Analysis, blocks: &[(usize, &Block)]) -> Vec<Located<'d>> {
        let mut links: Vec<_> = analysis.links.iter().filter(|link| !self.is_hidden(link.span)).collect();
        links.sort_by_key(|link| link.span.start);
        let mut place = Place::default();
        let locate = |link: &'d Link| {
            let at = blocks.partition_point(|(_, block)| block.span.start <= link.span.start).checked_sub(1);
            let found = at.and_then(|at| Some((at, blocks.get(at)?.1)));
            let found = found.filter(|(_, block)| link.span.start < block.span.end);
            let shown = found.and_then(|(at, block)| place.locate(at, block, link));
            Located { link, block: found.map(|(at, _)| at), shown }
        };
        links.into_iter().map(locate).collect()
    }

    /// 只记站内的。`first` 是题目的行号。
    fn links(&self, links: &[Located<'_>], first: i64) -> Result<()> {
        for Located { link, block, shown } in links {
            if link.is_external() || link.target.is_empty() {
                continue;
            }
            let sql = "INSERT INTO link (doc, kind, target, anchor, label, start, stop, block, shown, shown_stop)
                       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)";
            let row = params![
                self.doc,
                to_text(&link.kind)?,
                link.target,
                link.anchor,
                link.label,
                int(link.span.start),
                int(link.span.end),
                block.map(|at| first + 1 + int(at)),
                shown.map(|shown| int(shown.start)),
                shown.map(|shown| int(shown.end))
            ];
            run(self.tx, sql, row)?;
        }
        Ok(())
    }
}

/// `block` 和 `piece` 里的一行。
struct Row<'d> {
    no: i64,
    /// 是第几块，题目没有。
    at: Option<usize>,
    kind: BlockKind,
    section: Option<usize>,
    /// 标题管到哪一行。
    last: Option<i64>,
    span: Span,
    text: &'d str,
    words: &'d str,
    /// 哪几处已经是链接。
    linked: &'d [(usize, usize)],
}

impl<'d> Row<'d> {
    fn of(text: &'d str) -> Self {
        let (kind, span) = (BlockKind::Heading, Span::new(0, 0));
        Self { no: 0, at: None, kind, section: None, last: None, span, text, words: "", linked: &[] }
    }
}

/// 链接显示出来的字在块的文字里的哪个位置。
///
/// 解析结果里没有这个对应关系，要自己找回来。标记只会让原文更长，不会更短，所以从上一个
/// 链接往后数，显示的字不会晚于它在原文里的位置；同样的字出现好几次时，取这之前最靠后的
/// 一个。“茶经很好，见[[茶经]]”里，是链接的是后一个。
#[derive(Default)]
struct Place {
    /// 第几块。
    block: Option<usize>,
    /// 上一个链接的结尾，在原文里和在块的文字里。
    source_end: usize,
    text_end: usize,
}

impl Place {
    fn locate(&mut self, at: usize, block: &Block, link: &Link) -> Option<Span> {
        if self.block != Some(at) {
            *self = Self { block: Some(at), source_end: block.span.start, text_end: 0 };
        }
        // 链接文字里的图片，跟着外面那一层走。
        let latest = self.text_end + link.span.start.checked_sub(self.source_end)?;
        let shown = shown(link);
        let rest = block.text.get(self.text_end..).filter(|_| !shown.is_empty())?;
        let near = rest.get(..floor(rest, latest - self.text_end + shown.len()))?;
        let at = self.text_end + near.rfind(&*shown).or_else(|| rest.find(&*shown))?;
        self.source_end = link.span.end;
        self.text_end = at + shown.len();
        Some(Span::new(at, self.text_end))
    }
}

/// 没写显示文字的，照解析器的样子拼出来。
fn shown(link: &Link) -> Cow<'_, str> {
    if let Some(label) = &link.label {
        return Cow::Borrowed(label);
    }
    let target = link.target.as_str();
    match (link.kind, &link.anchor) {
        (LinkKind::Markdown | LinkKind::Image, _) => Cow::Borrowed(""),
        (LinkKind::Auto, Some(anchor)) => Cow::Owned(format!("{target}#{anchor}")),
        (LinkKind::Auto, None) => Cow::Borrowed(target.strip_prefix("mailto:").unwrap_or(target)),
        (_, Some(anchor)) if target.is_empty() => Cow::Borrowed(anchor),
        (_, Some(anchor)) => Cow::Owned(format!("{target} > {anchor}")),
        (_, None) => Cow::Borrowed(target),
    }
}

/// 不大于 `at` 的最近一个字边界。
fn floor(text: &str, at: usize) -> usize {
    let at = at.min(text.len());
    (0..=at).rev().find(|&at| text.is_char_boundary(at)).unwrap_or(0)
}
