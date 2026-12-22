//! 从外面取回来的：访客开口、问了没写过的、说解决了、要求删掉。

use std::collections::BTreeSet;
use std::sync::Arc;

use markio_base::Result;
use rusqlite::{OptionalExtension, Transaction, params};

use super::gaps::asked;
use super::{Desk, Kind, News, Sent, Words, add, ring};
use crate::db::{sql, wipe_log};
use crate::link::{Event, What};

impl Desk {
    /// 取到哪了。
    pub async fn cursor(&self) -> Result<(String, i64)> {
        self.db
            .call(|c| {
                let read = |key: &str| {
                    c.query_row("SELECT value FROM meta WHERE key = ?1", [key], |r| r.get::<_, String>(0))
                        .optional()
                        .map_err(sql)
                };
                let after = read("outside_after")?.and_then(|v| v.parse().ok()).unwrap_or(0);
                Ok((read("outside_epoch")?.unwrap_or_default(), after))
            })
            .await
    }

    /// 记下取回来的事，连同取到哪了，一次写完。中途断电就当没取过，下次重来。
    pub async fn absorb(&self, epoch: String, events: Vec<Event>) -> Result<()> {
        let (news, ready) = (self.news.clone(), Arc::clone(&self.ready));
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                // 断线很久以后一次取回几百件，同一段会话只说一次。
                let mut changed = BTreeSet::new();
                for event in &events {
                    changed.extend(apply(&tx, event)?);
                }
                save(&tx, "outside_epoch", &epoch)?;
                if let Some(last) = events.last() {
                    save(&tx, "outside_after", &last.seq.to_string())?;
                }
                tx.commit().map_err(sql)?;
                ring(&news, &ready, changed);
                if events.iter().any(|e| matches!(e.what, What::Forgotten { .. })) {
                    wipe_log(c)?;
                }
                Ok(())
            })
            .await
    }
}

/// 记下一件，返回因此变了的东西。
fn apply(tx: &Transaction<'_>, event: &Event) -> Result<Vec<News>> {
    let at = event.at_ms;
    match &event.what {
        What::Opened { talk, locale, about, contact } => {
            tx.execute(
                "INSERT OR IGNORE INTO talk(id, locale, about, contact, opened_ms, last_ms) VALUES (?1, ?2, ?3, ?4, ?5, ?5)",
                params![talk, locale, about, contact, at],
            )
            .map_err(sql)?;
            Ok(vec![News::Talk(talk.clone())])
        }
        What::Said { talk, n, text } => {
            // 外面的数据库从备份恢复过时，可能先收到后面的话。会话还没有就补一个。
            tx.execute(
                "INSERT OR IGNORE INTO talk(id, locale, opened_ms, last_ms) VALUES (?1, '', ?2, ?2)",
                params![talk, at],
            )
            .map_err(sql)?;
            let words = Words { text: text.clone(), cites: vec![] };
            if !add(tx, talk, Kind::Visitor, &words, None, &format!("v{n}"), Sent::Here, at)? {
                // 收过了，外面又给了一遍。
                return Ok(vec![]);
            }
            tx.execute(
                "UPDATE talk SET waiting_ms = COALESCE(waiting_ms, ?2), done = 0, last_ms = ?2 WHERE id = ?1",
                params![talk, at],
            )
            .map_err(sql)?;
            Ok(vec![News::Talk(talk.clone())])
        }
        What::Missed { question, locale } => asked(tx, question, locale, None, at).map(|_| vec![News::Gaps]),
        What::Rated { slug, locale, solved } => {
            tx.execute(
                "INSERT INTO rating(slug, locale, solved, at_ms) VALUES (?1, ?2, ?3, ?4)",
                params![slug, locale, solved, at],
            )
            .map_err(sql)?;
            Ok(vec![])
        }
        What::Solved { talk } => {
            tx.execute("UPDATE talk SET done = 1, waiting_ms = NULL WHERE id = ?1", [talk]).map_err(sql)?;
            Ok(vec![News::Talk(talk.clone())])
        }
        What::Forgotten { talk } => {
            forget(tx, talk)?;
            Ok(vec![News::Talk(talk.clone()), News::Gaps, News::Queued])
        }
    }
}

/// 访客要求删掉。他的原话可能已经记进缺口，也一起删。缺口的标题若正是他的话，换成别人问的
/// 那句；没有别人问过、也还没动笔，这个缺口就不留了。
fn forget(tx: &Transaction<'_>, talk: &str) -> Result<()> {
    tx.execute_batch("CREATE TEMP TABLE IF NOT EXISTS words(text TEXT); DELETE FROM words;").map_err(sql)?;
    tx.execute("INSERT INTO words SELECT text FROM asked WHERE talk = ?1", [talk]).map_err(sql)?;
    tx.execute("DELETE FROM asked WHERE talk = ?1", [talk]).map_err(sql)?;
    tx.execute("DELETE FROM gap WHERE doc IS NULL AND id NOT IN (SELECT gap FROM asked)", []).map_err(sql)?;
    tx.execute(
        "UPDATE gap SET question = COALESCE((SELECT text FROM asked WHERE gap = gap.id ORDER BY at_ms LIMIT 1), '')
         WHERE question IN (SELECT text FROM words)",
        [],
    )
    .map_err(sql)?;
    tx.execute("DELETE FROM words", []).map_err(sql)?;
    tx.execute("DELETE FROM outbox WHERE body ->> '$.talk' = ?1", [talk]).map_err(sql)?;
    tx.execute("DELETE FROM talk WHERE id = ?1", [talk]).map(drop).map_err(sql)
}

fn save(tx: &Transaction<'_>, key: &str, value: &str) -> Result<()> {
    tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES (?1, ?2)", [key, value]).map(drop).map_err(sql)
}
