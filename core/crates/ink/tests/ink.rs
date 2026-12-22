// `vec![from..to]` 是“一行里的一段”，不是想要一串数字。
#![allow(clippy::unwrap_used, clippy::panic, clippy::single_range_in_vec_init)]

use markio_base::Code;
use markio_ink::gesture::{Glyph, Mark, read};
use markio_ink::{Color, Drawing, Eraser, Paper, Point, Recognized, Stroke, StrokeId, Tool, erase, merge, outline};
use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};

fn stroke(points: Vec<Point>) -> Stroke {
    Stroke { id: StrokeId::generate(), tool: Tool::Pen, color: Color::Ink, width: 2.0, points }
}

fn line(from: (f32, f32), to: (f32, f32), count: u32, total_ms: u32) -> Vec<Point> {
    (0..count)
        .map(|i| {
            let t = i as f32 / (count - 1) as f32;
            Point::at(from.0 + (to.0 - from.0) * t, from.1 + (to.1 - from.1) * t, total_ms * i / (count - 1))
        })
        .collect()
}

fn scrawl(rng: &mut StdRng) -> Stroke {
    let (mut x, mut y) = (rng.random_range(20.0..600.0), rng.random_range(20.0..400.0));
    let (force, tilt) = (rng.random_ratio(1, 2), rng.random_ratio(1, 2));
    let points = (0..rng.random_range(1..80))
        .map(|i| {
            x += rng.random_range(-6.0..8.0);
            y += rng.random_range(-6.0..6.0);
            let mut p = Point::at(x, y, i * 4);
            p.force = (force && rng.random_ratio(9, 10)).then(|| rng.random_range(0.0..1.0));
            p.altitude = tilt.then(|| rng.random_range(0.2..1.57));
            p.azimuth = tilt.then(|| rng.random_range(0.0..std::f32::consts::TAU));
            p
        })
        .collect();
    let color = match rng.random_range(0..4) {
        0 => Color::Ink,
        1 => Color::Accent,
        2 => Color::Alert,
        _ => Color::Fixed(rng.random()),
    };
    let tool = [Tool::Pen, Tool::Pencil, Tool::Marker][rng.random_range(0..3)];
    Stroke { id: StrokeId::generate(), tool, color, width: rng.random_range(1.0..12.0), points }
}

fn page(rng: &mut StdRng, count: usize) -> Drawing {
    let mut drawing = Drawing::new(640.0, 480.0, 132.0);
    (0..count).for_each(|_| drawing.add(scrawl(rng)));
    drawing
}

fn ids(drawing: &Drawing) -> Vec<StrokeId> {
    drawing.strokes.iter().map(|s| s.id).collect()
}

#[test]
fn 存下来再读回来几乎分毫不差() {
    let mut rng = StdRng::seed_from_u64(1);
    let mut drawing = page(&mut rng, 60);
    let text = "水温 & <时间>\n\"九十度\"".to_owned();
    drawing.recognized = Some(Recognized { text, by: "试 \"1\" & 2".into(), stale: false });
    let svg = drawing.to_svg().unwrap();
    assert!(Drawing::is_ink(svg.as_bytes()));
    let back = Drawing::from_svg(svg.as_bytes()).unwrap();
    assert_eq!((back.sheet, ids(&back), &back.recognized), (drawing.sheet, ids(&drawing), &drawing.recognized));
    for (a, b) in drawing.strokes.iter().zip(&back.strokes) {
        assert_eq!((a.tool, a.color, a.points.len()), (b.tool, b.color, b.points.len()));
        for (p, q) in a.points.iter().zip(&b.points) {
            assert!((p.x - q.x).abs() < 0.016 && (p.y - q.y).abs() < 0.016 && p.ms.abs_diff(q.ms) <= 3, "{p:?} {q:?}");
            for (u, v, most) in
                [(p.force, q.force, 0.002), (p.altitude, q.altitude, 0.009), (p.azimuth, q.azimuth, 0.009)]
            {
                assert_eq!(u.is_some(), v.is_some());
                assert!((u.unwrap_or(0.0) - v.unwrap_or(0.0)).abs() < most);
            }
        }
    }
    assert_eq!(back.to_svg().unwrap(), svg, "打开再保存，一个字节都不变");
}

