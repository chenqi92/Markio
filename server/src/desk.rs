//! 客服里存着的东西：会话、回复、缺口、解决了没有。
//!
//! 会话从外面取回来以后，以这里的为准。外面的到期就删，访客要求删掉时两边一起删。

mod absorb;
mod gaps;

use std::sync::Arc;

use markio_base::{Clock, Code, Error, Result};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};
use serde::{Deserialize, Serialize};
use tokio::sync::{Notify, broadcast};

use crate::db::{Db, sql};
use crate::link::{Cite, Reply};
use crate::presence::Presence;

pub use gaps::{Asked, Gap};

/// 还没取走的消息攒到这么多，就不一条条留着了，听的人会知道自己落下了。
const BACKLOG: usize = 256;

pub const SCHEMA: &str = "
CREATE TABLE talk(
    id TEXT PRIMARY KEY, locale TEXT NOT NULL, about TEXT, contact TEXT,
    opened_ms INTEGER NOT NULL, last_ms INTEGER NOT NULL,
    -- 访客从什么时候开始等。回复过就是空的。
    waiting_ms INTEGER, done INTEGER NOT NULL DEFAULT 0
) WITHOUT ROWID;
CREATE TABLE line(
    talk TEXT NOT NULL REFERENCES talk(id) ON DELETE CASCADE, n INTEGER NOT NULL,
    kind TEXT NOT NULL, body TEXT NOT NULL, at_ms INTEGER NOT NULL,
    by INTEGER REFERENCES member(id) ON DELETE SET NULL,
    -- 访客那边的编号，或者回复的编号；重复收到时认得出。
    mark TEXT NOT NULL, state TEXT NOT NULL,
    PRIMARY KEY(talk, n), UNIQUE(talk, mark)
) WITHOUT ROWID;
CREATE TABLE outbox(seq INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT NOT NULL);
CREATE TABLE gap(
    id TEXT PRIMARY KEY, question TEXT NOT NULL, locale TEXT NOT NULL, opened_ms INTEGER NOT NULL,
    -- 写成了哪一篇，还没写就是空的。
    library TEXT, doc TEXT, closed_ms INTEGER
) WITHOUT ROWID;
CREATE TABLE asked(
    gap TEXT NOT NULL REFERENCES gap(id) ON DELETE CASCADE, text TEXT NOT NULL,
    talk TEXT REFERENCES talk(id) ON DELETE SET NULL, at_ms INTEGER NOT NULL
);
CREATE INDEX asked_gap ON asked(gap);
CREATE TABLE rating(slug TEXT NOT NULL, locale TEXT NOT NULL, solved INTEGER NOT NULL, at_ms INTEGER NOT NULL);
CREATE INDEX rating_slug ON rating(slug, locale);
";

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Talk {
    pub id: String,
    pub locale: String,
    pub about: Option<String>,
    pub contact: Option<String>,
    pub opened_ms: i64,
    pub last_ms: i64,
    pub waiting_ms: Option<i64>,
    pub done: bool,
    /// 列表里显示的最后一句。
    pub last: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Kind {
    Visitor,
    Reply,
    /// 只有自己人看得到，永远不送到外面。
    Note,
}

/// 一条回复送到哪了。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Sent {
    Here,
    /// 排着队，还没送到。
    Waiting,
    Done,
    /// 访客已经把会话删了。
    Gone,
    /// 外面不收，重发也没有用。
    Refused,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Line {
    pub n: i64,
    pub kind: Kind,
    pub text: String,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub cites: Vec<Cite>,
    pub at_ms: i64,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub by: Option<String>,
    pub sent: Sent,
}

/// 只看这几个数，每个点进去都是一件能做的事。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Numbers {
    pub waiting: i64,
    pub longest_wait_ms: Option<i64>,
    pub gaps: i64,
    /// 近 30 天看完说没解决、比说解决了的还多的文章。
    pub unhelpful: Vec<String>,
}

/// 要送到外面的东西，按先后一件一件送。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case", tag = "kind")]
pub enum Parcel {
    Reply(Reply),
    Close { talk: String, closed: bool },
}

/// 哪样东西变了。只说这么多，内容由听的人自己去取，所以漏掉一条也只是晚一点。
#[derive(Debug, Clone, PartialEq, Eq, PartialOrd, Ord)]
pub enum News {
    /// 有新的话、状态变了，或者有一条送到了。
    Talk(String),
    /// 谁在看、谁在写变了。`by` 是因为谁变的。
    Here {
        talk: String,
        by: i64,
    },
    Gaps,
    /// 还有几条没送到访客那边。
    Queued,
}

