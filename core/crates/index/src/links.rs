//! 链接指到哪一篇。规则全在 `markio_doc::links`，这里只管把文件清单交给它、把结果记下来，
//! 以及什么时候要重新找。

use std::cell::RefCell;
use std::collections::BTreeSet;

use markio_base::{RelPath, Result};
use markio_doc::LinkKind;
use markio_doc::links::{Lookup, Resolution, key, resolve};
use rusqlite::{Connection, params};

use crate::model::int;
use crate::put::run;
use crate::store::{db, from_text, parsed};
use crate::traces::Traces;

/// 一批改动以后要接着做的：哪些链接要重新找目标，删掉的字要不要去干净。
#[derive(Default)]
pub(crate) struct Changes {
    /// 内容换过的文档，里面的链接都要找一遍。
    pub docs: BTreeSet<i64>,
    /// 指到的东西变了的名字，文件名和别名都算。
    pub names: BTreeSet<String>,
    pub traces: Traces,
}

impl Changes {
    /// 有个文件来了或者走了。
    pub fn touch(&mut self, path: &str) {
        self.names.insert(stem(&key(last(path))).to_owned());
    }
}

/// 文件名去掉扩展名。链接里可以省略扩展名，所以一个名字指到的东西变没变，要按去掉以后
/// 的样子看。
pub(crate) fn stem(name: &str) -> &str {
    match name.rfind('.') {
        Some(dot) if dot > 0 => &name[..dot],
        _ => name,
    }
}

fn last(path: &str) -> &str {
    path.rsplit('/').next().unwrap_or(path)
}

/// 一个来源的文件清单。
///
/// 顺便记下问过哪些名字：找目标的结果只取决于这些问题的答案，所以只要这些名字没有动静，
/// 就不用重新找；有动静就一定要重新找，目标后来才出现的也就接上了。
struct Shelf<'c> {
    conn: &'c Connection,
    source: &'c str,
    asked: RefCell<BTreeSet<String>>,
}

impl<'c> Shelf<'c> {
    fn new(conn: &'c Connection, source: &'c str) -> Self {
        Self { conn, source, asked: RefCell::default() }
    }

    fn ask(&self, name: &str) {
        if !self.asked.borrow().contains(name) {
            self.asked.borrow_mut().insert(name.to_owned());
        }
    }

    fn paths(&self, sql: &str, wanted: &str) -> Result<Vec<RelPath>> {
        let mut query = self.conn.prepare_cached(sql).map_err(db)?;
        let rows = query.query_map(params![self.source, wanted], |r| r.get::<_, String>(0)).map_err(db)?;
        rows.map(|path| parsed(&path.map_err(db)?)).collect()
    }
}

impl Lookup for Shelf<'_> {
    fn by_path(&self, path: &str) -> Result<Vec<RelPath>> {
        self.ask(stem(last(path)));
        self.paths("SELECT path FROM doc WHERE source = ?1 AND key = ?2", path)
    }

    fn by_name(&self, name: &str) -> Result<Vec<RelPath>> {
        self.ask(stem(name));
        let mut found = self.paths("SELECT path FROM doc WHERE source = ?1 AND stem = ?2", stem(name))?;
        found.retain(|path| key(path.name()) == name);
        Ok(found)
    }

    fn by_alias(&self, alias: &str) -> Result<Vec<RelPath>> {
        self.ask(alias);
        self.paths(
            "SELECT doc.path FROM alias JOIN doc ON doc.no = alias.doc WHERE doc.source = ?1 AND alias.key = ?2",
            alias,
        )
    }
}

/// 一个要找目标的链接。
struct Open {
    kind: LinkKind,
    target: String,
    source: String,
    at: RelPath,
}

/// 把受影响的链接重新找一遍。
pub(crate) fn settle(conn: &Connection, changes: &Changes) -> Result<()> {
    let mut links = BTreeSet::new();
    let mut gather = |sql: &str, which: &dyn rusqlite::ToSql| -> Result<()> {
        let mut query = conn.prepare_cached(sql).map_err(db)?;
        for no in query.query_map([which], |r| r.get::<_, i64>(0)).map_err(db)? {
            links.insert(no.map_err(db)?);
        }
        Ok(())
    };
    changes.docs.iter().try_for_each(|doc| gather("SELECT no FROM link WHERE doc = ?1", doc))?;
    changes.names.iter().try_for_each(|name| gather("SELECT link FROM need WHERE key = ?1", name))?;
    links.into_iter().try_for_each(|no| settle_one(conn, no))
}

