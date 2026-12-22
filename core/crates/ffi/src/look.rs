//! 编辑器照着涂的样子，和按键。

use std::sync::Arc;

use markio_app::{Brush, Key, Session};
use markio_doc::look::{Align, Bullet, BulletKind, Cell, Line, LineKind, Run, RunKind};
use markio_doc::typing::{Block, Style};

use crate::app::TextSpan;

/// 界面上不是单纯往里加字的按键和按钮。
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum DraftKey {
    Enter,
    Backspace,
    Tab,
    BackTab,
    Strong,
    Emphasis,
    Strike,
    Highlight,
    Code,
    Body,
    Heading {
        level: u8,
    },
    Dots,
    Numbers,
    Tasks,
    Quote,
    /// 点了光标那一行的任务方框。
    Check,
    /// 单独放一块：图片、手写、表格。
    Insert {
        block: String,
    },
}

impl From<DraftKey> for Key {
    fn from(key: DraftKey) -> Self {
        match key {
            DraftKey::Enter => Key::Enter,
            DraftKey::Backspace => Key::Backspace,
            DraftKey::Tab => Key::Tab,
            DraftKey::BackTab => Key::BackTab,
            DraftKey::Strong => Key::Style(Style::Strong),
            DraftKey::Emphasis => Key::Style(Style::Emphasis),
            DraftKey::Strike => Key::Style(Style::Strike),
            DraftKey::Highlight => Key::Style(Style::Highlight),
            DraftKey::Code => Key::Style(Style::Code),
            DraftKey::Body => Key::Block(Block::Body),
            DraftKey::Heading { level } => Key::Block(Block::Heading(level)),
            DraftKey::Dots => Key::Block(Block::Dot),
            DraftKey::Numbers => Key::Block(Block::Number),
            DraftKey::Tasks => Key::Block(Block::Task),
            DraftKey::Quote => Key::Block(Block::Quote),
            DraftKey::Check => Key::Check,
            DraftKey::Insert { block } => Key::Insert(block),
        }
    }
}