#[derive(Clone)]
pub struct Desk {
    db: Db,
    clock: Arc<dyn Clock>,
    /// 有东西要送出去了。
    pub ready: Arc<Notify>,
    /// 谁在看、谁在写。
    pub presence: Presence,
    news: broadcast::Sender<News>,
}

#[derive(Serialize, Deserialize)]
struct Words {
    text: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    cites: Vec<Cite>,
}

impl Desk {
    pub fn new(db: Db, clock: Arc<dyn Clock>) -> Self {
        let news = broadcast::channel(BACKLOG).0;
        let presence = Presence::new(Arc::clone(&clock), news.clone());
        Self { db, clock, ready: Arc::default(), presence, news }
    }

    pub fn news(&self) -> broadcast::Receiver<News> {
        self.news.subscribe()
    }

    /// 改数据库，改成了再说一声哪些东西变了。都在后台线程里做完：请求半路断开，也不会写进去
    /// 了却没人知道、没人去送。
    async fn change<T: Send + 'static>(
        &self,
        work: impl FnOnce(&Transaction<'_>) -> Result<(T, Vec<News>)> + Send + 'static,
    ) -> Result<T> {
        let (news, ready) = (self.news.clone(), Arc::clone(&self.ready));
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let (done, changed) = work(&tx)?;
                tx.commit().map_err(sql)?;
                ring(&news, &ready, changed);
                Ok(done)
            })
            .await
    }

    // ---------- 会话 ----------

    pub async fn talks(&self, done: bool) -> Result<Vec<Talk>> {
        self.db
            .call(move |c| {
                // 等得最久的排最前面，其余按最近的来。
                let mut query = c
                    .prepare(&format!(
                        "{TALK} WHERE t.done = ?1 ORDER BY t.waiting_ms IS NULL, t.waiting_ms, t.last_ms DESC LIMIT 500"
                    ))
                    .map_err(sql)?;
                let rows = query.query_map([done], talk).map_err(sql)?;
                rows.map(|r| r.map_err(sql)).collect()
            })
            .await
    }

    pub async fn talk(&self, id: &str) -> Result<(Talk, Vec<Line>)> {
        let id = id.to_owned();
        self.db
            .call(move |c| {
                let found = c.query_row(&format!("{TALK} WHERE t.id = ?1"), [&id], talk).optional().map_err(sql)?;
                Ok((found.ok_or_else(no_talk)?, lines(c, &id)?))
            })
            .await
    }

    /// 没有这段会话就报错。
    pub async fn must_exist(&self, talk: &str) -> Result<()> {
        let talk = talk.to_owned();
        self.db.call(move |c| there(c, &talk)).await
    }

    /// 回复访客。`after` 是坐席看到的最后一句。后面访客又说了话，或者同事已经回了，就先
    /// 不发，说清楚是哪一种，让他看过再决定。`None` 是一次告诉很多人，没有“看到哪了”。
    pub async fn reply(
        &self,
        talk: &str,
        by: (i64, String),
        text: String,
        cites: Vec<Cite>,
        after: Option<i64>,
    ) -> Result<Line> {
        let reply = Reply { id: ulid::Ulid::generate().to_string(), talk: talk.to_owned(), text, by: by.1, cites };
        let now = self.clock.now_ms();
        self.change(move |tx| {
            there(tx, &reply.talk)?;
            if let Some(after) = after {
                nothing_new(tx, &reply.talk, after, by.0)?;
            }
            let words = Words { text: reply.text.clone(), cites: reply.cites.clone() };
            add(tx, &reply.talk, Kind::Reply, &words, Some(by.0), &reply.id, Sent::Waiting, now)?;
            tx.execute(
                "UPDATE talk SET waiting_ms = NULL, done = 0, last_ms = ?2 WHERE id = ?1",
                params![reply.talk, now],
            )
            .map_err(sql)?;
            post(tx, &Parcel::Reply(reply.clone()))?;
            let sent = lines(tx, &reply.talk)?.pop().ok_or_else(no_talk)?;
            Ok((sent, vec![News::Talk(reply.talk), News::Queued]))
        })
        .await
    }

    pub async fn note(&self, talk: &str, by: i64, text: String) -> Result<()> {
        let (talk, now) = (talk.to_owned(), self.clock.now_ms());
        self.change(move |tx| {
            there(tx, &talk)?;
            let mark = ulid::Ulid::generate().to_string();
            add(tx, &talk, Kind::Note, &Words { text, cites: vec![] }, Some(by), &mark, Sent::Here, now)?;
            Ok(((), vec![News::Talk(talk)]))
        })
        .await
    }

    pub async fn finish(&self, talk: &str, done: bool) -> Result<()> {
        let talk = talk.to_owned();
        self.change(move |tx| {
            there(tx, &talk)?;
            tx.execute(
                "UPDATE talk SET done = ?2, waiting_ms = CASE WHEN ?2 THEN NULL ELSE waiting_ms END WHERE id = ?1",
                params![talk, done],
            )
            .map_err(sql)?;
            post(tx, &Parcel::Close { talk: talk.clone(), closed: done })?;
            Ok(((), vec![News::Talk(talk), News::Queued]))
        })
        .await
    }

    // ---------- 送出去 ----------

    pub async fn next_parcel(&self) -> Result<Option<(i64, Parcel)>> {
        self.db
            .call(|c| {
                let row = c
                    .query_row("SELECT seq, body FROM outbox ORDER BY seq LIMIT 1", [], |r| {
                        Ok((r.get(0)?, r.get::<_, String>(1)?))
                    })
                    .optional()
                    .map_err(sql)?;
                row.map(|(seq, body)| Ok((seq, serde_json::from_str(&body).map_err(|_| unreadable())?))).transpose()
            })
            .await
    }

    pub async fn delivered(&self, seq: i64, parcel: Parcel, sent: Sent) -> Result<()> {
        self.change(move |tx| {
            tx.execute("DELETE FROM outbox WHERE seq = ?1", [seq]).map_err(sql)?;
            let mut changed = vec![News::Queued];
            if let Parcel::Reply(reply) = parcel {
                tx.execute(
                    "UPDATE line SET state = ?3 WHERE talk = ?1 AND mark = ?2",
                    params![reply.talk, reply.id, word(&sent)?],
                )
                .map_err(sql)?;
                changed.push(News::Talk(reply.talk));
            }
            Ok(((), changed))
        })
        .await
    }

    pub async fn queued(&self) -> Result<i64> {
        self.db.call(|c| c.query_row("SELECT COUNT(*) FROM outbox", [], |r| r.get(0)).map_err(sql)).await
    }

    pub async fn numbers(&self) -> Result<Numbers> {
        let now = self.clock.now_ms();
        self.db
            .call(move |c| {
                let (waiting, oldest): (i64, Option<i64>) = c
                    .query_row(
                        "SELECT COUNT(*), MIN(waiting_ms) FROM talk WHERE done = 0 AND waiting_ms IS NOT NULL",
                        [],
                        |r| Ok((r.get(0)?, r.get(1)?)),
                    )
                    .map_err(sql)?;
                let gaps =
                    c.query_row("SELECT COUNT(*) FROM gap WHERE closed_ms IS NULL", [], |r| r.get(0)).map_err(sql)?;
                let mut query = c
                    .prepare(
                        "SELECT slug FROM rating WHERE at_ms > ?1 GROUP BY slug
                         HAVING SUM(solved = 0) > SUM(solved) AND SUM(solved = 0) > 1
                         ORDER BY SUM(solved = 0) - SUM(solved) DESC LIMIT 20",
                    )
                    .map_err(sql)?;
                let rows = query.query_map([now - 30 * DAY_MS], |r| r.get(0)).map_err(sql)?;
                let unhelpful = rows.map(|r| r.map_err(sql)).collect::<Result<_>>()?;
                Ok(Numbers { waiting, longest_wait_ms: oldest.map(|at| now - at), gaps, unhelpful })
            })
            .await
    }
}

