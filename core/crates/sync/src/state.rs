//! 同步要记住的东西：基线、旧内容、冲突、等人确认的删除。
//!
//! 放在应用数据目录里，一台设备一份，不进用户的文件夹，也不上传。

use std::collections::HashMap;
use std::path::Path;
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use bytes::Bytes;
use markio_base::{Code, ContentHash, DocId, Error, PathKey, RelPath, Result};
use markio_sources::Version;
use rusqlite::{Connection, OptionalExtension, Row, params};
use serde::{Deserialize, Serialize};

const LAYOUT: i64 = 1;

/// 旧内容默认留 90 天。
pub const KEEP_HISTORY_MS: i64 = 90 * 24 * 60 * 60 * 1000;

/// 哪个本地文件夹和哪个来源配成一对。地址、账号、根目录有一样变了就是新的一对，
/// 从零比对，绝不沿用旧记录。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct Binding(i64);

/// 基线：对方某一版的内容，而且本地这份是从它改出来的。
///
/// 整个引擎只靠这一条来判断“谁动过”。先把对方的内容并进本地，再推进基线，
/// 所以任何时候中断都只会多合并一次，不会丢。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Base {
    pub doc: DocId,
    pub path: RelPath,
    pub hash: ContentHash,
    pub size: u64,
    pub version: Version,
    /// 来源给的稳定编号。
    pub id: Option<String>,
    /// 弱版本标记看不出同一秒内的第二次修改，刚写过的要再读一次才放心。
    pub settled: bool,
}

/// 为什么留了这份旧内容。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Why {
    /// 被对方的新版本替换前。
    Replaced,
    /// 合并前的本地版本。
    Merged,
    /// 对方删了，本地移进回收站前。
    Trashed,
    /// 本地删了，去删对方那份之前。
    RemovedRemotely,
    /// 覆盖对方的内容前。
    Overwritten,
    /// 在这台设备上动手改之前。
    Edited,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Kept {
    pub id: i64,
    pub doc: DocId,
    pub path: RelPath,
    pub hash: ContentHash,
    pub at_ms: i64,
    pub why: Why,
}

/// 一处没合上的冲突，等人来选。三份原文都在，界面随时能重新算出怎么并排。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Conflict {
    pub id: i64,
    pub path: RelPath,
    /// 本地那一份另存到了哪里。
    pub copy: RelPath,
    pub base: Option<ContentHash>,
    pub local: ContentHash,
    pub remote: ContentHash,
    pub at_ms: i64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Side {
    Local,
    Remote,
}

impl Side {
    fn as_str(self) -> &'static str {
        match self {
            Side::Local => "local",
            Side::Remote => "remote",
        }
    }
}

/// 写给只能先看再写的来源以后，还没再看一眼确认的一次。
///
/// 别人看的时候还没有我这一版，写下去却正好盖在上面，这种事只有回头再看才知道。
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Unsure {
    /// 我写之前那边是哪一版。新建的没有。
    pub before: Option<ContentHash>,
    pub at_ms: i64,
    /// 对方记的写入时间。
    pub modified_ms: Option<i64>,
    /// 还没过一分钟，对方就换了一版。
    pub crossed: bool,
}

pub struct SyncState {
    db: Mutex<Connection>,
}

impl SyncState {
    pub fn open(file: &Path) -> Result<Self> {
        if let Some(folder) = file.parent() {
            std::fs::create_dir_all(folder)?;
        }
        Self::prepare(Connection::open(file).map_err(db)?)
    }

    pub fn in_memory() -> Result<Self> {
        Self::prepare(Connection::open_in_memory().map_err(db)?)
    }

    fn prepare(db_conn: Connection) -> Result<Self> {
        db_conn.busy_timeout(Duration::from_secs(5)).map_err(db)?;
        // 基线丢了会退回从零比对，不丢字但会多出副本，所以每次提交都要落盘。
        db_conn
            .execute_batch("PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON;")
            .map_err(db)?;
        let layout: i64 = db_conn.query_row("PRAGMA user_version", [], |r| r.get(0)).map_err(db)?;
        if layout > LAYOUT {
            return Err(Error::unsupported("同步记录是更新版本的应用写的，请先升级"));
        }
        if layout == 0 {
            db_conn.execute_batch(&format!("BEGIN; {SCHEMA} PRAGMA user_version = {LAYOUT}; COMMIT;")).map_err(db)?;
        }
        Ok(Self { db: Mutex::new(db_conn) })
    }

