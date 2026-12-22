//! 外面这一半的数据库。

use std::path::Path;

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, Result};
use rusqlite::{Connection, OptionalExtension, Transaction, params};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

use crate::db::{Db, sql, wipe_log};
use crate::link::{Cite, Event, Page, Reply, Site, What};
use crate::shelf::Shelf;

/// 里面一直没来取时，最多攒这么多。
const MOST_EVENTS: i64 = 100_000;
/// 访客一段会话里最多说这么多句。
const MOST_LINES: i64 = 500;

const SCHEMA: &str = "
CREATE TABLE meta(key TEXT PRIMARY KEY, value BLOB NOT NULL) WITHOUT ROWID;
CREATE TABLE blob(hash TEXT PRIMARY KEY, body BLOB NOT NULL);
CREATE TABLE talk(
    id TEXT PRIMARY KEY, key BLOB NOT NULL, last_ms INTEGER NOT NULL, closed INTEGER NOT NULL DEFAULT 0
) WITHOUT ROWID;
CREATE TABLE said(
    talk TEXT NOT NULL REFERENCES talk(id) ON DELETE CASCADE, n INTEGER NOT NULL, visitor INTEGER NOT NULL,
    body TEXT NOT NULL, at_ms INTEGER NOT NULL, key TEXT NOT NULL,
    PRIMARY KEY(talk, n), UNIQUE(talk, key)
) WITHOUT ROWID;
CREATE TABLE event(seq INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT NOT NULL, at_ms INTEGER NOT NULL);
";

/// 会话里的一句，访客自己看到的样子。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Line {
    pub n: i64,
    pub visitor: bool,
    pub at_ms: i64,
    #[serde(flatten)]
    pub words: Words,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Words {
    pub text: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub by: Option<String>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub cites: Vec<Cite>,
}

/// 开一段会话要记的东西。
pub struct Opening {
    pub id: String,
    pub key: String,
    pub locale: String,
    pub about: Option<String>,
    pub contact: Option<String>,
    pub text: String,
    /// 访客那边给这句话起的编号，重发时认得出是同一句。
    pub once: String,
}

#[derive(Clone)]
pub struct Store(Db);

impl Store {
    pub async fn open(file: &Path) -> Result<Self> {
        let store = Self(Db::open(file, &[SCHEMA])?);
        // 数据库换过或者从备份恢复过，里面靠这个知道编号要从头来。
        let epoch = ulid::Ulid::generate().to_string();
        store
            .0
            .call(move |c| {
                c.execute("INSERT OR IGNORE INTO meta(key, value) VALUES ('epoch', ?1)", [epoch]).map(drop).map_err(sql)
            })
            .await?;
        Ok(store)
    }

    pub async fn epoch(&self) -> Result<String> {
        self.0.call(|c| c.query_row("SELECT value FROM meta WHERE key = 'epoch'", [], |r| r.get(0)).map_err(sql)).await
    }

    pub async fn set_code(&self, code: &str) -> Result<()> {
        let hash = digest(code);
        self.0
            .call(move |c| {
                c.execute("INSERT OR REPLACE INTO meta(key, value) VALUES ('code', ?1)", [hash]).map(drop).map_err(sql)
            })
            .await
    }

    pub async fn has_code(&self) -> Result<bool> {
        Ok(self.code().await?.is_some())
    }

    pub async fn is_code(&self, code: &str) -> Result<bool> {
        Ok(self.code().await?.is_some_and(|known| known == digest(code)))
    }

    async fn code(&self) -> Result<Option<Vec<u8>>> {
        self.0
            .call(|c| {
                c.query_row("SELECT value FROM meta WHERE key = 'code'", [], |r| r.get(0)).optional().map_err(sql)
            })
            .await
    }

    // ---------- 站点 ----------

    pub async fn site(&self) -> Result<Option<Site>> {
        let body: Option<String> = self
            .0
            .call(|c| {
                c.query_row("SELECT value FROM meta WHERE key = 'site'", [], |r| r.get(0)).optional().map_err(sql)
            })
            .await?;
        body.map(|b| serde_json::from_str(&b).map_err(|_| Error::corrupt("站点清单读不出来"))).transpose()
    }