/// 告诉听着的人哪些东西变了。排队要送的变了，顺便叫醒信使去看一眼。
fn ring(news: &broadcast::Sender<News>, ready: &Notify, changed: impl IntoIterator<Item = News>) {
    for one in changed {
        if one == News::Queued {
            ready.notify_one();
        }
        // 没人听着也没关系。
        let _ = news.send(one);
    }
}

const DAY_MS: i64 = 24 * 60 * 60 * 1000;

const TALK: &str = "
SELECT t.id, t.locale, t.about, t.contact, t.opened_ms, t.last_ms, t.waiting_ms, t.done,
    (SELECT body FROM line WHERE talk = t.id AND kind != 'note' ORDER BY n DESC LIMIT 1)
FROM talk t";

fn talk(r: &Row<'_>) -> rusqlite::Result<Talk> {
    let body: Option<String> = r.get(8)?;
    let last = body.and_then(|b| serde_json::from_str::<Words>(&b).ok()).map(|w| w.text).unwrap_or_default();
    Ok(Talk {
        id: r.get(0)?,
        locale: r.get(1)?,
        about: r.get(2)?,
        contact: r.get(3)?,
        opened_ms: r.get(4)?,
        last_ms: r.get(5)?,
        waiting_ms: r.get(6)?,
        done: r.get(7)?,
        last,
    })
}

