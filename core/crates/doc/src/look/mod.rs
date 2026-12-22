//! 编辑器照着画的样子：每一行是什么，行里哪几个字是什么，哪些标记这会儿收着。
//!
//! 文字还是原文，一个不多一个不少，样子只是附在上面。光标、选区、输入法因此都不用换算
//! 位置。位置按 UTF-16 算，和苹果、安卓、Windows 的文本控件一致。
//!
//! 各端只做一件事：把给出来的几行照着涂。哪几行变了、光标到了哪里该露出什么，都在这里定，
//! 四端才会一个样。

mod build;
mod painter;
mod units;

pub use painter::{Painter, Sheet};

/// 一行怎么画。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Line {
    pub start: u32,
    /// 含换行符。
    pub end: u32,
    pub kind: LineKind,
    /// 在几层引用里。
    pub quote: u8,
    /// 在第几层列表里。同一项后面几行也算，要缩到一样的位置。
    pub level: u8,
    /// 列表项的第一行才有。
    pub bullet: Option<Bullet>,
    /// 按起点排好，不出这一行。可以套着：链接里的粗体两样都要。
    pub runs: Vec<Run>,
    /// 这会儿收起来的几段，互不重叠。换行符不会在里面。
    pub hidden: Vec<(u32, u32)>,
    /// 光标碰着、正露出来的标记，画得比正文淡。
    pub shown: Vec<(u32, u32)>,
    /// 表格的一行里，每一格的内容在哪里。竖线和两边的空格一直收着，由界面对齐。
    pub cells: Vec<Cell>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LineKind {
    /// 隔开上下两段的空行，画成段距就好。
    Gap,
    /// 真的空着的一行，光标可以停在这里写。
    Blank,
    Body,
    Heading(u8),
    /// 代码、图表的内容。
    Code,
    /// 围栏那一行。
    Fence,
    Math,
    /// 表头、分隔线和其余的行。
    TableHead,
    TableRule,
    Table,
    /// 分隔线。
    Rule,
    /// 整段只有一张图。`target` 是解码后的目标，`label` 是说明文字。
    Picture {
        target: String,
        label: String,
    },
    /// 提示块的第一行。
    Callout(String),
    /// 文档开头的属性。
    Front,
    Html,
    Footnote,
    /// 账号块。光标不在里面时整行都收着，由界面遮住。
    Credential,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Bullet {
    pub kind: BulletKind,
    pub start: u32,
    /// 后面的空格也算在内，正文从这里开始。
    pub end: u32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BulletKind {
    Dot,
    Number,
    /// `mark` 是方括号里那个字的位置，勾选只改它。
    Task {
        done: bool,
        mark: u32,
    },
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Run {
    pub start: u32,
    pub end: u32,
    pub kind: RunKind,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum RunKind {
    Strong,
    Emphasis,
    Strike,
    Highlight,
    Code,
    Math,
    Html,
    Tag,
    Footnote,
    /// 夹在字里的图。
    Image {
        target: String,
    },
    /// `external` 的 `target` 是完整网址，其余的交给链接规则去找。
    Link {
        target: String,
        anchor: Option<String>,
        external: bool,
    },
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Cell {
    pub start: u32,
    pub end: u32,
    pub align: Align,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Align {
    Start,
    Center,
    End,
}

/// 整篇的样子，还没有算上光标。
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Look {
    /// 首尾相接，正好盖住全文。`hidden` 是空的，要看光标在哪里才知道。
    pub lines: Vec<Line>,
    /// 每一行里，引用和列表的记号过去以后，内容从哪里开始。
    pub inner: Vec<u32>,
    marks: Vec<Mark>,
}

/// 一段平时收起来的标记。光标碰到 `from` 到 `to`（含两端）才露出来，`from` 比 `to` 大就
/// 是一直收着。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct Mark {
    line: u32,
    start: u32,
    end: u32,
    from: u32,
    to: u32,
}

pub(crate) fn look(text: &str) -> Look {
    build::Builder::new(&crate::syntax::parse(text)).run()
}

#[cfg(test)]
mod tests;
