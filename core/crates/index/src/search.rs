//! 全文检索。

use std::collections::BTreeMap;

use markio_base::Result;
use markio_doc::BlockKind;
use rusqlite::{Connection, OptionalExtension};

use crate::field::Field;
use crate::marks::{marks, merged, snippet};
use crate::phrase::Phrase;
use crate::query::Query;
use crate::seen::{Doc, Seen, rarity, rows};
use crate::store::{Index, db, to_text};
use crate::{Hit, Scope, Snippet, read};

/// 命中越多越好，但第十次没有第二次要紧；文档越长，碰巧出现的机会越多。这两个数是 BM25
/// 的常用值。
const ENOUGH: f32 = 1.2;
const LONG: f32 = 0.75;
/// 拆开才找到的，比连着的低一等。
const LOOSE: f32 = 0.5;
/// 整个题目就是要找的那几个字。
const WHOLE_TITLE: f32 = 3.0;

impl Index {
    /// 搜索。几个词都要有，可以分散在同一篇的题目、标签、路径和正文里；最相关的在前。
    ///
    /// | 写法 | 意思 |
    /// | --- | --- |
    /// | `茶叶 水温` | 两个都要有，不分先后，不必挨着 |
    /// | `"茶叶水温"` | 一字不差地连着，中文引号也行 |
    /// | `-红茶` | 整篇都不能有 |
    /// | `tag:读书`、`#读书` | 有这个标签，或者它下面的标签 |
    /// | `path:工作/2026` | 路径里有这几个字 |
    ///
    /// 只写了筛选没写词的，按修改时间列出来。写什么都不会报语法错误，看不懂的符号不算。
    pub fn search(&self, query: &str, limit: usize, scope: &Scope) -> Result<Vec<Hit>> {
        let query = Query::parse(query);
        if limit == 0 || (query.wanted.is_empty() && query.filters.is_empty()) {
            return Ok(Vec::new());
        }
        self.with(|conn| {
            let seen = Seen::load(conn, scope, &query.filters)?;
            let mut found = Found::gather(conn, &seen, &query, false)?;
            if found.docs.len() < limit && query.wanted.iter().any(|phrase| !phrase.parts().is_empty()) {
                found = Found::gather(conn, &seen, &query, true)?;
            }
            found.best(conn, &seen, &query, limit)?.iter().map(|top| found.hit(conn, &seen, &query, top)).collect()
        })
    }
}

/// 一次搜索找到的。
struct Found {
    docs: Vec<Top>,
    words: Vec<Reading>,
}

/// 对得上的一篇：在 [`Seen`] 里是第几个，多少分。
#[derive(Clone, Copy)]
struct Top {
    at: usize,
    score: f32,
}

/// 一个词找下来的结果。
struct Reading {
    /// 每一篇多少分，没有它的是零。
    scores: Vec<f32>,
    /// 正文和小节标题里有它的块，和它的分量。
    rows: Vec<(Vec<i64>, f32)>,
}

impl Found {
    /// `loosen`：连着的找不够，不加引号的长词拆开再找。
    fn gather(conn: &Connection, seen: &Seen, query: &Query, loosen: bool) -> Result<Self> {
        let mut words = Vec::new();
        let mut totals = vec![0.0; seen.docs.len()];
        for phrase in &query.wanted {
            let mut reading = Reading::of(conn, seen, phrase)?;
            if loosen {
                reading.loosen(conn, seen, phrase)?;
            }
            for (total, score) in totals.iter_mut().zip(&reading.scores) {
                *total = if *score > 0.0 { *total + score } else { f32::NEG_INFINITY };
            }
            words.push(reading);
        }
        for phrase in &query.unwanted {
            let reading = Reading::of(conn, seen, phrase)?;
            for (total, score) in totals.iter_mut().zip(&reading.scores) {
                *total = if *score > 0.0 { f32::NEG_INFINITY } else { *total };
            }
        }
        let docs = totals.into_iter().enumerate().filter(|(_, score)| score.is_finite());
        Ok(Self { docs: docs.map(|(at, score)| Top { at, score }).collect(), words })
    }

    /// 最好的几篇。先按词粗排，靠前的再看题目对得上多少。
    fn best(&self, conn: &Connection, seen: &Seen, query: &Query, limit: usize) -> Result<Vec<Top>> {
        let mut docs = self.docs.clone();
        let newer = |top: &Top| seen.docs.get(top.at).map(|doc| std::cmp::Reverse(doc.modified_ms));
        let order = |a: &Top, b: &Top| b.score.total_cmp(&a.score).then_with(|| newer(a).cmp(&newer(b)));
        docs.sort_unstable_by(order);
        docs.truncate(limit.saturating_mul(2).saturating_add(50));
        let whole: f32 = self.words.iter().map(|reading| reading.weight()).sum();
        for top in &mut docs {
            if let Some(doc) = seen.docs.get(top.at).filter(|_| !query.wanted.is_empty()) {
                top.score += WHOLE_TITLE * whole * closeness(&read::text(conn, doc.first)?, &query.wanted);
            }
        }
        docs.sort_by(order);
        docs.truncate(limit);
        Ok(docs)
    }

