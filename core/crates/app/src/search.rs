//! 查：全文、谁链接到这里、标签、没做完的事。

use markio_base::{DocId, Result};
use markio_doc::{Span, Task};
use markio_index::{DocRef, Hit, LinkRef, Mention, Place as At, Scope, Snippet, TagCount, Visibility};

use crate::app::{App, blocking};
use crate::catalog::Card;

/// 搜到的一篇。
#[derive(Debug, Clone, PartialEq)]
pub struct Found {
    pub card: Card,
    /// 题目里要标出来的地方，按 UTF-8 字节。
    pub title_marks: Vec<Span>,
    pub snippet: Snippet,
    /// 这一段在原文的哪里，跳过去用。只有题目对得上时没有。
    pub at: Option<Span>,
}

/// 别的文档里提到这一篇的一处。
#[derive(Debug, Clone, PartialEq)]
pub struct Quoted {
    pub card: Card,
    pub snippet: Snippet,
    pub at: Span,
    /// 做成了链接。只是提到名字的没有。
    pub is_link: bool,
}

/// 一件没做完的事。
#[derive(Debug, Clone, PartialEq)]
pub struct Todo {
    pub card: Card,
    pub task: Task,
}

impl App {
    /// 搜全部来源，或者只搜一个。写法见 [`Index::search`](markio_index::Index::search)。
    pub async fn search(&self, query: &str, place: Option<&str>, limit: usize) -> Result<Vec<Found>> {
        let (query, scope) = (query.to_owned(), scope(place));
        let hits = self.ask(move |app| app.0.finder.index.search(&query, limit, &scope)).await?;
        let found = |Hit { doc, title_marks, block, snippet, .. }: Hit| {
            let card = self.current(&doc)?;
            Some(Found { card, title_marks, snippet, at: block.map(|block| block.span) })
        };
        Ok(hits.into_iter().filter_map(found).collect())
    }

    /// 哪些文档链接到这一篇，后面跟着只提到名字、没有做成链接的。
    pub async fn quoted(&self, id: DocId, limit: usize) -> Result<Vec<Quoted>> {
        let ask = move |app: &App| {
            let index = &app.0.finder.index;
            Ok((index.links_to(id, limit, &Scope::all())?, index.mentions(id, limit, &Scope::all())?))
        };
        let (links, mentions) = self.ask(ask).await?;
        let linked = links.into_iter().filter_map(|LinkRef { from, snippet, span, .. }| {
            Some(Quoted { card: self.current(&from)?, snippet, at: span, is_link: true })
        });
        let named = mentions.into_iter().filter_map(|Mention { from, snippet, block, .. }| {
            Some(Quoted { card: self.current(&from)?, snippet, at: block.span, is_link: false })
        });
        Ok(linked.chain(named).filter(|quoted| quoted.card.id != id).take(limit).collect())
    }

    pub async fn tags(&self) -> Result<Vec<TagCount>> {
        self.ask(|app| app.0.finder.index.tags(&Scope::all())).await
    }

    /// 打了这个标签的，下级标签也算。
    pub async fn tagged(&self, tag: &str, limit: usize) -> Result<Vec<Card>> {
        let tag = tag.to_owned();
        let docs = self.ask(move |app| app.0.finder.index.tagged(&tag, limit, &Scope::all())).await?;
        Ok(docs.iter().filter_map(|doc| self.current(doc)).collect())
    }

    /// 没做完的任务。
    pub async fn todos(&self, limit: usize) -> Result<Vec<Todo>> {
        let tasks = self.ask(move |app| app.0.finder.index.open_tasks(limit, &Scope::all())).await?;
        Ok(tasks
            .into_iter()
            .filter_map(|task| Some(Todo { card: self.current(&task.doc)?, task: task.task }))
            .collect())
    }

    /// 这个来源还没整理完，搜出来的可能不全。
    pub fn is_indexing(&self, place: &str) -> bool {
        !self.0.finder.is_ready(place)
    }

    /// 查询可能要几十毫秒，不占着界面那一侧的线程。
    async fn ask<T: Send + 'static>(&self, work: impl FnOnce(&App) -> Result<T> + Send + 'static) -> Result<T> {
        let app = self.clone();
        blocking(move || work(&app)).await
    }

    /// 索引可能慢半拍，已经不在了的不给。
    fn current(&self, doc: &DocRef) -> Option<Card> {
        self.card(doc.id).ok()
    }
}

fn scope(place: Option<&str>) -> Scope {
    match place {
        Some(place) => Scope::within(Visibility::Internal, [At::source(place)]),
        None => Scope::all(),
    }
}