/// 一行怎么画。位置都按 UTF-16、按整篇算。
#[derive(Debug, Clone, uniffi::Record)]
pub struct PaintLine {
    pub start: u32,
    /// 含换行符。
    pub end: u32,
    pub kind: PaintKind,
    /// 在几层引用里。
    pub quote: u8,
    /// 在第几层列表里。
    pub level: u8,
    /// 列表项的第一行才有。
    pub bullet: Option<PaintBullet>,
    pub runs: Vec<PaintRun>,
    /// 这会儿收起来的几段。
    pub hidden: Vec<TextSpan>,
    /// 光标碰着、正露出来的标记，画得比正文淡。
    pub shown: Vec<TextSpan>,
    /// 表格的一行里，每一格的内容在哪里。
    pub cells: Vec<PaintCell>,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum PaintKind {
    /// 隔开上下两段的空行，画成段距就好。
    Gap,
    Blank,
    Body,
    Heading {
        level: u8,
    },
    Code,
    Fence,
    Math,
    TableHead,
    TableRule,
    Table,
    Rule,
    /// 整段只有一张图。
    Picture {
        target: String,
        label: String,
    },
    /// 提示块的第一行。
    Callout {
        kind: String,
    },
    Front,
    Html,
    Footnote,
    Credential,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct PaintBullet {
    pub kind: PaintBulletKind,
    pub start: u32,
    /// 正文从这里开始。
    pub end: u32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum PaintBulletKind {
    Dot,
    Number,
    Task { done: bool },
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct PaintRun {
    pub start: u32,
    pub end: u32,
    pub kind: PaintRunKind,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum PaintRunKind {
    Strong,
    Emphasis,
    Strike,
    Highlight,
    Code,
    Math,
    Html,
    Tag,
    Footnote,
    Image {
        target: String,
    },
    /// `external` 的 `target` 是完整网址，其余的拿去 `follow`。
    Link {
        target: String,
        anchor: Option<String>,
        external: bool,
    },
}

#[derive(Debug, Clone, Copy, uniffi::Record)]
pub struct PaintCell {
    pub start: u32,
    pub end: u32,
    pub align: PaintAlign,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum PaintAlign {
    Start,
    Center,
    End,
}

/// 要重新涂的几行。
#[derive(Debug, Clone, uniffi::Record)]
pub struct Paint {
    /// 涂到屏幕上以后，下一次带着它来。
    pub ticket: u64,
    /// 是照哪一版文字算的。界面里的文字已经不是这一版，就丢掉，再要一次。
    pub revision: u64,
    pub lines: Vec<PaintLine>,
}

/// 一个编辑视图一支。
#[derive(uniffi::Object)]
pub struct DraftBrush(Brush);

impl DraftBrush {
    pub(crate) fn new(session: Arc<Session>) -> Self {
        Self(Brush::new(session))
    }
}

#[uniffi::export]
impl DraftBrush {
    /// `applied` 是屏幕上那一次的 `ticket`，还没涂过就是 0。`select` 是选区。
    ///
    /// 长文档可以放到后台线程上调。
    pub fn paint(&self, applied: u64, select: TextSpan) -> Paint {
        let painted = self.0.paint(applied, (select.start, select.end));
        let lines = painted.sheet.lines.into_iter().map(PaintLine::from).collect();
        Paint { ticket: painted.sheet.ticket, revision: painted.revision, lines }
    }
}

impl From<Line> for PaintLine {
    fn from(line: Line) -> Self {
        Self {
            start: line.start,
            end: line.end,
            kind: line.kind.into(),
            quote: line.quote,
            level: line.level,
            bullet: line.bullet.map(PaintBullet::from),
            runs: line.runs.into_iter().map(PaintRun::from).collect(),
            hidden: line.hidden.into_iter().map(TextSpan::from).collect(),
            shown: line.shown.into_iter().map(TextSpan::from).collect(),
            cells: line.cells.into_iter().map(PaintCell::from).collect(),
        }
    }
}

impl From<LineKind> for PaintKind {
    fn from(kind: LineKind) -> Self {
        match kind {
            LineKind::Gap => Self::Gap,
            LineKind::Blank => Self::Blank,
            LineKind::Body => Self::Body,
            LineKind::Heading(level) => Self::Heading { level },
            LineKind::Code => Self::Code,
            LineKind::Fence => Self::Fence,
            LineKind::Math => Self::Math,
            LineKind::TableHead => Self::TableHead,
            LineKind::TableRule => Self::TableRule,
            LineKind::Table => Self::Table,
            LineKind::Rule => Self::Rule,
            LineKind::Picture { target, label } => Self::Picture { target, label },
            LineKind::Callout(kind) => Self::Callout { kind },
            LineKind::Front => Self::Front,
            LineKind::Html => Self::Html,
            LineKind::Footnote => Self::Footnote,
            LineKind::Credential => Self::Credential,
        }
    }
}

impl From<Bullet> for PaintBullet {
    fn from(bullet: Bullet) -> Self {
        let kind = match bullet.kind {
            BulletKind::Dot => PaintBulletKind::Dot,
            BulletKind::Number => PaintBulletKind::Number,
            BulletKind::Task { done, .. } => PaintBulletKind::Task { done },
        };
        Self { kind, start: bullet.start, end: bullet.end }
    }
}

impl From<Run> for PaintRun {
    fn from(run: Run) -> Self {
        let kind = match run.kind {
            RunKind::Strong => PaintRunKind::Strong,
            RunKind::Emphasis => PaintRunKind::Emphasis,
            RunKind::Strike => PaintRunKind::Strike,
            RunKind::Highlight => PaintRunKind::Highlight,
            RunKind::Code => PaintRunKind::Code,
            RunKind::Math => PaintRunKind::Math,
            RunKind::Html => PaintRunKind::Html,
            RunKind::Tag => PaintRunKind::Tag,
            RunKind::Footnote => PaintRunKind::Footnote,
            RunKind::Image { target } => PaintRunKind::Image { target },
            RunKind::Link { target, anchor, external } => PaintRunKind::Link { target, anchor, external },
        };
        Self { start: run.start, end: run.end, kind }
    }
}

impl From<Cell> for PaintCell {
    fn from(cell: Cell) -> Self {
        let align = match cell.align {
            Align::Start => PaintAlign::Start,
            Align::Center => PaintAlign::Center,
            Align::End => PaintAlign::End,
        };
        Self { start: cell.start, end: cell.end, align }
    }
}
