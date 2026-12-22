//! 给一个问题找出处。

use std::collections::HashSet;

use markio_base::Result;
use markio_doc::BlockKind;
use rusqlite::Connection;

use crate::field::Field;
use crate::judge::{Judge, bit};
use crate::question::Question;
use crate::read::{self, Stored};
use crate::seen::{Seen, rows};
use crate::store::{Index, db};
use crate::{Passage, Scope};

/// 粗排以后细看多少块。
const LOOK: usize = 200;
/// 问的东西只讲到这么一点的不算。
const LEAST: f32 = 0.15;
/// 题目或小节标题对得上时，下面的块没再提那几个字，也多半是在讲它。看开头这么多块。
const OPENING: i64 = 30;
/// 讲到的有最好的几成，才算对得上。
const BY_NAME: f32 = 0.6;
/// 对得上的标题太多时，只看这么多块。
const MOST: usize = 10_000;
/// 实在的词不超过这么多个字时，单独的一个字也要去找。再多就用不着了，它们到处都是，找起来慢。
const FEW: usize = 4;

impl Index {
    /// 给一个问题找出处，最能回答的在前。
    ///
    /// 和 [`search`](Self::search) 不同，不要求每个词都有：去掉“怎么”“请问”这些问法，剩下
    /// 的字讲到得越多、挨得越近越靠前，写在题目和小节标题里的也算。一块都不沾边就是空的。
    ///
    /// 有没有答案看 [`cover`](Passage::cover)，不要看 `score`。
    pub fn passages(&self, question: &str, limit: usize, scope: &Scope) -> Result<Vec<Passage>> {
        let question = Question::parse(question);
        if limit == 0 || question.terms.is_empty() {
            return Ok(Vec::new());
        }
        self.with(|conn| {
            let seen = Seen::load(conn, scope, &[])?;
            let hits = Hits::gather(conn, &seen, &question)?;
            let judge = Judge::new(&question, &hits.counts, seen.rows());
            let found = shortlist(&judge, hits.candidates(&judge)).into_iter().map(|one| look(conn, &judge, &one));
            let mut found: Vec<Found> = found.filter_map(Result::transpose).collect::<Result<_>>()?;
            found.sort_by(|a, b| b.score.total_cmp(&a.score));
            // 抄来抄去的同一段话只留一处。
            let mut texts = HashSet::new();
            found.retain(|one| texts.insert(one.stored.text.clone()));
            found.truncate(limit);
            found.into_iter().filter_map(|one| one.passage(conn).transpose()).collect()
        })
    }
}

/// 可能有答案的一块。
struct Candidate {
    row: i64,
    /// 它自己有哪些词，一个词一位。
    own: u64,
    /// 题目、标签、路径和所在的各级小节标题里有哪些词。
    above: u64,
}

/// 细看过、留下来的一块。
struct Found {
    stored: Stored,
    score: f32,
    cover: f32,
}

impl Found {
    fn passage(self, conn: &Connection) -> Result<Option<Passage>> {
        let Self { stored, score, cover } = self;
        let Some(block) = stored.block else { return Ok(None) };
        Ok(Some(Passage { doc: read::doc(conn, stored.doc)?, block, text: stored.text, score, cover }))
    }
}

/// 粗排，留下最有希望的。
fn shortlist(judge: &Judge<'_>, candidates: Vec<Candidate>) -> Vec<Candidate> {
    let mut scored: Vec<_> = candidates.into_iter().map(|c| (judge.score(c.own, c.above), c)).collect();
    let order = |a: &(f32, Candidate), b: &(f32, Candidate)| b.0.total_cmp(&a.0).then(a.1.row.cmp(&b.1.row));
    if scored.len() > LOOK {
        scored.select_nth_unstable_by(LOOK, order);
        scored.truncate(LOOK);
    }
    scored.sort_unstable_by(order);
    scored.into_iter().map(|(_, candidate)| candidate).collect()
}

/// 细看一块。标题自己不是答案，下面的字才是。
fn look(conn: &Connection, judge: &Judge<'_>, candidate: &Candidate) -> Result<Option<Found>> {
    let stored = read::block(conn, candidate.row)?;
    let Some(kind) = stored.block.as_ref().map(|block| block.kind) else { return Ok(None) };
    if kind == BlockKind::Heading || stored.text.trim().is_empty() {
        return Ok(None);
    }
    let reading = judge.read(&stored.text);
    let cover = judge.cover(reading.own | candidate.above) + reading.letters;
    if cover < LEAST {
        return Ok(None);
    }
    // 代码、公式里碰巧有几个字，不如一句完整的话。
    let plain = match kind {
        BlockKind::Code | BlockKind::Diagram | BlockKind::Math | BlockKind::Html | BlockKind::Footnote => 0.9,
        _ => 1.0,
    };
    let score = (judge.score(reading.own, candidate.above) + reading.letters) * reading.close * plain;
    Ok(Some(Found { stored, score, cover: cover.min(1.0) }))
}

