//! 整理过的语法树。
//!
//! 解析器的树里有占位字符、行列位置、还没拆开的双链。这里一次整理成我们要的样子，
//! 分析和渲染都从它出发，不再各自解释一遍。
//!
//! 节点按出现顺序排成一列，每个记着后代到哪里为止。遍历只要一个循环，嵌套再深也
//! 不会爆栈。

use crate::front::Front;
use crate::syntax::fence::CodeInfo;
use crate::syntax::target::Target;
use crate::{LinkKind, Span};

pub(crate) struct Doc<'a> {
    pub source: &'a str,
    pub front: Option<Front>,
    pub nodes: Vec<Node>,
}

#[derive(Debug)]
pub(crate) struct Node {
    pub kind: Kind,
    /// 按整篇算的位置。
    pub span: Span,
    /// 后代到哪个下标为止（不含）。叶子等于自己的下标加一。
    pub end: usize,
}

#[derive(Debug)]
pub(crate) enum Kind {
    Paragraph,
    Heading {
        level: u8,
    },
    Quote,
    Callout {
        kind: String,
        /// 能不能折叠，以及一开始是不是折起来的。
        folded: Option<bool>,
    },
    CalloutTitle,
    List {
        /// 有序列表从几开始。
        start: Option<usize>,
        tight: bool,
    },
    Item,
    Task {
        done: bool,
        mark: Span,
    },
    Table,
    Row {
        header: bool,
    },
    Cell {
        align: Option<&'static str>,
    },
    CodeBlock {
        info: CodeInfo,
        text: String,
    },
    MathBlock(String),
    Diagram {
        engine: &'static str,
        source: String,
    },
    HtmlBlock(String),
    /// 账号块。内容在这里就丢掉，后面的代码拿不到，也就漏不出去。
    Credential,
    Footnote {
        name: String,
    },
    Rule,

    Text(String),
    SoftBreak,
    HardBreak,
    Code(String),
    Html(String),
    Emphasis,
    Strong,
    Strike,
    Highlight,
    Link(Box<LinkNode>),
    FootnoteRef {
        name: String,
        /// 第几个脚注，和第几次引用它。都从 1 起。
        number: u32,
        nth: u32,
    },
    Math {
        tex: String,
        display: bool,
    },
}

#[derive(Debug)]
pub(crate) struct LinkNode {
    pub kind: LinkKind,
    pub target: Target,
    /// 解开 Markdown 转义以后的完整地址，站外链接原样输出时用。
    pub url: String,
    pub title: String,
    /// 双链里写明的显示文字。普通链接的显示文字在子节点里。
    pub label: Option<String>,
    pub target_span: Span,
}

impl Doc<'_> {
    /// 直接的子节点的下标。
    pub fn children(&self, parent: usize) -> impl Iterator<Item = usize> {
        let end = self.nodes[parent].end;
        let mut next = parent + 1;
        std::iter::from_fn(move || {
            let at = next;
            if at >= end {
                return None;
            }
            next = self.nodes[at].end;
            Some(at)
        })
    }

    /// `$$ … $$` 写在一行里、自成一段的公式，和分行写的一样算公式块。
    pub fn lone_formula(&self, paragraph: usize) -> Option<&str> {
        let mut children = self.children(paragraph);
        match (children.next().map(|at| &self.nodes[at].kind), children.next()) {
            (Some(Kind::Math { tex, display: true }), None) => Some(tex),
            _ => None,
        }
    }
}

impl Kind {
    /// 里面直接放文字的块。
    pub fn is_leaf_block(&self) -> bool {
        matches!(
            self,
            Kind::Paragraph
                | Kind::Heading { .. }
                | Kind::CalloutTitle
                | Kind::Table
                | Kind::CodeBlock { .. }
                | Kind::MathBlock(_)
                | Kind::Diagram { .. }
                | Kind::HtmlBlock(_)
                | Kind::Credential
        )
    }
}
