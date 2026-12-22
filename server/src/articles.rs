//! 对外的文章：公开的是哪一篇的哪一版，外面现在该是什么样子。
//!
//! 公开的内容在这里另存一份。原文后来又改了，对外的还是点头时的那一版；外面那台机器
//! 换了，也从这里重新推过去。

use std::collections::HashSet;
use std::sync::{Arc, PoisonError, RwLock};

use bytes::Bytes;
use markio_base::{ContentHash, DocId, Error, Result};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};
use serde::{Deserialize, Serialize};
use tokio::sync::watch;

use crate::db::{Db, sql, wipe_log};
use crate::link::{Card, Page, Site};
use crate::shelf::Shelf;

pub const SCHEMA: &str = "
CREATE TABLE article(
    library TEXT NOT NULL REFERENCES library(id) ON DELETE CASCADE, doc TEXT NOT NULL,
    slug TEXT NOT NULL, locale TEXT NOT NULL, title TEXT NOT NULL, section TEXT,
    -- 点头时原文是哪一版，和由它排出来的网页。
    source TEXT NOT NULL, page TEXT NOT NULL, updated_ms INTEGER NOT NULL,
    by INTEGER REFERENCES member(id) ON DELETE SET NULL,
    PRIMARY KEY(library, doc), UNIQUE(slug, locale)
) WITHOUT ROWID;
CREATE TABLE shown(hash TEXT PRIMARY KEY, body BLOB NOT NULL);
";

/// 帮助中心自己的几样设置。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct Settings {
    pub name: String,
    pub theme: String,
    pub locale: String,
    pub widget_on: Vec<String>,
}

impl Default for Settings {
    fn default() -> Self {
        Self { name: "帮助中心".into(), theme: "native".into(), locale: "zh-Hans".into(), widget_on: vec![] }
    }
}

/// 已经公开的一篇。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Article {
    pub library: String,
    pub doc: DocId,
    /// 公开的是原文的哪一版。
    pub source: ContentHash,
    #[serde(flatten)]
    pub card: Card,
}

#[derive(Clone)]
pub struct Articles {
    db: Db,
    shelf: Arc<RwLock<Arc<Shelf>>>,
    /// 每变一次加一。信使看着它，变了就推。
    changed: watch::Sender<u64>,
}

impl Articles {
    pub async fn load(db: Db) -> Result<Self> {
        let shelf = db.call(|c| build(c)).await?;
        Ok(Self { db, shelf: Arc::new(RwLock::new(Arc::new(shelf))), changed: watch::channel(0).0 })
    }

    /// 已经公开的那些，坐席找出处用。和访客搜到的一样。
    pub fn shelf(&self) -> Arc<Shelf> {
        Arc::clone(&self.shelf.read().unwrap_or_else(PoisonError::into_inner))
    }

    pub fn watch(&self) -> watch::Receiver<u64> {
        self.changed.subscribe()
    }

    pub async fn settings(&self) -> Result<Settings> {
        self.db.call(|c| settings(c)).await
    }

