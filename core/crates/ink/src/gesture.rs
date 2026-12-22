//! 朱笔：在文字上画一笔，认出是想删、想插、想对调、想换字，还是想分段接段。
//!
//! 各家系统只给了“划掉”和“圈选”，其余的都没有，中文校对符号也没有接口，所以自己按
//! 几何形状认。只认有把握的，拿不准就返回 `None`，当成普通的批注笔迹，不替人做主。
//! 认出来以后界面先把改动标出来，人点了才真的改。
//!
//! 判断有先后：先看有没有合上的圈，再看其余的。圈住几个字、往外拉一根线的时候会来回
//! 拐几次，先判涂抹就会被当成删除。

use std::f32::consts::PI;
use std::ops::Range;

use crate::Point;

/// 屏幕上的一个字：在正文里的位置（由调用方决定单位，原样还回去）和它的框。
#[derive(Debug, Clone, PartialEq)]
pub struct Glyph {
    pub range: Range<usize>,
    /// 在第几段。只用来认“另起一段”和“接上一段”。
    pub paragraph: usize,
    pub left: f32,
    pub top: f32,
    pub right: f32,
    pub bottom: f32,
}

#[derive(Debug, Clone, PartialEq)]
pub enum Mark {
    /// 划掉、涂掉、打叉。跨行时一行一段。
    Delete(Vec<Range<usize>>),
    /// 圈起来。
    Select(Vec<Range<usize>>),
    /// 圈住，牵出去。`from` 是离开圈的地方，`to` 是抬笔的地方，便条从那里长出来。
    Lead { about: Vec<Range<usize>>, from: (f32, f32), to: (f32, f32) },
    /// 在这个位置插入。
    Insert(usize),
    /// 前后两段对调。
    Swap(Range<usize>, Range<usize>),
    /// 从这个位置另起一段。
    Break(usize),
    /// 从这个位置开始的那一段，接到上一段后面。
    Join(usize),
}

impl Glyph {
    fn middle(&self) -> (f32, f32) {
        ((self.left + self.right) / 2.0, (self.top + self.bottom) / 2.0)
    }

    fn height(&self) -> f32 {
        self.bottom - self.top
    }
}

/// 认一个记号。平时只有一笔；打叉是两笔，把紧挨着的前一笔也一起给。
///
/// `glyphs` 按正文顺序给出这几笔附近的字，换行处自然分成几行。
pub fn read(strokes: &[Vec<Point>], glyphs: &[Glyph]) -> Option<Mark> {
    let line_height = median(glyphs.iter().map(Glyph::height)).filter(|h| *h > 0.0)?;
    let lines = lines(glyphs, line_height);
    match strokes {
        [one] => {
            let path = clean(one)?;
            let shape = Shape::of(&path, line_height);
            circle(&path, line_height, &lines).unwrap_or_else(|| {
                joined_up(&path, &shape, glyphs)
                    .or_else(|| caret(&path, &shape, &lines))
                    .or_else(|| broken(&path, &shape, &lines))
                    .or_else(|| swap(&path, &shape, &lines))
                    .or_else(|| strike(&path, &shape, &lines))
            })
        }
        [first, second] => cross(&clean(first)?, &clean(second)?, line_height, &lines),
        _ => None,
    }
}

fn clean(stroke: &[Point]) -> Option<Vec<(f32, f32)>> {
    let path: Vec<_> = stroke.iter().map(|p| (p.x, p.y)).filter(|(x, y)| x.is_finite() && y.is_finite()).collect();
    (path.len() >= 2).then_some(path)
}

/// 笔画的整体样子，长度都按行高折算，字号变了也一样判断。
struct Shape {
    length: f32,
    wide: f32,
    tall: f32,
    /// 首尾离得多远。
    gap: f32,
    /// 左右来回折了几次。
    turns: usize,
    line: f32,
}