#[test]
fn 一行一笔而且体积合理() {
    let mut rng = StdRng::seed_from_u64(2);
    let drawing = page(&mut rng, 200);
    let svg = drawing.to_svg().unwrap();
    assert_eq!(svg.lines().filter(|l| l.starts_with("<path ") && l.ends_with("/>")).count(), 200);
    let points: usize = drawing.strokes.iter().map(|s| s.points.len()).sum();
    let each = svg.len() / points;
    assert!(each < 60, "每个采样点 {each} 字节");
    // 改一笔只动一行，别的设备合并、看历史都省事。
    let mut next = drawing.clone();
    next.remove(drawing.strokes[50].id);
    let after = next.to_svg().unwrap();
    assert_eq!(after.lines().count() + 1, svg.lines().count());
}

/// 停顿、忽快忽慢、少几个值，时间都要对得上，再存一次也不变。
#[test]
fn 采样的时间忽快忽慢也记得准() {
    let mut rng = StdRng::seed_from_u64(12);
    for _ in 0..500 {
        let mut ms = rng.random_range(0..300);
        let points = (0..rng.random_range(1..60))
            .map(|i| {
                let point = Point::at(i as f32, 3.0, ms);
                ms += if rng.random_ratio(1, 12) { rng.random_range(50..4_000) } else { rng.random_range(7..10) };
                point
            })
            .collect();
        let mut drawing = Drawing::new(100.0, 100.0, 132.0);
        drawing.add(stroke(points));
        let svg = drawing.to_svg().unwrap();
        let back = Drawing::from_svg(svg.as_bytes()).unwrap();
        let pairs = drawing.strokes[0].points.iter().zip(&back.strokes[0].points);
        assert!(pairs.clone().all(|(p, q)| p.ms.abs_diff(q.ms) <= 3));
        assert_eq!(back.to_svg().unwrap(), svg);
    }
}

#[test]
fn 别的软件重新存过也一笔不少() {
    let mut rng = StdRng::seed_from_u64(13);
    let drawing = page(&mut rng, 30);
    let svg = drawing.to_svg().unwrap();
    let same = |text: &str| {
        let back = Drawing::from_svg(text.as_bytes()).unwrap();
        assert!(Drawing::is_ink(text.as_bytes()));
        assert_eq!(back.to_svg().unwrap(), svg);
    };
    // 网页工具会把自闭合的标签写成一对。
    same(&svg.replace("/>", "></path>").replacen("></path>", "></rect>", 1));
    same(&format!("\u{feff}<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- 某某软件 -->\n{svg}"));
    same(&svg.replacen("<rect", "<title>一页</title><metadata><rdf><li>某某</li></rdf></metadata><rect", 1));
    // 去掉换行、把矩形也改写成路径。
    same(&svg.replace('\n', "").replacen("<rect data-k=\"paper\"", "<path data-k=\"paper\"", 1));
    // Git 两边都在末尾加了笔画。
    let lines: Vec<&str> = svg.lines().collect();
    let (shared, tail) = lines.split_at(lines.len() - 6);
    let clash = |ours: &str, theirs: &str| {
        format!("{}\n<<<<<<< HEAD\n{ours}\n=======\n{theirs}\n>>>>>>> 另一处\n</svg>\n", shared.join("\n"))
    };
    same(&clash(&tail[..3].join("\n"), &tail[1..5].join("\n")));
}

/// 读漏了还存回去，别的设备上的笔迹会一起没掉。所以有一处看不懂，就不给接着写、不给合并。
#[test]
fn 看不懂的地方不会当作没有() {
    let mut rng = StdRng::seed_from_u64(14);
    let drawing = page(&mut rng, 12);
    let svg = drawing.to_svg().unwrap();
    let first = svg.lines().find(|line| line.contains("data-p=")).unwrap();
    let changed = [
        svg.replace("</svg>", "<text x=\"1\">批注</text></svg>"),
        svg.replace("</svg>", "<path d=\"M0 0h9\"/></svg>"),
        svg.replace("</svg>", "<g transform=\"translate(9)\"><path d=\"M0 0\"/></g></svg>"),
        svg.replacen("<path ", "<path transform=\"translate(9 9)\" ", 1),
        svg.replacen(" data-i=", " data-old=", 1),
        svg.replacen(" data-p=\"", " data-p=\"!", 1),
        svg.replace(first, &first.replace(" data-k=\"", " data-k=\"new-")),
        svg.replacen(" data-sheet=", " data-page=", 1),
        svg.replace(first, &first.replace(" data-w=", " data-width=")),
    ];
    for (i, text) in changed.iter().enumerate() {
        assert_eq!(Drawing::from_svg(text.as_bytes()).unwrap_err().code(), Code::Unsupported, "第 {i} 种");
        let seen = Drawing::salvage(text.as_bytes()).unwrap();
        assert!(seen.strokes.len() >= 11 && seen.sheet != drawing.sheet, "第 {i} 种：能看的照样看");
        assert!(!seen.to_svg().unwrap().contains("批注"));
    }
}