    pub async fn set_settings(&self, new: Settings) -> Result<()> {
        let name = new.name.trim().chars().count();
        if name == 0 || name > 60 {
            return Err(Error::invalid("名字要在 1 到 60 个字之间"));
        }
        if let Some(bad) = new.widget_on.iter().find(|o| !is_origin(o)) {
            return Err(Error::invalid(format!("网站要写成 https://example.com 这样：{bad}")));
        }
        let body = serde_json::to_string(&new).map_err(|e| Error::internal(e.to_string()))?;
        let work = |tx: &Transaction<'_>| {
            tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES ('site', ?1)", [body]).map_err(sql).map(Some)
        };
        self.change(work).await.map(drop)
    }

    pub async fn all(&self) -> Result<Vec<Article>> {
        self.db.call(|c| articles(c)).await
    }

    pub async fn blob(&self, hash: ContentHash) -> Result<Option<Bytes>> {
        let body: Option<Vec<u8>> = self
            .db
            .call(move |c| {
                c.query_row("SELECT body FROM shown WHERE hash = ?1", [hash.to_string()], |r| r.get(0))
                    .optional()
                    .map_err(sql)
            })
            .await?;
        Ok(body.map(Bytes::from))
    }

    /// 公开这一版。`files` 是正文里用到的图片，编号必须和 `page.files` 对得上。
    pub async fn show(&self, article: Article, page: &Page, files: Vec<Bytes>, by: i64) -> Result<()> {
        let page = page.clone();
        self.change(move |tx| put(tx, &article, &page, &files, by).map(Some)).await.map(drop)
    }

    /// 撤下。返回原来是不是公开着。
    pub async fn withdraw(&self, library: &str, doc: DocId) -> Result<bool> {
        let library = library.to_owned();
        let gone = self.change(move |tx| Ok(take_down(tx, &library, doc)?.then_some(()))).await?;
        Ok(gone.is_some())
    }

    /// 改对外的内容。`work` 返回 `None` 是没有东西要改。
    ///
    /// 写进数据库、换上新的、告诉信使，都在后台线程里一口气做完：请求半路断开，也不会数据库里
    /// 撤下了、外面却还看得到。
    pub(crate) async fn change<T: Send + 'static>(
        &self,
        work: impl FnOnce(&Transaction<'_>) -> Result<Option<T>> + Send + 'static,
    ) -> Result<Option<T>> {
        let (shelf, changed) = (Arc::clone(&self.shelf), self.changed.clone());
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let Some(done) = work(&tx)? else { return Ok(None) };
                let new = build(&tx)?;
                sweep(&tx, &new)?;
                tx.commit().map_err(sql)?;
                *shelf.write().unwrap_or_else(PoisonError::into_inner) = Arc::new(new);
                changed.send_modify(|n| *n += 1);
                if let Err(e) = wipe_log(c) {
                    tracing::warn!("撤下的内容还留在数据库的日志里：{e}");
                }
                Ok(Some(done))
            })
            .await
    }
}

/// 公开一篇，或者换上新的一版。`files` 里可以缺先前已经存过的。
pub(crate) fn put(tx: &Transaction<'_>, article: &Article, page: &Page, files: &[Bytes], by: i64) -> Result<()> {
    let Article { library, doc, source, card } = article;
    if keep(tx, page, files)? != card.page {
        return Err(Error::internal("文章和它的编号对不上"));
    }
    let doc = doc.to_string();
    let taken: bool = tx
        .query_row(
            "SELECT EXISTS(SELECT 1 FROM article
             WHERE slug = ?1 AND locale = ?2 AND NOT (library = ?3 AND doc = ?4))",
            params![card.slug, card.locale, library, doc],
            |r| r.get(0),
        )
        .map_err(sql)?;
    if taken {
        return Err(Error::conflict(format!("网址已经被另一篇用了：{}", card.slug)));
    }
    tx.execute(
        "INSERT INTO article(library, doc, slug, locale, title, section, source, page, updated_ms, by)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)
         ON CONFLICT(library, doc) DO UPDATE SET slug = excluded.slug, locale = excluded.locale,
             title = excluded.title, section = excluded.section, source = excluded.source, page = excluded.page,
             updated_ms = excluded.updated_ms, by = excluded.by",
        params![
            library,
            doc,
            card.slug,
            card.locale,
            card.title,
            card.group,
            source.to_string(),
            card.page.to_string(),
            card.updated_ms,
            by
        ],
    )
    .map(drop)
    .map_err(sql)
}

/// 同一版原文重新排过，只换网页。什么时候公开的、谁点的头都不变。
pub(crate) fn reset(tx: &Transaction<'_>, library: &str, doc: DocId, page: &Page, files: &[Bytes]) -> Result<()> {
    let hash = keep(tx, page, files)?;
    tx.execute(
        "UPDATE article SET page = ?3 WHERE library = ?1 AND doc = ?2",
        params![library, doc.to_string(), hash.to_string()],
    )
    .map(drop)
    .map_err(sql)
}

/// 返回原来是不是公开着。
pub(crate) fn take_down(tx: &Transaction<'_>, library: &str, doc: DocId) -> Result<bool> {
    let gone = tx.execute("DELETE FROM article WHERE library = ?1 AND doc = ?2", params![library, doc.to_string()]);
    gone.map(|gone| gone > 0).map_err(sql)
}

/// 一篇的内容怎么存、它的编号是什么。
pub(crate) fn page_body(page: &Page) -> Result<(Vec<u8>, ContentHash)> {
    let body = serde_json::to_vec(page).map_err(|e| Error::internal(e.to_string()))?;
    let hash = ContentHash::of(&body);
    Ok((body, hash))
}