impl Shape {
    fn of(path: &[(f32, f32)], line: f32) -> Self {
        let [left, top, right, bottom] = bounds(path);
        let (first, last) = (path[0], path[path.len() - 1]);
        Self {
            length: length(path) / line,
            wide: (right - left) / line,
            tall: (bottom - top) / line,
            gap: far(first, last) / line,
            turns: turns(path, line * 0.35),
            line,
        }
    }
}

/// 有合上的圈，就由这里说了算：外层的 `None` 是“没有圈”，里层的 `None` 是“有圈，但拿
/// 不准什么意思”，不再往下猜。
fn circle(path: &[(f32, f32)], line: f32, lines: &[&[Glyph]]) -> Option<Option<Mark>> {
    let (start, end) = closed(path, line)?;
    let ring = &path[start..=end];
    let shape = Shape::of(ring, line);
    let [left, top, right, bottom] = bounds(ring);
    let full = area(ring).abs() / ((right - left) * (bottom - top)).max(1.0);
    // 真的是一圈，不是来回涂出来的细长环：里面要空，绕着中心也要转过将近一整圈。
    let round = shape.tall > 0.9 && shape.wide > 0.6 && full > 0.45 && winding(ring).abs() > PI * 1.4;
    if !round {
        return None;
    }
    let about = spans(lines, |g| inside(g.middle(), ring))?;
    let (tail, last) = (&path[end..], path[path.len() - 1]);
    let (away, walked) = (distance_to(ring, last) / line, length(tail) / line);
    if away < 0.8 && walked < shape.length * 0.4 {
        // 收笔时多画出来的一点不算。
        Some(Some(Mark::Select(about)))
    } else if away >= LEAD && walked < away * 1.7 + 1.0 {
        Some(Some(Mark::Lead { about, from: path[end], to: last }))
    } else if turns(tail, line * 0.35) >= 2 {
        // 涂的时候碰巧先绕了一圈。
        None
    } else {
        Some(None)
    }
}

/// 引线至少走出这么多行高才算牵出去。
const LEAD: f32 = 2.0;

/// 找到圈合上的地方：从 `start` 走到 `end` 又回到了原处。
fn closed(path: &[(f32, f32)], line: f32) -> Option<(usize, usize)> {
    let mut walked = vec![0.0];
    for w in path.windows(2) {
        walked.push(walked[walked.len() - 1] + far(w[0], w[1]) / line);
    }
    let total = walked[walked.len() - 1];
    for end in 1..path.len() {
        for start in 0..end {
            // 起笔可以有一小段没画进圈里；圈本身至少要走这么长，否则只是字里的小弯。
            if walked[start] > (total * 0.3).min(2.0) || walked[end] - walked[start] < 2.8 {
                break;
            }
            let met = end + 1 < path.len()
                && start + 1 < end
                && cross_at(path[start], path[start + 1], path[end], path[end + 1]);
            // 差一点没合上也算，圈越大允许的口子越大。
            let near = far(path[start], path[end]) / line < ((walked[end] - walked[start]) * 0.06).clamp(0.25, 0.9);
            if met || (near && winding(&path[start..=end]).abs() > PI * 1.6) {
                return Some((start, end));
            }
        }
    }
    // 整笔首尾接近也算合上。
    let gap = far(path[0], path[path.len() - 1]) / line;
    (gap < total * 0.22 && total > 2.8).then_some((0, path.len() - 1))
}