/// 每个词落在哪里。
struct Hits {
    /// 每个词在多少块里有，没去找的是 `None`。
    counts: Vec<Option<usize>>,
    /// 正文里：哪一行，有哪些词。
    own: Vec<(i64, u64)>,
    above: Vec<Above>,
}

/// 有词的题目或小节标题。
struct Above {
    row: i64,
    /// 管到哪一行。
    last: i64,
    /// 连同上级标题，一共有哪些词。
    terms: u64,
}

impl Hits {
    fn gather(conn: &Connection, seen: &Seen, question: &Question) -> Result<Self> {
        let is_few = (0..question.terms.len()).filter(|term| !question.is_alone(*term)).count() <= FEW;
        let (mut counts, mut own, mut above) = (Vec::new(), Vec::new(), Vec::new());
        for (at, term) in question.terms.iter().enumerate() {
            if !is_few && question.is_alone(at) {
                counts.push(None);
                continue;
            }
            let before = own.len() + above.len();
            for field in Field::ALL {
                let rows = rows(conn, &term.expression(field))?;
                let shown = seen.split(&rows).flat_map(|(_, rows)| rows).map(|row| (*row, bit(at)));
                if field == Field::Body { own.extend(shown) } else { above.extend(shown) }
            }
            counts.push(Some(own.len() + above.len() - before));
        }

        let mut open: Vec<(i64, u64)> = Vec::new();
        let above = merge(above).into_iter().map(|(row, terms)| {
            let last = last(conn, seen, row)?;
            open.retain(|(last, _)| *last >= row);
            let terms = terms | open.last().map_or(0, |(_, terms)| *terms);
            open.push((last, terms));
            Ok(Above { row, last, terms })
        });
        let above = above.collect::<Result<_>>()?;
        Ok(Self { counts, own: merge(own), above })
    }

    /// 自己提到了的块，和标题对得上的那些小节里的块。
    fn candidates(self, judge: &Judge<'_>) -> Vec<Candidate> {
        let own = self.under(&self.own).into_iter().map(|c| judge.cover(c.own | c.above));
        let best = own.chain(self.above.iter().map(|above| judge.cover(above.terms))).fold(0.0, f32::max);
        let near = self.above.iter().filter(|above| judge.cover(above.terms) >= BY_NAME * best);
        let near = near.flat_map(|above| above.row + 1..=above.last.min(above.row + OPENING)).map(|row| (row, 0));
        let rows = near.take(MOST).chain(self.own.iter().copied()).collect();
        self.under(&merge(rows))
    }

    /// 从头到尾走一遍，给每一块配上管着它的标题里有哪些词。
    fn under(&self, rows: &[(i64, u64)]) -> Vec<Candidate> {
        let mut above = self.above.iter().peekable();
        let mut open: Vec<&Above> = Vec::new();
        let candidate = |(row, own): &(i64, u64)| {
            while let Some(next) = above.next_if(|above| above.row < *row) {
                open.retain(|above| above.last >= next.row);
                open.push(next);
            }
            open.retain(|above| above.last >= *row);
            Candidate { row: *row, own: *own, above: open.last().map_or(0, |above| above.terms) }
        };
        rows.iter().map(candidate).collect()
    }
}

/// 同一行的并在一起，从小到大。
fn merge(mut hits: Vec<(i64, u64)>) -> Vec<(i64, u64)> {
    hits.sort_unstable();
    hits.dedup_by(|next, first| {
        let is_same = next.0 == first.0;
        first.1 |= if is_same { next.1 } else { 0 };
        is_same
    });
    hits
}

/// 标题管到哪一行。
fn last(conn: &Connection, seen: &Seen, row: i64) -> Result<i64> {
    if let Some(doc) = seen.starting(row) {
        return Ok(doc.last);
    }
    let mut query = conn.prepare_cached("SELECT coalesce(last, no) FROM block WHERE no = ?1").map_err(db)?;
    query.query_row([row], |r| r.get(0)).map_err(db)
}