fn keep(tx: &Transaction<'_>, page: &Page, files: &[Bytes]) -> Result<ContentHash> {
    let (body, hash) = page_body(page)?;
    let files = files.iter().map(|file| (ContentHash::of(file), &file[..]));
    for (hash, body) in std::iter::once((hash, &body[..])).chain(files) {
        tx.execute("INSERT OR IGNORE INTO shown(hash, body) VALUES (?1, ?2)", params![hash.to_string(), body])
            .map_err(sql)?;
    }
    for file in &page.files {
        let there = "SELECT EXISTS(SELECT 1 FROM shown WHERE hash = ?1)";
        if !tx.query_row(there, [file.hash.to_string()], |r| r.get::<_, bool>(0)).map_err(sql)? {
            return Err(Error::internal("少了一张图片"));
        }
    }
    Ok(hash)
}

/// 照数据库里的，重新做一份对外的样子。
fn build(c: &Connection) -> Result<Shelf> {
    let Settings { name, theme, locale, widget_on } = settings(c)?;
    let cards: Vec<Card> = articles(c)?.into_iter().map(|a| a.card).collect();
    let pages = cards.iter().map(|card| page(c, card.page)).collect::<Result<Vec<_>>>()?;
    Ok(Shelf::build(Site { name, theme, locale, articles: cards, widget_on }, pages))
}

pub(crate) fn settings(c: &Connection) -> Result<Settings> {
    let body: Option<String> =
        c.query_row("SELECT value FROM meta WHERE key = 'site'", [], |r| r.get(0)).optional().map_err(sql)?;
    match body {
        Some(body) => serde_json::from_str(&body).map_err(|_| Error::corrupt("帮助中心的设置读不出来")),
        None => Ok(Settings::default()),
    }
}

fn articles(c: &Connection) -> Result<Vec<Article>> {
    let mut query = c
        .prepare(
            "SELECT library, doc, source, slug, locale, title, section, updated_ms, page FROM article
             ORDER BY section IS NULL, section, title, slug, locale",
        )
        .map_err(sql)?;
    type Raw = (String, String, String, Card);
    let rows = query.query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, card(r, 3)?))).map_err(sql)?;
    let broken = || Error::corrupt("公开的文章清单读不出来");
    rows.map(|row| {
        let (library, doc, source, card): Raw = row.map_err(sql)?;
        let (doc, source) = (doc.parse().map_err(|_| broken())?, source.parse().map_err(|_| broken())?);
        Ok(Article { library, doc, source, card })
    })
    .collect()
}

/// 从第 `at` 列起，依次是 slug、locale、title、section、updated_ms、page。
pub(crate) fn card(r: &Row<'_>, at: usize) -> rusqlite::Result<Card> {
    let page: String = r.get(at + 5)?;
    Ok(Card {
        slug: r.get(at)?,
        locale: r.get(at + 1)?,
        title: r.get(at + 2)?,
        group: r.get(at + 3)?,
        updated_ms: r.get(at + 4)?,
        page: page.parse().map_err(|_| rusqlite::Error::InvalidQuery)?,
    })
}

fn page(c: &Connection, hash: ContentHash) -> Result<Page> {
    let body: Option<Vec<u8>> = c
        .query_row("SELECT body FROM shown WHERE hash = ?1", [hash.to_string()], |r| r.get(0))
        .optional()
        .map_err(sql)?;
    let body = body.ok_or_else(|| Error::corrupt("少了一篇公开文章的内容"))?;
    serde_json::from_slice(&body).map_err(|_| Error::corrupt("公开文章的内容读不出来"))
}

/// 不再公开的内容当场删掉。
fn sweep(tx: &Transaction<'_>, shelf: &Shelf) -> Result<()> {
    let used: HashSet<String> = shelf.used().iter().map(ToString::to_string).collect();
    let known: Vec<String> = {
        let mut query = tx.prepare("SELECT hash FROM shown").map_err(sql)?;
        let rows = query.query_map([], |r| r.get(0)).map_err(sql)?;
        rows.map(|r| r.map_err(sql)).collect::<Result<_>>()?
    };
    for hash in known.iter().filter(|h| !used.contains(*h)) {
        tx.execute("DELETE FROM shown WHERE hash = ?1", [hash]).map_err(sql)?;
    }
    Ok(())
}

/// 协议加域名，可以带端口，不带路径。这一段会原样写进响应头，只许出现这些字符。
fn is_origin(text: &str) -> bool {
    let Some(host) = text.strip_prefix("https://").or_else(|| text.strip_prefix("http://")) else { return false };
    !host.is_empty() && host.bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b':'))
}
