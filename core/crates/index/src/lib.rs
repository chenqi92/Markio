//! 本地索引：中文全文检索、链接图、标签、任务，以及给回答找出处。
//!
//! 索引只从解析结果来，随时可以整个重建，不存任何只有它才有的东西。用法是固定的：
//!
//! 1. 打开 [`Index`]，用 [`Index::known`] 对一遍哪些文件变了；
//! 2. 变了的解析以后 [`Index::put`]，附件 [`Index::put_attachments`]，不在了的 [`Index::remove`]；
//! 3. 查的时候每次都给出 [`Scope`]：以什么身份、在哪些地方查；
//! 4. 任何一次调用报 [`Code::Corrupt`](markio_base::Code::Corrupt)，说明库坏了、已经清空，从第一步重来。

mod asking;
mod content;
mod cut;
mod field;
mod graph;
mod judge;
mod links;
mod lists;
mod marks;
mod model;
mod passages;
mod phrase;
mod put;
mod query;
mod question;
mod read;
mod scope;
mod search;
mod seen;
mod store;
mod traces;

pub use model::{
    Attachment, BlockRef, DocRef, Document, Hit, Known, LinkRef, Mention, Passage, Snippet, TagCount, TaskRef,
    Visibility,
};
pub use scope::{Place, Scope};
pub use store::Index;