#[test]
fn 夹带的脚本不会留下来() {
    let mut drawing = Drawing::new(100.0, 100.0, 132.0);
    drawing.add(stroke(line((0.0, 0.0), (50.0, 50.0), 20, 200)));
    let svg = drawing.to_svg().unwrap();
    let extra = "<script>alert(1)</script><path d=\"M0 0\" onclick=\"x()\"/><image href=\"http://x\"/></svg>";
    let evil = svg.replace("</svg>", extra).replace("<path data-i", "<path onload=\"x()\" data-i");
    assert_eq!(Drawing::from_svg(evil.as_bytes()).unwrap_err().code(), Code::Unsupported);
    let clean = Drawing::salvage(evil.as_bytes()).unwrap();
    assert_eq!((clean.strokes.len(), ids(&clean)), (1, ids(&drawing)));
    let picture = clean.to_picture().unwrap();
    assert!(!picture.contains("script") && !picture.contains("onload") && !picture.contains("http://x"));
}

#[test]
fn 给外人看的只有样子() {
    let mut rng = StdRng::seed_from_u64(15);
    let mut drawing = page(&mut rng, 8);
    drawing.recognized = Some(Recognized { text: "私下写的".into(), by: "试".into(), stale: false });
    let picture = drawing.to_picture().unwrap();
    assert!(!picture.contains("私下写的") && !Drawing::is_ink(picture.as_bytes()));
    for private in ["data-i=", "data-p=", "data-sheet=", &drawing.strokes[0].id.to_string()] {
        assert!(!picture.contains(private), "{private}");
    }
    let shapes = |text: &str| {
        text.lines()
            .filter_map(|l| l.split(" d=\"").nth(1))
            .map(|l| l.split('"').next().unwrap().to_owned())
            .collect::<Vec<_>>()
    };
    assert_eq!(shapes(&picture), shapes(&drawing.to_svg().unwrap()), "样子一模一样");
}

#[test]
fn 屏幕上写完的和重新打开的一样() {
    let mut rng = StdRng::seed_from_u64(16);
    let mut paper = Paper::new(Drawing::new(640.0, 480.0, 153.0));
    for _ in 0..30 {
        paper.draw(scrawl(&mut rng));
    }
    let back = Drawing::from_svg(paper.drawing().to_svg().unwrap().as_bytes()).unwrap();
    assert_eq!(&back, paper.drawing());
}

#[test]
fn 坏文件只会报错不会崩() {
    let mut rng = StdRng::seed_from_u64(3);
    let svg = page(&mut rng, 6).to_svg().unwrap().into_bytes();
    for _ in 0..4_000 {
        let mut bad = svg.clone();
        for _ in 0..rng.random_range(1..6) {
            let at = rng.random_range(0..bad.len());
            match rng.random_range(0..3) {
                0 => bad[at] = rng.random(),
                1 => drop(bad.remove(at)),
                _ => bad.truncate(at.max(10)),
            }
        }
        if let Ok(drawing) = Drawing::from_svg(&bad) {
            for s in &drawing.strokes {
                let _ = outline(s, drawing.per_inch);
            }
        }
    }
    assert_eq!(Drawing::from_svg(b"<svg xmlns=\"x\"></svg>").unwrap_err().code(), Code::Unsupported);
    let newer = String::from_utf8(svg).unwrap().replace("data-markio=\"1\"", "data-markio=\"2\"");
    assert_eq!(
        Drawing::from_svg(newer.as_bytes()).unwrap_err().code(),
        Code::Unsupported,
        "看不懂的新版本不能硬读再写坏"
    );
}