    pub async fn keep(&self, hash: ContentHash, body: Bytes) -> Result<()> {
        self.0
            .call(move |c| {
                c.execute(
                    "INSERT OR IGNORE INTO blob(hash, body) VALUES (?1, ?2)",
                    params![hash.to_string(), &body[..]],
                )
                .map(drop)
                .map_err(sql)
            })
            .await
    }

    pub async fn blob(&self, hash: ContentHash) -> Result<Option<Bytes>> {
        let body: Option<Vec<u8>> = self
            .0
            .call(move |c| {
                c.query_row("SELECT body FROM blob WHERE hash = ?1", [hash.to_string()], |r| r.get(0))
                    .optional()
                    .map_err(sql)
            })
            .await?;
        Ok(body.map(Bytes::from))
    }

    pub async fn page(&self, hash: ContentHash) -> Result<Page> {
        let body = self.blob(hash).await?.ok_or_else(|| Error::corrupt("少了一篇文章的内容"))?;
        serde_json::from_slice(&body).map_err(|_| Error::corrupt("文章的内容读不出来"))
    }

    /// 用到的内容都在库里时才能调用，少一份就报错。
    pub async fn shelf(&self, site: Site) -> Result<Shelf> {
        let mut pages = Vec::with_capacity(site.articles.len());
        for card in &site.articles {
            pages.push(self.page(card.page).await?);
        }
        Ok(Shelf::build(site, pages))
    }

    pub async fn missing(&self, hashes: Vec<ContentHash>) -> Result<Vec<ContentHash>> {
        self.0
            .call(move |c| {
                let mut query = c.prepare("SELECT 1 FROM blob WHERE hash = ?1").map_err(sql)?;
                let mut missing = vec![];
                for hash in hashes {
                    if !query.exists([hash.to_string()]).map_err(sql)? {
                        missing.push(hash);
                    }
                }
                Ok(missing)
            })
            .await
    }

