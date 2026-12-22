//! 公开这件事要记住的：哪些文档想公开、点头时的原文、用过的网址、后台看到哪了。

use std::collections::{HashMap, HashSet};
use std::str::FromStr;

use markio_base::{ContentHash, DocId, Error, RelPath, Result};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};
use serde::Serialize;
use serde::de::DeserializeOwned;

use super::around::{Around, Public};
use super::files::Files;
use super::in_background;
use super::page::Map;
use crate::articles::{card, settings};
use crate::db::{Db, sql};
use crate::library::Change;

pub(crate) const SCHEMA: &str = "
-- 属性里写着要公开的文档，和它现在能不能公开。后台照着文件记，文件变了就跟着变。
CREATE TABLE wanted(
    library TEXT NOT NULL REFERENCES library(id) ON DELETE CASCADE, doc TEXT NOT NULL,
    path TEXT NOT NULL, hash TEXT NOT NULL,
    -- 语言没写就是空的，跟着站点走。
    title TEXT NOT NULL, slug TEXT NOT NULL, locale TEXT, section TEXT,
    -- 用到的图片是哪几版，和它们的文件名：图片换了，也算有改动。
    attachments TEXT NOT NULL, uses TEXT NOT NULL,
    -- 为什么不能公开。能公开的是空的。
    troubles TEXT NOT NULL,
    PRIMARY KEY(library, doc)
) WITHOUT ROWID;
-- 点头时的原文，和里面每个链接指到哪里。别的文章公开或撤下以后，拿它重新排版。
-- 只留在里面这一半，不推出去。
CREATE TABLE approved(
    library TEXT NOT NULL, doc TEXT NOT NULL, path TEXT NOT NULL,
    body TEXT NOT NULL, attachments TEXT NOT NULL, goes TEXT NOT NULL,
    PRIMARY KEY(library, doc),
    FOREIGN KEY(library, doc) REFERENCES article(library, doc) ON DELETE CASCADE
) WITHOUT ROWID;
-- 公开过的网址，撤下以后再公开还用它。
CREATE TABLE address(
    library TEXT NOT NULL REFERENCES library(id) ON DELETE CASCADE, doc TEXT NOT NULL, slug TEXT NOT NULL,
    PRIMARY KEY(library, doc)
) WITHOUT ROWID;
-- 每篇文档的别名，链接里可以写它。
CREATE TABLE alias(
    library TEXT NOT NULL REFERENCES library(id) ON DELETE CASCADE, doc TEXT NOT NULL, name TEXT NOT NULL,
    PRIMARY KEY(library, doc, name)
) WITHOUT ROWID;
-- 每个库的变更，后台看到哪里了。
CREATE TABLE watched(
    library TEXT PRIMARY KEY REFERENCES library(id) ON DELETE CASCADE, at TEXT NOT NULL
) WITHOUT ROWID;
";

/// 想公开的一篇，后台看过以后记下的样子。
#[derive(Debug, Clone)]
pub(super) struct Wanted {
    pub library: String,
    pub doc: DocId,
    pub path: RelPath,
    pub hash: ContentHash,
    pub title: String,
    /// 属性里写的或者推出来的，不一定用得上。
    pub slug: String,
    pub locale: Option<String>,
    pub group: Option<String>,
    pub attachments: ContentHash,
    pub uses: Vec<String>,
    pub troubles: Vec<String>,
}

/// 点头时的那一版原文。
#[derive(Debug, Clone)]
pub(super) struct Approved {
    pub library: String,
    pub doc: DocId,
    pub path: RelPath,
    pub text: String,
    pub attachments: ContentHash,
    pub goes: Map,
}

/// 后台看过的一篇。`wanted` 是空的，就是不想公开，或者已经没有了。
#[derive(Debug)]
pub(super) struct Seen {
    pub doc: DocId,
    /// 看的是第几次变更以后的样子。
    pub rev: i64,
    pub aliases: Vec<String>,
    pub wanted: Option<Wanted>,
}

