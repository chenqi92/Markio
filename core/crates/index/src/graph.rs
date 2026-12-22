//! 链接图：出链、反向链接、断链、未链接的提及。

use markio_base::{DocId, Result};
use markio_doc::links::Catalog;
use markio_doc::{BlockKind, Span};
use rusqlite::types::Value;
use rusqlite::{Connection, Row, params_from_iter};

use crate::cut::Cut;
use crate::field::Field;
use crate::marks::{Mark, marks, snippet};
use crate::model::{DOC, int, span};
use crate::phrase::Phrase;
use crate::scope::WITH_PLACES;
use crate::seen::{Seen, rows};
use crate::store::{Index, db, from_text, parsed};
use crate::{DocRef, LinkRef, Mention, Scope, read};

impl Index {
    /// 这一篇里写的站内链接和图片，按出现的先后。没有这一篇、或者看不见，是空的。
    pub fn links_from(&self, id: DocId, scope: &Scope) -> Result<Vec<LinkRef>> {
        self.with(|conn| {
            let Some(no) = read::find(conn, id, scope)? else { return Ok(Vec::new()) };
            links(conn, scope, BY_DOC, "doc.no = ?2 ORDER BY link.start", vec![Value::from(no)])
        })
    }

    /// 别处指向它的链接，最近改过的文档在前。附件也能查。自己指向自己的不算。
    pub fn links_to(&self, id: DocId, limit: usize, scope: &Scope) -> Result<Vec<LinkRef>> {
        self.with(|conn| {
            let Some(no) = read::find(conn, id, scope)? else { return Ok(Vec::new()) };
            let which = "link.no IN (SELECT link FROM edge WHERE edge.doc = ?2) AND link.doc <> ?2
                         ORDER BY doc.modified_ms DESC, doc.no, link.start LIMIT ?3";
            links(conn, scope, BY_LINK, which, vec![Value::from(no), Value::from(int(limit))])
        })
    }

    /// 找不到目标的链接，按所在文档的位置排。
    pub fn broken_links(&self, limit: usize, scope: &Scope) -> Result<Vec<LinkRef>> {
        // 目标都看得见时，断没断早就记下了，不用逐个去找。
        let is_known = if scope.is_all() { "link.goals = 0 AND" } else { "" };
        let which = format!(
            "{is_known} NOT EXISTS (
                 SELECT 1 FROM edge JOIN doc AS goal ON goal.no = edge.doc WHERE edge.link = link.no AND {})
             ORDER BY doc.source, doc.place, link.start LIMIT ?2",
            scope.sees("goal")
        );
        self.with(|conn| links(conn, scope, BY_DOC, &which, vec![Value::from(int(limit))]))
    }

    /// 别处提到了它的题目或别名、却没有做成链接的地方。
    ///
    /// 中文没有词边界，“茶经”在“陆羽茶经里”也算提到；英文要整个词。代码、公式里的不算。
    pub fn mentions(&self, id: DocId, limit: usize, scope: &Scope) -> Result<Vec<Mention>> {
        self.with(|conn| {
            let seen = Seen::load(conn, scope, &[])?;
            let no = read::find(conn, id, scope)?;
            let Some(doc) = seen.docs.iter().find(|doc| Some(doc.no) == no) else { return Ok(Vec::new()) };
            let names = read::text(conn, doc.first)?;
            let names: Vec<Phrase> = names.lines().filter_map(|name| Phrase::exact(&Cut::of(name))).collect();
            let mut hits = Vec::new();
            for (name, field) in names.iter().flat_map(|name| [(name, Field::Heading), (name, Field::Body)]) {
                hits.extend(rows(conn, &name.expression(field))?);
            }
            hits.sort_unstable();
            hits.dedup();
            let elsewhere = seen.split(&hits).filter(|(at, _)| seen.docs[*at].no != doc.no);
            let found = elsewhere.flat_map(|(_, rows)| rows).filter_map(|row| mention(conn, *row, &names).transpose());
            found.take(limit).collect()
        })
    }

    /// 一个来源的文件清单，连同别名。改名时要照着它改写别处的链接，点开还没存盘的链接也要用。
    pub fn catalog(&self, source: &str, scope: &Scope) -> Result<Catalog> {
        self.with(|conn| {
            let sql = format!(
                "{WITH_PLACES} SELECT doc.path, alias.name FROM doc LEFT JOIN alias ON alias.doc = doc.no
                 WHERE doc.source = ?2 AND {} ORDER BY doc.no",
                scope.sees("doc")
            );
            let mut query = conn.prepare_cached(&sql).map_err(db)?;
            let read = |r: &Row<'_>| Ok((r.get::<_, String>(0)?, r.get::<_, Option<String>>(1)?));
            let mut catalog = Catalog::new();
            let mut last = String::new();
            for row in query.query_map((scope.places()?, source), read).map_err(db)? {
                let (path, alias) = row.map_err(db)?;
                if path != last {
                    catalog.add(parsed(&path)?);
                }
                if let Some(alias) = alias {
                    catalog.add_alias(&alias, parsed(&path)?);
                }
                last = path;
            }
            Ok(catalog)
        })
    }
}

