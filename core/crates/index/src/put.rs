//! 放进来、去掉。

use markio_base::{ContentHash, DocId, RelPath, Result};
use markio_doc::links::key;
use rusqlite::{Connection, Params, Row, Transaction, TransactionBehavior, params};

use crate::content;
use crate::links::{self, Changes};
use crate::store::{Index, db, parsed};
use crate::traces::empty_journal;
use crate::{Attachment, Document, Known, Visibility};

impl Index {
    /// 某个来源里已经有哪些文件，各是哪一版。
    pub fn known(&self, source: &str) -> Result<Vec<Known>> {
        self.with(|conn| {
            let sql = "SELECT id, path, hash FROM doc WHERE source = ?1 ORDER BY place";
            let mut query = conn.prepare_cached(sql).map_err(db)?;
            let rows = query
                .query_map([source], |r| Ok((r.get(0)?, r.get(1)?, r.get::<_, Option<String>>(2)?)))
                .map_err(db)?;
            rows.map(|row| {
                let (id, path, hash): (String, String, _) = row.map_err(db)?;
                Ok(Known { id: parsed(&id)?, path: parsed(&path)?, hash: hash.map(|hash| parsed(&hash)).transpose()? })
            })
            .collect()
        })
    }

    /// 放进一批文档，编号相同的覆盖，内容没变的不重新切词。返回重新切了几篇。
    ///
    /// 要么整批都写进去，要么一篇也没有。写的时候别处查不了，边建索引边要能搜的话，一批
    /// 不要超过几百篇。
    pub fn put(&self, documents: &[Document]) -> Result<usize> {
        self.write(|tx, changes| {
            let mut written = 0;
            for document in documents {
                written += usize::from(put(tx, document, changes)?);
            }
            Ok(written)
        })
    }

    /// 放进一批附件。不放的话，指向它们的链接都会算成断的。
    pub fn put_attachments(&self, files: &[Attachment]) -> Result<()> {
        self.write(|tx, changes| {
            files.iter().try_for_each(|file| {
                let entry = Entry {
                    id: file.id,
                    source: &file.source,
                    path: &file.path,
                    title: file.path.name(),
                    hash: None,
                    modified_ms: 0,
                    visibility: file.visibility,
                };
                entry.register(tx, changes).map(drop)
            })
        })
    }

    /// 去掉文档或附件。返回去掉了几个，本来就没有的不算。
    pub fn remove(&self, ids: &[DocId]) -> Result<usize> {
        self.write(|tx, changes| {
            let mut removed = 0;
            for id in ids {
                if let Some(old) = Old::by_id(tx, *id)? {
                    old.remove(tx, changes)?;
                    removed += 1;
                }
            }
            Ok(removed)
        })
    }

    /// 整个来源都不要了。
    pub fn remove_source(&self, source: &str) -> Result<usize> {
        self.write(|tx, changes| {
            let all = Old::select(tx, "source = ?1", [source])?;
            all.iter().try_for_each(|old| old.remove(tx, changes))?;
            Ok(all.len())
        })
    }

    /// 整批写完以后再统一看链接指到哪里：先放进来的，也要能指向后放进来的。
    fn write<T>(&self, work: impl FnOnce(&Transaction<'_>, &mut Changes) -> Result<T>) -> Result<T> {
        self.with(|conn| {
            let tx = conn.transaction_with_behavior(TransactionBehavior::Immediate).map_err(db)?;
            let mut changes = Changes::default();
            let done = work(&tx, &mut changes)?;
            links::settle(&tx, &changes)?;
            let is_erased = changes.traces.erase(&tx)?;
            tx.commit().map_err(db)?;
            if is_erased {
                empty_journal(conn)?;
            }
            Ok(done)
        })
    }
}

/// 执行一句会反复用到的。
pub(crate) fn run(conn: &Connection, sql: &str, params: impl Params) -> Result<usize> {
    conn.prepare_cached(sql).and_then(|mut statement| statement.execute(params)).map_err(db)
}

fn put(tx: &Connection, document: &Document, changes: &mut Changes) -> Result<bool> {
    let title = document.title.trim();
    let entry = Entry {
        id: document.id,
        source: &document.source,
        path: &document.path,
        title: if title.is_empty() { document.path.stem() } else { title },
        hash: Some(document.hash),
        modified_ms: document.modified_ms,
        visibility: document.visibility,
    };
    let Some(no) = entry.register(tx, changes)? else { return Ok(false) };
    content::write(tx, no, entry.title, document, changes)?;
    changes.docs.insert(no);
    Ok(true)
}

/// 文档和附件都要登记的几样。
struct Entry<'a> {
    id: DocId,
    source: &'a str,
    path: &'a RelPath,
    title: &'a str,
    hash: Option<ContentHash>,
    modified_ms: i64,
    visibility: Visibility,
}