    fn hit(&self, conn: &Connection, seen: &Seen, query: &Query, top: &Top) -> Result<Hit> {
        let doc = &seen.docs[top.at];
        let found = read::doc(conn, doc.no)?;
        let title_marks = merged(&marks(&found.title, &query.wanted));
        let no = self.best_row(doc).map_or_else(|| opening(conn, doc), |no| Ok(Some(no)))?;
        let stored = no.map(|no| read::block(conn, no)).transpose()?;
        let (block, snippet) = match stored {
            Some(stored) => (stored.block, snippet(&stored.text, &marks(&stored.text, &query.wanted))),
            None => (None, Snippet::default()),
        };
        Ok(Hit { doc: found, title_marks, block, snippet, score: top.score })
    }

    /// 对得上的词最全的一块，一样全的取靠前的。
    fn best_row(&self, doc: &Doc) -> Option<i64> {
        let mut found: BTreeMap<i64, f32> = BTreeMap::new();
        for (rows, weight) in self.words.iter().flat_map(|reading| &reading.rows) {
            let from = rows.partition_point(|row| *row < doc.first);
            for row in rows[from..].iter().take_while(|row| **row <= doc.last) {
                *found.entry(*row).or_default() += weight;
            }
        }
        found.into_iter().reduce(|best, next| if next.1 > best.1 { next } else { best }).map(|(row, _)| row)
    }
}

impl Reading {
    fn of(conn: &Connection, seen: &Seen, phrase: &Phrase) -> Result<Self> {
        let mut scores = vec![0.0; seen.docs.len()];
        let mut found = Vec::new();
        for field in Field::ALL {
            let rows = rows(conn, &phrase.expression(field))?;
            for (at, rows) in seen.split(&rows) {
                let times = rows.len() as f32;
                let length = if field == Field::Body { 1.0 - LONG + LONG * seen.length(at) } else { 1.0 };
                scores[at] += field.weight() * times * (ENOUGH + 1.0) / (times + ENOUGH * length);
            }
            if matches!(field, Field::Heading | Field::Body) {
                found.push(rows);
            }
        }
        let weight = rarity(seen.docs.len(), scores.iter().filter(|score| **score > 0.0).count());
        scores.iter_mut().for_each(|score| *score *= weight);
        // 标题只有几个字，光标出它来不如标出下面的正文。
        let rows = found.into_iter().zip([weight * 0.9, weight]).collect();
        Ok(Self { scores, rows })
    }

    /// 把长词拆开再找一遍，补上连着的没找到的。
    fn loosen(&mut self, conn: &Connection, seen: &Seen, phrase: &Phrase) -> Result<()> {
        let parts = phrase.parts();
        let parts: Vec<Self> = parts.iter().map(|part| Self::of(conn, seen, part)).collect::<Result<_>>()?;
        for (at, score) in self.scores.iter_mut().enumerate().filter(|(_, score)| **score == 0.0) {
            let has = |part: Option<&Self>| part.is_some_and(|part| part.scores[at] > 0.0);
            // 每个字都要有着落：两头的不能少，中间不能连着少两个。
            let is_whole = has(parts.first())
                && has(parts.last())
                && parts.windows(2).all(|pair| pair.iter().any(|part| has(Some(part))));
            if is_whole {
                *score = LOOSE * parts.iter().map(|part| part.scores[at]).sum::<f32>() / parts.len() as f32;
            }
        }
        self.rows.extend(parts.into_iter().flat_map(|part| part.rows));
        Ok(())
    }

    fn weight(&self) -> f32 {
        self.rows.iter().map(|(_, weight)| *weight).fold(0.0, f32::max)
    }
}

/// 题目和别名一行一个，最接近的那个有几成正是要找的字。
fn closeness(names: &str, wanted: &[Phrase]) -> f32 {
    let close = |name: &str| {
        let marked: usize = merged(&marks(name, wanted)).iter().map(|span| span.of(name).chars().count()).sum();
        marked as f32 / name.chars().count().max(1) as f32
    };
    names.lines().map(close).fold(0.0, f32::max)
}

/// 只有题目、标签、路径对得上时，给出正文开头。
fn opening(conn: &Connection, doc: &Doc) -> Result<Option<i64>> {
    let sql = "SELECT no FROM block WHERE no > ?1 AND no <= ?2 AND kind <> ?3 AND text <> '' ORDER BY no LIMIT 1";
    let mut query = conn.prepare_cached(sql).map_err(db)?;
    let heading = to_text(&BlockKind::Heading)?;
    query.query_row((doc.first, doc.last, heading), |r| r.get(0)).optional().map_err(db)
}
