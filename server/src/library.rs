//! 一个库：磁盘上的一个普通文件夹，加上数据库里的版本历史。
//!
//! 磁盘是真相。别人可能通过文件共享直接改里面的文件，所以每次动手之前都先看
//! 一眼磁盘，发现和记录不一样就先补一条“在外面改的”，再按它来核对版本。

mod scan;
mod steps;
mod trash;

use std::path::PathBuf;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use bytes::Bytes;
use markio_base::{Clock, Code, ContentHash, DocId, Error, RelPath, Result};
use markio_sources::local::LocalFolder;
use markio_sources::{Expect, Source, Version};
use rusqlite::{OptionalExtension, params};
use serde::Serialize;
use tokio::sync::{broadcast, watch};

use crate::db::{Db, sql};
use steps::{New, SELECT, Step, collect, cursor, head, known_cursor, read_change};
use trash::Trash;

pub(crate) use steps::SCHEMA;

/// 超过这个大小或者不是文字的，不留历史版本。
const TEXT_LIMIT: usize = 4 * 1024 * 1024;

/// 谁、在哪台设备上改的。`None` 表示绕过服务端直接改了磁盘上的文件。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct Who {
    pub member: Option<i64>,
    pub session: Option<i64>,
}

/// 一次变更以后，某个路径现在的样子。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Change {
    pub path: RelPath,
    pub doc: DocId,
    /// 没有了就是 `None`。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hash: Option<ContentHash>,
    pub size: u64,
    pub modified_ms: Option<i64>,
    /// 每改一次加一，整个库共用。
    pub rev: i64,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Revision {
    pub rev: i64,
    pub path: RelPath,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hash: Option<ContentHash>,
    pub size: u64,
    /// 名字。直接改磁盘的没有。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub by: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub device: Option<String>,
    pub at_ms: i64,
    /// 这一版的原文还在不在。
    pub kept: bool,
}

/// 写入的前提。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Need {
    Absent,
    Exactly(ContentHash),
}

#[derive(Debug, Clone, Serialize)]
pub struct Page {
    pub changes: Vec<Change>,
    /// 下次从这里接着看。
    pub cursor: String,
    pub more: bool,
}

/// 库现在是什么状况。`complete` 为假时，客户端不能把“列表里没有”当成删除。
#[derive(Debug, Clone, Default, Serialize)]
pub struct Health {
    pub complete: bool,
    pub checked_ms: Option<i64>,
    /// 看到了但没法管的文件。
    pub skipped: Vec<(String, String)>,
    /// 磁盘上突然少了的一大批，还没算删除。共用的库等管理员确认，私人的库等主人确认。
    pub missing: Vec<RelPath>,
    pub trouble: Option<String>,
}

pub struct Library {
    id: String,
    folder: LocalFolder,
    trash: Trash,
    /// 只有主人看得到的库。
    private: bool,
    db: Db,
    clock: Arc<dyn Clock>,
    /// 一个库同一时刻只有一个人在改，核对版本和写入才能算同一步。
    turn: tokio::sync::Mutex<()>,
    health: Mutex<Health>,
    head: watch::Sender<i64>,
    news: broadcast::Sender<(String, i64)>,
}

impl Library {
    pub(crate) async fn open(
        id: String,
        folder: LocalFolder,
        trash: PathBuf,
        private: bool,
        db: Db,
        clock: Arc<dyn Clock>,
        news: broadcast::Sender<(String, i64)>,
    ) -> Result<Self> {
        let key = id.clone();
        let head = watch::channel(db.call(move |c| head(c, &key)).await?).0;
        let (trash, turn, health) = (Trash::new(trash), tokio::sync::Mutex::new(()), Mutex::default());
        Ok(Self { id, folder, trash, private, db, clock, turn, health, head, news })
    }

    pub fn id(&self) -> &str {
        &self.id
    }

    pub fn health(&self) -> Health {
        self.lock_health().clone()
    }