#[test]
fn 两台设备同时写同一块谁的都不丢() {
    let mut rng = StdRng::seed_from_u64(4);
    for _ in 0..200 {
        let base = page(&mut rng, 12);
        let (mut phone, mut mac) = (base.clone(), base.clone());
        let (a, b) = (scrawl(&mut rng), scrawl(&mut rng));
        phone.add(a.clone());
        mac.add(b.clone());
        phone.remove(base.strokes[3].id);
        mac.remove(base.strokes[7].id);
        phone.height = 900.0;
        let merged = merge(&base, &phone, &mac).unwrap();
        let got = ids(&merged);
        assert!(got.contains(&a.id) && got.contains(&b.id));
        assert!(!got.contains(&base.strokes[3].id) && !got.contains(&base.strokes[7].id));
        assert_eq!((got.len(), merged.height), (12, 900.0));
        assert_eq!(ids(&merge(&base, &mac, &phone).unwrap()), got, "先后顺序不影响结果");
        assert_eq!(ids(&merge(&base, &merged, &mac).unwrap()), got, "再合一次不变");
    }
    let (one, other) = (page(&mut rng, 3), page(&mut rng, 3));
    assert!(merge(&one.untouched(), &one, &other).is_none(), "不是同一张纸，不能叠在一起");
}

#[test]
fn 认出来的字跟着合并走() {
    let mut rng = StdRng::seed_from_u64(5);
    let mut base = page(&mut rng, 3);
    base.recognized = Some(Recognized { text: "旧的".into(), by: "试".into(), stale: false });
    let mut phone = base.clone();
    phone.add(scrawl(&mut rng));
    assert!(phone.recognized.as_ref().unwrap().stale, "又写了几笔，原来认的就不作准了");
    phone.recognized = Some(Recognized { text: "旧的 新的".into(), by: "试".into(), stale: false });
    assert_eq!(merge(&base, &phone, &base).unwrap().recognized, phone.recognized);
    let mut mac = base.clone();
    mac.add(scrawl(&mut rng));
    mac.recognized = Some(Recognized { text: "另一行".into(), by: "试".into(), stale: false });
    let both = merge(&base, &phone, &mac).unwrap().recognized.unwrap();
    assert!(both.stale && both.text.contains("旧的 新的") && both.text.contains("另一行"));
}

#[test]
fn 粗细跟着压力快慢和倾斜走() {
    let thick = |s: &Stroke| {
        let [_, top, _, bottom] = outline(s, 132.0).bounds().unwrap();
        bottom - top
    };
    let level = |ms, tool, change: fn(&mut Point)| {
        let mut points = line((0.0, 50.0), (200.0, 50.0), 60, ms);
        points.iter_mut().for_each(change);
        Stroke { tool, width: 4.0, ..stroke(points) }
    };
    let (slow, fast) = (thick(&level(3_000, Tool::Pen, |_| {})), thick(&level(120, Tool::Pen, |_| {})));
    assert!(slow > fast * 1.4, "慢写 {slow}，快写 {fast}");
    let press =
        |force| thick(&level(500, Tool::Pen, if force { |p| p.force = Some(1.0) } else { |p| p.force = Some(0.1) }));
    assert!(press(true) > press(false) * 1.8);
    let lean = thick(&level(500, Tool::Pencil, |p| p.altitude = Some(0.3)));
    assert!(lean > thick(&level(500, Tool::Pencil, |p| p.altitude = Some(1.4))) * 2.0);
    assert!((thick(&level(120, Tool::Marker, |_| {})) - 4.0).abs() < 0.1, "荧光笔一样粗");
    let dot = outline(&stroke(vec![Point::at(5.0, 5.0, 0)]), 132.0).bounds().unwrap();
    assert!(dot[2] - dot[0] > 1.0, "点一下也看得见");
}