    /// 换上新的一份，不再用到的内容当场删掉：撤下的文章连图片一起消失。
    pub async fn replace_site(&self, site: &Site, used: Vec<ContentHash>) -> Result<()> {
        let body = serde_json::to_string(site).map_err(|e| Error::internal(e.to_string()))?;
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES ('site', ?1)", [body]).map_err(sql)?;
                tx.execute_batch("CREATE TEMP TABLE IF NOT EXISTS used(hash TEXT PRIMARY KEY); DELETE FROM used;")
                    .map_err(sql)?;
                {
                    let mut add = tx.prepare("INSERT OR IGNORE INTO used VALUES (?1)").map_err(sql)?;
                    for hash in used {
                        add.execute([hash.to_string()]).map_err(sql)?;
                    }
                }
                tx.execute("DELETE FROM blob WHERE hash NOT IN (SELECT hash FROM used)", []).map_err(sql)?;
                tx.commit().map_err(sql)?;
                wipe_log(c)
            })
            .await
    }

    // ---------- 会话 ----------

    pub async fn open_talk(&self, talk: Opening, now: i64) -> Result<i64> {
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                room(&tx)?;
                tx.execute(
                    "INSERT INTO talk(id, key, last_ms) VALUES (?1, ?2, ?3)",
                    params![talk.id, digest(&talk.key), now],
                )
                .map_err(sql)?;
                let Opening { id, locale, about, contact, text, once, .. } = talk;
                tell(&tx, &What::Opened { talk: id.clone(), locale, about, contact }, now)?;
                say(&tx, &id, &text, &once, now)?;
                let last = last_event(&tx)?;
                tx.commit().map_err(sql)?;
                Ok(last)
            })
            .await
    }

    /// 访客又说了一句。返回这一句的编号和最新的事件编号。
    pub async fn say(&self, talk: &str, text: String, once: String, now: i64) -> Result<(i64, i64)> {
        let talk = talk.to_owned();
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                room(&tx)?;
                let n = say(&tx, &talk, &text, &once, now)?;
                tx.execute("UPDATE talk SET closed = 0, last_ms = ?2 WHERE id = ?1", params![talk, now])
                    .map_err(sql)?;
                let last = last_event(&tx)?;
                tx.commit().map_err(sql)?;
                Ok((n, last))
            })
            .await
    }

    /// 编号和钥匙都对才给看。不对时一律说没有，不透露这个编号存不存在。
    pub async fn admit(&self, talk: &str, key: &str) -> Result<()> {
        let (talk, key) = (talk.to_owned(), digest(key));
        let known: bool = self
            .0
            .call(move |c| {
                c.query_row("SELECT EXISTS(SELECT 1 FROM talk WHERE id = ?1 AND key = ?2)", params![talk, key], |r| {
                    r.get(0)
                })
                .map_err(sql)
            })
            .await?;
        if known { Ok(()) } else { Err(Error::not_found("没有这段会话，可能已经过期")) }
    }

    pub async fn lines(&self, talk: &str, after: i64) -> Result<(Vec<Line>, bool)> {
        let talk = talk.to_owned();
        self.0
            .call(move |c| {
                let closed = c
                    .query_row("SELECT closed FROM talk WHERE id = ?1", [&talk], |r| r.get(0))
                    .optional()
                    .map_err(sql)?;
                let closed = closed.ok_or_else(|| Error::not_found("没有这段会话，可能已经过期"))?;
                let mut query = c
                    .prepare("SELECT n, visitor, body, at_ms FROM said WHERE talk = ?1 AND n > ?2 ORDER BY n")
                    .map_err(sql)?;
                let rows = query
                    .query_map(params![talk, after], |r| Ok((r.get(0)?, r.get(1)?, r.get::<_, String>(2)?, r.get(3)?)))
                    .map_err(sql)?;
                let mut lines = vec![];
                for row in rows {
                    let (n, visitor, body, at_ms) = row.map_err(sql)?;
                    let words = serde_json::from_str(&body).map_err(|_| Error::corrupt("会话读不出来"))?;
                    lines.push(Line { n, visitor, at_ms, words });
                }
                Ok((lines, closed))
            })
            .await
    }

    /// 里面送来的回复。同一条重发只留一条；会话已经没了返回 `false`。
    pub async fn deliver(&self, reply: Reply, now: i64) -> Result<bool> {
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let there: bool = tx
                    .query_row("SELECT EXISTS(SELECT 1 FROM talk WHERE id = ?1)", [&reply.talk], |r| r.get(0))
                    .map_err(sql)?;
                if !there {
                    return Ok(false);
                }
                let words = Words { text: reply.text, by: Some(reply.by), cites: reply.cites };
                add(&tx, &reply.talk, false, &words, &reply.id, now)?;
                tx.execute("UPDATE talk SET last_ms = ?2 WHERE id = ?1", params![reply.talk, now]).map_err(sql)?;
                tx.commit().map_err(sql)?;
                Ok(true)
            })
            .await
    }

    pub async fn close(&self, talk: &str, closed: bool) -> Result<()> {
        let talk = talk.to_owned();
        self.0
            .call(move |c| {
                c.execute("UPDATE talk SET closed = ?2 WHERE id = ?1", params![talk, closed]).map(drop).map_err(sql)
            })
            .await
    }

    /// 访客要求删掉。没取走的那些话也一起删，只留一条“请忘掉”。
    pub async fn forget(&self, talk: &str, now: i64) -> Result<i64> {
        let talk = talk.to_owned();
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                tx.execute("DELETE FROM talk WHERE id = ?1", [&talk]).map_err(sql)?;
                tx.execute("DELETE FROM event WHERE body ->> '$.talk' = ?1", [&talk]).map_err(sql)?;
                tell(&tx, &What::Forgotten { talk }, now)?;
                let last = last_event(&tx)?;
                tx.commit().map_err(sql)?;
                wipe_log(c)?;
                Ok(last)
            })
            .await
    }

    pub async fn forget_older(&self, before_ms: i64) -> Result<()> {
        self.0
            .call(move |c| {
                c.execute("DELETE FROM talk WHERE last_ms < ?1", [before_ms]).map_err(sql)?;
                wipe_log(c)
            })
            .await
    }

    // ---------- 告诉里面 ----------

    pub async fn tell(&self, what: What, now: i64) -> Result<i64> {
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                room(&tx)?;
                tell(&tx, &what, now)?;
                let last = last_event(&tx)?;
                tx.commit().map_err(sql)?;
                Ok(last)
            })
            .await
    }

    pub async fn last_event(&self) -> Result<i64> {
        self.0.call(|c| last_event(c)).await
    }

    /// `after` 以前的都已经被里面记下了，这里就不留了。
    pub async fn events(&self, after: i64, most: usize) -> Result<Vec<Event>> {
        self.0
            .call(move |c| {
                c.execute("DELETE FROM event WHERE seq <= ?1", [after]).map_err(sql)?;
                let mut query = c
                    .prepare("SELECT seq, body, at_ms FROM event WHERE seq > ?1 ORDER BY seq LIMIT ?2")
                    .map_err(sql)?;
                let most = i64::try_from(most).unwrap_or(i64::MAX);
                let rows = query
                    .query_map(params![after, most], |r| Ok((r.get(0)?, r.get::<_, String>(1)?, r.get(2)?)))
                    .map_err(sql)?;
                rows.map(|row| {
                    let (seq, body, at_ms) = row.map_err(sql)?;
                    let what = serde_json::from_str(&body).map_err(|_| Error::corrupt("记下的事读不出来"))?;
                    Ok(Event { seq, at_ms, what })
                })
                .collect()
            })
            .await
    }
}