impl Seen {
    pub fn unwanted(doc: DocId, rev: i64, aliases: Vec<String>) -> Self {
        Self { doc, rev, aliases, wanted: None }
    }
}

/// 访客说解决了几次、没解决几次。按网址和语言记。
pub(super) type Ratings = HashMap<(String, String), (i64, i64)>;

#[derive(Clone)]
pub(super) struct Store(pub Db);

impl Store {
    pub async fn around(&self) -> Result<Around> {
        self.0.call(|c| around(c)).await
    }

    /// 清单要的，是同一时刻的样子。
    pub async fn overview(&self) -> Result<(Vec<Wanted>, Around, Ratings)> {
        self.0
            .call(|c| {
                let tx = c.transaction().map_err(sql)?;
                Ok((all_wanted(&tx)?, around(&tx)?, ratings(&tx)?))
            })
            .await
    }

    /// 一个库里现在的全部文件。盘没接上也答得出来，用的是上次的记录。
    pub async fn files(&self, library: &str) -> Result<Files> {
        let library = library.to_owned();
        let (files, aliases) = self
            .0
            .call(move |c| {
                let files = rows(
                    c,
                    "SELECT path, doc, hash, size, rev FROM file WHERE library = ?1 AND hash IS NOT NULL",
                    [&library],
                    |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?)),
                )?;
                let aliases = rows(
                    c,
                    "SELECT a.name, f.path FROM alias a JOIN file f ON f.library = a.library AND f.doc = a.doc
                     WHERE a.library = ?1 AND f.hash IS NOT NULL",
                    [&library],
                    |r| Ok((r.get(0)?, r.get(1)?)),
                )?;
                Ok((files, aliases))
            })
            .await?;
        // 几万个名字要算一会儿，不占着数据库。
        in_background(move || {
            let file = |(path, doc, hash, size, rev): (String, String, String, i64, i64)| {
                let (path, hash) = (path.parse()?, Some(hash.parse()?));
                Ok(Change {
                    path,
                    doc: doc.parse()?,
                    hash,
                    size: u64::try_from(size).unwrap_or(0),
                    modified_ms: None,
                    rev,
                })
            };
            let files = files.into_iter().map(file).collect::<Result<_>>()?;
            let alias = |(name, path): (String, String)| Ok((name, path.parse()?));
            Ok(Files::new(files, aliases.into_iter().map(alias).collect::<Result<_>>()?))
        })
        .await
    }

    /// 这篇文档现在在哪。
    pub async fn place(&self, library: &str, doc: DocId) -> Result<Option<RelPath>> {
        let (library, doc) = (library.to_owned(), doc.to_string());
        self.0
            .call(move |c| {
                let found = c.query_row(
                    "SELECT path FROM file WHERE library = ?1 AND doc = ?2 AND hash IS NOT NULL",
                    [library, doc],
                    |r| read(r, 0),
                );
                found.optional().map_err(sql)
            })
            .await
    }

    /// 每一篇最近的一次变更是第几次。改名是先去掉旧的、再加上新的，最近那次才作数。
    pub async fn latest(&self, library: &str, docs: Vec<DocId>) -> Result<HashMap<DocId, i64>> {
        let library = library.to_owned();
        self.0
            .call(move |c| {
                let mut query =
                    c.prepare_cached("SELECT MAX(rev) FROM revision WHERE library = ?1 AND doc = ?2").map_err(sql)?;
                let mut latest = HashMap::new();
                for doc in docs {
                    let rev: Option<i64> =
                        query.query_row(params![library, doc.to_string()], |r| r.get(0)).map_err(sql)?;
                    latest.extend(rev.map(|rev| (doc, rev)));
                }
                Ok(latest)
            })
            .await
    }

    /// 这个库里记着想公开或者公开着的。
    pub async fn tracked(&self, library: &str) -> Result<HashSet<DocId>> {
        let library = library.to_owned();
        self.0
            .call(move |c| {
                let both =
                    "SELECT doc FROM wanted WHERE library = ?1 UNION SELECT doc FROM approved WHERE library = ?1";
                Ok(rows(c, both, [library], |r| read(r, 0))?.into_iter().collect())
            })
            .await
    }

    /// 用到了这些名字的文件的，有哪几篇。
    pub async fn users(&self, library: &str, names: HashSet<String>) -> Result<HashSet<DocId>> {
        let library = library.to_owned();
        self.0
            .call(move |c| {
                let all = rows(c, "SELECT doc, uses FROM wanted WHERE library = ?1", [library], |r| {
                    Ok((read(r, 0)?, r.get::<_, String>(1)?))
                })?;
                let mut users = HashSet::new();
                for (doc, uses) in all {
                    if from_json::<Vec<String>>(&uses)?.iter().any(|name| names.contains(name)) {
                        users.insert(doc);
                    }
                }
                Ok(users)
            })
            .await
    }

    /// 记下后台看过的这一批。
    pub async fn note(&self, library: &str, seen: Vec<Seen>) -> Result<()> {
        let library = library.to_owned();
        self.0
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                for one in seen {
                    let doc = one.doc.to_string();
                    run(&tx, "DELETE FROM alias WHERE library = ?1 AND doc = ?2", params![library, doc])?;
                    for name in one.aliases {
                        let add = "INSERT OR IGNORE INTO alias(library, doc, name) VALUES (?1, ?2, ?3)";
                        run(&tx, add, params![library, doc, name])?;
                    }
                    match one.wanted {
                        Some(wanted) => want(&tx, &wanted)?,
                        None => run(&tx, "DELETE FROM wanted WHERE library = ?1 AND doc = ?2", params![library, doc])?,
                    }
                }
                tx.commit().map_err(sql)
            })
            .await
    }

    pub async fn cursor(&self, library: &str) -> Result<Option<String>> {
        let library = library.to_owned();
        self.0
            .call(move |c| {
                c.query_row("SELECT at FROM watched WHERE library = ?1", [library], |r| r.get(0))
                    .optional()
                    .map_err(sql)
            })
            .await
    }

    pub async fn set_cursor(&self, library: &str, at: &str) -> Result<()> {
        let (library, at) = (library.to_owned(), at.to_owned());
        self.0
            .call(move |c| run(c, "INSERT OR REPLACE INTO watched(library, at) VALUES (?1, ?2)", params![library, at]))
            .await
    }

    /// 一个库里公开着的每一篇，点头时的原文。
    pub async fn approved(&self, library: &str) -> Result<Vec<Approved>> {
        let library = library.to_owned();
        self.0
            .call(move |c| {
                let all = rows(
                    c,
                    "SELECT doc, path, body, attachments, goes FROM approved WHERE library = ?1",
                    [&library],
                    |r| Ok((read(r, 0)?, read(r, 1)?, r.get(2)?, read(r, 3)?, r.get::<_, String>(4)?)),
                )?;
                let whole = |(doc, path, text, attachments, goes): (_, _, _, _, String)| {
                    Ok(Approved { library: library.clone(), doc, path, text, attachments, goes: from_json(&goes)? })
                };
                all.into_iter().map(whole).collect()
            })
            .await
    }
}