#[test]
fn 擦掉一截剩下两段() {
    let mut drawing = Drawing::new(300.0, 100.0, 132.0);
    drawing.add(stroke(line((0.0, 50.0), (200.0, 50.0), 101, 1000)));
    drawing.add(stroke(line((0.0, 90.0), (200.0, 90.0), 101, 1000)));
    let before = drawing.clone();
    let (removed, added) = erase(&mut drawing, &[(100.0, 40.0), (100.0, 60.0)], 6.0, Eraser::Part);
    assert_eq!((removed.len(), added.len(), drawing.strokes.len()), (1, 2, 3));
    let ends: Vec<_> = drawing
        .strokes
        .iter()
        .filter(|s| added.contains(&s.id))
        .map(|s| (s.points[0].x, s.points.last().unwrap().x))
        .collect();
    assert!(ends.iter().any(|(a, b)| *a == 0.0 && *b < 94.0) && ends.iter().any(|(a, b)| *a > 106.0 && *b == 200.0));

    // 两台设备擦了同样的地方，合起来不会变成四段。
    let mut other = before.clone();
    erase(&mut other, &[(100.0, 40.0), (100.0, 60.0)], 6.0, Eraser::Part);
    assert_eq!(ids(&merge(&before, &drawing, &other).unwrap()), ids(&drawing));

    let mut whole = before.clone();
    assert_eq!(erase(&mut whole, &[(100.0, 40.0), (100.0, 60.0)], 6.0, Eraser::Whole).0.len(), 1);
    assert_eq!(whole.strokes.len(), 1);
    let mut missed = before.clone();
    assert!(erase(&mut missed, &[(100.0, 10.0), (120.0, 12.0)], 6.0, Eraser::Whole).0.is_empty());

    // 写得快、点很稀，从两点之间擦过去也算碰到。
    let mut sparse = Drawing::new(300.0, 100.0, 132.0);
    sparse.add(stroke(vec![Point::at(0.0, 50.0, 0), Point::at(90.0, 50.0, 8), Point::at(200.0, 50.0, 16)]));
    assert_eq!(erase(&mut sparse, &[(40.0, 20.0), (40.0, 80.0)], 3.0, Eraser::Whole).0.len(), 1);
}

/// 排好的正文：每行 `per_line` 个字，字号 `size`，行高 1.7 倍，每两行一段。
fn text(count: usize, per_line: usize, size: f32) -> Vec<Glyph> {
    (0..count)
        .map(|i| {
            let (row, x) = (i / per_line, (i % per_line) as f32 * size);
            let y = row as f32 * size * 1.7;
            Glyph { range: i..i + 1, paragraph: row / 2, left: x, top: y, right: x + size, bottom: y + size * 1.2 }
        })
        .collect()
}

/// 照着样子画一笔，像人那样：整体歪一点，走着走着会飘，点还会抖。
fn drawn(rng: &mut StdRng, size: f32, points: impl IntoIterator<Item = (f32, f32)>) -> Vec<Point> {
    let points: Vec<_> = points.into_iter().collect();
    let last = (points.len() - 1).max(1) as f32;
    let tilt = rng.random_range(-0.04..0.04f32);
    let drift: [f32; 4] = std::array::from_fn(|_| rng.random_range(0.0..std::f32::consts::TAU));
    let jitter = size * 0.02;
    let (ox, oy) = points[0];
    let one = |(i, (x, y)): (usize, (f32, f32))| {
        let t = i as f32 / last * std::f32::consts::TAU;
        let (dx, dy) = (x - ox, y - oy);
        Point::at(
            ox + dx - dy * tilt + size * 0.05 * (t * 1.3 + drift[0]).sin() + rng.random_range(-jitter..jitter),
            oy + dy + dx * tilt + size * 0.05 * (t * 1.7 + drift[1]).sin() + rng.random_range(-jitter..jitter),
            i as u32 * 6,
        )
    };
    points.into_iter().enumerate().map(one).collect()
}

fn straight(from: (f32, f32), to: (f32, f32), steps: usize) -> impl Iterator<Item = (f32, f32)> {
    (0..steps).map(move |i| {
        let t = i as f32 / (steps - 1) as f32;
        (from.0 + (to.0 - from.0) * t, from.1 + (to.1 - from.1) * t)
    })
}

