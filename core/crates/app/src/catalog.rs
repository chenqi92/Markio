//! 每篇文档的编号，和列表上要显示的几样东西。
//!
//! 编号只存在这里，不写进用户的文件。应用里改名直接记下来；在外面改名的，靠“一次完整的
//! 列举里少了一个、多了一个、内容一样”认出来。

use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use markio_base::{Code, ContentHash, DocId, Error, PathKey, RelPath, Result};
use markio_sources::{Entry, Listing, Object};
use rusqlite::{Connection, OptionalExtension, Row, Transaction, params};

const LAYOUT: i64 = 1;

/// 不见了的文件，编号留这么久。盘重新插上、从回收站放回来，还是原来那一篇。
const REMEMBER_MS: i64 = 90 * 24 * 60 * 60 * 1000;

const SCHEMA: &str = "
CREATE TABLE doc (
    id TEXT PRIMARY KEY,
    place TEXT NOT NULL,
    key TEXT NOT NULL,
    path TEXT NOT NULL,
    hash TEXT,
    size INTEGER NOT NULL DEFAULT 0,
    modified_ms INTEGER NOT NULL DEFAULT 0,
    title TEXT,
    excerpt TEXT NOT NULL DEFAULT '',
    opened_ms INTEGER,
    gone_ms INTEGER,
    UNIQUE (place, key)
) STRICT, WITHOUT ROWID;
CREATE INDEX doc_recent ON doc (modified_ms) WHERE gone_ms IS NULL;
";

/// 一个文件。文档和附件都有编号。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Card {
    pub id: DocId,
    pub place: String,
    pub path: RelPath,
    /// 正文里的标题。没有就用文件名。
    pub title: Option<String>,
    /// 开头几句，列表里显示。
    pub excerpt: String,
    pub modified_ms: i64,
    pub opened_ms: Option<i64>,
    pub(crate) hash: Option<ContentHash>,
}

impl Card {
    pub fn name(&self) -> &str {
        self.title.as_deref().unwrap_or_else(|| self.path.stem())
    }

    /// 是不是合不上时另存的那一份。
    pub fn is_copy(&self) -> bool {
        markio_sync::original_of(&self.path).is_some()
    }
}

/// 一次核对看出来的变化。
#[derive(Debug, Default)]
pub(crate) struct Changes {
    /// 新的，或者内容变了的，要重新读。
    pub fresh: Vec<Card>,
    /// 只换了位置的：从哪里来，现在在哪里。
    pub moved: Vec<(RelPath, Card)>,
    pub gone: Vec<Card>,
}

impl Changes {
    pub fn is_empty(&self) -> bool {
        self.fresh.is_empty() && self.moved.is_empty() && self.gone.is_empty()
    }
}

pub(crate) struct Catalog {
    db: Mutex<Connection>,
}

const COLUMNS: &str = "id, place, path, title, excerpt, modified_ms, opened_ms, hash";

impl Catalog {
    pub fn open(file: &Path) -> Result<Self> {
        let conn = Connection::open(file).map_err(db)?;
        conn.busy_timeout(Duration::from_secs(5)).map_err(db)?;
        conn.execute_batch("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;").map_err(db)?;
        let layout: i64 = conn.query_row("PRAGMA user_version", [], |r| r.get(0)).map_err(db)?;
        match layout {
            0 => conn.execute_batch(&format!("BEGIN; {SCHEMA} PRAGMA user_version = {LAYOUT}; COMMIT;")).map_err(db)?,
            LAYOUT => {}
            _ => return Err(Error::unsupported("数据是更新的版本写的，请先更新应用")),
        }
        Ok(Self { db: Mutex::new(conn) })
    }

    fn db(&self) -> MutexGuard<'_, Connection> {
        self.db.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// 某个位置上那一篇的编号，没有就发一个。
    pub fn id(&self, place: &str, path: &RelPath) -> Result<DocId> {
        let conn = self.db();
        let known: Option<String> = conn
            .prepare_cached("SELECT id FROM doc WHERE place = ?1 AND key = ?2")
            .and_then(|mut q| q.query_row(params![place, path.key().as_str()], |r| r.get(0)).optional())
            .map_err(db)?;
        if let Some(id) = known {
            return id.parse();
        }
        let id = DocId::generate();
        conn.execute(
            "INSERT INTO doc (id, place, key, path) VALUES (?1, ?2, ?3, ?4)",
            params![id.to_string(), place, path.key().as_str(), path.as_str()],
        )
        .map_err(db)?;
        Ok(id)
    }

