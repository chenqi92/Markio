//! 库文件：打开、结构、坏了怎么办。

use std::path::Path;
use std::str::FromStr;
use std::sync::{Mutex, PoisonError};
use std::time::Duration;

use markio_base::{Code, Error, Result};
use rusqlite::Connection;
use rusqlite::config::DbConfig;
use serde::{Deserialize, Serialize};

/// 库的结构和切词规则的版本，有一样变了就加一。
///
/// 解析出来的块变了也算：同一篇文档哈希没变，重新放进来会被跳过。
pub(crate) const LAYOUT: i64 = 1;

/// 本地索引：全文检索、链接图、标签、任务，以及给回答找出处。
///
/// 一个库文件只开一份，内部加锁，可以放心地在几个线程里共用。里面的东西都能从文档重新
/// 算出来，所以不做升级：结构变了、文件坏了，都清空重来。
pub struct Index {
    db: Mutex<Connection>,
}

impl Index {
    /// 打开，没有就新建。
    ///
    /// 打开以后先用 [`known`](Self::known) 对一遍，缺的、变了的重新放进来，不在了的去掉。
    /// 第一次用、换了版本、库坏过，走的都是这一条路。
    pub fn open(file: &Path) -> Result<Self> {
        if let Some(folder) = file.parent() {
            std::fs::create_dir_all(folder)?;
        }
        Self::prepare(Connection::open(file).map_err(db)?)
    }

    pub fn in_memory() -> Result<Self> {
        Self::prepare(Connection::open_in_memory().map_err(db)?)
    }

    fn prepare(conn: Connection) -> Result<Self> {
        conn.busy_timeout(Duration::from_secs(5)).map_err(db)?;
        conn.set_prepared_statement_cache_capacity(64);
        if !is_usable(&conn)? {
            reset(&conn)?;
        }
        // 丢了能重建，不必每次提交都等落盘；攒到十几兆再并回库里，头一回建索引时少等很多次。
        // 删掉的内容用零盖过去，不只是标成“空闲”。
        conn.execute_batch(
            "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA wal_autocheckpoint = 4000;
             PRAGMA secure_delete = ON; PRAGMA temp_store = MEMORY; PRAGMA cache_size = -16000;",
        )
        .map_err(db)?;
        Ok(Self { db: Mutex::new(conn) })
    }

    /// 借用连接做一件事。做到一半发现库坏了，就清空，下一次能正常用；这一次要报出去，
    /// 调用方才知道得把文档重新放一遍。
    pub(crate) fn with<T>(&self, work: impl FnOnce(&mut Connection) -> Result<T>) -> Result<T> {
        let mut conn = self.db.lock().unwrap_or_else(PoisonError::into_inner);
        let done = work(&mut conn);
        if done.as_ref().is_err_and(|error| error.is(Code::Corrupt)) {
            reset(&conn)?;
            return Err(Error::corrupt("索引坏了，已经清空，文档要重新放一遍"));
        }
        done
    }
}

/// 结构对不上、文件坏了，都不能接着用。别的程序占着、磁盘读不了是另一回事，要报出去。
fn is_usable(conn: &Connection) -> Result<bool> {
    let look = || {
        let layout: i64 = conn.query_row("PRAGMA user_version", [], |r| r.get(0))?;
        if layout != LAYOUT {
            return Ok(false);
        }
        // 只核对最要紧的一张，全查一遍要读完整个文件，打开就慢了。别处坏了，用到时会发现。
        let sound: String = conn.query_row("PRAGMA quick_check(doc)", [], |r| r.get(0))?;
        if sound != "ok" {
            return Ok(false);
        }
        conn.prepare("SELECT 1 FROM piece, block, heading, alias, tag, task, link, edge, need, stale LIMIT 0")
            .map(|_| true)
    };
    match look().map_err(db) {
        Err(error) if matches!(error.code(), Code::Corrupt | Code::Internal) => Ok(false),
        other => other,
    }
}

/// 清空重建。这是 SQLite 给坏掉的库准备的办法，不用删文件：别的进程正开着时，删了会乱。
fn reset(conn: &Connection) -> Result<()> {
    conn.flush_prepared_statement_cache();
    conn.set_db_config(DbConfig::SQLITE_DBCONFIG_RESET_DATABASE, true).map_err(db)?;
    let wiped = conn.execute_batch("VACUUM");
    conn.set_db_config(DbConfig::SQLITE_DBCONFIG_RESET_DATABASE, false).map_err(db)?;
    wiped.map_err(db)?;
    conn.execute_batch(&format!("BEGIN; {SCHEMA} PRAGMA user_version = {LAYOUT}; COMMIT;")).map_err(db)
}

