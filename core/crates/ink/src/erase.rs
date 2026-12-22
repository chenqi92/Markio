use crate::{Drawing, Point, Stroke, StrokeId};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Eraser {
    /// 碰到就整笔去掉。
    Whole,
    /// 只擦掉碰到的那一截。
    Part,
}

/// 沿着 `path` 擦过去。返回去掉的和新添的，撤销时反着做一遍就行。
pub fn erase(drawing: &mut Drawing, path: &[(f32, f32)], radius: f32, how: Eraser) -> (Vec<Stroke>, Vec<StrokeId>) {
    let hits = |s: &Stroke| -> Vec<bool> {
        let reach = radius + s.width / 2.0;
        s.points.iter().map(|p| near(p, path, reach)).collect()
    };
    let (mut removed, mut added) = (vec![], vec![]);
    for stroke in std::mem::take(&mut drawing.strokes) {
        let touched = hits(&stroke);
        let crossed = crossed(&stroke, path, radius + stroke.width / 2.0);
        if !touched.contains(&true) && crossed.is_none() {
            drawing.strokes.push(stroke);
            continue;
        }
        if how == Eraser::Part {
            for piece in pieces(&stroke, &touched, crossed) {
                added.push(piece.id);
                drawing.strokes.push(piece);
            }
        }
        removed.push(stroke);
    }
    if !removed.is_empty() {
        drawing.strokes.sort_by_key(|s| s.id);
        drawing.touched();
    }
    (removed, added)
}

fn near(p: &Point, path: &[(f32, f32)], reach: f32) -> bool {
    match path {
        [only] => length(p.x - only.0, p.y - only.1) <= reach,
        _ => path.windows(2).any(|w| to_segment((p.x, p.y), w[0], w[1]) <= reach),
    }
}

/// 采样点都没碰到，但两点之间的线被擦到了：写得快、点很稀的时候会这样。
fn crossed(stroke: &Stroke, path: &[(f32, f32)], reach: f32) -> Option<usize> {
    let hit = |a: &Point, b: &Point| {
        let (a, b) = ((a.x, a.y), (b.x, b.y));
        path.iter().any(|p| to_segment(*p, a, b) <= reach) || path.windows(2).any(|w| cross(a, b, w[0], w[1]))
    };
    stroke.points.windows(2).position(|w| hit(&w[0], &w[1]))
}

/// 剩下的几段。太短的渣子不留。
fn pieces(stroke: &Stroke, touched: &[bool], crossed: Option<usize>) -> Vec<Stroke> {
    let mut out = vec![];
    let mut run: Vec<Point> = vec![];
    let mut close = |run: &mut Vec<Point>, end: usize| {
        let points = std::mem::take(run);
        let long: f32 = points.windows(2).map(|w| w[0].distance(&w[1])).sum();
        if points.len() >= 2 && long >= stroke.width {
            let seed =
                (u64::try_from(end - points.len()).unwrap_or(0) << 32) | u64::try_from(points.len()).unwrap_or(0);
            out.push(Stroke { id: stroke.id.piece(seed), points, ..stroke.clone() });
        }
    };
    for (i, point) in stroke.points.iter().enumerate() {
        if touched[i] {
            close(&mut run, i);
            continue;
        }
        run.push(*point);
        if crossed == Some(i) && !touched.contains(&true) {
            close(&mut run, i + 1);
        }
    }
    close(&mut run, stroke.points.len());
    out
}

fn to_segment(p: (f32, f32), a: (f32, f32), b: (f32, f32)) -> f32 {
    let (dx, dy) = (b.0 - a.0, b.1 - a.1);
    let long = dx * dx + dy * dy;
    let t = if long == 0.0 { 0.0 } else { (((p.0 - a.0) * dx + (p.1 - a.1) * dy) / long).clamp(0.0, 1.0) };
    length(p.0 - a.0 - t * dx, p.1 - a.1 - t * dy)
}

fn cross(a: (f32, f32), b: (f32, f32), c: (f32, f32), d: (f32, f32)) -> bool {
    let turn = |p: (f32, f32), q: (f32, f32), r: (f32, f32)| (q.0 - p.0) * (r.1 - p.1) - (q.1 - p.1) * (r.0 - p.0);
    turn(a, b, c) * turn(a, b, d) < 0.0 && turn(c, d, a) * turn(c, d, b) < 0.0
}

/// 各个平台算出来都一样，同一下擦除在哪里断开才会一样。
fn length(x: f32, y: f32) -> f32 {
    (x * x + y * y).sqrt()
}
