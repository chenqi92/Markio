//! 手写。
//!
//! 一块手写就是一个 SVG 文件，正文里用普通的图片语法引用它。别的软件打开看得见，
//! 我们打开还能接着写：每一笔的原始采样点就存在画它的那个元素上，一行一笔，不会
//! 有“图对不上数据”的时候。
//!
//! 苹果、安卓、Windows 自带的笔迹格式都是私有的，也不能互相无损转换，所以只把它们
//! 当输入，真正保存的是这里的 [`Drawing`]。画多粗、边缘怎么走也由这里算，四端看到
//! 的才会一样。
//!
//! 能力下限按 iPhone Duo 的笔来定：有位置、时间、倾斜，没有压力。有压力就用，没有
//! 就看快慢。

mod codec;
mod erase;
pub mod gesture;
mod merge;
mod model;
mod outline;
mod paper;
mod svg;

pub use erase::{Eraser, erase};
pub use merge::merge;
pub use model::{Color, Drawing, Point, Recognized, SheetId, Stroke, StrokeId, Tool};
pub use outline::{Outline, outline};
pub use paper::{Paper, Step};