/// 插入符：一个小尖角，尖对着两个字之间。
fn caret(path: &[(f32, f32)], shape: &Shape, lines: &[&[Glyph]]) -> Option<Mark> {
    if !(0.25..1.6).contains(&shape.wide) || !(0.25..1.6).contains(&shape.tall) || shape.gap < shape.wide * 0.55 {
        return None;
    }
    let (first, last) = (path[0], path[path.len() - 1]);
    let low = (first.1 + last.1) / 2.0;
    let tip = *path.iter().max_by(|a, b| (a.1 - low).abs().total_cmp(&(b.1 - low).abs()))?;
    let depth = (tip.1 - low).abs() / shape.line;
    // 两脚差不多一样高，尖在两脚中间，两条边都差不多直。
    if (first.1 - last.1).abs() > (tip.1 - low).abs() * 0.7 {
        return None;
    }
    let centred = (tip.0 - (first.0 + last.0) / 2.0).abs() < (last.0 - first.0).abs() * 0.3;
    let straight = (tip.0 - first.0).hypot(tip.1 - first.1) + (last.0 - tip.0).hypot(last.1 - tip.1);
    if depth < 0.25 || !centred || shape.length * shape.line > straight * 1.25 {
        return None;
    }
    let line = lines.iter().min_by(|a, b| off_line(a, tip.1).total_cmp(&off_line(b, tip.1)))?;
    if off_line(line, tip.1) > shape.line * 0.6 {
        return None;
    }
    let after = line.iter().find(|g| g.middle().0 > tip.0);
    Some(Mark::Insert(after.map_or_else(|| line.last().map_or(0, |g| g.range.end), |g| g.range.start)))
}

/// 换位符 ∽：从前一段的上面过去，中间穿下来，再从后一段的下面兜过去（或者反过来）。
fn swap(path: &[(f32, f32)], shape: &Shape, lines: &[&[Glyph]]) -> Option<Mark> {
    if shape.turns > 0 || shape.wide < 1.2 || !(0.7..2.6).contains(&shape.tall) || shape.length > shape.wide * 3.5 + 2.0
    {
        return None;
    }
    let mut path = path.to_vec();
    if path[0].0 > path[path.len() - 1].0 {
        path.reverse();
    }
    let middle = path.iter().map(|p| p.1).sum::<f32>() / path.len() as f32;
    let line = lines.iter().min_by(|a, b| off_line(a, middle).total_cmp(&off_line(b, middle)))?;
    let centre = line.iter().map(|g| g.middle().1).sum::<f32>() / line.len() as f32;
    if (middle - centre).abs() > shape.line * 0.6 {
        return None;
    }
    // 只能从上到下（或从下到上）穿过这一行一次。
    let crossings: Vec<f32> = path
        .windows(2)
        .filter(|w| (w[0].1 - centre) * (w[1].1 - centre) < 0.0)
        .map(|w| (w[0].0 + w[1].0) / 2.0)
        .collect();
    let [cut] = crossings[..] else { return None };
    let far = shape.line * 0.38;
    let before = path
        .iter()
        .filter(|p| p.0 < cut)
        .map(|p| p.1 - centre)
        .fold(0.0f32, |a, d| if d.abs() > a.abs() { d } else { a });
    let after = path
        .iter()
        .filter(|p| p.0 >= cut)
        .map(|p| p.1 - centre)
        .fold(0.0f32, |a, d| if d.abs() > a.abs() { d } else { a });
    if before * after >= 0.0 || before.abs() < far || after.abs() < far {
        return None;
    }
    let (from, to) = (path[0].0, path[path.len() - 1].0);
    let first = joined(line.iter().filter(|g| g.middle().0 > from && g.middle().0 < cut))?;
    let second = joined(line.iter().filter(|g| g.middle().0 >= cut && g.middle().0 < to))?;
    (first.end <= second.start).then_some(Mark::Swap(first, second))
}

/// 接上一段：从段首往上拉，拉到上一段的末尾。
fn joined_up(path: &[(f32, f32)], shape: &Shape, glyphs: &[Glyph]) -> Option<Mark> {
    if shape.turns > 1 || shape.length > shape.gap * 1.6 {
        return None;
    }
    let (from, to) = (path[0], path[path.len() - 1]);
    let reach = shape.line * 0.9;
    let heads = glyphs.iter().enumerate().filter(|(i, g)| *i > 0 && glyphs[i - 1].paragraph != g.paragraph);
    let (at, head) = heads.min_by(|(_, a), (_, b)| off(a, from).total_cmp(&off(b, from)))?;
    let tail = &glyphs[at - 1];
    // 往上走，而且正好是从这一段的头到上一段的尾。
    let fits = off(head, from) < reach
        && from.0 < head.middle().0 + reach * 0.5
        && off(tail, to) < reach
        && to.0 > tail.middle().0;
    (fits && to.1 < from.1).then_some(Mark::Join(head.range.start))
}

