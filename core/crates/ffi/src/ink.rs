//! 手写。

use std::sync::Arc;

use markio_app::Sketch;
use markio_ink::gesture::{self, Glyph, Mark};
use markio_ink::{Color, Drawing, Eraser, Paper, Point, Step, Stroke, StrokeId, Tool, outline};

use crate::Trouble;
use crate::app::{Core, SaveResult};

#[derive(Debug, Clone, Copy, uniffi::Record)]
pub struct InkPoint {
    pub x: f32,
    pub y: f32,
    /// 距离落笔的毫秒数。
    pub ms: u32,
    /// 0 到 1。设备给不出就留空，不要填假的。
    pub force: Option<f32>,
    pub altitude: Option<f32>,
    pub azimuth: Option<f32>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum InkTool {
    Pen,
    Pencil,
    Marker,
}

/// 前三种跟着主题和明暗走。
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum InkColor {
    Ink,
    Accent,
    Alert,
    Fixed { red: u8, green: u8, blue: u8 },
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct InkStyle {
    pub tool: InkTool,
    pub color: InkColor,
    pub width: f32,
}

/// 画在屏幕上的一笔：填满这个外形就行。
#[derive(Debug, Clone, uniffi::Record)]
pub struct InkShape {
    pub id: String,
    pub tool: InkTool,
    pub color: InkColor,
    /// x、y 交替排列。
    pub outline: Vec<f32>,
}

/// 纸上变了什么。
#[derive(Debug, Clone, uniffi::Record)]
pub struct InkChange {
    pub removed: Vec<String>,
    pub added: Vec<InkShape>,
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct InkSize {
    pub width: f32,
    pub height: f32,
    pub per_inch: f32,
}

/// 正在写的一张纸。同一张在几个窗口里打开，用的是同一份。
#[derive(uniffi::Object)]
pub struct InkPaper {
    core: Core,
    place: String,
    sketch: Arc<Sketch>,
}

#[uniffi::export]
impl InkPaper {
    /// 在来源里的位置，正文里用它引用。
    pub fn path(&self) -> String {
        self.sketch.path().to_string()
    }

    pub async fn save(&self) -> Result<SaveResult, Trouble> {
        let (place, sketch) = (self.place.clone(), Arc::clone(&self.sketch));
        self.core.on(|app| async move { app.save_sketch(&place, &sketch).await }).await.map(SaveResult::from)
    }

    pub fn size(&self) -> InkSize {
        self.sketch.with(|paper| {
            let Drawing { width, height, per_inch, .. } = *paper.drawing();
            InkSize { width, height, per_inch }
        })
    }

    pub fn grow(&self, width: f32, height: f32) {
        self.sketch.with(|paper| paper.grow(width, height));
    }

    pub fn shapes(&self) -> Vec<InkShape> {
        self.sketch.with(|paper| {
            let drawing = paper.drawing();
            drawing.strokes.iter().map(|s| shape(s, drawing.per_inch)).collect()
        })
    }

    /// 写完一笔。采样点是空的时候什么也不发生。
    pub fn draw(&self, style: InkStyle, points: Vec<InkPoint>) -> InkChange {
        if points.is_empty() {
            return change(Step::default(), 1.0);
        }
        self.change(|paper| paper.draw(stroke(&style, &points)))
    }

    /// 橡皮走过一段。`same` 表示还没有离开过纸面，撤销时算一次。
    pub fn erase(&self, path: Vec<f32>, radius: f32, whole: bool, same: bool) -> InkChange {
        let path: Vec<(f32, f32)> = path.as_chunks().0.iter().map(|[x, y]| (*x, *y)).collect();
        let how = if whole { Eraser::Whole } else { Eraser::Part };
        self.change(|paper| paper.erase(&path, radius, how, same))
    }

    pub fn can_undo(&self) -> bool {
        self.sketch.with(|paper| paper.can_undo())
    }

    pub fn can_redo(&self) -> bool {
        self.sketch.with(|paper| paper.can_redo())
    }

    pub fn undo(&self) -> Option<InkChange> {
        self.maybe_change(Paper::undo)
    }

    pub fn redo(&self) -> Option<InkChange> {
        self.maybe_change(Paper::redo)
    }

    /// 把别处刚写的几笔并进来。没有新的就是空的。
    pub fn take_in(&self) -> Option<InkChange> {
        let step = self.sketch.take_in()?;
        self.maybe_change(|_| Some(step))
    }

    /// 认出来的字，和它是不是已经过时了。
    pub fn recognized(&self) -> Option<InkText> {
        let text = self.sketch.with(|paper| paper.drawing().recognized.clone())?;
        Some(InkText { text: text.text, by: text.by, stale: text.stale })
    }

    /// `by` 是谁认的、哪一版，换了更准的好重新认。
    pub fn recognize(&self, text: Option<String>, by: String) {
        self.sketch.with(|paper| paper.recognize(text, &by));
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct InkText {
    pub text: String,
    pub by: String,
    pub stale: bool,
}

impl InkPaper {
    pub(crate) fn new(core: Core, place: String, sketch: Arc<Sketch>) -> Self {
        Self { core, place, sketch }
    }

    fn change(&self, work: impl FnOnce(&mut Paper) -> Step) -> InkChange {
        self.sketch.with(|paper| {
            let per_inch = paper.drawing().per_inch;
            change(work(paper), per_inch)
        })
    }

    fn maybe_change(&self, work: impl FnOnce(&mut Paper) -> Option<Step>) -> Option<InkChange> {
        self.sketch.with(|paper| {
            let per_inch = paper.drawing().per_inch;
            work(paper).map(|step| change(step, per_inch))
        })
    }
}

/// 还没写完的一笔现在是什么样子。和写完以后的外形用同一个算法，抬笔时不会变样。
#[uniffi::export]
pub fn ink_preview(style: InkStyle, points: Vec<InkPoint>, per_inch: f32) -> Vec<f32> {
    flat(&stroke(&style, &points).settled(), per_inch)
}

/// 屏幕上的一个字和它的框。`start`、`end` 是正文里的位置，原样还回来；`paragraph` 是第几段。
#[derive(Debug, Clone, uniffi::Record)]
pub struct InkGlyph {
    pub start: u32,
    pub end: u32,
    pub paragraph: u32,
    pub left: f32,
    pub top: f32,
    pub right: f32,
    pub bottom: f32,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct InkRange {
    pub start: u32,
    pub end: u32,
}

/// 朱笔在正文上画的这一下是什么意思。
#[derive(Debug, Clone, PartialEq, uniffi::Enum)]
pub enum InkMark {
    Delete {
        ranges: Vec<InkRange>,
    },
    Select {
        ranges: Vec<InkRange>,
    },
    /// 圈住，牵出去。便条长在 `(to_x, to_y)`。
    Lead {
        ranges: Vec<InkRange>,
        from_x: f32,
        from_y: f32,
        to_x: f32,
        to_y: f32,
    },
    Insert {
        at: u32,
    },
    Swap {
        first: InkRange,
        second: InkRange,
    },
    Break {
        at: u32,
    },
    Join {
        at: u32,
    },
}

/// 认不准就是空的，当成普通批注，不替人做主。
///
/// `before` 是紧挨着的上一笔，还没认出意思的时候给，打叉要两笔一起看。
#[uniffi::export]
pub fn ink_read_mark(before: Option<Vec<InkPoint>>, points: Vec<InkPoint>, glyphs: Vec<InkGlyph>) -> Option<InkMark> {
    let strokes: Vec<Vec<Point>> = before.iter().chain([&points]).map(|s| s.iter().map(point).collect()).collect();
    let glyphs: Vec<Glyph> = glyphs
        .iter()
        .map(|g| Glyph {
            range: g.start as usize..g.end as usize,
            paragraph: g.paragraph as usize,
            left: g.left,
            top: g.top,
            right: g.right,
            bottom: g.bottom,
        })
        .collect();
    let range = |r: std::ops::Range<usize>| InkRange { start: narrow(r.start), end: narrow(r.end) };
    let ranges = |all: Vec<std::ops::Range<usize>>| all.into_iter().map(range).collect();
    Some(match gesture::read(&strokes, &glyphs)? {
        Mark::Delete(all) => InkMark::Delete { ranges: ranges(all) },
        Mark::Select(all) => InkMark::Select { ranges: ranges(all) },
        Mark::Lead { about, from, to } => {
            InkMark::Lead { ranges: ranges(about), from_x: from.0, from_y: from.1, to_x: to.0, to_y: to.1 }
        }
        Mark::Insert(at) => InkMark::Insert { at: narrow(at) },
        Mark::Break(at) => InkMark::Break { at: narrow(at) },
        Mark::Join(at) => InkMark::Join { at: narrow(at) },
        Mark::Swap(a, b) => InkMark::Swap { first: range(a), second: range(b) },
    })
}

/// 位置都是从 `u32` 来的，不会真的溢出。
fn narrow(at: usize) -> u32 {
    u32::try_from(at).unwrap_or(u32::MAX)
}

fn point(p: &InkPoint) -> Point {
    Point { x: p.x, y: p.y, ms: p.ms, force: p.force, altitude: p.altitude, azimuth: p.azimuth }
}

fn stroke(style: &InkStyle, points: &[InkPoint]) -> Stroke {
    let tool = match style.tool {
        InkTool::Pen => Tool::Pen,
        InkTool::Pencil => Tool::Pencil,
        InkTool::Marker => Tool::Marker,
    };
    let color = match style.color {
        InkColor::Ink => Color::Ink,
        InkColor::Accent => Color::Accent,
        InkColor::Alert => Color::Alert,
        InkColor::Fixed { red, green, blue } => Color::Fixed([red, green, blue]),
    };
    Stroke { id: StrokeId::generate(), tool, color, width: style.width, points: points.iter().map(point).collect() }
}

fn shape(stroke: &Stroke, per_inch: f32) -> InkShape {
    let tool = match stroke.tool {
        Tool::Pen => InkTool::Pen,
        Tool::Pencil => InkTool::Pencil,
        Tool::Marker => InkTool::Marker,
    };
    let color = match stroke.color {
        Color::Ink => InkColor::Ink,
        Color::Accent => InkColor::Accent,
        Color::Alert => InkColor::Alert,
        Color::Fixed([red, green, blue]) => InkColor::Fixed { red, green, blue },
    };
    InkShape { id: stroke.id.to_string(), tool, color, outline: flat(stroke, per_inch) }
}

fn flat(stroke: &Stroke, per_inch: f32) -> Vec<f32> {
    outline(stroke, per_inch).0.into_iter().flat_map(|(x, y)| [x, y]).collect()
}

fn change(step: Step, per_inch: f32) -> InkChange {
    InkChange {
        removed: step.removed.iter().map(|s| s.id.to_string()).collect(),
        added: step.added.iter().map(|s| shape(s, per_inch)).collect(),
    }
}