/// 先找文档，再看里面的链接。`CROSS JOIN` 定死了先后：按文档的次序走，够数了就停。
const BY_DOC: &str = "doc CROSS JOIN link ON link.doc = doc.no";
/// 先找链接，再看在哪一篇里。
const BY_LINK: &str = "link CROSS JOIN doc ON doc.no = link.doc";

/// 找出一批链接。`which` 是条件和次序，参数从第二个开始。
fn links(conn: &Connection, scope: &Scope, tables: &str, which: &str, rest: Vec<Value>) -> Result<Vec<LinkRef>> {
    let sql = format!(
        "{WITH_PLACES} SELECT {DOC}, link.kind, link.target, link.anchor, link.label, link.start, link.stop,
             link.no, link.block, link.shown, link.shown_stop
         FROM {tables} WHERE {} AND {which}",
        scope.sees("doc")
    );
    let params = [Value::from(scope.places()?)].into_iter().chain(rest);
    let mut query = conn.prepare_cached(&sql).map_err(db)?;
    let found = query.query_map(params_from_iter(params), Found::read).map_err(db)?;
    found.map(|found| found.map_err(db)?.link(conn, scope)).collect()
}

/// 库里的一个链接。
struct Found {
    from: Result<DocRef>,
    kind: String,
    target: String,
    anchor: Option<String>,
    label: Option<String>,
    span: Span,
    no: i64,
    /// 写在哪一块，显示的字在这一块的哪里。
    block: Option<i64>,
    shown: Option<Span>,
}

impl Found {
    fn read(r: &Row<'_>) -> rusqlite::Result<Self> {
        let (kind, target, anchor, label) = (r.get(6)?, r.get(7)?, r.get(8)?, r.get(9)?);
        let shown: (Option<i64>, Option<i64>) = (r.get(14)?, r.get(15)?);
        Ok(Self {
            from: DocRef::read(r, 0)?,
            kind,
            target,
            anchor,
            label,
            span: span(r.get(10)?, r.get(11)?),
            no: r.get(12)?,
            block: r.get(13)?,
            shown: shown.0.zip(shown.1).map(|(start, stop)| span(start, stop)),
        })
    }

    fn link(self, conn: &Connection, scope: &Scope) -> Result<LinkRef> {
        let mark = self.shown.map(|span| Mark { span, phrase: 0 });
        let around = |no| read::text(conn, no).map(|text| snippet(&text, mark.as_slice()));
        Ok(LinkRef {
            from: self.from?,
            kind: from_text(&self.kind)?,
            target: self.target,
            anchor: self.anchor,
            label: self.label,
            span: self.span,
            to: goals(conn, scope, self.no)?,
            snippet: self.block.map(around).transpose()?.unwrap_or_default(),
        })
    }
}

/// 看得见的目标，近的在前。
fn goals(conn: &Connection, scope: &Scope, link: i64) -> Result<Vec<DocRef>> {
    let sql = format!(
        "{WITH_PLACES} SELECT {DOC} FROM edge JOIN doc ON doc.no = edge.doc WHERE edge.link = ?2 AND {}
         ORDER BY edge.rank",
        scope.sees("doc")
    );
    let mut query = conn.prepare_cached(&sql).map_err(db)?;
    let found = query.query_map((scope.places()?, link), |r| DocRef::read(r, 0)).map_err(db)?;
    found.map(|doc| doc.map_err(db)?).collect()
}

/// 这一块里提到了几个名字中的哪些，已经是链接的不算。
fn mention(conn: &Connection, row: i64, names: &[Phrase]) -> Result<Option<Mention>> {
    let stored = read::block(conn, row)?;
    let Some(block) = stored.block else { return Ok(None) };
    if matches!(block.kind, BlockKind::Code | BlockKind::Math | BlockKind::Diagram | BlockKind::Html) {
        return Ok(None);
    }
    let linked: Vec<Span> = match &stored.linked {
        Some(linked) => from_text::<Vec<(usize, usize)>>(linked)?.iter().map(|(a, b)| Span::new(*a, *b)).collect(),
        None => Vec::new(),
    };
    let mut found = marks(&stored.text, names);
    found.retain(|mark| !linked.iter().any(|link| link.start < mark.span.end && mark.span.start < link.end));
    let Some(first) = found.first() else { return Ok(None) };
    let name = first.span.of(&stored.text).to_owned();
    Ok(Some(Mention { from: read::doc(conn, stored.doc)?, block, name, snippet: snippet(&stored.text, &found) }))
}