fn lines(c: &Connection, talk: &str) -> Result<Vec<Line>> {
    let mut query = c
        .prepare(
            "SELECT l.n, l.kind, l.body, l.at_ms, m.name, l.state
             FROM line l LEFT JOIN member m ON m.id = l.by WHERE l.talk = ?1 ORDER BY l.n",
        )
        .map_err(sql)?;
    type Raw = (i64, String, String, i64, Option<String>, String);
    let rows = query
        .query_map([talk], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?, r.get(5)?)))
        .map_err(sql)?;
    rows.map(|row| {
        let (n, kind, body, at_ms, by, sent): Raw = row.map_err(sql)?;
        let Words { text, cites } = serde_json::from_str(&body).map_err(|_| unreadable())?;
        Ok(Line { n, kind: unword(&kind)?, text, cites, at_ms, by, sent: unword(&sent)? })
    })
    .collect()
}

/// 坐席看到的是不是最后一句。同事已经回了，和对方又说了话，接下来要做的事不一样，所以说清楚
/// 是哪一种。备注不算，访客看不到，回复也不用因此改。
fn nothing_new(c: &Connection, talk: &str, after: i64, me: i64) -> Result<()> {
    let (last, spoke): (i64, bool) = c
        .query_row(
            "SELECT COALESCE(MAX(n), 0), COALESCE(MAX(kind = 'visitor' AND n > ?2), 0) FROM line WHERE talk = ?1",
            params![talk, after],
            |r| Ok((r.get(0)?, r.get(1)?)),
        )
        .map_err(sql)?;
    let replied: Option<(Option<i64>, Option<String>)> = c
        .query_row(
            "SELECT l.by, m.name FROM line l LEFT JOIN member m ON m.id = l.by
             WHERE l.talk = ?1 AND l.kind = 'reply' AND l.n > ?2 ORDER BY l.n DESC LIMIT 1",
            params![talk, after],
            |r| Ok((r.get(0)?, r.get(1)?)),
        )
        .optional()
        .map_err(sql)?;
    let who = replied.map(|(by, name)| match name {
        // 多半是上次发出去了却没收到回音，或者用另一台设备回的。
        _ if by == Some(me) => "你已经".to_owned(),
        Some(name) => format!("{name} 已经"),
        None => "同事已经".to_owned(),
    });
    Err(Error::conflict(match (who, spoke) {
        (Some(who), false) => format!("{who}回复过了。先看看，还要发的话再发一次"),
        (Some(who), true) => format!("{who}回复过了，对方也说了新的话。先看看，还要发的话再发一次"),
        (None, true) => "对方又说了新的话。先看看，还要发的话再发一次".to_owned(),
        (None, false) if after > last => "这段会话和你看到的对不上，重新打开再发".to_owned(),
        (None, false) => return Ok(()),
    }))
}

/// 已经有同一个编号的就不再加，返回是不是新的。
#[allow(clippy::too_many_arguments)]
fn add(
    tx: &Transaction<'_>,
    talk: &str,
    kind: Kind,
    words: &Words,
    by: Option<i64>,
    mark: &str,
    sent: Sent,
    at: i64,
) -> Result<bool> {
    let body = serde_json::to_string(words).map_err(|e| Error::internal(e.to_string()))?;
    let added = tx
        .execute(
            "INSERT OR IGNORE INTO line(talk, n, kind, body, at_ms, by, mark, state)
             VALUES (?1, (SELECT COALESCE(MAX(n), 0) + 1 FROM line WHERE talk = ?1), ?2, ?3, ?4, ?5, ?6, ?7)",
            params![talk, word(&kind)?, body, at, by, mark, word(&sent)?],
        )
        .map_err(sql)?;
    Ok(added == 1)
}

fn post(tx: &Transaction<'_>, parcel: &Parcel) -> Result<()> {
    let body = serde_json::to_string(parcel).map_err(|e| Error::internal(e.to_string()))?;
    tx.execute("INSERT INTO outbox(body) VALUES (?1)", [body]).map(drop).map_err(sql)
}

fn there(c: &Connection, talk: &str) -> Result<()> {
    let there: bool =
        c.query_row("SELECT EXISTS(SELECT 1 FROM talk WHERE id = ?1)", [talk], |r| r.get(0)).map_err(sql)?;
    if there { Ok(()) } else { Err(no_talk()) }
}

/// 枚举在数据库里存成一个词，和接口里的一样。
fn word<T: Serialize>(value: &T) -> Result<String> {
    match serde_json::to_value(value) {
        Ok(serde_json::Value::String(word)) => Ok(word),
        _ => Err(Error::internal("不是一个词")),
    }
}

fn unword<T: for<'de> Deserialize<'de>>(word: &str) -> Result<T> {
    serde_json::from_value(word.into()).map_err(|_| unreadable())
}

fn no_talk() -> Error {
    Error::not_found("没有这段会话")
}

fn unreadable() -> Error {
    Error::new(Code::Corrupt, "会话记录读不出来")
}
