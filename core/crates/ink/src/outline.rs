//! 从采样点算出一笔的外形。四端都拿这个去填色，粗细和边缘才会一样。
//!
//! 三角函数不用系统自带的：各家的末位不一样，同一笔在两台设备上会存成两个样子。

use crate::{Point, Stroke, Tool};

/// 闭合的外形，按顺序连起来填满就是这一笔。
#[derive(Debug, Clone, PartialEq, Default)]
pub struct Outline(pub Vec<(f32, f32)>);

/// 每秒走过这么多英寸算“快”，这时线最细。
const FAST: f32 = 12.0;
const CAP_STEPS: usize = 6;

pub fn outline(stroke: &Stroke, per_inch: f32) -> Outline {
    let path = settle(&stroke.points, stroke.width);
    let widths = widths(stroke, &path, per_inch);
    match &path[..] {
        [] => Outline::default(),
        [only] => Outline(arc(only.x, only.y, widths[0] / 2.0, 0.0, std::f32::consts::TAU, CAP_STEPS * 2)),
        _ => ribbon(&path, &widths),
    }
}

/// 去掉手抖和挤在一起的点，长的空档补几个点，线才圆。
fn settle(points: &[Point], width: f32) -> Vec<Point> {
    let gap = (width * 0.25).max(0.3);
    let mut kept: Vec<Point> = vec![];
    for (i, p) in points.iter().enumerate() {
        let last = i + 1 == points.len();
        match kept.last() {
            Some(prev) if p.distance(prev) < gap && !last => {}
            Some(prev) if p.distance(prev) < 0.01 => {}
            _ => kept.push(*p),
        }
    }
    let mut smooth = kept.clone();
    for i in 1..kept.len().saturating_sub(1) {
        let (a, b, c) = (&kept[i - 1], &kept[i], &kept[i + 1]);
        smooth[i].x = (a.x + 2.0 * b.x + c.x) / 4.0;
        smooth[i].y = (a.y + 2.0 * b.y + c.y) / 4.0;
    }
    fill_gaps(&smooth, (width * 1.5).max(3.0))
}

/// 采样稀的地方沿着曲线补点。
fn fill_gaps(points: &[Point], longest: f32) -> Vec<Point> {
    let Some(first) = points.first() else { return vec![] };
    let mut out = vec![*first];
    for i in 1..points.len() {
        let (p1, p2) = (points[i - 1], points[i]);
        let (p0, p3) = (points[i.saturating_sub(2)], points[(i + 1).min(points.len() - 1)]);
        // 再长的空档也只补有限个，坏数据不会把内存撑爆。
        let pieces = ((p1.distance(&p2) / longest).ceil() as usize).clamp(1, 64);
        for k in 1..pieces {
            let t = k as f32 / pieces as f32;
            let mut p = p2;
            p.x = curve(p0.x, p1.x, p2.x, p3.x, t);
            p.y = curve(p0.y, p1.y, p2.y, p3.y, t);
            p.ms = p1.ms + ((p2.ms.saturating_sub(p1.ms)) as f32 * t) as u32;
            p.force = p1.force.zip(p2.force).map(|(a, b)| a + (b - a) * t);
            out.push(p);
        }
        out.push(p2);
    }
    out
}

fn curve(a: f32, b: f32, c: f32, d: f32, t: f32) -> f32 {
    let (t2, t3) = (t * t, t * t * t);
    0.5 * (2.0 * b + (c - a) * t + (2.0 * a - 5.0 * b + 4.0 * c - d) * t2 + (3.0 * b - a - 3.0 * c + d) * t3)
}

fn widths(stroke: &Stroke, path: &[Point], per_inch: f32) -> Vec<f32> {
    let mut out = Vec::with_capacity(path.len());
    let mut smooth = None;
    for (i, p) in path.iter().enumerate() {
        let raw = match stroke.tool {
            Tool::Marker => 1.0,
            Tool::Pen => match p.force {
                Some(force) => 0.45 + 1.1 * libm::powf(force.clamp(0.0, 1.0), 0.8),
                None => 1.2 - 0.65 * speed(path, i, per_inch),
            },
            Tool::Pencil => {
                let lean = p.altitude.map_or(0.0, |a| ((1.1 - a) / 0.8).clamp(0.0, 1.0));
                (0.7 + 0.5 * p.force.unwrap_or(0.5).clamp(0.0, 1.0)) * (1.0 + 3.0 * lean)
            }
        };
        // 粗细慢慢变，不跟着每个采样点跳。
        let now = smooth.map_or(raw, |last: f32| last + (raw - last) * 0.35);
        smooth = Some(now);
        out.push(now * stroke.width);
    }
    // 没有压力时，起笔和收笔自己收一点，才像写出来的。
    if stroke.tool == Tool::Pen && path.iter().all(|p| p.force.is_none()) && out.len() > 6 {
        let last = out.len() - 1;
        for (k, thin) in [0.55, 0.75, 0.9].into_iter().enumerate() {
            out[k] *= thin;
            out[last - k] *= thin;
        }
    }
    out
}