/// 从 `at` 起绕一圈，`over` 是多转或少转的一点。
fn ring(centre: (f32, f32), radius: (f32, f32), at: f32, over: f32) -> impl Iterator<Item = (f32, f32)> {
    (0..=60).map(move |i| {
        let a = at + i as f32 / 60.0 * std::f32::consts::TAU * (1.0 + over);
        (centre.0 + radius.0 * a.cos(), centre.1 + radius.1 * a.sin())
    })
}

/// 每种改稿符号换不同的字号、起止、画法，各画几百次。
#[test]
fn 改稿符号认得准() {
    const TIMES: usize = 400;
    let mut rng = StdRng::seed_from_u64(6);
    let mut wrong = std::collections::BTreeMap::<&str, (usize, usize)>::new();
    for _ in 0..TIMES {
        let size = rng.random_range(13.0..30.0f32);
        let glyphs = text(80, 20, size);
        // 都画在第二行，前后都有别的行。
        let (top, mid) = (size * 1.7, size * 2.3);
        let from = rng.random_range(2..8usize);
        let to = from + rng.random_range(2..7usize);
        let (left, right) = (from as f32 * size, to as f32 * size);
        let words = 20 + from..20 + to;
        let mut check = |name, strokes: &[Vec<Point>], want: &dyn Fn(&Mark) -> bool| {
            let got = read(strokes, &glyphs);
            let tally = wrong.entry(name).or_default();
            match &got {
                Some(mark) if want(mark) => {}
                Some(_) => tally.0 += 1,
                None => tally.1 += 1,
            }
        };
        let cut = |mark: &Mark| *mark == Mark::Delete(vec![words.clone()]);

        let strike = drawn(&mut rng, size, straight((left, mid), (right, mid), 30));
        check("横着划掉", &[strike], &cut);

        let scribble = (0..70).map(|i| {
            let wave = (i as f32 / 69.0 * 5.0 * std::f32::consts::PI).cos();
            (left + (right - left) * (0.5 - wave * 0.5), top + size * 0.2 + size * 0.8 * i as f32 / 69.0)
        });
        let scribble = drawn(&mut rng, size, scribble);
        check("左右涂掉", &[scribble], &cut);

        let teeth = (to - from) as f32 * 2.0 + 2.0;
        let zigzag = (0..90).map(|i| {
            let t = i as f32 / 89.0;
            (left + (right - left) * t, mid + size * 0.5 * (t * teeth * std::f32::consts::PI).cos())
        });
        let zigzag = drawn(&mut rng, size, zigzag);
        check("上下涂掉", &[zigzag], &cut);

        let across = (left + size * 0.1, right - size * 0.1);
        let one = drawn(&mut rng, size, straight((across.0, top), (across.1, top + size * 1.2), 20));
        let two = drawn(&mut rng, size, straight((across.1, top), (across.0, top + size * 1.2), 20));
        check("打叉", &[one, two], &cut);

        let centre = ((left + right) / 2.0, mid);
        let radius = ((right - left) / 2.0 + size * 0.15, size * rng.random_range(0.75..0.95));
        let (start, over) = (rng.random_range(0.0..std::f32::consts::TAU), rng.random_range(-0.04..0.1));
        let circle: Vec<_> = ring(centre, radius, start, over).collect();
        let plain = drawn(&mut rng, size, circle.iter().copied());
        check("圈起来", &[plain], &|mark| *mark == Mark::Select(vec![words.clone()]));

        // 圈完不抬笔，往旁边、上下、页边牵出去。
        let away = rng.random_range(3.0..14.0) * size;
        let angle = start + rng.random_range(-0.7..0.7f32);
        let leave = circle[circle.len() - 1];
        let note = (leave.0 + away * angle.cos(), leave.1 + away * angle.sin());
        let bent = ((leave.0 + note.0) / 2.0 + size * rng.random_range(-0.6..0.6), (leave.1 + note.1) / 2.0);
        let lead = circle.iter().copied().chain(straight(leave, bent, 15)).chain(straight(bent, note, 15));
        let lead = drawn(&mut rng, size, lead);
        check("圈住牵出去", &[lead], &|mark| {
            matches!(mark, Mark::Lead { about, to, .. }
                if *about == [words.clone()] && (to.0 - note.0).hypot(to.1 - note.1) < size * 1.5)
        });

        let at = from as f32 * size;
        let (foot, tip) = (top + size * 1.35, top + size * 0.55);
        let caret =
            straight((at - size * 0.4, foot), (at, tip), 10).chain(straight((at, tip), (at + size * 0.4, foot), 10));
        let caret = drawn(&mut rng, size, caret);
        check("插入", &[caret], &|mark| *mark == Mark::Insert(20 + from));

        let (cut_at, end) = ((from + 2) as f32 * size, (from + 4) as f32 * size);
        let swap = (0..40).map(|i| {
            let x = left + (end - left) * i as f32 / 39.0;
            (x, mid - size * 0.85 * ((x - cut_at) / (cut_at - left) * std::f32::consts::FRAC_PI_2 * -1.6).sin())
        });
        let swap = drawn(&mut rng, size, swap);
        check("对调", &[swap], &|mark| *mark == Mark::Swap(20 + from..22 + from, 22 + from..24 + from));

        let corner = (left, top + size * 1.4);
        let back = (left - size * rng.random_range(1.2..2.0), corner.1);
        let broken =
            drawn(&mut rng, size, straight((left, top - size * 0.1), corner, 15).chain(straight(corner, back, 15)));
        check("另起一段", &[broken], &|mark| *mark == Mark::Break(20 + from));

        // 第三行是新的一段，从它的段首拉到第二行末尾。
        let (head, tail) = ((size * 0.3, size * 1.7 * 2.0 + size * 0.5), (size * 19.9, mid));
        let join = drawn(&mut rng, size, straight(head, tail, 40));
        check("接上一段", &[join], &|mark| *mark == Mark::Join(40));
    }
    eprintln!("每种 {TIMES} 次，（认成别的，没认出来）：{wrong:#?}");
    for (name, (mistaken, missed)) in wrong {
        assert!(mistaken * 100 <= TIMES, "{name} 有 {mistaken} 次认成了别的");
        assert!((mistaken + missed) * 100 <= TIMES * 4, "{name} 有 {missed} 次没认出来");
    }
}