    pub fn card(&self, id: DocId) -> Result<Card> {
        let conn = self.db();
        let sql = format!("SELECT {COLUMNS} FROM doc WHERE id = ?1 AND gone_ms IS NULL");
        let found = conn.query_row(&sql, [id.to_string()], read_card).optional().map_err(db)?;
        found.ok_or_else(|| Error::not_found("这篇文档不在了"))?
    }

    pub fn at(&self, place: &str, path: &RelPath) -> Result<Option<Card>> {
        let conn = self.db();
        let sql = format!("SELECT {COLUMNS} FROM doc WHERE place = ?1 AND key = ?2 AND gone_ms IS NULL");
        conn.query_row(&sql, params![place, path.key().as_str()], read_card).optional().map_err(db)?.transpose()
    }

    /// 全部文件，最近改的在前。
    pub fn all(&self, place: Option<&str>) -> Result<Vec<Card>> {
        let conn = self.db();
        let sql = format!(
            "SELECT {COLUMNS} FROM doc WHERE gone_ms IS NULL AND hash IS NOT NULL AND (?1 IS NULL OR place = ?1)
             ORDER BY modified_ms DESC, path"
        );
        let mut query = conn.prepare_cached(&sql).map_err(db)?;
        let rows = query.query_map([place], read_card).map_err(db)?;
        rows.map(|row| row.map_err(db)?).collect()
    }

    /// 和刚列出来的对一遍。只有列全了才会说“不在了”。
    pub fn compare(&self, place: &str, listing: &Listing, now_ms: i64) -> Result<Changes> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        let known: HashMap<PathKey, (Card, bool)> = {
            let sql = format!("SELECT {COLUMNS}, gone_ms IS NOT NULL FROM doc WHERE place = ?1");
            let mut query = tx.prepare(&sql).map_err(db)?;
            let rows = query.query_map([place], |r| Ok((read_card(r)?, r.get(8)?))).map_err(db)?;
            rows.map(|row| {
                let (card, gone): (Result<Card>, bool) = row.map_err(db)?;
                card.map(|card| (card.path.key(), (card, gone)))
            })
            .collect::<Result<_>>()?
        };
        let here: HashSet<PathKey> = listing.entries().iter().map(|e| e.path.key()).collect();
        let missing: Vec<&Card> = known
            .values()
            .filter(|(card, gone)| !gone && card.hash.is_some() && !here.contains(&card.path.key()))
            .filter(|(card, _)| listing.complete().is_some_and(|all| all.confirms_absent(&card.path)))
            .map(|(card, _)| card)
            .collect();

