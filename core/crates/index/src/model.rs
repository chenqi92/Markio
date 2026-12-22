//! 放进来的和查出来的长什么样。

use markio_base::{ContentHash, DocId, RelPath, Result};
use markio_doc::{Analysis, BlockKind, LinkKind, Span, Task};
use rusqlite::Row;
use serde::{Deserialize, Serialize};

use crate::store::parsed;

/// 谁能看见。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Visibility {
    /// 只给自己人看。
    Internal,
    /// 已经对外发布。
    Public,
}

/// 要放进索引的一篇文档。
#[derive(Debug, Clone, PartialEq)]
pub struct Document {
    pub id: DocId,
    /// 来源的编号。
    pub source: String,
    pub path: RelPath,
    /// 给人看的题目。空着就用文件名。
    pub title: String,
    /// 原文的哈希，没变的不重新切词。
    pub hash: ContentHash,
    pub modified_ms: i64,
    pub visibility: Visibility,
    pub analysis: Analysis,
}

/// 图片这类附件。只记在哪里，链接指过来时才知道它在。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Attachment {
    pub id: DocId,
    pub source: String,
    pub path: RelPath,
    pub visibility: Visibility,
}

/// 索引里已经有的一个文件。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Known {
    pub id: DocId,
    pub path: RelPath,
    /// 附件没有。
    pub hash: Option<ContentHash>,
}

/// 查到的是哪一篇。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct DocRef {
    pub id: DocId,
    pub source: String,
    pub path: RelPath,
    /// 附件是文件名。
    pub title: String,
    pub modified_ms: i64,
    pub visibility: Visibility,
}

/// 是文档里的哪一块。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct BlockRef {
    /// `Analysis::blocks` 里的下标。
    pub index: usize,
    pub kind: BlockKind,
    /// 在原文里的位置，跳过去用。
    pub span: Span,
    /// 在哪个小节里，从外到内的标题。
    pub section: Vec<String>,
}

/// 一小段文字，和里面要标出来的地方。
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Snippet {
    /// 前后有没显示的，用省略号代替。
    pub text: String,
    /// 位置从 `text` 的开头算，按 UTF-8 字节。
    pub marks: Vec<Span>,
}

/// 搜到的一篇。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Hit {
    pub doc: DocRef,
    /// 题目里要标出来的地方，按 UTF-8 字节。
    pub title_marks: Vec<Span>,
    /// 最相关的一块。只有题目、标签、路径对得上时，是正文的开头。没有正文的没有。
    pub block: Option<BlockRef>,
    /// 从这一块里截出来的。
    pub snippet: Snippet,
    /// 只用来排先后，不同的查询之间不能比。
    pub score: f32,
}

/// 能拿来回答问题的一块。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Passage {
    pub doc: DocRef,
    pub block: BlockRef,
    /// 整块的文字。
    pub text: String,
    /// 只用来排先后。
    pub score: f32,
    /// 问题里要紧的字，这一块连同它的题目、小节标题讲到了几成，从 0 到 1。
    ///
    /// 少见的字占得多。都不到一半时，多半没有写过答案，不该硬答。
    pub cover: f32,
}

/// 文档里写的一个站内链接。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct LinkRef {
    /// 写在哪一篇里。
    pub from: DocRef,
    pub kind: LinkKind,
    /// 写的目标，不含 `#` 后面的部分。
    pub target: String,
    pub anchor: Option<String>,
    pub label: Option<String>,
    /// 在原文里的位置。
    pub span: Span,
    /// 指向哪几篇，近的在前。空的是断了，不止一个是分不清指的哪个。
    pub to: Vec<DocRef>,
    /// 前后的文字，标出这个链接。
    pub snippet: Snippet,
}

/// 提到了某一篇、没有做成链接的一块。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Mention {
    pub from: DocRef,
    pub block: BlockRef,
    /// 文字里是怎么写的，大小写可能和题目不同。有好几处时是第一处。
    pub name: String,
    pub snippet: Snippet,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TagCount {
    /// 不带 `#`，层级用 `/` 分隔。
    pub name: String,
    pub docs: usize,
}

/// 一条没做完的任务。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TaskRef {
    pub doc: DocRef,
    /// 位置是放进索引时的。勾选之前先看原文变没变，`markio_doc::edit::set_task` 会核对。
    pub task: Task,
}

/// 读出一篇文档要的几列，配 [`DocRef::read`] 用。
pub(crate) const DOC: &str = "doc.id, doc.source, doc.path, doc.title, doc.modified_ms, doc.public";

impl DocRef {
    /// `from` 是 [`DOC`] 这几列从第几列开始。
    pub(crate) fn read(row: &Row<'_>, from: usize) -> rusqlite::Result<Result<Self>> {
        let (id, source, path): (String, _, String) = (row.get(from)?, row.get(from + 1)?, row.get(from + 2)?);
        let (title, modified_ms, public) = (row.get(from + 3)?, row.get(from + 4)?, row.get(from + 5)?);
        let visibility = if public { Visibility::Public } else { Visibility::Internal };
        let build = || Ok(Self { id: parsed(&id)?, source, path: parsed(&path)?, title, modified_ms, visibility });
        Ok(build())
    }
}

/// 库里的位置都是整数，负的不会有。
pub(crate) fn span(start: i64, end: i64) -> Span {
    Span::new(usize::try_from(start).unwrap_or(0), usize::try_from(end).unwrap_or(0))
}

/// 写进库里的位置和下标。
pub(crate) fn int(at: usize) -> i64 {
    i64::try_from(at).unwrap_or(i64::MAX)
}