/// 另起一段：从两个字之间落下去，到行底再往左折回来，像回车键上的箭头。
fn broken(path: &[(f32, f32)], shape: &Shape, lines: &[&[Glyph]]) -> Option<Mark> {
    if !(0.6..2.6).contains(&shape.tall) || shape.wide < 0.8 || shape.length > (shape.tall + shape.wide) * 1.35 {
        return None;
    }
    let (first, last) = (path[0], path[path.len() - 1]);
    let corner = (first.0, last.1);
    // 先竖后横，只有一个弯，弯在右下角。
    let bend = path.iter().map(|p| far(*p, corner)).fold(f32::MAX, f32::min) / shape.line;
    let sideways = (first.0 - last.0) / shape.line;
    if sideways < 0.8 || last.1 <= first.1 || bend > 0.4 {
        return None;
    }
    let line = lines.iter().find(|l| {
        let (top, bottom) = height_of(l);
        first.1 < (top + bottom) / 2.0 && first.1 > top - shape.line * 0.6 && last.1 > (top + bottom) / 2.0
    })?;
    let (_, bottom) = height_of(line);
    if last.1 < bottom - shape.line * 0.2 || last.1 > bottom + shape.line * 1.2 {
        return None;
    }
    let after = line.iter().find(|g| g.middle().0 > first.0)?;
    // 断在行首等于没断。
    (after.range.start > line.first()?.range.start).then_some(Mark::Break(after.range.start))
}

/// 划掉：横着一道穿过字的中间，或者来回涂。
fn strike(path: &[(f32, f32)], shape: &Shape, lines: &[&[Glyph]]) -> Option<Mark> {
    if let Some([left, top, right, bottom]) = scribbled(path, shape.line) {
        // 来回涂要盖住字的中心。
        let covered = |g: &Glyph| (left..right).contains(&g.middle().0) && (top..bottom).contains(&g.middle().1);
        return spans(lines, covered).map(Mark::Delete);
    }
    if shape.tall > 0.55 || shape.wide < 0.5 || shape.length > shape.wide * 1.35 {
        return None;
    }
    let [left, _, right, _] = bounds(path);
    let height = path.iter().map(|p| p.1).sum::<f32>() / path.len() as f32;
    // 一道横线要穿过字的中间，压着底边的是下划线。
    let through = |g: &Glyph| {
        let (x, y) = g.middle();
        (left..right).contains(&x) && (y - height).abs() < g.height() * 0.27
    };
    spans(lines, through).map(Mark::Delete)
}

/// 来回涂过的范围。左右来回，或者上下来回一路往前，都算。
///
/// 范围取大多数来回到过的地方：起笔落笔甩出去的一截，不该多删几个字。
fn scribbled(path: &[(f32, f32)], line: f32) -> Option<[f32; 4]> {
    let [left, top, right, bottom] = bounds(path);
    // 涂的时候总朝着一个方向来回。写数字、画圆，横着和竖着走得差不多。
    let (across, along) =
        path.windows(2).fold((0.0, 0.0), |(x, y), w| (x + (w[1].0 - w[0].0).abs(), y + (w[1].1 - w[0].1).abs()));
    let sideways = ends(path, line * 0.35, |p| p.0);
    if sideways.len() >= 4 && across > along * 1.8 {
        let (low, high) = split(&sideways)?;
        // 每一趟都要扫过差不多同一段，不是在写一行字。
        let width = high - low;
        let steady = sideways.windows(2).filter(|w| (w[1] - w[0]).abs() > width * 0.6).count();
        return (width > line * 0.4 && steady * 3 >= (sideways.len() - 1) * 2).then_some([low, top, high, bottom]);
    }
    let upright = ends(path, line * 0.35, |p| p.1);
    if upright.len() >= 6 && along > across * 1.1 {
        let (low, high) = split(&upright)?;
        return (high - low > line * 0.45 && high - low < line * 1.8).then_some([left, low, right, high]);
    }
    None
}

