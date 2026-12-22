//! Markdown 方言。
//!
//! 全产品只有这一个解析器：编辑、搜索、反向链接、导出、服务端发布页都从这里
//! 取结果。原文是唯一真相，这里不提供“整篇写回”，只给出最小改动。

mod analyze;
pub mod anchor;
mod chars;
pub mod codec;
pub mod edit;
mod front;
pub mod links;
pub mod look;
mod model;
pub mod render;
mod syntax;
pub mod typing;

pub use analyze::analyze;
pub use model::{Analysis, Block, BlockKind, Field, FrontMatter, Heading, Link, LinkKind, Span, Tag, Task, Value};
pub use render::render;