fn settle_one(conn: &Connection, no: i64) -> Result<()> {
    let link = read(conn, no)?;
    let (goals, asked) = goals(conn, &link)?;
    run(conn, "DELETE FROM edge WHERE link = ?1", [no])?;
    run(conn, "DELETE FROM need WHERE link = ?1", [no])?;
    for (rank, goal) in goals.iter().enumerate() {
        run(conn, "INSERT OR IGNORE INTO edge (link, rank, doc) VALUES (?1, ?2, ?3)", params![no, int(rank), goal])?;
    }
    for name in &asked {
        run(conn, "INSERT INTO need (link, key) VALUES (?1, ?2)", params![no, name])?;
    }
    run(conn, "UPDATE link SET goals = ?2 WHERE no = ?1", params![no, int(goals.len())]).map(drop)
}

fn read(conn: &Connection, no: i64) -> Result<Open> {
    let sql = "SELECT link.kind, link.target, doc.source, doc.path FROM link JOIN doc ON doc.no = link.doc
               WHERE link.no = ?1";
    let (kind, target, source, at): (String, _, _, String) = conn
        .prepare_cached(sql)
        .and_then(|mut query| query.query_row([no], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?))))
        .map_err(db)?;
    Ok(Open { kind: from_text(&kind)?, target, source, at: parsed(&at)? })
}

/// 可能指向哪几篇，近的在前；以及为此问过哪些名字。
fn goals(conn: &Connection, link: &Open) -> Result<(Vec<i64>, BTreeSet<String>)> {
    let shelf = Shelf::new(conn, &link.source);
    let mut found = numbers(&shelf, resolve(&link.target, &link.at, &shelf)?)?;
    let asked = shelf.asked.into_inner();
    if found.is_empty() && by_name_only(link) {
        // 别的来源里没有“相对于这一篇”的位置，从它的根算起。
        let root = RelPath::parse("_")?;
        for source in elsewhere(conn, &link.source, &asked)? {
            let shelf = Shelf::new(conn, &source);
            found.extend(numbers(&shelf, resolve(&link.target, &root, &shelf)?)?);
        }
    }
    Ok((found, asked))
}

/// 双链写的是名字，跨来源也有效。`[文字](图/1.png)` 写的是位置，到别的来源里去找，找到的
/// 多半是碰巧同名的另一张图。
fn by_name_only(link: &Open) -> bool {
    let is_place = ["/", "./", "../", "\\", ".\\", "..\\"].iter().any(|head| link.target.starts_with(head));
    matches!(link.kind, LinkKind::Wiki | LinkKind::Embed) && !is_place
}

/// 还有哪些来源里有叫这个名字的。
fn elsewhere(conn: &Connection, source: &str, names: &BTreeSet<String>) -> Result<BTreeSet<String>> {
    let sql = "SELECT source FROM doc WHERE stem = ?1
               UNION SELECT doc.source FROM alias JOIN doc ON doc.no = alias.doc WHERE alias.key = ?1";
    let mut query = conn.prepare_cached(sql).map_err(db)?;
    let mut sources = BTreeSet::new();
    for name in names {
        for found in query.query_map([name], |r| r.get::<_, String>(0)).map_err(db)? {
            sources.insert(found.map_err(db)?);
        }
    }
    sources.remove(source);
    Ok(sources)
}

fn numbers(shelf: &Shelf<'_>, resolution: Resolution) -> Result<Vec<i64>> {
    let paths = match resolution {
        Resolution::Found(path) => vec![path],
        Resolution::Ambiguous(paths) => paths,
        Resolution::Missing => return Ok(Vec::new()),
    };
    let sql = "SELECT no FROM doc WHERE source = ?1 AND place = ?2";
    let mut query = shelf.conn.prepare_cached(sql).map_err(db)?;
    let number = |path: &RelPath| query.query_row(params![shelf.source, path.key().as_str()], |r| r.get(0));
    paths.iter().map(number).collect::<rusqlite::Result<_>>().map_err(db)
}