        let mut out = Changes::default();
        let mut left: HashSet<DocId> = missing.iter().map(|card| card.id).collect();
        for entry in listing.entries() {
            match known.get(&entry.path.key()) {
                Some((card, false)) if card.hash.is_some() && card.hash == entry.hash => {
                    if card.path != entry.path {
                        out.moved.push((card.path.clone(), place_at(&tx, card.id, entry)?));
                    }
                }
                Some((card, _)) => out.fresh.push(place_at(&tx, card.id, entry)?),
                None => match same_content(&missing, listing, entry) {
                    Some(old) => {
                        left.remove(&old.id);
                        out.moved.push((old.path.clone(), place_at(&tx, old.id, entry)?));
                    }
                    None => {
                        let id = DocId::generate();
                        tx.execute(
                            "INSERT INTO doc (id, place, key, path) VALUES (?1, ?2, ?3, ?4)",
                            params![id.to_string(), place, entry.path.key().as_str(), entry.path.as_str()],
                        )
                        .map_err(db)?;
                        out.fresh.push(place_at(&tx, id, entry)?);
                    }
                },
            }
        }
        for card in missing.into_iter().filter(|card| left.contains(&card.id)) {
            tx.execute("UPDATE doc SET gone_ms = ?2 WHERE id = ?1", params![card.id.to_string(), now_ms])
                .map_err(db)?;
            out.gone.push(card.clone());
        }
        tx.execute("DELETE FROM doc WHERE gone_ms < ?1", [now_ms - REMEMBER_MS]).map_err(db)?;
        tx.commit().map_err(db)?;
        Ok(out)
    }

    /// 应用自己刚写过的一个文件。
    pub fn record(&self, place: &str, path: &RelPath, object: &Object) -> Result<Card> {
        let id = self.id(place, path)?;
        let entry = Entry {
            path: path.clone(),
            size: object.bytes.len() as u64,
            modified_ms: object.modified_ms,
            version: object.version.clone(),
            id: None,
            hash: Some(ContentHash::of(&object.bytes)),
        };
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        let card = place_at(&tx, id, &entry)?;
        tx.commit().map_err(db)?;
        Ok(card)
    }

    /// 读过正文以后，记下列表上要显示的。
    pub fn describe(&self, id: DocId, title: Option<&str>, excerpt: &str) -> Result<()> {
        self.db()
            .execute("UPDATE doc SET title = ?2, excerpt = ?3 WHERE id = ?1", params![id.to_string(), title, excerpt])
            .map(drop)
            .map_err(db)
    }

    pub fn opened(&self, id: DocId, now_ms: i64) -> Result<()> {
        self.db()
            .execute("UPDATE doc SET opened_ms = ?2 WHERE id = ?1", params![id.to_string(), now_ms])
            .map(drop)
            .map_err(db)
    }

    /// 应用自己改了名，编号跟过去。
    pub fn renamed(&self, id: DocId, to: &RelPath) -> Result<()> {
        let mut conn = self.db();
        let tx = conn.transaction().map_err(db)?;
        move_to(&tx, id, to)?;
        tx.commit().map_err(db)
    }

    pub fn forget_place(&self, place: &str) -> Result<()> {
        self.db().execute("DELETE FROM doc WHERE place = ?1", [place]).map(drop).map_err(db)
    }
}

/// 内容一样、又都只有一个的，才算是改了名。空文件不算，到处都是。
fn same_content<'a>(missing: &[&'a Card], listing: &Listing, entry: &Entry) -> Option<&'a Card> {
    let hash = entry.hash.filter(|_| entry.size > 0)?;
    let mut fits = missing.iter().filter(|card| card.hash == Some(hash));
    let (only, None) = (fits.next()?, fits.next()) else { return None };
    let twins = listing.entries().iter().filter(|e| e.hash == Some(hash)).count();
    (twins == 1).then_some(only)
}

fn place_at(tx: &Transaction<'_>, id: DocId, entry: &Entry) -> Result<Card> {
    move_to(tx, id, &entry.path)?;
    tx.execute(
        "UPDATE doc SET hash = ?2, size = ?3, modified_ms = ?4, gone_ms = NULL WHERE id = ?1",
        params![
            id.to_string(),
            entry.hash.map(|h| h.to_string()),
            i64::try_from(entry.size).unwrap_or(i64::MAX),
            entry.modified_ms.unwrap_or_default()
        ],
    )
    .map_err(db)?;
    let sql = format!("SELECT {COLUMNS} FROM doc WHERE id = ?1");
    tx.query_row(&sql, [id.to_string()], read_card).map_err(db)?
}

/// 目标位置上记着一篇早就没了的，就让它让开。
fn move_to(tx: &Transaction<'_>, id: DocId, to: &RelPath) -> Result<()> {
    let key = to.key();
    tx.execute(
        "DELETE FROM doc WHERE id <> ?1 AND key = ?2 AND place = (SELECT place FROM doc WHERE id = ?1)",
        params![id.to_string(), key.as_str()],
    )
    .map_err(db)?;
    tx.execute("UPDATE doc SET key = ?2, path = ?3 WHERE id = ?1", params![id.to_string(), key.as_str(), to.as_str()])
        .map(drop)
        .map_err(db)
}

fn read_card(row: &Row<'_>) -> rusqlite::Result<Result<Card>> {
    let (id, path, hash): (String, String, Option<String>) = (row.get(0)?, row.get(2)?, row.get(7)?);
    let (place, title, excerpt) = (row.get(1)?, row.get(3)?, row.get(4)?);
    let (modified_ms, opened_ms) = (row.get(5)?, row.get(6)?);
    let build = || {
        let hash = hash.map(|h| h.parse()).transpose()?;
        Ok(Card { id: id.parse()?, place, path: path.parse()?, title, excerpt, modified_ms, opened_ms, hash })
    };
    Ok(build())
}