/// 记下想公开的一篇。
fn want(c: &Connection, one: &Wanted) -> Result<()> {
    run(
        c,
        "INSERT OR REPLACE INTO
         wanted(library, doc, path, hash, title, slug, locale, section, attachments, uses, troubles)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11)",
        params![
            one.library,
            one.doc.to_string(),
            one.path.as_str(),
            one.hash.to_string(),
            one.title,
            one.slug,
            one.locale,
            one.group,
            one.attachments.to_string(),
            to_json(&one.uses)?,
            to_json(&one.troubles)?
        ],
    )
}

/// 点头了：留下这一版原文，记住用的网址。那一篇要先公开出去。
pub(super) fn approve(tx: &Transaction<'_>, one: &Approved, slug: &str) -> Result<()> {
    let doc = one.doc.to_string();
    run(
        tx,
        "INSERT OR REPLACE INTO approved(library, doc, path, body, attachments, goes) VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
        params![one.library, doc, one.path.as_str(), one.text, one.attachments.to_string(), to_json(&one.goes)?],
    )?;
    run(tx, "INSERT OR REPLACE INTO address(library, doc, slug) VALUES (?1, ?2, ?3)", params![one.library, doc, slug])
}

fn around(c: &Connection) -> Result<Around> {
    let public = rows(
        c,
        "SELECT a.library, a.doc, a.source, m.name, p.path, p.attachments,
             a.slug, a.locale, a.title, a.section, a.updated_ms, a.page
         FROM article a LEFT JOIN member m ON m.id = a.by
         LEFT JOIN approved p ON p.library = a.library AND p.doc = a.doc",
        [],
        |r| {
            let origin = match r.get::<_, Option<String>>(4)? {
                Some(_) => Some((read(r, 4)?, read(r, 5)?)),
                None => None,
            };
            let (library, doc, source) = (r.get(0)?, read(r, 1)?, read(r, 2)?);
            Ok(Public { library, doc, card: card(r, 6)?, source, origin, by: r.get(3)? })
        },
    )?;
    let kept = rows(c, "SELECT library, doc, slug FROM address", [], |r| Ok(((r.get(0)?, read(r, 1)?), r.get(2)?)))?;
    Ok(Around { public, kept: kept.into_iter().collect(), locale: settings(c)?.locale })
}