/// 误认比认不出更糟：普通写字、画线、点点不能变成删字。
#[test]
fn 写在空白处和字下面的笔画不当成改稿() {
    let mut rng = StdRng::seed_from_u64(7);
    let size = 18.0;
    let glyphs = text(40, 20, size);
    let below = 2.0 * size * 1.7 + size;
    for _ in 0..2_000 {
        let (mut x, mut y) = (rng.random_range(0.0..300.0), below + rng.random_range(10.0..80.0));
        let written: Vec<_> = (0..rng.random_range(2..40))
            .map(|_| {
                x += rng.random_range(-5.0..6.0);
                y += rng.random_range(-4.0..5.0);
                (x, y.max(below + 6.0))
            })
            .collect();
        assert_eq!(read(&[drawn(&mut rng, size, written)], &glyphs), None);
    }
    // 朱笔在字上写数字，大的小的都有，不能变成删字、对调、分段。
    for _ in 0..2_000 {
        let tall = size * 1.2 * rng.random_range(0.6..2.2f32);
        let (x, y) = (rng.random_range(30.0..250.0), rng.random_range(0.0..size * 2.0));
        let bowl = |cy: f32, r: f32, at: f32| ring((x, cy), (r, r), at, 0.0);
        let digit: Vec<_> = match rng.random_range(0..4) {
            // 9：先绕一圈，再往下拖。
            0 => bowl(y + tall * 0.25, tall * 0.25, 0.0)
                .chain(straight((x + tall * 0.25, y + tall * 0.25), (x + tall * 0.1, y + tall), 15))
                .collect(),
            // 6：先往下拖，再绕一圈。
            1 => straight((x + tall * 0.2, y), (x - tall * 0.25, y + tall * 0.75), 15)
                .chain(bowl(y + tall * 0.75, tall * 0.25, std::f32::consts::PI))
                .collect(),
            // 8：上下两个圈一笔连着。
            2 => bowl(y + tall * 0.25, tall * 0.25, std::f32::consts::FRAC_PI_2)
                .chain(bowl(y + tall * 0.75, tall * 0.25, -std::f32::consts::FRAC_PI_2))
                .collect(),
            // 7：一横再往左下撇。
            _ => straight((x - tall * 0.25, y), (x + tall * 0.25, y), 10)
                .chain(straight((x + tall * 0.25, y), (x - tall * 0.05, y + tall), 15))
                .collect(),
        };
        let got = read(&[drawn(&mut rng, size, digit.iter().copied())], &glyphs);
        assert!(matches!(got, None | Some(Mark::Select(_))), "{digit:?} 当成了 {got:?}");
    }
    let mut one = |points: Vec<(f32, f32)>| read(&[drawn(&mut rng, size, points)], &glyphs);
    assert_eq!(one(straight((40.0, size * 1.22), (156.0, size * 1.22), 30).collect()), None, "下划线不是删除");
    assert_eq!(one(vec![(50.0, 8.0), (50.5, 8.5)]), None);
    assert_eq!(one(straight((54.0, 0.0), (54.0, 38.0), 20).collect()), None, "竖线不是改稿");
    for odd in [vec![], vec![Point::at(f32::NAN, 0.0, 0), Point::at(1.0, f32::INFINITY, 1)]] {
        assert_eq!(read(&[odd], &glyphs), None);
    }
    assert_eq!(read(&[line((0.0, 0.0), (90.0, 0.0), 9, 90)], &[]), None);
    assert_eq!(read(&[], &glyphs), None);

    // 涂上半天，几千个点，也要马上有结果。
    let long = (0..6_000).map(|i| (150.0 + 140.0 * (i as f32 * 0.03).cos(), 20.0 + 9.0 * (i as f32 * 0.0171).sin()));
    let long = drawn(&mut rng, size, long);
    let started = std::time::Instant::now();
    assert!(matches!(read(&[long], &glyphs), Some(Mark::Delete(_))));
    assert!(started.elapsed().as_millis() < 500, "{:?}", started.elapsed());
}

