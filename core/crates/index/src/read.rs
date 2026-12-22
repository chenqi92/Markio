//! 从库里读出要交出去的样子。

use markio_base::{DocId, Result};
use rusqlite::{Connection, OptionalExtension};

use crate::model::{DOC, span};
use crate::scope::WITH_PLACES;
use crate::store::{db, from_text};
use crate::{BlockRef, DocRef, Scope};

/// 库里的一块。
pub(crate) struct Stored {
    pub doc: i64,
    pub text: String,
    /// 题目那一行没有。
    pub block: Option<BlockRef>,
    /// 哪几处已经是链接。
    pub linked: Option<String>,
}

pub(crate) fn doc(conn: &Connection, no: i64) -> Result<DocRef> {
    let mut query = conn.prepare_cached(&format!("SELECT {DOC} FROM doc WHERE no = ?1")).map_err(db)?;
    query.query_row([no], |r| DocRef::read(r, 0)).map_err(db)?
}

/// 按编号找一篇。不在范围里的和没有的一样，都是 `None`。
pub(crate) fn find(conn: &Connection, id: DocId, scope: &Scope) -> Result<Option<i64>> {
    let sql = format!("{WITH_PLACES} SELECT doc.no FROM doc WHERE doc.id = ?2 AND {}", scope.sees("doc"));
    let mut query = conn.prepare_cached(&sql).map_err(db)?;
    query.query_row((scope.places()?, id.to_string()), |r| r.get(0)).optional().map_err(db)
}

/// 一块的文字。
pub(crate) fn text(conn: &Connection, no: i64) -> Result<String> {
    let mut query = conn.prepare_cached("SELECT text FROM block WHERE no = ?1").map_err(db)?;
    query.query_row([no], |r| r.get(0)).map_err(db)
}

pub(crate) fn block(conn: &Connection, no: i64) -> Result<Stored> {
    let sql = "SELECT doc, text, linked, at, kind, start, stop, section FROM block WHERE no = ?1";
    let mut query = conn.prepare_cached(sql).map_err(db)?;
    let read = |r: &rusqlite::Row<'_>| {
        let stored = Stored { doc: r.get(0)?, text: r.get(1)?, linked: r.get(2)?, block: None };
        let place: (Option<i64>, String, i64, i64, Option<i64>) =
            (r.get(3)?, r.get(4)?, r.get(5)?, r.get(6)?, r.get(7)?);
        Ok((stored, place))
    };
    let (mut stored, (at, kind, start, stop, section)) = query.query_row([no], read).map_err(db)?;
    if let Some(index) = at.and_then(|at| usize::try_from(at).ok()) {
        let section = sections(conn, stored.doc, section)?;
        stored.block = Some(BlockRef { index, kind: from_text(&kind)?, span: span(start, stop), section });
    }
    Ok(stored)
}

/// 从外到内的小节标题。
fn sections(conn: &Connection, doc: i64, mut at: Option<i64>) -> Result<Vec<String>> {
    let mut names = Vec::new();
    let mut query = conn.prepare_cached("SELECT parent, text FROM heading WHERE doc = ?1 AND at = ?2").map_err(db)?;
    while let Some(here) = at {
        let (parent, name): (Option<i64>, String) =
            query.query_row([doc, here], |r| Ok((r.get(0)?, r.get(1)?))).map_err(db)?;
        names.push(name);
        // 上一级总在前面。坏掉的库里万一不是，也不能绕着圈走。
        at = parent.filter(|parent| *parent < here);
    }
    names.retain(|name| !name.is_empty());
    names.reverse();
    Ok(names)
}