fn all_wanted(c: &Connection) -> Result<Vec<Wanted>> {
    let all = rows(
        c,
        "SELECT library, doc, path, hash, title, slug, locale, section, attachments, uses, troubles FROM wanted",
        [],
        |r| {
            let (uses, troubles): (String, String) = (r.get(9)?, r.get(10)?);
            let wanted = Wanted {
                library: r.get(0)?,
                doc: read(r, 1)?,
                path: read(r, 2)?,
                hash: read(r, 3)?,
                title: r.get(4)?,
                slug: r.get(5)?,
                locale: r.get(6)?,
                group: r.get(7)?,
                attachments: read(r, 8)?,
                uses: vec![],
                troubles: vec![],
            };
            Ok((wanted, uses, troubles))
        },
    )?;
    let whole = |(wanted, uses, troubles): (Wanted, String, String)| {
        Ok(Wanted { uses: from_json(&uses)?, troubles: from_json(&troubles)?, ..wanted })
    };
    all.into_iter().map(whole).collect()
}

fn ratings(c: &Connection) -> Result<Ratings> {
    let counts = "SELECT slug, locale, SUM(solved != 0), SUM(solved = 0) FROM rating GROUP BY slug, locale";
    let all = rows(c, counts, [], |r| Ok(((r.get(0)?, r.get(1)?), (r.get(2)?, r.get(3)?))))?;
    Ok(all.into_iter().collect())
}

fn rows<T>(
    c: &Connection,
    query: &str,
    given: impl rusqlite::Params,
    row: impl FnMut(&Row<'_>) -> rusqlite::Result<T>,
) -> Result<Vec<T>> {
    let mut query = c.prepare_cached(query).map_err(sql)?;
    let rows = query.query_map(given, row).map_err(sql)?;
    rows.map(|row| row.map_err(sql)).collect()
}

fn run(c: &Connection, query: &str, given: impl rusqlite::Params) -> Result<()> {
    c.prepare_cached(query).and_then(|mut query| query.execute(given)).map(drop).map_err(sql)
}

/// 编号、哈希、路径都存成文字。
fn read<T: FromStr>(r: &Row<'_>, at: usize) -> rusqlite::Result<T> {
    r.get::<_, String>(at)?.parse().map_err(|_| rusqlite::Error::InvalidQuery)
}

fn to_json(value: &impl Serialize) -> Result<String> {
    serde_json::to_string(value).map_err(|e| Error::internal(e.to_string()))
}

fn from_json<T: DeserializeOwned>(text: &str) -> Result<T> {
    serde_json::from_str(text).map_err(|_| Error::corrupt("公开文章的记录读不出来"))
}