/// 每次掉头时走到了哪里，连同起点和终点。
fn ends(path: &[(f32, f32)], least: f32, axis: impl Fn(&(f32, f32)) -> f32) -> Vec<f32> {
    let mut out = vec![axis(&path[0])];
    let (mut heading, mut edge) = (0.0f32, axis(&path[0]));
    for p in path {
        let moved = axis(p) - edge;
        if heading == 0.0 {
            if moved.abs() > least {
                (heading, edge) = (moved.signum(), axis(p));
            }
        } else if moved * heading > 0.0 {
            edge = axis(p);
        } else if moved.abs() > least {
            out.push(edge);
            (heading, edge) = (-heading, axis(p));
        }
    }
    out.push(edge);
    out
}

/// 两头各自最常到的位置：取中间那一个，不受甩出去的那几下影响。
fn split(ends: &[f32]) -> Option<(f32, f32)> {
    let middle = ends.iter().sum::<f32>() / ends.len() as f32;
    let low = median(ends.iter().copied().filter(|e| *e < middle))?;
    let high = median(ends.iter().copied().filter(|e| *e >= middle))?;
    Some((low, high))
}

/// 打叉：两笔都是斜的直线，在中间交叉。
fn cross(a: &[(f32, f32)], b: &[(f32, f32)], line: f32, lines: &[&[Glyph]]) -> Option<Mark> {
    let slope = |path: &[(f32, f32)]| {
        let shape = Shape::of(path, line);
        let (first, last) = (path[0], path[path.len() - 1]);
        let straight = shape.length < shape.gap * 1.2 && shape.tall > 0.5 && shape.wide > 0.3;
        straight.then(|| ((last.0 - first.0) * (last.1 - first.1)).signum())
    };
    if slope(a)? * slope(b)? >= 0.0 {
        return None;
    }
    let met = cross_at(a[0], a[a.len() - 1], b[0], b[b.len() - 1]);
    let (one, two) = (bounds(a), bounds(b));
    let [left, top, right, bottom] = [one[0].min(two[0]), one[1].min(two[1]), one[2].max(two[2]), one[3].max(two[3])];
    // 两笔差不多大，不是凑巧碰在一起。
    let alike = |i: usize, j: usize| {
        let (x, y) = (one[j] - one[i], two[j] - two[i]);
        x.min(y) > x.max(y) * 0.45
    };
    if !met || !alike(0, 2) || !alike(1, 3) {
        return None;
    }
    let covered = |g: &Glyph| (left..right).contains(&g.middle().0) && (top..bottom).contains(&g.middle().1);
    spans(lines, covered).map(Mark::Delete)
}

fn lines(glyphs: &[Glyph], line_height: f32) -> Vec<&[Glyph]> {
    glyphs.chunk_by(|a, b| b.left >= a.left && (b.middle().1 - a.middle().1).abs() < line_height * 0.6).collect()
}

fn height_of(line: &[Glyph]) -> (f32, f32) {
    line.iter().fold((f32::MAX, f32::MIN), |(t, b), g| (t.min(g.top), b.max(g.bottom)))
}

fn off_line(line: &[Glyph], y: f32) -> f32 {
    let (top, bottom) = height_of(line);
    if y < top { top - y } else { (y - bottom).max(0.0) }
}

/// 离这个字的框有多远，在里面是 0。
fn off(glyph: &Glyph, p: (f32, f32)) -> f32 {
    let outside = |v: f32, low: f32, high: f32| (low - v).max(v - high).max(0.0);
    outside(p.0, glyph.left, glyph.right).hypot(outside(p.1, glyph.top, glyph.bottom))
}