/// 0 是停着，1 是很快。
fn speed(path: &[Point], i: usize, per_inch: f32) -> f32 {
    let (a, b) = (&path[i.saturating_sub(1)], &path[(i + 1).min(path.len() - 1)]);
    let seconds = b.ms.saturating_sub(a.ms) as f32 / 1000.0;
    if seconds <= 0.0 { 0.4 } else { (a.distance(b) / per_inch.max(1.0) / seconds / FAST).clamp(0.0, 1.0) }
}

/// 沿着中线往两边撑开，两头补圆。
fn ribbon(path: &[Point], widths: &[f32]) -> Outline {
    let last = path.len() - 1;
    let heading = |i: usize| {
        let (a, b) = (&path[i.saturating_sub(1)], &path[(i + 1).min(last)]);
        libm::atan2f(b.y - a.y, b.x - a.x)
    };
    let side = |i: usize, sign: f32| {
        let (angle, r) = (heading(i), widths[i] / 2.0 * sign);
        (path[i].x - libm::sinf(angle) * r, path[i].y + libm::cosf(angle) * r)
    };
    let quarter = std::f32::consts::FRAC_PI_2;
    let half = std::f32::consts::PI;
    let mut out: Vec<_> = (0..=last).map(|i| side(i, 1.0)).collect();
    out.extend(arc(path[last].x, path[last].y, widths[last] / 2.0, heading(last) + quarter, -half, CAP_STEPS));
    out.extend((0..=last).rev().map(|i| side(i, -1.0)));
    out.extend(arc(path[0].x, path[0].y, widths[0] / 2.0, heading(0) - quarter, -half, CAP_STEPS));
    Outline(out)
}

fn arc(x: f32, y: f32, r: f32, from: f32, sweep: f32, steps: usize) -> Vec<(f32, f32)> {
    let angles = (1..steps).map(|k| from + sweep * k as f32 / steps as f32);
    angles.map(|a| (x + r * libm::cosf(a), y + r * libm::sinf(a))).collect()
}

impl Outline {
    /// 去掉不影响形状的点：留下的连起来，离原来的最远不超过 `most`。
    pub(crate) fn thinned(&self, most: f32) -> Self {
        let points = &self.0;
        let Some(first) = points.first() else { return Self::default() };
        // 外形是闭合的，最后补上第一个点一起算。
        let at = |i: usize| points.get(i).unwrap_or(first);
        let mut keep = vec![false; points.len()];
        keep[0] = true;
        let mut todo = vec![(0, points.len())];
        while let Some((from, to)) = todo.pop() {
            let (a, b) = (at(from), at(to));
            let (dx, dy) = (b.0 - a.0, b.1 - a.1);
            let length = (dx * dx + dy * dy).sqrt();
            let away = |i: usize| {
                let (px, py) = (at(i).0 - a.0, at(i).1 - a.1);
                if length < 1e-6 { (px * px + py * py).sqrt() } else { (dx * py - dy * px).abs() / length }
            };
            let far = (from + 1..to).map(|i| (away(i), i)).max_by(|a, b| a.0.total_cmp(&b.0));
            if let Some((_, i)) = far.filter(|(distance, _)| *distance > most) {
                keep[i] = true;
                todo.extend([(from, i), (i, to)]);
            }
        }
        Self(points.iter().zip(keep).filter(|(_, keep)| *keep).map(|(point, _)| *point).collect())
    }

    pub fn bounds(&self) -> Option<[f32; 4]> {
        let (first, rest) = self.0.split_first()?;
        let start = [first.0, first.1, first.0, first.1];
        Some(rest.iter().fold(start, |[l, t, r, b], (x, y)| [l.min(*x), t.min(*y), r.max(*x), b.max(*y)]))
    }
}