#[test]
fn 随便写擦撤销重做都回得到原来() {
    let mut rng = StdRng::seed_from_u64(11);
    for _ in 0..60 {
        let start = page(&mut rng, 6);
        let mut paper = Paper::new(start.clone());
        let mut history = vec![ids(&start)];
        for _ in 0..12 {
            if rng.random_ratio(1, 2) {
                paper.draw(scrawl(&mut rng));
            } else {
                // 一次擦除分成好几段送来，中间不抬笔。
                let how = [Eraser::Whole, Eraser::Part][rng.random_range(0..2)];
                let mut same = false;
                for _ in 0..4 {
                    let from = (rng.random_range(0.0..640.0), rng.random_range(0.0..480.0));
                    let to = (from.0 + rng.random_range(-60.0..60.0), from.1 + rng.random_range(-60.0..60.0));
                    same |= !paper.erase(&[from, to], 6.0, how, same).is_empty();
                }
            }
            if *history.last().unwrap() != ids(paper.drawing()) {
                history.push(ids(paper.drawing()));
            }
        }
        let end = paper.drawing().clone();
        for before in history.iter().rev().skip(1) {
            paper.undo().unwrap();
            assert_eq!(ids(paper.drawing()), *before);
        }
        assert!(paper.undo().is_none() && paper.drawing().strokes == start.strokes, "一笔不多一笔不少");
        for after in history.iter().skip(1) {
            paper.redo().unwrap();
            assert_eq!(ids(paper.drawing()), *after);
        }
        assert_eq!(paper.drawing().strokes, end.strokes);
    }
}

#[test]
fn 写到一半收下别的设备写的撤销只撤自己的() {
    let mut rng = StdRng::seed_from_u64(12);
    let base = page(&mut rng, 3);
    let mut paper = Paper::new(base.clone());
    let mine = scrawl(&mut rng);
    paper.draw(mine.clone());
    // 另一台设备添了一笔，擦了一笔。
    let (mut theirs, new) = (base.clone(), scrawl(&mut rng));
    let gone = theirs.strokes[1].clone();
    theirs.remove(gone.id);
    theirs.add(new.clone());
    let step = paper.absorb(&base, &theirs).unwrap();
    assert_eq!((step.removed, step.added), (vec![gone.clone()], vec![new.clone()]));
    assert!(ids(paper.drawing()).contains(&mine.id));

    paper.undo().unwrap();
    assert_eq!(ids(paper.drawing()), ids(&theirs), "撤掉自己那一笔，别人的都还在");
    assert!(paper.undo().is_none());
}
