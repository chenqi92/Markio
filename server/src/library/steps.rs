//! 记进数据库的这一半：一次变更怎么记，游标怎么认，表长什么样。

use bytes::Bytes;
use markio_base::{Code, ContentHash, DocId, RelPath, Result};
use rusqlite::{Connection, Row, Transaction, params};

use super::{Change, Who};
use crate::db::sql;

pub(super) struct New {
    pub path: RelPath,
    pub doc: DocId,
    pub hash: ContentHash,
    /// 只有文字才留历史。
    pub bytes: Option<Bytes>,
    pub size: usize,
    pub modified_ms: Option<i64>,
}

pub(super) enum Step {
    Put(New),
    Gone(RelPath),
}

impl Step {
    pub fn apply(self, tx: &Transaction<'_>, library: &str, who: Who, now: i64) -> Result<Change> {
        let rev: i64 = tx
            .query_row("UPDATE library SET head = head + 1 WHERE id = ?1 RETURNING head", [library], |r| r.get(0))
            .map_err(sql)?;
        let change = match self {
            Step::Put(new) => {
                if let Some(bytes) = &new.bytes {
                    tx.prepare_cached("INSERT OR IGNORE INTO blob(hash, bytes) VALUES (?1, ?2)")
                        .and_then(|mut q| q.execute(params![new.hash.to_string(), &bytes[..]]))
                        .map_err(sql)?;
                }
                Change {
                    path: new.path,
                    doc: new.doc,
                    hash: Some(new.hash),
                    size: u64::try_from(new.size).unwrap_or(u64::MAX),
                    modified_ms: new.modified_ms,
                    rev,
                }
            }
            Step::Gone(path) => {
                let doc: String = tx
                    .query_row(
                        "SELECT doc FROM file WHERE library = ?1 AND key = ?2",
                        params![library, path.key().as_str()],
                        |r| r.get(0),
                    )
                    .map_err(sql)?;
                Change { doc: doc.parse()?, path, hash: None, size: 0, modified_ms: None, rev }
            }
        };
        let (doc, path, hash) = (change.doc.to_string(), change.path.as_str(), change.hash.map(|h| h.to_string()));
        let size = i64::try_from(change.size).unwrap_or(i64::MAX);
        let (key, folded) = (change.path.key(), change.path.folded_key());
        // 这个位置上原来的那一版，到现在为止。
        tx.prepare_cached(
            "UPDATE revision SET replaced_ms = ?3
             WHERE library = ?1 AND rev = (SELECT rev FROM file WHERE library = ?1 AND key = ?2)",
        )
        .and_then(|mut q| q.execute(params![library, key.as_str(), now]))
        .map_err(sql)?;
        tx.prepare_cached(
            "INSERT OR REPLACE INTO file(library, key, folded, path, doc, hash, size, modified_ms, rev)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)",
        )
        .and_then(|mut q| {
            q.execute(params![library, key.as_str(), folded.as_str(), path, doc, hash, size, change.modified_ms, rev])
        })
        .map_err(sql)?;
        tx.prepare_cached(
            "INSERT INTO revision(library, rev, mark, doc, path, hash, size, member, device, at_ms)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, (SELECT device FROM session WHERE id = ?9), ?10)",
        )
        .and_then(|mut q| {
            let mark = i64::from(rand::random::<u32>());
            q.execute(params![library, rev, mark, doc, path, hash, size, who.member, who.session, now])
        })
        .map_err(sql)?;
        Ok(change)
    }
}

pub(super) fn head(c: &Connection, library: &str) -> Result<i64> {
    c.query_row("SELECT head FROM library WHERE id = ?1", [library], |r| r.get(0)).map_err(sql)
}

/// 游标是“第几次变更”加上那次变更的随机记号。数据库从备份恢复以后编号会重来，
/// 记号对不上，就知道不能接着增量。
pub(super) fn cursor(c: &Connection, library: &str, rev: i64) -> Result<String> {
    if rev == 0 {
        return Ok("0-0".into());
    }
    let mark: i64 = c
        .query_row("SELECT mark FROM revision WHERE library = ?1 AND rev = ?2", params![library, rev], |r| r.get(0))
        .map_err(sql)?;
    Ok(format!("{rev}-{mark:x}"))
}

pub(super) fn known_cursor(c: &Connection, library: &str, at: &str) -> Result<Option<i64>> {
    let Some(rev) = at
        .split('-')
        .next()
        .and_then(|n| n.parse::<i64>().ok())
        .filter(|n| (0..=head(c, library).unwrap_or(0)).contains(n))
    else {
        return Ok(None);
    };
    match cursor(c, library, rev) {
        Ok(real) => Ok((real == at).then_some(rev)),
        Err(e) if e.is(Code::NotFound) => Ok(None),
        Err(e) => Err(e),
    }
}

pub(super) const SELECT: &str = "SELECT path, doc, hash, size, modified_ms, rev FROM file";

pub(super) fn read_change(r: &Row<'_>) -> rusqlite::Result<Result<Change>> {
    let (path, doc, hash): (String, String, Option<String>) = (r.get(0)?, r.get(1)?, r.get(2)?);
    let (size, modified_ms, rev): (i64, _, _) = (r.get(3)?, r.get(4)?, r.get(5)?);
    Ok((|| {
        Ok(Change {
            path: path.parse()?,
            doc: doc.parse()?,
            hash: hash.map(|h| h.parse()).transpose()?,
            size: u64::try_from(size).unwrap_or(0),
            modified_ms,
            rev,
        })
    })())
}

pub(super) fn collect<T>(rows: impl Iterator<Item = rusqlite::Result<Result<T>>>) -> Result<Vec<T>> {
    rows.map(|r| r.map_err(sql)?).collect()
}

pub(crate) const SCHEMA: &str = "
CREATE TABLE library(
    id TEXT PRIMARY KEY, name TEXT NOT NULL, folder TEXT NOT NULL UNIQUE,
    owner INTEGER REFERENCES member(id), head INTEGER NOT NULL DEFAULT 0, created_ms INTEGER NOT NULL);
CREATE TABLE file(
    library TEXT NOT NULL REFERENCES library(id) ON DELETE CASCADE,
    key TEXT NOT NULL, folded TEXT NOT NULL, path TEXT NOT NULL, doc TEXT NOT NULL,
    hash TEXT, size INTEGER NOT NULL, modified_ms INTEGER, rev INTEGER NOT NULL,
    PRIMARY KEY(library, key)) WITHOUT ROWID;
CREATE INDEX file_rev ON file(library, rev);
CREATE INDEX file_folded ON file(library, folded);
CREATE INDEX file_doc ON file(library, doc);
CREATE TABLE revision(
    library TEXT NOT NULL REFERENCES library(id) ON DELETE CASCADE,
    rev INTEGER NOT NULL, mark INTEGER NOT NULL, doc TEXT NOT NULL, path TEXT NOT NULL, hash TEXT,
    size INTEGER NOT NULL, member INTEGER REFERENCES member(id), device TEXT, at_ms INTEGER NOT NULL,
    -- 什么时候被下一版换下来的。还是最新的就是空的，一直留着。
    replaced_ms INTEGER,
    PRIMARY KEY(library, rev)) WITHOUT ROWID;
CREATE INDEX revision_doc ON revision(library, doc, rev);
CREATE TABLE blob(hash TEXT PRIMARY KEY, bytes BLOB NOT NULL);
";
