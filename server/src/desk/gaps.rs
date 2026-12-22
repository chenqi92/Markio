//! 缺口：有人问、库里答不上来的。意思一样的并成一条，写成文章以后关掉。

use markio_base::{DocId, Error, Result};
use markio_desk::{closest, redact};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};
use serde::Serialize;

use super::{DAY_MS, Desk, News};
use crate::db::sql;

/// 像到这个程度就当成同一个问题，自动并到一起。再低就只提示，由人来并。
const SAME: f32 = 0.8;
const MAYBE: f32 = 0.2;

#[derive(Debug, Clone, PartialEq, Serialize)]
pub struct Gap {
    pub id: String,
    pub question: String,
    pub locale: String,
    /// 一共问了几次，近 30 天几次。
    pub times: i64,
    pub lately: i64,
    pub library: Option<String>,
    pub doc: Option<DocId>,
    pub closed_ms: Option<i64>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Asked {
    pub text: String,
    pub talk: Option<String>,
    pub at_ms: i64,
}

impl Desk {
    pub async fn gaps(&self) -> Result<Vec<Gap>> {
        let since = self.clock.now_ms() - 30 * DAY_MS;
        self.db
            .call(move |c| {
                let mut query = c
                    .prepare(&format!("{GAP} WHERE g.closed_ms IS NULL ORDER BY 6 DESC, 5 DESC, g.opened_ms LIMIT 500"))
                    .map_err(sql)?;
                let rows = query.query_map([since], gap).map_err(sql)?;
                rows.map(|r| r.map_err(sql)).collect()
            })
            .await
    }

    /// 一个缺口、问过的原话，以及可能是同一件事的其他缺口。
    pub async fn gap(&self, id: &str) -> Result<(Gap, Vec<Asked>, Vec<Gap>)> {
        let (id, since) = (id.to_owned(), self.clock.now_ms() - 30 * DAY_MS);
        self.db
            .call(move |c| {
                let one = c.query_row(&format!("{GAP} WHERE g.id = ?2"), params![since, id], gap).optional();
                let one = one.map_err(sql)?.ok_or_else(no_gap)?;
                let mut query = c
                    .prepare("SELECT text, talk, at_ms FROM asked WHERE gap = ?1 ORDER BY at_ms DESC LIMIT 200")
                    .map_err(sql)?;
                let rows = query
                    .query_map([&id], |r| Ok(Asked { text: r.get(0)?, talk: r.get(1)?, at_ms: r.get(2)? }))
                    .map_err(sql)?;
                let asked = rows.map(|r| r.map_err(sql)).collect::<Result<Vec<_>>>()?;
                let mut query = c.prepare(&format!("{GAP} WHERE g.closed_ms IS NULL AND g.id != ?2")).map_err(sql)?;
                let rows = query.query_map(params![since, id], gap).map_err(sql)?;
                let others = rows.map(|r| r.map_err(sql)).collect::<Result<Vec<_>>>()?;
                let near = closest(&one.question, others.iter().map(|g| (g, g.question.as_str())), MAYBE);
                Ok((one, asked, near.into_iter().take(5).map(|(g, _)| g.clone()).collect()))
            })
            .await
    }

    /// 坐席把一个问题记成缺口。已经有一样的就并进去。
    pub async fn record(&self, question: &str, locale: &str, talk: Option<String>) -> Result<String> {
        let (question, locale, now) = (redact(question.trim()).0, locale.to_owned(), self.clock.now_ms());
        if question.is_empty() || question.chars().count() > 500 {
            return Err(Error::invalid("问题要在 1 到 500 个字之间"));
        }
        self.change(move |tx| Ok((asked(tx, &question, &locale, talk.as_deref(), now)?, vec![News::Gaps]))).await
    }

    /// 两个缺口其实是一件事。
    pub async fn join(&self, from: &str, into: &str) -> Result<()> {
        let (from, into) = (from.to_owned(), into.to_owned());
        if from == into {
            return Err(Error::invalid("不能并到自己里面"));
        }
        self.change(move |tx| {
            gap_there(tx, &into)?;
            tx.execute("UPDATE asked SET gap = ?2 WHERE gap = ?1", params![from, into]).map_err(sql)?;
            if tx.execute("DELETE FROM gap WHERE id = ?1", [from]).map_err(sql)? == 0 {
                return Err(no_gap());
            }
            Ok(((), vec![News::Gaps]))
        })
        .await
    }