    fn db(&self) -> MutexGuard<'_, Connection> {
        self.db.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn binding(&self, local: &str, remote: &str, now_ms: i64) -> Result<Binding> {
        let conn = self.db();
        conn.execute(
            "INSERT INTO binding(local, remote, created_ms) VALUES (?1, ?2, ?3) ON CONFLICT DO NOTHING",
            params![local, remote, now_ms],
        )
        .map_err(db)?;
        conn.query_row("SELECT id FROM binding WHERE local = ?1 AND remote = ?2", params![local, remote], |r| r.get(0))
            .map(Binding)
            .map_err(db)
    }

    /// 上一次从头到尾没出错地跑完是什么时候。
    pub fn last_ok_ms(&self, binding: Binding) -> Result<Option<i64>> {
        self.db().query_row("SELECT last_ok_ms FROM binding WHERE id = ?1", [binding.0], |r| r.get(0)).map_err(db)
    }

    /// 某个本地文件夹上一次同步好是什么时候，不管和谁同步。还没连上对方时界面先用它。
    pub fn last_ok_of(&self, local: &str) -> Result<Option<i64>> {
        let sql = "SELECT max(last_ok_ms) FROM binding WHERE local = ?1";
        self.db().query_row(sql, [local], |r| r.get(0)).map_err(db)
    }

    /// 某个本地文件夹里的这个文件，对方那里现在是哪一版。不用连上对方也说得出来。
    pub fn agreed_hash(&self, local: &str, key: &PathKey) -> Result<Option<ContentHash>> {
        let sql = "SELECT hash FROM base WHERE key = ?2 AND binding =
                   (SELECT id FROM binding WHERE local = ?1 ORDER BY coalesce(last_ok_ms, created_ms) DESC LIMIT 1)";
        let found: Option<String> =
            self.db().query_row(sql, params![local, key.as_str()], |r| r.get(0)).optional().map_err(db)?;
        found.map(|hash| hash.parse()).transpose()
    }

    pub fn mark_ok(&self, binding: Binding, now_ms: i64) -> Result<()> {
        self.db()
            .execute("UPDATE binding SET last_ok_ms = ?2 WHERE id = ?1", params![binding.0, now_ms])
            .map(drop)
            .map_err(db)
    }

    pub fn bases(&self, binding: Binding) -> Result<Vec<Base>> {
        let conn = self.db();
        let mut query = conn
            .prepare_cached(
                "SELECT doc, path, hash, size, version, id, settled FROM base WHERE binding = ?1 ORDER BY key",
            )
            .map_err(db)?;
        let rows = query.query_map([binding.0], read_base).map_err(db)?;
        rows.map(|row| row.map_err(db)?).collect()
    }

    pub fn base(&self, binding: Binding, key: &PathKey) -> Result<Option<Base>> {
        let sql = "SELECT doc, path, hash, size, version, id, settled FROM base WHERE binding = ?1 AND key = ?2";
        self.db().query_row(sql, params![binding.0, key.as_str()], read_base).optional().map_err(db)?.transpose()
    }