fn db(error: rusqlite::Error) -> Error {
    Error::new(Code::Io, format!("记录文档时出错：{error}"))
}

#[cfg(test)]
mod tests {
    use markio_sources::{ListingBuilder, Version};

    use super::*;

    fn listing(files: &[(&str, &str)], broken: bool) -> Listing {
        let mut out = ListingBuilder::new();
        for (path, content) in files {
            let hash = ContentHash::of(content.as_bytes());
            out.push(Entry {
                path: path.parse().unwrap(),
                size: content.len() as u64,
                modified_ms: Some(5),
                version: Version::Strong(hash.to_string()),
                id: None,
                hash: Some(hash),
            });
        }
        if broken {
            out.fail("读不了的", Error::offline("断了"));
        }
        out.finish()
    }

    fn paths(cards: &[Card]) -> Vec<&str> {
        cards.iter().map(|c| c.path.as_str()).collect()
    }

    #[test]
    fn 编号跟着文档走() {
        let folder = tempfile::tempdir().unwrap();
        let catalog = Catalog::open(&folder.path().join("a.db")).unwrap();
        let first = catalog.compare("一", &listing(&[("茶.md", "茶"), ("水.md", "水")], false), 1).unwrap();
        assert_eq!(paths(&first.fresh), ["水.md", "茶.md"]);
        let tea = first.fresh[1].id;
        assert_eq!(catalog.id("一", &"茶.md".parse().unwrap()).unwrap(), tea);
        assert!(catalog.compare("一", &listing(&[("茶.md", "茶"), ("水.md", "水")], false), 2).unwrap().is_empty());

        // 在外面改了名，内容没变。
        let moved = catalog.compare("一", &listing(&[("读书/茶.md", "茶"), ("水.md", "水")], false), 3).unwrap();
        assert_eq!((moved.moved[0].0.as_str(), moved.moved[0].1.path.as_str()), ("茶.md", "读书/茶.md"));
        assert_eq!((moved.moved[0].1.id, moved.fresh.len(), moved.gone.len()), (tea, 0, 0));

        // 没列全的时候不说谁不在了。
        assert!(catalog.compare("一", &listing(&[], true), 4).unwrap().is_empty());
        let gone = catalog.compare("一", &listing(&[("水.md", "水")], false), 5).unwrap();
        assert_eq!(paths(&gone.gone), ["读书/茶.md"]);
        assert!(catalog.card(tea).unwrap_err().is(Code::NotFound));

        // 从回收站放回来，还是原来那一篇。
        let back = catalog.compare("一", &listing(&[("水.md", "水"), ("读书/茶.md", "茶")], false), 6).unwrap();
        assert_eq!(back.fresh[0].id, tea);
    }

    #[test]
    fn 内容相同的有好几个就不猜是谁改了名() {
        let folder = tempfile::tempdir().unwrap();
        let catalog = Catalog::open(&folder.path().join("a.db")).unwrap();
        catalog.compare("一", &listing(&[("a.md", "同"), ("b.md", "同")], false), 1).unwrap();
        let changes = catalog.compare("一", &listing(&[("c.md", "同"), ("d.md", "同")], false), 2).unwrap();
        assert_eq!((changes.moved.len(), changes.fresh.len(), changes.gone.len()), (0, 2, 2));
    }

    #[test]
    fn 应用里改名盖得住早就没了的那一篇() {
        let folder = tempfile::tempdir().unwrap();
        let catalog = Catalog::open(&folder.path().join("a.db")).unwrap();
        catalog.compare("一", &listing(&[("旧.md", "1"), ("新.md", "2")], false), 1).unwrap();
        catalog.compare("一", &listing(&[("旧.md", "1")], false), 2).unwrap();
        let id = catalog.id("一", &"旧.md".parse().unwrap()).unwrap();
        catalog.renamed(id, &"新.md".parse().unwrap()).unwrap();
        assert_eq!(catalog.card(id).unwrap().path.as_str(), "新.md");
    }
}
