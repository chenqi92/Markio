//! 标签和任务的清单。

use std::collections::BTreeMap;

use markio_base::Result;
use markio_doc::Task;
use rusqlite::Row;

use crate::cut::fold;
use crate::model::{DOC, int, span};
use crate::scope::WITH_PLACES;
use crate::store::{Index, db};
use crate::{DocRef, Scope, TagCount, TaskRef};

impl Index {
    /// 所有标签，用得多的在前。
    ///
    /// 上一级的标签也在里面，数目含下级：只写过 `#读书/唐代`，也会有“读书”。不分大小写，
    /// 几种写法都有时给最常见的那种。
    pub fn tags(&self, scope: &Scope) -> Result<Vec<TagCount>> {
        self.with(|conn| {
            let sql = format!(
                "{WITH_PLACES} SELECT tag.key, tag.name FROM tag JOIN doc ON doc.no = tag.doc WHERE {}
                 ORDER BY tag.key",
                scope.sees("doc")
            );
            let mut query = conn.prepare_cached(&sql).map_err(db)?;
            let mut rows = query.query([scope.places()?]).map_err(db)?;
            let mut last = String::new();
            let mut tags: Vec<BTreeMap<String, usize>> = Vec::new();
            while let Some(row) = rows.next().map_err(db)? {
                let (key, name): (String, String) = (row.get(0).map_err(db)?, row.get(1).map_err(db)?);
                match tags.last_mut().filter(|_| key == last) {
                    Some(names) => *names.entry(name).or_default() += 1,
                    None => tags.push(BTreeMap::from([(name, 1)])),
                }
                last = key;
            }
            let mut tags: Vec<_> = tags.into_iter().filter_map(count).collect();
            tags.sort_by_key(|tag| std::cmp::Reverse(tag.docs));
            Ok(tags)
        })
    }

    /// 有这个标签、或者它下级标签的文档，最近改过的在前。带不带 `#` 都行。
    pub fn tagged(&self, tag: &str, limit: usize, scope: &Scope) -> Result<Vec<DocRef>> {
        self.with(|conn| {
            let sql = format!(
                "{WITH_PLACES} SELECT {DOC} FROM tag JOIN doc ON doc.no = tag.doc WHERE tag.key = ?2 AND {}
                 ORDER BY doc.modified_ms DESC, doc.no LIMIT ?3",
                scope.sees("doc")
            );
            let key = tag_key(tag);
            let mut query = conn.prepare_cached(&sql).map_err(db)?;
            let found = query.query_map((scope.places()?, key, int(limit)), |r| DocRef::read(r, 0)).map_err(db)?;
            found.map(|doc| doc.map_err(db)?).collect()
        })
    }

    /// 还没做完的任务，最近改过的文档在前，同一篇里按出现的先后。
    pub fn open_tasks(&self, limit: usize, scope: &Scope) -> Result<Vec<TaskRef>> {
        self.with(|conn| {
            let sql = format!(
                "{WITH_PLACES} SELECT {DOC}, task.text, task.start, task.stop, task.mark, task.mark_stop
                 FROM doc CROSS JOIN task ON task.doc = doc.no WHERE {}
                 ORDER BY doc.modified_ms DESC, doc.no, task.at LIMIT ?2",
                scope.sees("doc")
            );
            let read = |r: &Row<'_>| {
                let (span, mark) = (span(r.get(7)?, r.get(8)?), span(r.get(9)?, r.get(10)?));
                Ok((DocRef::read(r, 0)?, Task { done: false, text: r.get(6)?, span, mark }))
            };
            let mut query = conn.prepare_cached(&sql).map_err(db)?;
            let found = query.query_map((scope.places()?, int(limit)), read).map_err(db)?;
            found.map(|found| found.map_err(db).and_then(|(doc, task)| Ok(TaskRef { doc: doc?, task }))).collect()
        })
    }
}

/// 同一个标签的几种写法，各有几篇。
fn count(names: BTreeMap<String, usize>) -> Option<TagCount> {
    let docs = names.values().sum();
    let (name, _) = names.into_iter().reduce(|most, next| if next.1 > most.1 { next } else { most })?;
    Some(TagCount { name, docs })
}

/// 标签比较时用的键。
pub(crate) fn tag_key(tag: &str) -> String {
    fold(tag.trim_matches(['#', '/', ' ']))
}