impl Entry<'_> {
    /// 登记它在哪里。内容要重新写时返回它的内部编号，这时旧的内容已经去掉了。
    fn register(&self, tx: &Connection, changes: &mut Changes) -> Result<Option<i64>> {
        self.make_room(tx, changes)?;
        let old = Old::by_id(tx, self.id)?;
        if let Some(old) = &old {
            if self.is_same_text(old) {
                let sql = "UPDATE doc SET modified_ms = ?2, public = ?3 WHERE no = ?1";
                if (old.modified_ms, old.public) != (self.modified_ms, self.is_public()) {
                    run(tx, sql, params![old.no, self.modified_ms, self.is_public()])?;
                }
                return Ok(None);
            }
            old.erase(tx, changes)?;
        }
        // 文件还在老地方时，指向它的链接不受影响，不用重新找。
        let stayed = old.as_ref().is_some_and(|old| old.source == self.source && old.path == self.path.as_str());
        if !stayed {
            old.iter().for_each(|old| changes.touch(&old.path));
            changes.touch(self.path.as_str());
        }
        self.save(tx).map(Some)
    }

    /// 同一个位置只能有一篇，换了编号就是换了一篇。
    fn make_room(&self, tx: &Connection, changes: &mut Changes) -> Result<()> {
        let (place, id) = (self.path.key(), self.id.to_string());
        let here = params![self.source, place.as_str(), id];
        let others = Old::select(tx, "source = ?1 AND place = ?2 AND id <> ?3", here)?;
        others.iter().try_for_each(|other| other.remove(tx, changes))
    }

    fn is_public(&self) -> bool {
        self.visibility == Visibility::Public
    }

    fn is_same_text(&self, old: &Old) -> bool {
        old.hash == self.hash.map(|hash| hash.to_string())
            && old.title == self.title
            && old.source == self.source
            && old.path == self.path.as_str()
    }

    fn save(&self, tx: &Connection) -> Result<i64> {
        let sql = "INSERT INTO doc (id, source, path, place, key, stem, title, hash, modified_ms, public)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)
             ON CONFLICT (id) DO UPDATE SET source = excluded.source, path = excluded.path, place = excluded.place,
                 key = excluded.key, stem = excluded.stem, title = excluded.title, hash = excluded.hash,
                 modified_ms = excluded.modified_ms, public = excluded.public, first = 0, last = -1, size = 0
             RETURNING no";
        let (path, place, name) = (self.path.as_str(), self.path.key(), key(self.path.name()));
        let row = params![
            self.id.to_string(),
            self.source,
            path,
            place.as_str(),
            key(path),
            links::stem(&name),
            self.title,
            self.hash.map(|hash| hash.to_string()),
            self.modified_ms,
            self.is_public()
        ];
        tx.prepare_cached(sql).and_then(|mut insert| insert.query_row(row, |r| r.get(0))).map_err(db)
    }
}

/// 已经登记过的一篇。
struct Old {
    no: i64,
    source: String,
    path: String,
    title: String,
    hash: Option<String>,
    modified_ms: i64,
    public: bool,
    /// 内容占着 `block` 里的哪几行。
    first: i64,
    last: i64,
}

impl Old {
    fn read(row: &Row<'_>) -> rusqlite::Result<Self> {
        Ok(Self {
            no: row.get(0)?,
            source: row.get(1)?,
            path: row.get(2)?,
            title: row.get(3)?,
            hash: row.get(4)?,
            modified_ms: row.get(5)?,
            public: row.get(6)?,
            first: row.get(7)?,
            last: row.get(8)?,
        })
    }

    fn select(tx: &Connection, which: &str, params: impl Params) -> Result<Vec<Self>> {
        let columns = "no, source, path, title, hash, modified_ms, public, first, last";
        let mut query = tx.prepare_cached(&format!("SELECT {columns} FROM doc WHERE {which}")).map_err(db)?;
        query.query_map(params, Self::read).and_then(Iterator::collect).map_err(db)
    }

    fn by_id(tx: &Connection, id: DocId) -> Result<Option<Self>> {
        Ok(Self::select(tx, "id = ?1", [id.to_string()])?.pop())
    }

    /// 去掉它的内容，登记还留着。
    fn erase(&self, tx: &Connection, changes: &mut Changes) -> Result<()> {
        let mut aliases = tx.prepare_cached("SELECT key FROM alias WHERE doc = ?1").map_err(db)?;
        for alias in aliases.query_map([self.no], |r| r.get(0)).map_err(db)? {
            changes.names.insert(alias.map_err(db)?);
        }
        run(tx, "DELETE FROM piece WHERE rowid BETWEEN ?1 AND ?2", [self.first, self.last])?;
        let mut blocks =
            tx.prepare_cached("DELETE FROM block WHERE no BETWEEN ?1 AND ?2 RETURNING text").map_err(db)?;
        for text in blocks.query_map([self.first, self.last], |r| r.get::<_, String>(0)).map_err(db)? {
            changes.traces.drop(&text.map_err(db)?);
        }
        run(tx, "DELETE FROM edge WHERE link IN (SELECT no FROM link WHERE doc = ?1)", [self.no])?;
        run(tx, "DELETE FROM need WHERE link IN (SELECT no FROM link WHERE doc = ?1)", [self.no])?;
        for table in ["link", "task", "heading", "tag", "alias"] {
            run(tx, &format!("DELETE FROM {table} WHERE doc = ?1"), [self.no])?;
        }
        Ok(())
    }

    fn remove(&self, tx: &Connection, changes: &mut Changes) -> Result<()> {
        self.erase(tx, changes)?;
        changes.touch(&self.path);
        changes.docs.remove(&self.no);
        run(tx, "DELETE FROM edge WHERE doc = ?1", [self.no])?;
        run(tx, "DELETE FROM doc WHERE no = ?1", [self.no]).map(drop)
    }
}