    fn lock_health(&self) -> MutexGuard<'_, Health> {
        self.health.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// 现在的全部文件，和它对应的游标是同一时刻的。
    pub async fn everything(&self) -> Result<Page> {
        let id = self.id.clone();
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let mut query = tx
                    .prepare_cached(&format!("{SELECT} WHERE library = ?1 AND hash IS NOT NULL ORDER BY path"))
                    .map_err(sql)?;
                let changes = collect(query.query_map([&id], read_change).map_err(sql)?)?;
                let at = head(&tx, &id)?;
                Ok(Page { changes, cursor: cursor(&tx, &id, at)?, more: false })
            })
            .await
    }

    /// 某个游标之后变过的。游标太旧，或者数据库从备份恢复过，返回 `None`，让对方
    /// 重新拿一份完整的。
    pub async fn since(&self, at: &str, limit: usize) -> Result<Option<Page>> {
        let (id, at) = (self.id.clone(), at.to_owned());
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let Some(from) = known_cursor(&tx, &id, &at)? else {
                    return Ok(None);
                };
                let mut query = tx
                    .prepare_cached(&format!("{SELECT} WHERE library = ?1 AND rev > ?2 ORDER BY rev LIMIT ?3"))
                    .map_err(sql)?;
                let most = i64::try_from(limit + 1).unwrap_or(i64::MAX);
                let mut changes = collect(query.query_map(params![id, from, most], read_change).map_err(sql)?)?;
                let more = changes.len() > limit;
                changes.truncate(limit);
                let to = match changes.last() {
                    Some(last) if more => last.rev,
                    _ => head(&tx, &id)?,
                };
                Ok(Some(Page { changes, cursor: cursor(&tx, &id, to)?, more }))
            })
            .await
    }

    /// 清掉太旧的版本和没人再用的原文。每个文件最近的一版总是留着。
    ///
    /// 从被换下来那天算起，不是从写下那天：三年没动过的一篇今天被改坏了，昨天的样子也要找得回。
    pub async fn sweep(&self, older_than_ms: i64) -> Result<()> {
        let id = self.id.clone();
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                tx.execute("DELETE FROM revision WHERE library = ?1 AND replaced_ms < ?2", params![id, older_than_ms])
                    .map_err(sql)?;
                tx.execute("DELETE FROM blob WHERE hash NOT IN (SELECT hash FROM revision WHERE hash IS NOT NULL)", [])
                    .map_err(sql)?;
                tx.commit().map_err(sql)
            })
            .await
    }

    /// 等到有新变化，或者等够了时间。
    pub async fn wait(&self, at: &str, longest: std::time::Duration) {
        let seen = at.split('-').next().and_then(|n| n.parse::<i64>().ok()).unwrap_or(0);
        let mut head = self.head.subscribe();
        let _ = tokio::time::timeout(longest, head.wait_for(|now| *now != seen)).await;
    }

    pub async fn read(&self, path: &RelPath) -> Result<(Change, Bytes)> {
        let _turn = self.turn.lock().await;
        self.current(path).await?.ok_or_else(|| Error::not_found(format!("没有 {path}")))
    }

    pub async fn write(&self, path: &RelPath, bytes: Bytes, need: Need, who: Who) -> Result<(Change, bool)> {
        let _turn = self.turn.lock().await;
        if !self.folder.in_scope(path) {
            return Err(Error::invalid(format!("{path} 在这个库的排除规则里")));
        }
        let hash = ContentHash::of(&bytes);
        let current = self.current(path).await?;
        if !self.lock_health().missing.is_empty() {
            return Err(self.accident());
        }
        let (doc, old) = match (need, current) {
            // 已经是这份内容，多半是上次写成了但对方没收到回应。
            (_, Some((now, _))) if now.hash == Some(hash) => return Ok((now, false)),
            (Need::Absent, None) => {
                self.refuse_lookalike(path, None).await?;
                (DocId::generate(), None)
            }
            (Need::Exactly(v), Some((now, old))) if now.hash == Some(v) => (now.doc, Some((v, old))),
            (Need::Absent, Some(_)) => return Err(Error::conflict(format!("{path} 已经存在"))),
            (Need::Exactly(_), Some(_)) => {
                return Err(Error::conflict(format!("{path} 已经被别人改过")));
            }
            (Need::Exactly(_), None) => return Err(Error::conflict(format!("{path} 已经不在了"))),
        };
        let made = old.is_none();
        let receipt = match old {
            None => self.folder.write(path, bytes.clone(), Expect::Absent).await?,
            Some((version, old)) => self.replace(path, version, old, bytes.clone()).await?,
        };
        let new = New {
            path: path.clone(),
            doc,
            hash,
            bytes: text_only(&bytes),
            size: bytes.len(),
            modified_ms: receipt.modified_ms,
        };
        Ok((self.record(vec![Step::Put(new)], who).await?, made))
    }

    pub async fn remove(&self, path: &RelPath, need: ContentHash, who: Who) -> Result<()> {
        let _turn = self.turn.lock().await;
        let (now, _) = self.current(path).await?.ok_or_else(|| Error::not_found(format!("没有 {path}")))?;
        if now.hash != Some(need) {
            return Err(Error::conflict(format!("{path} 已经被别人改过")));
        }
        self.folder.remove(path, &Version::Strong(need.to_string())).await?;
        self.record(vec![Step::Gone(path.clone())], who).await.map(drop)
    }

    pub async fn rename(&self, from: &RelPath, to: &RelPath, need: ContentHash, who: Who) -> Result<Change> {
        let _turn = self.turn.lock().await;
        if !self.folder.in_scope(to) {
            return Err(Error::invalid(format!("{to} 在这个库的排除规则里")));
        }
        let Some((now, bytes)) = self.current(from).await? else {
            // 上次改成了但对方没收到回应。
            return match self.current(to).await? {
                Some((there, _)) if there.hash == Some(need) => Ok(there),
                _ => Err(Error::not_found(format!("没有 {from}"))),
            };
        };
        if now.hash != Some(need) {
            return Err(Error::conflict(format!("{from} 已经被别人改过")));
        }
        // 只改大小写时，不区分大小写的盘上“新名字”就是它自己。
        if from.folded_key() != to.folded_key() && self.current(to).await?.is_some() {
            return Err(Error::conflict(format!("{to} 已经存在")));
        }
        self.refuse_lookalike(to, Some(from)).await?;
        let receipt = self.folder.rename(from, to, &Version::Strong(need.to_string())).await?;
        let new = New {
            path: to.clone(),
            doc: now.doc,
            hash: need,
            bytes: text_only(&bytes),
            size: bytes.len(),
            modified_ms: receipt.modified_ms,
        };
        self.record(vec![Step::Gone(from.clone()), Step::Put(new)], who).await
    }

    pub async fn history(&self, doc: DocId) -> Result<Vec<Revision>> {
        let id = self.id.clone();
        self.db
            .call(move |c| {
                let mut query = c
                    .prepare_cached(
                        "SELECT r.rev, r.path, r.hash, r.size, m.name, r.device, r.at_ms, b.hash IS NOT NULL
                         FROM revision r LEFT JOIN member m ON m.id = r.member LEFT JOIN blob b ON b.hash = r.hash
                         WHERE r.library = ?1 AND r.doc = ?2 ORDER BY r.rev DESC",
                    )
                    .map_err(sql)?;
                let rows = query
                    .query_map(params![id, doc.to_string()], |r| {
                        let (path, hash): (String, Option<String>) = (r.get(1)?, r.get(2)?);
                        let (rev, size, by, device) = (r.get(0)?, r.get::<_, i64>(3)?, r.get(4)?, r.get(5)?);
                        let (at_ms, kept) = (r.get(6)?, r.get(7)?);
                        Ok((|| {
                            let (path, hash) = (path.parse()?, hash.map(|h| h.parse()).transpose()?);
                            Ok(Revision {
                                rev,
                                path,
                                hash,
                                size: u64::try_from(size).unwrap_or(0),
                                by,
                                device,
                                at_ms,
                                kept,
                            })
                        })())
                    })
                    .map_err(sql)?;
                collect(rows)
            })
            .await
    }

    /// 某一版的原文。
    pub async fn revision(&self, rev: i64) -> Result<(RelPath, Bytes)> {
        let id = self.id.clone();
        self.db
            .call(move |c| {
                let (path, bytes): (String, Vec<u8>) = c
                    .query_row(
                        "SELECT r.path, b.bytes FROM revision r JOIN blob b ON b.hash = r.hash WHERE r.library = ?1 AND r.rev = ?2",
                        params![id, rev],
                        |r| Ok((r.get(0)?, r.get(1)?)),
                    )
                    .optional()
                    .map_err(sql)?
                    .ok_or_else(|| Error::not_found("这一版的原文没有留下"))?;
                Ok((path.parse()?, bytes.into()))
            })
            .await
    }

    /// 某个路径现在的真实内容。和记录不一样就先补记。
    async fn current(&self, path: &RelPath) -> Result<Option<(Change, Bytes)>> {
        let known = self.known_at(path).await?;
        let object = match self.folder.read(path).await {
            Ok(object) => object,
            Err(e) if e.is(Code::NotFound) => {
                // 单看一个文件分不清是删了还是整个盘掉了，所以看一遍全部再下结论。
                if known.is_some() {
                    self.look_around().await?;
                    if self.known_at(path).await?.is_some() {
                        return Err(self.accident());
                    }
                }
                return Ok(None);
            }
            Err(e) => return Err(e),
        };
        let hash = ContentHash::of(&object.bytes);
        if let Some(known) = &known
            && known.hash == Some(hash)
        {
            return Ok(Some((known.clone(), object.bytes)));
        }
        let new = New {
            path: path.clone(),
            doc: known.map_or_else(DocId::generate, |c| c.doc),
            hash,
            size: object.bytes.len(),
            bytes: text_only(&object.bytes),
            modified_ms: object.modified_ms,
        };
        let change = self.record(vec![Step::Put(new)], Who::default()).await?;
        Ok(Some((change, object.bytes)))
    }

    async fn known_at(&self, path: &RelPath) -> Result<Option<Change>> {
        let (id, key) = (self.id.clone(), path.key());
        self.db
            .call(move |c| {
                c.query_row(
                    &format!("{SELECT} WHERE library = ?1 AND key = ?2 AND hash IS NOT NULL"),
                    params![id, key.as_str()],
                    read_change,
                )
                .optional()
                .map_err(sql)?
                .transpose()
            })
            .await
    }

    async fn known(&self) -> Result<Vec<Change>> {
        self.everything().await.map(|page| page.changes)
    }

    /// Mac 和 Windows 上放不下两个只差大小写的名字，从服务端就不让它出现。
    async fn refuse_lookalike(&self, path: &RelPath, except: Option<&RelPath>) -> Result<()> {
        let (id, folded) = (self.id.clone(), path.folded_key().as_str().to_owned());
        let except = except.map(|p| p.key().as_str().to_owned());
        let found: Option<String> = self
            .db
            .call(move |c| {
                c.query_row(
                    "SELECT path FROM file WHERE library = ?1 AND folded = ?2 AND hash IS NOT NULL AND key IS NOT ?3",
                    params![id, folded, except],
                    |r| r.get(0),
                )
                .optional()
                .map_err(sql)
            })
            .await?;
        match found {
            Some(other) => Err(Error::conflict(format!("已经有 {other}，只差大小写"))),
            None => Ok(()),
        }
    }

    /// 把一批变更记进数据库，一起成功或一起失败，然后通知在等的人。
    async fn record(&self, steps: Vec<Step>, who: Who) -> Result<Change> {
        let (id, now) = (self.id.clone(), self.clock.now_ms());
        let (last, head) = self
            .db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let mut last = None;
                for step in steps {
                    last = Some(step.apply(&tx, &id, who, now)?);
                }
                let head = head(&tx, &id)?;
                tx.commit().map_err(sql)?;
                Ok((last, head))
            })
            .await?;
        self.head.send_replace(head);
        self.announce();
        last.ok_or_else(|| Error::internal("没有要记的变更"))
    }

    /// 说一声这个库变了。
    pub(crate) fn announce(&self) {
        let _ = self.news.send((self.id.clone(), *self.head.borrow()));
    }

    fn accident(&self) -> Error {
        // 私人的库只有主人看得到，看到这句的就是他。
        let who = if self.private { "你" } else { "管理员" };
        Error::offline(format!("服务器上的文件夹突然少了很多文件，等{who}确认是不是磁盘没接上"))
    }
}

fn text_only(bytes: &Bytes) -> Option<Bytes> {
    (bytes.len() <= TEXT_LIMIT && std::str::from_utf8(bytes).is_ok()).then(|| bytes.clone())
}
