use std::fmt;
use std::str::FromStr;

use markio_base::{Error, Result};
use serde::{Deserialize, Serialize};
use ulid::Ulid;

use crate::codec;
use crate::svg::short;

macro_rules! id {
    ($(#[$doc:meta])* $name:ident, $wrong:literal) => {
        $(#[$doc])*
        #[derive(Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
        #[serde(transparent)]
        pub struct $name(Ulid);

        impl $name {
            pub fn generate() -> Self {
                Self(Ulid::generate())
            }
        }

        impl fmt::Display for $name {
            fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
                self.0.fmt(f)
            }
        }

        impl fmt::Debug for $name {
            fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
                self.0.fmt(f)
            }
        }

        impl FromStr for $name {
            type Err = Error;
            fn from_str(text: &str) -> Result<Self> {
                Ulid::from_string(text).map(Self).map_err(|_| Error::invalid($wrong))
            }
        }
    };
}

id!(
    /// 一张纸的编号。两台设备碰巧用了同一个文件名，也不会把两张不相干的叠在一起。
    SheetId,
    "不是合法的纸张编号"
);

id!(
    /// 一笔的编号。按落笔时间排序，谁压在谁上面就由它决定。
    StrokeId,
    "不是合法的笔画编号"
);

impl StrokeId {
    /// 擦掉中间一截以后剩下的几段，用同一个来历算出各自的编号。两台设备各擦
    /// 一次同样的地方，结果也一样，合并时不会变成两份。
    pub(crate) fn piece(self, seed: u64) -> Self {
        let mut mixed = u128::from(self.0) ^ (u128::from(seed).wrapping_mul(0x9e37_79b9_7f4a_7c15_f39c));
        mixed ^= mixed >> 61;
        // 前 48 位是时间，留着才能保持原来的上下次序。
        let time = u128::from(self.0) & !((1 << 80) - 1);
        Self(Ulid::from(time | (mixed & ((1 << 80) - 1))))
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Tool {
    /// 钢笔，粗细跟着轻重或快慢走。
    Pen,
    /// 铅笔，放平了变宽。
    Pencil,
    /// 荧光笔，一样粗、半透明。
    Marker,
}

/// 前三种跟着主题走，换主题、切夜间时一起变。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Color {
    /// 正文的墨色。
    Ink,
    /// 主题的强调色。
    Accent,
    /// 提醒的红。
    Alert,
    Fixed([u8; 3]),
}

/// 一个采样点。设备给不出的就是 `None`，不拿假数据充数。
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct Point {
    pub x: f32,
    pub y: f32,
    /// 距离落笔的毫秒数。
    pub ms: u32,
    /// 0 到 1，已经除以设备的最大力度。
    pub force: Option<f32>,
    /// 笔身和纸面的夹角，弧度，竖直是 π/2。
    pub altitude: Option<f32>,
    /// 笔尾朝向，弧度，朝右是 0，顺时针增大。
    pub azimuth: Option<f32>,
}

impl Point {
    pub fn at(x: f32, y: f32, ms: u32) -> Self {
        Self { x, y, ms, force: None, altitude: None, azimuth: None }
    }

    pub(crate) fn distance(&self, other: &Point) -> f32 {
        let (dx, dy) = (self.x - other.x, self.y - other.y);
        (dx * dx + dy * dy).sqrt()
    }
}

/// 一笔。写完就不再改，擦一截等于去掉它、换成剩下的几段。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Stroke {
    pub id: StrokeId,
    pub tool: Tool,
    pub color: Color,
    /// 基准粗细，和坐标同一个单位。
    pub width: f32,
    pub points: Vec<Point>,
}

/// 笔的采样再快，存下来的两点之间也隔这么久。再密也看不出差别，文件却大一倍。
const CLOSEST_MS: u32 = 7;

impl Stroke {
    /// 刚写完的一笔整理成要存的样子。屏幕上从这时起画的就是它，重新打开不会变样。
    pub fn settled(mut self) -> Self {
        let last = self.points.len().saturating_sub(1);
        let (mut at, mut from) = (0, None);
        self.points.retain(|point| {
            let is_end = at == 0 || at == last;
            at += 1;
            let keep = is_end || from.is_none_or(|from| point.ms.saturating_sub(from) >= CLOSEST_MS);
            if keep {
                from = Some(point.ms);
            }
            keep
        });
        self.kept()
    }

    /// 存进文件再读回来是什么样子。
    pub(crate) fn kept(&self) -> Self {
        let points = codec::decode(&codec::encode(&self.points)).unwrap_or_else(|_| self.points.clone());
        Self { width: short(self.width).parse().unwrap_or(self.width), points, ..*self }
    }
}

/// 识别出来的文字。跟着笔迹一起存，没有识别能力的设备和服务端也能搜到。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Recognized {
    pub text: String,
    /// 谁认的，哪一版。换了更准的可以重新认一遍。
    pub by: String,
    /// 笔迹在识别之后又变过，该重新认一遍。
    pub stale: bool,
}

/// 一块手写。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Drawing {
    pub sheet: SheetId,
    pub width: f32,
    pub height: f32,
    /// 写的时候一英寸有多少个单位。识别文字要按真实大小来，iPad 是 132，
    /// iPhone Duo 约 153。
    pub per_inch: f32,
    /// 按编号从早到晚排好。
    pub strokes: Vec<Stroke>,
    pub recognized: Option<Recognized>,
}

/// 再大就不是“一块手写”了，多半是坏数据。
const LARGEST: f32 = 100_000.0;

impl Drawing {
    pub fn new(width: f32, height: f32, per_inch: f32) -> Self {
        Self { sheet: SheetId::generate(), width, height, per_inch, strokes: vec![], recognized: None }
    }

    /// 同一张纸，还没有落笔。两台设备各自第一次存下它时，拿这个当共同的起点。
    pub fn untouched(&self) -> Self {
        Self { strokes: vec![], recognized: None, ..self.clone() }
    }

    pub fn add(&mut self, stroke: Stroke) {
        let at = self.strokes.partition_point(|s| s.id < stroke.id);
        if self.strokes.get(at).is_none_or(|s| s.id != stroke.id) {
            self.strokes.insert(at, stroke);
            self.touched();
        }
    }

    pub fn remove(&mut self, id: StrokeId) -> Option<Stroke> {
        let at = self.strokes.binary_search_by_key(&id, |s| s.id).ok()?;
        self.touched();
        Some(self.strokes.remove(at))
    }

    /// 笔迹变了，之前认出来的字就不作准了，但在重新认之前还能拿来搜。
    pub(crate) fn touched(&mut self) {
        if let Some(recognized) = &mut self.recognized {
            recognized.stale = true;
        }
    }

    pub(crate) fn check(&self) -> Result<()> {
        let sane = |v: f32| v.is_finite() && v > 0.0 && v <= LARGEST;
        if !sane(self.width) || !sane(self.height) || !sane(self.per_inch) {
            return Err(Error::corrupt("手写块的大小不对"));
        }
        let fine = |p: &Point| p.x.abs() <= LARGEST && p.y.abs() <= LARGEST;
        let good = |s: &Stroke| sane(s.width) && !s.points.is_empty() && s.points.iter().all(fine);
        if self.strokes.iter().all(good) { Ok(()) } else { Err(Error::corrupt("有一笔的数据不对")) }
    }
}
