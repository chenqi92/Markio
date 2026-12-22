//! 一次查询看得见哪些文档，命中的块归哪一篇。

use markio_base::Result;
use rusqlite::types::Value;
use rusqlite::{Connection, params_from_iter};

use crate::Scope;
use crate::query::{Filter, On};
use crate::scope::WITH_PLACES;
use crate::store::db;

/// 看得见的文档，按内容在 `block` 里的位置排好。
///
/// 全文表里只有块的编号，不知道归哪一篇、能不能看。一篇的块编号是连着的，把看得见的几段
/// 排在一起，和命中的编号一起从头往后走一遍，就都分清楚了，不用一条条去查。
pub(crate) struct Seen {
    pub docs: Vec<Doc>,
    /// 平均多长。
    average: f32,
}

pub(crate) struct Doc {
    pub no: i64,
    /// 题目那一行，后面是正文，到 `last` 为止。
    pub first: i64,
    pub last: i64,
    size: f32,
    pub modified_ms: i64,
}

impl Doc {
    fn read(row: &rusqlite::Row<'_>) -> rusqlite::Result<Self> {
        let (no, first, last) = (row.get(0)?, row.get(1)?, row.get(2)?);
        Ok(Self { no, first, last, size: row.get(3)?, modified_ms: row.get(4)? })
    }
}

impl Seen {
    pub fn load(conn: &Connection, scope: &Scope, filters: &[Filter]) -> Result<Self> {
        let mut sql = format!(
            "{WITH_PLACES} SELECT doc.no, doc.first, doc.last, CAST(doc.size AS REAL), doc.modified_ms FROM doc
             WHERE doc.last >= doc.first AND {}",
            scope.sees("doc")
        );
        let mut params = vec![Value::from(scope.places()?)];
        for filter in filters {
            params.push(Value::from(filter.value.clone()));
            let at = params.len();
            let not = if filter.negated { "NOT" } else { "" };
            sql += &match filter.on {
                On::Tag => format!(" AND doc.no {not} IN (SELECT doc FROM tag WHERE key = ?{at})"),
                // 前面补一条斜线，`path:/工作` 就只认以它开头的文件夹。
                On::Path => format!(" AND {not} instr('/' || doc.key, ?{at})"),
            };
        }
        sql += " ORDER BY doc.first";
        let mut query = conn.prepare_cached(&sql).map_err(db)?;
        let rows = query.query_map(params_from_iter(params), Doc::read).map_err(db)?;
        let docs: Vec<Doc> = rows.collect::<rusqlite::Result<_>>().map_err(db)?;
        let average = docs.iter().map(|doc| doc.size).sum::<f32>() / docs.len().max(1) as f32;
        Ok(Self { docs, average: average.max(1.0) })
    }

    /// 是平均长度的几倍。
    pub fn length(&self, at: usize) -> f32 {
        self.docs.get(at).map_or(1.0, |doc| doc.size / self.average)
    }

    /// 一共多少块。
    pub fn rows(&self) -> usize {
        self.docs.iter().map(|doc| usize::try_from(doc.last - doc.first + 1).unwrap_or(0)).sum()
    }

    /// 从这一行开始的是哪一篇。
    pub fn starting(&self, row: i64) -> Option<&Doc> {
        self.docs.binary_search_by_key(&row, |doc| doc.first).ok().and_then(|at| self.docs.get(at))
    }

    /// 把排好序的行号按文档分开，给出第几篇和它的那几行。看不见的丢掉。
    pub fn split<'r>(&self, rows: &'r [i64]) -> impl Iterator<Item = (usize, &'r [i64])> {
        let (mut at, mut rest) = (0, rows);
        std::iter::from_fn(move || {
            loop {
                let row = *rest.first()?;
                at += self.docs[at..].partition_point(|doc| doc.last < row);
                let doc = self.docs.get(at)?;
                if doc.first <= row {
                    let (mine, others) = rest.split_at(rest.partition_point(|row| *row <= doc.last));
                    rest = others;
                    return Some((at, mine));
                }
                rest = &rest[rest.partition_point(|row| *row < doc.first)..];
            }
        })
    }
}

/// 哪些行命中了，从小到大。
pub(crate) fn rows(conn: &Connection, expression: &str) -> Result<Vec<i64>> {
    let sql = "SELECT rowid FROM piece WHERE piece MATCH ?1 ORDER BY rowid";
    let mut query = conn.prepare_cached(sql).map_err(db)?;
    query.query_map([expression], |r| r.get(0)).and_then(Iterator::collect).map_err(db)
}

/// 越少见的词越要紧。`all` 里有 `with` 个有它。
pub(crate) fn rarity(all: usize, with: usize) -> f32 {
    (1.0 + (all.saturating_sub(with) as f32 + 0.5) / (with as f32 + 0.5)).ln()
}