/// 全文表 `piece` 一块一行，行号就是 `block` 里的编号。它不存原文，正文只在 `block` 里有
/// 一份。每篇文档的第一行是题目，标签和路径里的词也记在这一行。
const SCHEMA: &str = "
CREATE TABLE doc (
    no INTEGER PRIMARY KEY,
    id TEXT NOT NULL UNIQUE,
    source TEXT NOT NULL,
    path TEXT NOT NULL,
    place TEXT NOT NULL,
    key TEXT NOT NULL,
    stem TEXT NOT NULL,
    title TEXT NOT NULL,
    hash TEXT,
    modified_ms INTEGER NOT NULL,
    public INTEGER NOT NULL,
    first INTEGER NOT NULL DEFAULT 0,
    last INTEGER NOT NULL DEFAULT -1,
    size INTEGER NOT NULL DEFAULT 0,
    hidden INTEGER NOT NULL DEFAULT 0,
    UNIQUE (source, place)
) STRICT;
CREATE INDEX doc_rows ON doc (first, last, size, modified_ms, public) WHERE last >= first;
CREATE INDEX doc_key ON doc (source, key);
CREATE INDEX doc_stem ON doc (stem, source);
CREATE INDEX doc_time ON doc (modified_ms DESC);
CREATE TABLE alias (
    key TEXT NOT NULL, doc INTEGER NOT NULL, name TEXT NOT NULL, PRIMARY KEY (key, doc)
) STRICT, WITHOUT ROWID;
CREATE INDEX alias_doc ON alias (doc);
CREATE TABLE tag (
    key TEXT NOT NULL, doc INTEGER NOT NULL, name TEXT NOT NULL, PRIMARY KEY (key, doc)
) STRICT, WITHOUT ROWID;
CREATE INDEX tag_doc ON tag (doc);
CREATE TABLE heading (
    doc INTEGER NOT NULL, at INTEGER NOT NULL, parent INTEGER, text TEXT NOT NULL, PRIMARY KEY (doc, at)
) STRICT, WITHOUT ROWID;
CREATE TABLE task (
    doc INTEGER NOT NULL, at INTEGER NOT NULL, text TEXT NOT NULL,
    start INTEGER NOT NULL, stop INTEGER NOT NULL, mark INTEGER NOT NULL, mark_stop INTEGER NOT NULL,
    PRIMARY KEY (doc, at)
) STRICT, WITHOUT ROWID;
CREATE TABLE block (
    no INTEGER PRIMARY KEY,
    doc INTEGER NOT NULL,
    at INTEGER,
    kind TEXT NOT NULL,
    section INTEGER,
    last INTEGER,
    start INTEGER NOT NULL,
    stop INTEGER NOT NULL,
    text TEXT NOT NULL,
    linked TEXT
) STRICT;
CREATE TABLE link (
    no INTEGER PRIMARY KEY,
    doc INTEGER NOT NULL,
    kind TEXT NOT NULL,
    target TEXT NOT NULL,
    anchor TEXT,
    label TEXT,
    start INTEGER NOT NULL,
    stop INTEGER NOT NULL,
    block INTEGER,
    shown INTEGER,
    shown_stop INTEGER,
    goals INTEGER NOT NULL DEFAULT 0
) STRICT;
CREATE INDEX link_doc ON link (doc);
CREATE INDEX link_broken ON link (doc) WHERE goals = 0;
CREATE TABLE edge (
    link INTEGER NOT NULL, rank INTEGER NOT NULL, doc INTEGER NOT NULL, PRIMARY KEY (link, rank)
) STRICT, WITHOUT ROWID;
CREATE INDEX edge_doc ON edge (doc);
CREATE TABLE need (
    link INTEGER NOT NULL, key TEXT NOT NULL, PRIMARY KEY (link, key)
) STRICT, WITHOUT ROWID;
CREATE INDEX need_key ON need (key);
CREATE TABLE stale (no INTEGER PRIMARY KEY) STRICT;
CREATE VIRTUAL TABLE piece USING fts5(words, content = '', contentless_delete = 1, tokenize = 'ascii');
";

pub(crate) fn to_text<T: Serialize>(value: &T) -> Result<String> {
    serde_json::to_string(value).map_err(|e| Error::internal(e.to_string()))
}

pub(crate) fn from_text<T: for<'a> Deserialize<'a>>(value: &str) -> Result<T> {
    serde_json::from_str(value).map_err(|_| unreadable())
}

/// 读回写进去时好好的编号、路径。
pub(crate) fn parsed<T: FromStr>(value: &str) -> Result<T> {
    value.parse().map_err(|_| unreadable())
}

fn unreadable() -> Error {
    Error::corrupt("索引里的记录看不懂")
}

pub(crate) fn db(e: rusqlite::Error) -> Error {
    use rusqlite::Error as S;
    use rusqlite::ErrorCode as E;
    let code = match e.sqlite_error_code() {
        Some(E::DatabaseCorrupt | E::NotADatabase) => Code::Corrupt,
        Some(E::DiskFull) => Code::TooLarge,
        Some(E::CannotOpen | E::ReadOnly | E::SystemIoFailure | E::DatabaseBusy | E::DatabaseLocked) => Code::Io,
        Some(_) => Code::Internal,
        // 该在的行不在了，读出来的不是写进去的类型：都是库坏了。可以没有的，查的时候已经分开了。
        None => match e {
            S::QueryReturnedNoRows
            | S::FromSqlConversionFailure(..)
            | S::IntegralValueOutOfRange(..)
            | S::InvalidColumnType(..)
            | S::Utf8Error(..) => Code::Corrupt,
            _ => Code::Internal,
        },
    };
    Error::new(code, format!("索引：{e}"))
}