fn spans(lines: &[&[Glyph]], wanted: impl Fn(&Glyph) -> bool) -> Option<Vec<Range<usize>>> {
    let found: Vec<_> = lines.iter().filter_map(|line| joined(line.iter().filter(|g| wanted(g)))).collect();
    (!found.is_empty()).then_some(found)
}

fn joined<'a>(glyphs: impl Iterator<Item = &'a Glyph>) -> Option<Range<usize>> {
    glyphs.fold(None, |all: Option<Range<usize>>, g| {
        Some(all.map_or_else(|| g.range.clone(), |r| r.start.min(g.range.start)..r.end.max(g.range.end)))
    })
}

fn bounds(path: &[(f32, f32)]) -> [f32; 4] {
    path.iter().fold([f32::MAX, f32::MAX, f32::MIN, f32::MIN], |[l, t, r, b], (x, y)| {
        [l.min(*x), t.min(*y), r.max(*x), b.max(*y)]
    })
}

/// 左右掉头的次数，小于 `least` 的抖动不算。
fn turns(path: &[(f32, f32)], least: f32) -> usize {
    ends(path, least, |p| p.0).len() - 2
}

fn far(a: (f32, f32), b: (f32, f32)) -> f32 {
    (a.0 - b.0).hypot(a.1 - b.1)
}

fn length(path: &[(f32, f32)]) -> f32 {
    path.windows(2).map(|w| far(w[0], w[1])).sum()
}

fn distance_to(path: &[(f32, f32)], p: (f32, f32)) -> f32 {
    path.iter().map(|q| far(*q, p)).fold(f32::MAX, f32::min)
}

/// 首尾相连以后围住的面积，方向不同正负不同。
fn area(path: &[(f32, f32)]) -> f32 {
    let next = path.iter().cycle().skip(1);
    path.iter().zip(next).map(|(a, b)| a.0 * b.1 - b.0 * a.1).sum::<f32>() / 2.0
}

/// 两条线段有没有真的穿过。
fn cross_at(a: (f32, f32), b: (f32, f32), c: (f32, f32), d: (f32, f32)) -> bool {
    let side = |p: (f32, f32), q: (f32, f32), r: (f32, f32)| (q.0 - p.0) * (r.1 - p.1) - (q.1 - p.1) * (r.0 - p.0);
    side(a, b, c) * side(a, b, d) < 0.0 && side(c, d, a) * side(c, d, b) < 0.0
}

fn inside(p: (f32, f32), path: &[(f32, f32)]) -> bool {
    let mut odd = false;
    for i in 0..path.len() {
        let (a, b) = (path[i], path[(i + 1) % path.len()]);
        if (a.1 > p.1) != (b.1 > p.1) && p.0 < (b.0 - a.0) * (p.1 - a.1) / (b.1 - a.1) + a.0 {
            odd = !odd;
        }
    }
    odd
}

/// 绕着自己的中心一共转了多少弧度。
fn winding(path: &[(f32, f32)]) -> f32 {
    let [left, top, right, bottom] = bounds(path);
    let centre = ((left + right) / 2.0, (top + bottom) / 2.0);
    let angle = |p: &(f32, f32)| (p.1 - centre.1).atan2(p.0 - centre.0);
    path.windows(2)
        .map(|w| {
            let turn = angle(&w[1]) - angle(&w[0]);
            let full = PI * 2.0;
            if turn > full / 2.0 {
                turn - full
            } else if turn < -full / 2.0 {
                turn + full
            } else {
                turn
            }
        })
        .sum()
}

fn median(values: impl Iterator<Item = f32>) -> Option<f32> {
    let mut all: Vec<f32> = values.filter(|v| v.is_finite()).collect();
    all.sort_by(f32::total_cmp);
    all.get(all.len() / 2).copied()
}