    /// 推进基线。`content` 是合并时要用的原文，不需要合并的大文件传 `None`。
    pub fn advance(&self, binding: Binding, old: Option<&PathKey>, base: &Base, content: Option<&[u8]>) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        let new = base.path.key();
        for key in old.into_iter().chain([&new]) {
            tx.execute("DELETE FROM base WHERE binding = ?1 AND key = ?2", params![binding.0, key.as_str()])
                .map_err(db)?;
            tx.execute("DELETE FROM intent WHERE binding = ?1 AND key = ?2", params![binding.0, key.as_str()])
                .map_err(db)?;
        }
        tx.execute(
            "INSERT INTO base(binding, key, doc, path, hash, size, version, id, settled)
             VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9)",
            params![
                binding.0,
                new.as_str(),
                base.doc.to_string(),
                base.path.as_str(),
                base.hash.to_string(),
                i64::try_from(base.size).unwrap_or(i64::MAX),
                serde_json::to_string(&base.version).map_err(|e| Error::internal(e.to_string()))?,
                base.id,
                base.settled,
            ],
        )
        .map_err(db)?;
        if let Some(bytes) = content {
            put_blob(&tx, base.hash, bytes)?;
        }
        tx.commit().map_err(db)
    }

    pub fn forget(&self, binding: Binding, key: &PathKey) -> Result<()> {
        self.trust(binding, key)?;
        self.db()
            .execute("DELETE FROM base WHERE binding = ?1 AND key = ?2", params![binding.0, key.as_str()])
            .map(drop)
            .map_err(db)
    }

    /// 写给对方之前先记下打算写什么。
    ///
    /// 写成功了但回应没收到时，下次看见对方正好是这份内容，就知道是自己写的，
    /// 不会把它当成别人的修改来合并。基线一推进，记录就清掉。`content` 是原文，太大的不存。
    pub fn intend(&self, binding: Binding, key: &PathKey, hash: ContentHash, content: Option<&[u8]>) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        tx.execute(
            "INSERT OR IGNORE INTO intent(binding, key, hash) VALUES (?1, ?2, ?3)",
            params![binding.0, key.as_str(), hash.to_string()],
        )
        .map_err(db)?;
        if let Some(bytes) = content {
            put_blob(&tx, hash, bytes)?;
        }
        tx.commit().map_err(db)
    }

    /// 打算写过去、还不知道成没成的几份。
    pub fn intents(&self, binding: Binding, key: &PathKey) -> Result<Vec<ContentHash>> {
        let conn = self.db();
        let mut query = conn.prepare_cached("SELECT hash FROM intent WHERE binding = ?1 AND key = ?2").map_err(db)?;
        let rows = query.query_map(params![binding.0, key.as_str()], |r| text(r, 0)).map_err(db)?;
        rows.map(|hash| hash.map_err(db)?.parse()).collect()
    }

    /// 又写过去一次。`since_ms` 以前的几次已经不可能再被谁盖掉。
    pub(crate) fn doubt(&self, binding: Binding, key: &PathKey, unsure: &Unsure, since_ms: i64) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        tx.execute(
            "DELETE FROM unsure WHERE binding = ?1 AND key = ?2 AND at_ms < ?3",
            params![binding.0, key.as_str(), since_ms],
        )
        .map_err(db)?;
        let before = unsure.before.map(|hash| hash.to_string());
        tx.execute(
            "INSERT INTO unsure(binding, key, before, at_ms, modified_ms) VALUES (?1, ?2, ?3, ?4, ?5)",
            params![binding.0, key.as_str(), before, unsure.at_ms, unsure.modified_ms],
        )
        .map_err(db)?;
        tx.commit().map_err(db)
    }

    /// 刚写过去对方就换了一版。
    pub(crate) fn crossed(&self, binding: Binding, key: &PathKey) -> Result<()> {
        let sql = "UPDATE unsure SET crossed = 1 WHERE binding = ?1 AND key = ?2";
        self.db().execute(sql, params![binding.0, key.as_str()]).map(drop).map_err(db)
    }

    /// 再看过一眼，心里有数了。
    pub(crate) fn trust(&self, binding: Binding, key: &PathKey) -> Result<()> {
        self.db()
            .execute("DELETE FROM unsure WHERE binding = ?1 AND key = ?2", params![binding.0, key.as_str()])
            .map(drop)
            .map_err(db)
    }

    /// 每一篇还没确认的几次，先写的在前。
    pub(crate) fn unsure(&self, binding: Binding) -> Result<HashMap<String, Vec<Unsure>>> {
        let conn = self.db();
        let mut query = conn
            .prepare_cached(
                "SELECT key, before, at_ms, modified_ms, crossed FROM unsure WHERE binding = ?1 ORDER BY id",
            )
            .map_err(db)?;
        let rows = query
            .query_map([binding.0], |r| {
                Ok((text(r, 0)?, r.get::<_, Option<String>>(1)?, r.get(2)?, r.get(3)?, r.get(4)?))
            })
            .map_err(db)?;
        let mut out: HashMap<String, Vec<Unsure>> = HashMap::new();
        for row in rows {
            let (key, before, at_ms, modified_ms, crossed) = row.map_err(db)?;
            let before = before.map(|hash| hash.parse()).transpose()?;
            out.entry(key).or_default().push(Unsure { before, at_ms, modified_ms, crossed });
        }
        Ok(out)
    }

    pub fn blob(&self, hash: ContentHash) -> Result<Option<Bytes>> {
        let bytes: Option<Vec<u8>> = self
            .db()
            .query_row("SELECT bytes FROM blob WHERE hash = ?1", [hash.to_string()], |r| r.get(0))
            .optional()
            .map_err(db)?;
        match bytes {
            // 这份内容要拿去合并，坏了就当没有，宁可留两份。
            Some(b) if ContentHash::of(&b) == hash => Ok(Some(b.into())),
            _ => Ok(None),
        }
    }

    /// 覆盖或删除任何内容之前，先把旧的留一份。
    pub fn keep(&self, doc: DocId, path: &RelPath, bytes: &[u8], why: Why, now_ms: i64) -> Result<()> {
        let hash = ContentHash::of(bytes);
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        put_blob(&tx, hash, bytes)?;
        tx.execute(
            "INSERT INTO kept(doc, path, hash, at_ms, why) VALUES (?1, ?2, ?3, ?4, ?5)",
            params![doc.to_string(), path.as_str(), hash.to_string(), now_ms, to_text(&why)?],
        )
        .map_err(db)?;
        tx.commit().map_err(db)
    }

    /// 某篇文档留下的旧内容，新的在前。不给编号就列全部。
    pub fn kept(&self, doc: Option<DocId>) -> Result<Vec<Kept>> {
        let conn = self.db();
        let mut query = conn
            .prepare_cached(
                "SELECT id, doc, path, hash, at_ms, why FROM kept WHERE ?1 IS NULL OR doc = ?1 ORDER BY at_ms DESC, id DESC",
            )
            .map_err(db)?;
        let rows = query
            .query_map([doc.map(|d| d.to_string())], |r| {
                Ok((r.get(0)?, text(r, 1)?, text(r, 2)?, text(r, 3)?, r.get(4)?, text(r, 5)?))
            })
            .map_err(db)?;
        rows.map(|row| {
            let (id, doc, path, hash, at_ms, why) = row.map_err(db)?;
            Ok(Kept { id, doc: doc.parse()?, path: path.parse()?, hash: hash.parse()?, at_ms, why: from_text(&why)? })
        })
        .collect()
    }

    /// 清掉过期的旧内容和没人再用的原文。
    pub fn sweep(&self, older_than_ms: i64) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        tx.execute("DELETE FROM kept WHERE at_ms < ?1", [older_than_ms]).map_err(db)?;
        tx.execute_batch(
            "DELETE FROM blob WHERE hash NOT IN (
                 SELECT hash FROM base UNION SELECT hash FROM kept UNION SELECT hash FROM intent
                 UNION SELECT before FROM unsure WHERE before IS NOT NULL
                 UNION SELECT local FROM conflict UNION SELECT remote FROM conflict
                 UNION SELECT base FROM conflict WHERE base IS NOT NULL);",
        )
        .map_err(db)?;
        tx.commit().map_err(db)
    }

    pub fn record_conflict(&self, binding: Binding, c: &Conflict, local: &[u8], remote: &[u8]) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        put_blob(&tx, c.local, local)?;
        put_blob(&tx, c.remote, remote)?;
        tx.execute(
            "INSERT INTO conflict(binding, path, copy, base, local, remote, at_ms) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)
             ON CONFLICT DO NOTHING",
            params![
                binding.0,
                c.path.as_str(),
                c.copy.as_str(),
                c.base.map(|h| h.to_string()),
                c.local.to_string(),
                c.remote.to_string(),
                c.at_ms
            ],
        )
        .map_err(db)?;
        tx.commit().map_err(db)
    }

    pub fn conflicts(&self, binding: Binding) -> Result<Vec<Conflict>> {
        let conn = self.db();
        let mut query = conn
            .prepare_cached(
                "SELECT id, path, copy, base, local, remote, at_ms FROM conflict WHERE binding = ?1 ORDER BY id",
            )
            .map_err(db)?;
        let rows = query
            .query_map([binding.0], |r| {
                Ok((
                    r.get(0)?,
                    text(r, 1)?,
                    text(r, 2)?,
                    r.get::<_, Option<String>>(3)?,
                    text(r, 4)?,
                    text(r, 5)?,
                    r.get(6)?,
                ))
            })
            .map_err(db)?;
        rows.map(|row| {
            let (id, path, copy, base, local, remote, at_ms) = row.map_err(db)?;
            Ok(Conflict {
                id,
                path: path.parse()?,
                copy: copy.parse()?,
                base: base.map(|h| h.parse()).transpose()?,
                local: local.parse()?,
                remote: remote.parse()?,
                at_ms,
            })
        })
        .collect()
    }

    pub fn settle_conflict(&self, id: i64) -> Result<()> {
        self.db().execute("DELETE FROM conflict WHERE id = ?1", [id]).map(drop).map_err(db)
    }

    /// 用户点头的那一批删除。只认这几个文件，批准之后又冒出来的不算。
    pub fn approve(&self, binding: Binding, side: Side, keys: &[PathKey]) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        for key in keys {
            tx.execute(
                "INSERT OR IGNORE INTO approved(binding, side, key) VALUES (?1, ?2, ?3)",
                params![binding.0, side.as_str(), key.as_str()],
            )
            .map_err(db)?;
        }
        tx.commit().map_err(db)
    }

    pub fn approved(&self, binding: Binding, side: Side) -> Result<std::collections::HashSet<String>> {
        let conn = self.db();
        let mut query = conn.prepare_cached("SELECT key FROM approved WHERE binding = ?1 AND side = ?2").map_err(db)?;
        let rows = query.query_map(params![binding.0, side.as_str()], |r| r.get(0)).map_err(db)?;
        rows.map(|r| r.map_err(db)).collect()
    }

    pub fn clear_approval(&self, binding: Binding, side: Side) -> Result<()> {
        self.db()
            .execute("DELETE FROM approved WHERE binding = ?1 AND side = ?2", params![binding.0, side.as_str()])
            .map(drop)
            .map_err(db)
    }
}