    /// 写成了哪一篇。文章发布以后再关掉。
    pub async fn written(&self, id: &str, library: &str, doc: DocId) -> Result<()> {
        let (id, library, doc) = (id.to_owned(), library.to_owned(), doc.to_string());
        self.change(move |tx| {
            gap_there(tx, &id)?;
            tx.execute("UPDATE gap SET library = ?2, doc = ?3 WHERE id = ?1", params![id, library, doc])
                .map_err(sql)?;
            Ok(((), vec![News::Gaps]))
        })
        .await
    }

    pub async fn close_gap(&self, id: &str, closed: bool) -> Result<()> {
        let (id, at) = (id.to_owned(), closed.then(|| self.clock.now_ms()));
        self.change(move |tx| {
            gap_there(tx, &id)?;
            tx.execute("UPDATE gap SET closed_ms = ?2 WHERE id = ?1", params![id, at]).map_err(sql)?;
            Ok(((), vec![News::Gaps]))
        })
        .await
    }

    /// 这篇文章发布了，由它写成的缺口都关掉。返回关掉的那几个。
    pub async fn close_gaps_for(&self, library: &str, doc: DocId) -> Result<Vec<String>> {
        let (library, doc, now) = (library.to_owned(), doc.to_string(), self.clock.now_ms());
        self.change(move |tx| {
            let mut query = tx
                .prepare(
                    "UPDATE gap SET closed_ms = ?3 WHERE library = ?1 AND doc = ?2 AND closed_ms IS NULL RETURNING id",
                )
                .map_err(sql)?;
            let rows = query.query_map(params![library, doc, now], |r| r.get(0)).map_err(sql)?;
            let closed: Vec<String> = rows.map(|r| r.map_err(sql)).collect::<Result<_>>()?;
            let changed = if closed.is_empty() { vec![] } else { vec![News::Gaps] };
            Ok((closed, changed))
        })
        .await
    }

    /// 问过这个问题、会话还在的访客。
    pub async fn askers(&self, gap: &str) -> Result<Vec<String>> {
        let gap = gap.to_owned();
        self.db
            .call(move |c| {
                let mut query = c
                    .prepare("SELECT DISTINCT talk FROM asked WHERE gap = ?1 AND talk IS NOT NULL ORDER BY talk")
                    .map_err(sql)?;
                let rows = query.query_map([gap], |r| r.get(0)).map_err(sql)?;
                rows.map(|r| r.map_err(sql)).collect()
            })
            .await
    }
}

const GAP: &str = "
SELECT g.id, g.question, g.locale, g.library,
    (SELECT COUNT(*) FROM asked WHERE gap = g.id), (SELECT COUNT(*) FROM asked WHERE gap = g.id AND at_ms > ?1),
    g.doc, g.closed_ms
FROM gap g";

fn gap(r: &Row<'_>) -> rusqlite::Result<Gap> {
    Ok(Gap {
        id: r.get(0)?,
        question: r.get(1)?,
        locale: r.get(2)?,
        library: r.get(3)?,
        times: r.get(4)?,
        lately: r.get(5)?,
        doc: r.get::<_, Option<String>>(6)?.and_then(|d| d.parse().ok()),
        closed_ms: r.get(7)?,
    })
}

/// 有人问了库里没有的。和已有的像到几乎一样才自动并。
pub(super) fn asked(tx: &Transaction<'_>, question: &str, locale: &str, talk: Option<&str>, at: i64) -> Result<String> {
    let mut query = tx.prepare("SELECT id, question FROM gap WHERE closed_ms IS NULL AND locale = ?1").map_err(sql)?;
    let rows = query.query_map([locale], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?))).map_err(sql)?;
    let open = rows.map(|r| r.map_err(sql)).collect::<Result<Vec<_>>>()?;
    let same =
        closest(question, open.iter().map(|(id, q)| (id, q.as_str())), SAME).first().map(|(id, _)| (*id).clone());
    let id = match same {
        Some(id) => id,
        None => {
            let id = ulid::Ulid::generate().to_string();
            tx.execute(
                "INSERT INTO gap(id, question, locale, opened_ms) VALUES (?1, ?2, ?3, ?4)",
                params![id, question, locale, at],
            )
            .map_err(sql)?;
            id
        }
    };
    tx.execute("INSERT INTO asked(gap, text, talk, at_ms) VALUES (?1, ?2, ?3, ?4)", params![id, question, talk, at])
        .map_err(sql)?;
    Ok(id)
}

fn gap_there(c: &Connection, id: &str) -> Result<()> {
    let there: bool = c.query_row("SELECT EXISTS(SELECT 1 FROM gap WHERE id = ?1)", [id], |r| r.get(0)).map_err(sql)?;
    if there { Ok(()) } else { Err(no_gap()) }
}

fn no_gap() -> Error {
    Error::not_found("没有这个缺口")
}
