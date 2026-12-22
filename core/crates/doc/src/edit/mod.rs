//! 改动。所有修改都表示成“把哪一段换成什么”，没提到的字节一个不动。

mod property;

use std::collections::HashMap;

use markio_base::{Error, Result};
use serde::{Deserialize, Serialize};

pub use property::{remove_field, set_field};

use crate::links::write;
use crate::syntax::url::has_scheme;
use crate::{Link, LinkKind, Span, Task, analyze};

/// 把 `span` 换成 `text`。`span` 为空就是插入，`text` 为空就是删除。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Edit {
    pub span: Span,
    pub text: String,
}

impl Edit {
    pub fn new(span: Span, text: impl Into<String>) -> Self {
        Self { span, text: text.into() }
    }

    pub fn insert(at: usize, text: impl Into<String>) -> Self {
        Self::new(Span::new(at, at), text)
    }
}

/// 一次改完。位置都按改动之前的 `text` 算，顺序不限；同一处的几个插入按给出的顺序排。
///
/// 出界、切在字中间、互相重叠都报 `Invalid`，一处也不改。
pub fn apply(text: &str, edits: &[Edit]) -> Result<String> {
    let mut sorted: Vec<&Edit> = edits.iter().collect();
    sorted.sort_by_key(|edit| (edit.span.start, edit.span.end));
    let mut out = String::with_capacity(text.len() + edits.iter().map(|edit| edit.text.len()).sum::<usize>());
    let mut from = 0;
    for edit in sorted {
        let Span { start, end } = edit.span;
        if start > end || end > text.len() {
            return Err(Error::invalid("改动的位置超出了文档"));
        }
        if start < from {
            return Err(Error::invalid("有两处改动互相重叠"));
        }
        let kept = text.get(from..start).filter(|_| text.is_char_boundary(end));
        out.push_str(kept.ok_or_else(|| Error::invalid("改动的位置切在了字中间"))?);
        out.push_str(&edit.text);
        from = end;
    }
    out.push_str(&text[from..]);
    Ok(out)
}

/// 勾上或取消一个任务。已经是那个样子就没有改动。
pub fn set_task(text: &str, task: &Task, done: bool) -> Result<Vec<Edit>> {
    let brackets = Span::new(task.mark.start.saturating_sub(1), task.mark.end + 1).of(text);
    let is_done = match brackets {
        "[ ]" => false,
        "[x]" | "[X]" => true,
        _ => return Err(stale()),
    };
    let mark = if done { "x" } else { " " };
    Ok(if done == is_done { Vec::new() } else { vec![Edit::new(task.mark, mark)] })
}

/// 改一个链接的目标，`#标题`、显示文字和其余写法都留着。换成网址时 `#标题` 不留，那是
/// 原来那篇里的。
///
/// `target` 是没有编码的路径或完整网址，怎么编码照原来的写法来。路径第一段像协议名的
/// （`note:1.md`）要写成 `./note:1.md`。引用式链接改的是定义，用同一个定义的会一起变。
pub fn set_link_target(text: &str, link: &Link, target: &str) -> Result<Vec<Edit>> {
    let links = analyze(text).links;
    if !links.contains(link) {
        return Err(stale());
    }
    if target.trim().is_empty() || target.chars().any(char::is_control) {
        return Err(Error::invalid("链接的目标不能是空的，也不能有换行"));
    }
    if link.kind == LinkKind::Auto && !has_scheme(target) {
        return Err(Error::unsupported("直接写在正文里的网址不能改成站内链接"));
    }
    if link.target_span.is_empty() && !link.target.is_empty() {
        return Err(Error::unsupported("没找到这个链接的目标写在哪里"));
    }
    write::retarget(text, &links, &HashMap::from([(link.target_span, target.to_owned())]))
}

fn stale() -> Error {
    Error::conflict("文档已经变了，请重新解析以后再改")
}

#[cfg(test)]
mod tests;