const SCHEMA: &str = "
CREATE TABLE binding(
    id INTEGER PRIMARY KEY, local TEXT NOT NULL, remote TEXT NOT NULL,
    created_ms INTEGER NOT NULL, last_ok_ms INTEGER, UNIQUE(local, remote));
CREATE TABLE base(
    binding INTEGER NOT NULL REFERENCES binding(id) ON DELETE CASCADE,
    key TEXT NOT NULL, doc TEXT NOT NULL, path TEXT NOT NULL, hash TEXT NOT NULL, size INTEGER NOT NULL,
    version TEXT NOT NULL, id TEXT, settled INTEGER NOT NULL, PRIMARY KEY(binding, key)) WITHOUT ROWID;
CREATE TABLE blob(hash TEXT PRIMARY KEY, bytes BLOB NOT NULL);
CREATE TABLE kept(
    id INTEGER PRIMARY KEY, doc TEXT NOT NULL, path TEXT NOT NULL, hash TEXT NOT NULL,
    at_ms INTEGER NOT NULL, why TEXT NOT NULL);
CREATE INDEX kept_doc ON kept(doc, at_ms);
CREATE TABLE conflict(
    id INTEGER PRIMARY KEY, binding INTEGER NOT NULL REFERENCES binding(id) ON DELETE CASCADE,
    path TEXT NOT NULL, copy TEXT NOT NULL, base TEXT, local TEXT NOT NULL, remote TEXT NOT NULL,
    at_ms INTEGER NOT NULL, UNIQUE(binding, copy));
