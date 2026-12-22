//! 删掉的字，什么时候要从文件里去干净。

use std::collections::HashSet;
use std::hash::{DefaultHasher, Hash, Hasher};

use markio_base::Result;
use rusqlite::Connection;

use crate::put::run;
use crate::store::db;

/// 一批改动里去掉了什么、藏起了什么。
///
/// 全文表删一行只是记一笔“不要了”，词要到以后合并时才真的去掉，平时不必管。可是原来写在
/// 正文里的密码挪进账号块以后，就不能还留在文件里。
///
/// 账号块里写了什么，索引看不到，只知道它占的地方变了。所以账号块变过、又有删掉的字还没
/// 去干净时，就去一次，不管两样是不是在同一篇、同一批里：先剪掉，过一会儿再贴进账号块，
/// 也是挪。只在账号块里打字，没有删掉别的，不会每存一次就去一次。
#[derive(Default)]
pub(crate) struct Traces {
    /// 去掉了、又没有原样写回来的块，记的是散列。
    dropped: HashSet<u64>,
    is_hiding: bool,
}

impl Traces {
    pub fn drop(&mut self, text: &str) {
        self.dropped.insert(hash(text));
    }

    pub fn keep(&mut self, text: &str) {
        self.dropped.remove(&hash(text));
    }

    /// 有账号块占的地方变了。
    pub fn hide(&mut self) {
        self.is_hiding = true;
    }

    /// 提交之前调用。返回 `true` 时，提交以后还要 [`empty_journal`]。
    pub fn erase(&self, tx: &Connection) -> Result<bool> {
        if !self.dropped.is_empty() {
            run(tx, "INSERT OR IGNORE INTO stale (no) VALUES (1)", [])?;
        }
        if !self.is_hiding || run(tx, "DELETE FROM stale", [])? == 0 {
            return Ok(false);
        }
        tx.execute_batch("INSERT INTO piece (piece) VALUES ('optimize')").map_err(db)?;
        Ok(true)
    }
}

/// 日志里还有改动之前的样子，并回库里再清空。
pub(crate) fn empty_journal(conn: &Connection) -> Result<()> {
    conn.execute_batch("PRAGMA wal_checkpoint(TRUNCATE)").map_err(db)
}

fn hash(text: &str) -> u64 {
    let mut hasher = DefaultHasher::new();
    text.hash(&mut hasher);
    hasher.finish()
}