fn say(tx: &Transaction<'_>, talk: &str, text: &str, once: &str, now: i64) -> Result<i64> {
    let words = Words { text: text.to_owned(), by: None, cites: vec![] };
    let (n, fresh) = add(tx, talk, true, &words, once, now)?;
    if fresh {
        tell(tx, &What::Said { talk: talk.to_owned(), n, text: text.to_owned() }, now)?;
    }
    Ok(n)
}

/// 同一个 `once` 只记一次，返回它的编号和是不是新的。
fn add(tx: &Transaction<'_>, talk: &str, visitor: bool, words: &Words, once: &str, now: i64) -> Result<(i64, bool)> {
    let known: Option<i64> = tx
        .query_row("SELECT n FROM said WHERE talk = ?1 AND key = ?2", params![talk, once], |r| r.get(0))
        .optional()
        .map_err(sql)?;
    if let Some(n) = known {
        return Ok((n, false));
    }
    let n: i64 =
        tx.query_row("SELECT COALESCE(MAX(n), 0) + 1 FROM said WHERE talk = ?1", [talk], |r| r.get(0)).map_err(sql)?;
    if visitor && n > MOST_LINES {
        return Err(Error::new(Code::RateLimited, "这段会话太长了，请重新开一段"));
    }
    let body = serde_json::to_string(words).map_err(|e| Error::internal(e.to_string()))?;
    tx.execute(
        "INSERT INTO said(talk, n, visitor, body, at_ms, key) VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
        params![talk, n, visitor, body, now, once],
    )
    .map_err(sql)?;
    Ok((n, true))
}

fn tell(tx: &Transaction<'_>, what: &What, now: i64) -> Result<()> {
    let body = serde_json::to_string(what).map_err(|e| Error::internal(e.to_string()))?;
    tx.execute("INSERT INTO event(body, at_ms) VALUES (?1, ?2)", params![body, now]).map(drop).map_err(sql)
}

fn last_event(c: &Connection) -> Result<i64> {
    c.query_row("SELECT COALESCE((SELECT seq FROM sqlite_sequence WHERE name = 'event'), 0)", [], |r| r.get(0))
        .map_err(sql)
}

fn room(tx: &Transaction<'_>) -> Result<()> {
    let waiting: i64 = tx.query_row("SELECT COUNT(*) FROM event", [], |r| r.get(0)).map_err(sql)?;
    if waiting < MOST_EVENTS { Ok(()) } else { Err(Error::offline("现在收不了新消息，请过一会儿再试")) }
}

fn digest(text: &str) -> Vec<u8> {
    Sha256::digest(text.as_bytes()).to_vec()
}