CREATE TABLE intent(
    binding INTEGER NOT NULL REFERENCES binding(id) ON DELETE CASCADE,
    key TEXT NOT NULL, hash TEXT NOT NULL, PRIMARY KEY(binding, key, hash)) WITHOUT ROWID;
CREATE TABLE unsure(
    id INTEGER PRIMARY KEY, binding INTEGER NOT NULL REFERENCES binding(id) ON DELETE CASCADE,
    key TEXT NOT NULL, before TEXT, at_ms INTEGER NOT NULL, modified_ms INTEGER,
    crossed INTEGER NOT NULL DEFAULT 0);
CREATE INDEX unsure_key ON unsure(binding, key);
CREATE TABLE approved(
    binding INTEGER NOT NULL REFERENCES binding(id) ON DELETE CASCADE,
    side TEXT NOT NULL, key TEXT NOT NULL, PRIMARY KEY(binding, side, key)) WITHOUT ROWID;
";

fn put_blob(conn: &Connection, hash: ContentHash, bytes: &[u8]) -> Result<()> {
    // 已有的那份若是坏了，顺手换成好的。
    let put = "INSERT INTO blob(hash, bytes) VALUES (?1, ?2)
               ON CONFLICT(hash) DO UPDATE SET bytes = excluded.bytes WHERE bytes <> excluded.bytes";
    conn.prepare_cached(put).and_then(|mut q| q.execute(params![hash.to_string(), bytes])).map(drop).map_err(db)
}

