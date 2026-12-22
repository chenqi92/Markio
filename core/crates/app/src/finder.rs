//! 全文、链接、标签、任务的索引。
//!
//! 里面的东西都能从文件重新算出来。所以它出了错只是搜得不全，不拦着写字和同步；坏了就清空，
//! 后台再补一遍。

use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::{Mutex, MutexGuard, PoisonError};

use markio_base::{DocId, Result};
use markio_doc::links::Catalog as Files;
use markio_index::{Attachment, Document, Index, Known, Scope, Visibility};
use tokio::sync::Notify;

use crate::catalog::Card;

pub(crate) struct Finder {
    pub index: Index,
    /// 打开应用以后，已经和文件对过一遍的来源。
    ready: Mutex<HashSet<String>>,
    /// 索引坏过，要重新对一遍。
    pub broken: Notify,
}

/// 索引和文件差在哪里。
pub(crate) struct Behind {
    pub missing: Vec<Card>,
    pub gone: Vec<DocId>,
}

impl Finder {
    /// 打不开就先放在内存里，应用照样能用。
    pub fn open(file: &Path) -> Result<Self> {
        let index = Index::open(file).or_else(|e| {
            tracing::warn!("索引打不开，这一次先放在内存里：{e}");
            Index::in_memory()
        })?;
        Ok(Self { index, ready: Mutex::default(), broken: Notify::new() })
    }

    fn ready(&self) -> MutexGuard<'_, HashSet<String>> {
        self.ready.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn is_ready(&self, place: &str) -> bool {
        self.ready().contains(place)
    }

    pub fn settle(&self, place: &str) {
        self.ready().insert(place.to_owned());
    }

    /// 出了错不往外报，等后台重新对一遍。
    fn watch<T>(&self, done: Result<T>) -> Option<T> {
        done.inspect_err(|e| {
            tracing::warn!("索引要重新整理：{e}");
            self.ready().clear();
            self.broken.notify_one();
        })
        .ok()
    }

    pub fn put(&self, documents: &[Document]) {
        self.watch(self.index.put(documents));
    }

    pub fn attach(&self, cards: &[Card]) {
        let files: Vec<_> = cards.iter().map(attachment).collect();
        self.watch(self.index.put_attachments(&files));
    }

    pub fn remove(&self, ids: &[DocId]) {
        self.watch(self.index.remove(ids));
    }

    pub fn forget(&self, place: &str) {
        self.ready().remove(place);
        self.watch(self.index.remove_source(place));
    }

    /// 这个来源里有哪些文件、各有什么别名。还没对过一遍时不全，不给。
    pub fn files(&self, place: &str) -> Option<Files> {
        self.is_ready(place).then(|| self.watch(self.index.catalog(place, &Scope::all()))).flatten()
    }

    /// `all` 是这个来源现在的全部文件。
    pub fn behind(&self, place: &str, all: Vec<Card>) -> Option<Behind> {
        let known = self.watch(self.index.known(place))?;
        let mut known: HashMap<DocId, Known> = known.into_iter().map(|known| (known.id, known)).collect();
        let is_missing = |card: &Card| {
            known
                .remove(&card.id)
                .is_none_or(|known| known.path != card.path || (card.path.is_markdown() && known.hash != card.hash))
        };
        let missing = all.into_iter().filter(is_missing).collect();
        Some(Behind { missing, gone: known.into_keys().collect() })
    }
}

fn attachment(card: &Card) -> Attachment {
    let (source, path) = (card.place.clone(), card.path.clone());
    Attachment { id: card.id, source, path, visibility: Visibility::Internal }
}