fn read_base(r: &Row<'_>) -> rusqlite::Result<Result<Base>> {
    let (doc, path, hash, size) = (text(r, 0)?, text(r, 1)?, text(r, 2)?, r.get::<_, i64>(3)?);
    let (version, id, settled) = (text(r, 4)?, r.get(5)?, r.get(6)?);
    Ok((|| {
        Ok(Base {
            doc: doc.parse()?,
            path: path.parse()?,
            hash: hash.parse()?,
            size: u64::try_from(size).unwrap_or(0),
            version: from_text(&version)?,
            id,
            settled,
        })
    })())
}

fn text(r: &Row<'_>, i: usize) -> rusqlite::Result<String> {
    r.get(i)
}

fn to_text<T: Serialize>(value: &T) -> Result<String> {
    serde_json::to_string(value).map_err(|e| Error::internal(e.to_string()))
}

fn from_text<T: for<'a> Deserialize<'a>>(value: &str) -> Result<T> {
    serde_json::from_str(value).map_err(|_| Error::corrupt("同步记录看不懂"))
}

fn db(e: rusqlite::Error) -> Error {
    use rusqlite::ErrorCode as E;
    let code = match e.sqlite_error_code() {
        Some(E::DatabaseCorrupt | E::NotADatabase) => Code::Corrupt,
        Some(E::DiskFull) => Code::TooLarge,
        Some(E::CannotOpen | E::ReadOnly | E::SystemIoFailure | E::DatabaseBusy | E::DatabaseLocked) => Code::Io,
        _ => Code::Internal,
    };
    Error::new(code, format!("同步记录：{e}"))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn base(path: &str, text: &str) -> Base {
        Base {
            doc: DocId::generate(),
            path: path.parse().unwrap(),
            hash: ContentHash::of(text.as_bytes()),
            size: text.len() as u64,
            version: Version::Strong("v1".into()),
            id: Some("7".into()),
            settled: true,
        }
    }

    #[test]
    fn 换了地方就是新的一对() {
        let state = SyncState::in_memory().unwrap();
        let a = state.binding("本机", "旧服务器", 1).unwrap();
        state.advance(a, None, &base("茶.md", "茶"), Some("茶".as_bytes())).unwrap();
        assert_eq!(state.binding("本机", "旧服务器", 9).unwrap(), a);
        let b = state.binding("本机", "新服务器", 2).unwrap();
        assert!(state.bases(b).unwrap().is_empty());
        assert_eq!(state.bases(a).unwrap().len(), 1);
    }

    #[test]
    fn 基线能存能取能换位置() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join("数据/sync.db");
        let made = base("读书/茶.md", "茶");
        {
            let state = SyncState::open(&file).unwrap();
            let binding = state.binding("a", "b", 1).unwrap();
            state.advance(binding, None, &made, Some("茶".as_bytes())).unwrap();
        }
        let state = SyncState::open(&file).unwrap();
        let binding = state.binding("a", "b", 1).unwrap();
        assert_eq!(state.bases(binding).unwrap(), std::slice::from_ref(&made));
        assert_eq!(state.blob(made.hash).unwrap().as_deref(), Some("茶".as_bytes()));

        let moved = Base { path: "茶.md".parse().unwrap(), ..made.clone() };
        state.advance(binding, Some(&made.path.key()), &moved, None).unwrap();
        assert_eq!(state.bases(binding).unwrap(), [moved]);
    }

    #[test]
    fn 过期的旧内容会清掉但基线用的留着() {
        let state = SyncState::in_memory().unwrap();
        let binding = state.binding("a", "b", 1).unwrap();
        let used = base("a.md", "在用");
        state.advance(binding, None, &used, Some("在用".as_bytes())).unwrap();
        state.keep(used.doc, &used.path, "很旧".as_bytes(), Why::Replaced, 10).unwrap();
        state.keep(used.doc, &used.path, "较新".as_bytes(), Why::Merged, 100).unwrap();
        state.sweep(50).unwrap();
        assert_eq!(state.kept(Some(used.doc)).unwrap().iter().map(|k| k.why).collect::<Vec<_>>(), [Why::Merged]);
        assert!(state.blob(ContentHash::of("很旧".as_bytes())).unwrap().is_none());
        assert!(
            state.blob(used.hash).unwrap().is_some()
                && state.blob(ContentHash::of("较新".as_bytes())).unwrap().is_some()
        );
    }

    #[test]
    fn 更新版本写的记录不硬读() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join("sync.db");
        drop(SyncState::open(&file).unwrap());
        Connection::open(&file).unwrap().execute_batch("PRAGMA user_version = 99").unwrap();
        assert_eq!(SyncState::open(&file).err().unwrap().code(), Code::Unsupported);
    }
}
