use std::time::{Duration, Instant};

use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};

use super::*;

const AWAY: (u32, u32) = (u32::MAX, u32::MAX);

fn painted(text: &str, caret: (u32, u32)) -> Vec<Line> {
    Painter::default().paint(text, 0, None, caret).lines
}

fn units(text: &str) -> Vec<u16> {
    text.encode_utf16().collect()
}

fn length(text: &str) -> u32 {
    u32::try_from(text.encode_utf16().count()).unwrap()
}

/// 按 UTF-16 位置切出来的字。
fn cut(text: &str, start: u32, end: u32) -> String {
    String::from_utf16(&units(text)[start as usize..end as usize]).expect("切在了字中间")
}

fn kinds(text: &str) -> Vec<LineKind> {
    painted(text, AWAY).into_iter().map(|line| line.kind).collect()
}

/// 收起标记以后看到的字。
fn shown_at(text: &str, caret: (u32, u32)) -> String {
    let hidden: Vec<_> = painted(text, caret).into_iter().flat_map(|line| line.hidden).collect();
    let is_hidden = |at: usize| hidden.iter().any(|&(start, end)| (start as usize..end as usize).contains(&at));
    let seen: Vec<u16> =
        units(text).into_iter().enumerate().filter(|(at, _)| !is_hidden(*at)).map(|(_, u)| u).collect();
    String::from_utf16(&seen).unwrap()
}

fn shown(text: &str) -> String {
    shown_at(text, AWAY)
}

fn runs(text: &str) -> Vec<(String, RunKind)> {
    let lines = painted(text, AWAY).into_iter();
    lines.flat_map(|line| line.runs).map(|run| (cut(text, run.start, run.end), run.kind)).collect()
}

#[test]
fn 行内的样子和收起来的标记() {
    let text = "这是**重点**、*斜*、~~删~~、==亮==、`码`、$x^2$ 和 #茶/绿茶 😀**粗**";
    assert_eq!(shown(text), "这是重点、斜、删、亮、码、x^2 和 #茶/绿茶 😀粗");
    use RunKind::*;
    assert_eq!(
        runs(text),
        [
            ("**重点**".to_owned(), Strong),
            ("*斜*".to_owned(), Emphasis),
            ("~~删~~".to_owned(), Strike),
            ("==亮==".to_owned(), Highlight),
            ("`码`".to_owned(), Code),
            ("$x^2$".to_owned(), Math),
            ("#茶/绿茶".to_owned(), Tag),
            ("**粗**".to_owned(), Strong),
        ]
    );
    assert_eq!(shown("***都要*** 和 **里面有`码`** \\*不是斜体\\*"), "都要 和 里面有码 *不是斜体*");
    // 跨行的强调两行各记一段。
    assert_eq!(runs("**上\n下**"), [("**上".to_owned(), Strong), ("下**".to_owned(), Strong)]);
}

#[test]
fn 光标碰到哪里只露出那里的标记() {
    let text = "# 茶经\n\n用**山水**上，*江水*中\n\n```rust\na\n```\n";
    let at = |words: &str| length(&text[..text.find(words).unwrap()]);
    let caret = |at: u32| (at, at);
    assert_eq!(shown(text), "茶经\n\n用山水上，江水中\n\n\na\n\n");
    assert_eq!(shown_at(text, caret(at("经"))), "# 茶经\n\n用山水上，江水中\n\n\na\n\n");
    assert_eq!(shown_at(text, caret(at("**山水"))), "茶经\n\n用**山水**上，江水中\n\n\na\n\n");
    assert_eq!(shown_at(text, caret(at("上，"))), "茶经\n\n用**山水**上，江水中\n\n\na\n\n", "紧挨着也算碰到");
    assert_eq!(shown_at(text, caret(at("，"))), "茶经\n\n用山水上，江水中\n\n\na\n\n");
    assert_eq!(shown_at(text, caret(at("a\n"))), "茶经\n\n用山水上，江水中\n\n```rust\na\n```\n");
    // 全选只看两头，中间的不冒出来。
    assert_eq!(shown_at(text, (0, length(text))), "# 茶经\n\n用山水上，江水中\n\n\na\n\n");
}

#[test]
fn 露出来的标记单独报账号块平时整行收着() {
    let text = "用**山水**上\n\n```credential\n密码 1\n```\n尾";
    let signs = |caret: u32| -> Vec<String> {
        painted(text, (caret, caret)).iter().flat_map(|line| &line.shown).map(|&(a, b)| cut(text, a, b)).collect()
    };
    assert_eq!(signs(0), Vec::<String>::new());
    assert_eq!(signs(2), ["**", "**"]);
    assert_eq!(shown(text), "用山水上\n\n\n\n\n尾");
    let inside = length(&text[..text.find("密码").unwrap()]);
    assert_eq!(shown_at(text, (inside, inside)), "用山水上\n\n```credential\n密码 1\n```\n尾");
}

#[test]
fn 链接收起地址图片单独成段才占一整块() {
    let text = "见 [水经注](读书/水经注.md#河水)、[[茶|喝茶]]、[[茶]]、<https://a.cn/x>、https://b.cn";
    assert_eq!(shown(text), "见 水经注、喝茶、茶、https://a.cn/x、https://b.cn");
    let links: Vec<_> = runs(text).into_iter().map(|(_, kind)| kind).collect();
    let link = |target: &str, anchor: Option<&str>, external| RunKind::Link {
        target: target.into(),
        anchor: anchor.map(str::to_owned),
        external,
    };
    assert_eq!(
        links,
        [
            link("读书/水经注.md", Some("河水"), false),
            link("茶", None, false),
            link("茶", None, false),
            link("https://a.cn/x", None, true),
            link("https://b.cn", None, true)
        ]
    );
    let picture = |target: &str, label: &str| LineKind::Picture { target: target.into(), label: label.into() };
    assert_eq!(
        kinds("![先温杯](手写/一张.svg)\n\n![[图/壶.png]]\n\n字里的 ![小图](a.png)"),
        [picture("手写/一张.svg", "先温杯"), LineKind::Gap, picture("图/壶.png", ""), LineKind::Gap, LineKind::Body]
    );
}

#[test]
fn 每一行是什么() {
    use LineKind::*;
    let text = "---\ntitle: 茶\n---\n# 茶经 #\n\n正文\n第二行\n\n```rust\nlet a = 1;\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n---\n\n$$\nx\n$$\n\n$$E=mc^2$$\n\n<div>\n</div>\n\n[^1]: 注\n\n小标题\n---\n";
    assert_eq!(
        kinds(text),
        [
            Front,
            Front,
            Front,
            Heading(1),
            Gap,
            Body,
            Body,
            Gap,
            Fence,
            Code,
            Fence,
            Gap,
            TableHead,
            TableRule,
            Table,
            Gap,
            Rule,
            Gap,
            Fence,
            Math,
            Fence,
            Gap,
            Math,
            Gap,
            Html,
            Html,
            Gap,
            Footnote,
            Gap,
            Heading(2),
            Heading(2),
            Blank
        ]
    );
    // 隔开两段的空行只是间隔，多出来的才是能停下来写的空行。
    assert_eq!(kinds("上\n\n下\n\n\n\n尾\n\n"), [Body, Gap, Body, Gap, Blank, Gap, Body, Gap, Blank]);
    assert_eq!(kinds(""), [Blank]);
    assert_eq!(kinds("\n上"), [Blank, Body]);
    let seen = shown(text);
    assert!(seen.contains("\n茶经\n") && seen.contains("\nlet a = 1;\n") && !seen.contains("rust"), "{seen}");
    assert!(seen.contains("\n小标题\n\n") && seen.contains("\nE=mc^2\n"), "{seen}");
}

#[test]
fn 列表引用提示块套在一起() {
    let text = "> [!tip]- 水温\n> 九十度\n>\n> - 绿茶\n>   八十度\n>   1. 头泡\n>   2. [x] 二泡\n\n- [ ] 买茶\n  - 白茶\n    ```\n      缩进两格\n    ```\n";
    let look = painted(text, AWAY);
    let bullet = |line: &Line| line.bullet.map(|b| cut(text, b.start, b.end));
    let lines: Vec<_> = look.iter().map(|line| (line.quote, line.level, bullet(line))).collect();
    let some = |bullet: &str| Some(bullet.to_owned());
    assert_eq!(
        lines,
        [
            (1, 0, None),
            (1, 0, None),
            (1, 0, None),
            (1, 1, some("- ")),
            (1, 1, None),
            (1, 2, some("1. ")),
            (1, 2, some("2. [x] ")),
            (0, 0, None),
            (0, 1, some("- [ ] ")),
            (0, 2, some("- ")),
            (0, 2, None),
            (0, 2, None),
            (0, 2, None),
            (0, 0, None),
        ]
    );
    assert_eq!((&look[0].kind, &look[2].kind), (&LineKind::Callout("tip".into()), &LineKind::Gap));
    let Some(Bullet { kind: BulletKind::Task { done: true, mark }, .. }) = look[6].bullet else { panic!() };
    assert_eq!(cut(text, mark, mark + 1), "x");
    assert_eq!(
        shown(text),
        "水温\n九十度\n\n- 绿茶\n八十度\n1. 头泡\n2. [x] 二泡\n\n- [ ] 买茶\n- 白茶\n\n  缩进两格\n\n",
        "该收的缩进都收起来，代码自己的留着"
    );
}

#[test]
fn 表格给出每一格在哪里() {
    let text = "| 茶类 | 水温 |  |\n|:--|--:|:-:|\n| 绿茶 | **80** \\| 85 |  |\n白茶|90\n";
    let look = painted(text, AWAY);
    let cells = |line: &Line| line.cells.iter().map(|c| (cut(text, c.start, c.end), c.align)).collect::<Vec<_>>();
    let cell = |words: &str, align| (words.to_owned(), align);
    assert_eq!(cells(&look[0]), [cell("茶类", Align::Start), cell("水温", Align::End), cell("", Align::Center)]);
    assert_eq!(cells(&look[2])[1], cell("**80** \\| 85", Align::End));
    assert_eq!(cells(&look[3])[..2], [cell("白茶", Align::Start), cell("90", Align::End)]);
    assert_eq!(shown(text), "茶类水温\n\n绿茶80 | 85\n白茶90\n");
}

#[test]
fn 账号块只说有一块() {
    let text = "```server\nhost: a\npassword: 暗号\n```\n";
    let look = painted(text, AWAY);
    assert!(look[..4].iter().all(|line| line.kind == LineKind::Credential && line.runs.is_empty()));
    assert_eq!(shown(text), "\n\n\n\n");
}

fn scramble(rng: &mut StdRng, pieces: &[&str], most: usize) -> String {
    (0..rng.random_range(0..most)).map(|_| pieces[rng.random_range(0..pieces.len())]).collect()
}

const PIECES: &[&str] = &[
    "茶",
    "茶",
    "水😀",
    " ",
    "\n",
    "\n",
    "\n\n",
    "\r\n",
    "\r",
    "**",
    "*",
    "==",
    "~~",
    "`",
    "```",
    "~~~",
    "$",
    "$$",
    "# ",
    "## ",
    "> ",
    "- ",
    "1. ",
    "- [ ] ",
    "[x] ",
    "[",
    "]",
    "(",
    ")",
    "[[",
    "]]",
    "|",
    "![",
    "#标签",
    "\\",
    "---\n",
    "    ",
    "\t",
    "<b>",
    "https://a.cn",
    "[^1]",
    "[^1]: ",
    "> [!tip] ",
    "| a | b |\n|---|---|\n",
    "a:b\n",
    "%%",
    "\u{200d}",
];

/// 不管怎么乱写：行首尾相接盖住全文，位置都落在字的边界上，标记不会盖住换行。
#[test]
fn 乱写也不会出界() {
    let mut rng = StdRng::seed_from_u64(5);
    for _ in 0..15_000 {
        let text = scramble(&mut rng, PIECES, 24);
        let units = units(&text);
        let whole = |at: u32| at as usize == units.len() || !(0xDC00..0xE000).contains(&units[at as usize]);
        let caret = rng.random_range(0..=length(&text));
        let mut at = 0;
        for line in painted(&text, (caret, caret)) {
            assert_eq!(line.start, at, "{text:?}");
            at = line.end;
            assert!(line.end >= line.start && whole(line.end), "{text:?}");
            let inside = |start: u32, end: u32| line.start <= start && end <= line.end && whole(start) && whole(end);
            assert!(line.runs.iter().all(|run| run.start < run.end && inside(run.start, run.end)), "{text:?}");
            assert!(line.hidden.windows(2).all(|pair| pair[0].1 < pair[1].0), "{text:?} {:?}", line.hidden);
            for &(start, end) in &line.hidden {
                assert!(start < end && inside(start, end), "{text:?}");
                assert!(!units[start as usize..end as usize].iter().any(|u| [10, 13].contains(u)), "{text:?}");
            }
            assert!(line.cells.iter().all(|cell| cell.start <= cell.end && inside(cell.start, cell.end)), "{text:?}");
            assert!(line.bullet.is_none_or(|bullet| bullet.start < bullet.end && inside(bullet.start, bullet.end)));
        }
        assert_eq!(at as usize, units.len(), "{text:?}");
    }
}

/// 屏幕上每个字现在的样子。界面就是这么做的：先按原来的挪，再把给出来的几行重新涂。
#[derive(Clone, Debug, PartialEq)]
struct Screen(Vec<(Option<Line>, u32)>);

impl Screen {
    /// 改了字：新字先跟着前一个字的样子，和系统文本控件一样。
    fn type_in(&mut self, start: u32, end: u32, come: u32) {
        let near = start.checked_sub(1).and_then(|at| self.0.get(at as usize)).cloned().unwrap_or((None, 0));
        self.0.splice(start as usize..end as usize, (0..come).map(|_| near.clone()));
    }

    fn apply(&mut self, lines: &[Line]) {
        for line in lines {
            let shape = painter::from_its_start(line);
            for at in line.start..line.end {
                self.0[at as usize] = (Some(shape.clone()), at - line.start);
            }
        }
    }
}

/// 随便打字、删字、挪光标，有的结果来不及用就过期了，屏幕上最后都要和从头涂一遍一样。
#[test]
fn 只涂变了的几行屏幕上也和全部重涂一样() {
    let mut rng = StdRng::seed_from_u64(6);
    let (mut redrawn, mut total) = (0usize, 0usize);
    for _ in 0..300 {
        let mut text = scramble(&mut rng, PIECES, 60);
        let (mut painter, mut applied) = (Painter::default(), 0);
        let mut screen = Screen(vec![(None, 0); length(&text) as usize]);
        // 上次涂好以后改过的一段，按现在的位置算。
        let mut touched: Option<(u32, u32)> = None;
        for step in 0..30 {
            if rng.random_bool(0.7) {
                let old = units(&text);
                let edge = |rng: &mut StdRng, from: usize, to: usize| loop {
                    let at = rng.random_range(from..=to.min(old.len()));
                    if at == old.len() || !(0xDC00..0xE000).contains(&old[at]) {
                        break at;
                    }
                };
                let start = edge(&mut rng, 0, old.len());
                let end = if rng.random_bool(0.4) { edge(&mut rng, start, start + 6) } else { start };
                // 有时原样贴回去：文字没变，样子却丢了。
                let same = rng.random_bool(0.1);
                let come = if same { old[start..end].to_vec() } else { units(&scramble(&mut rng, PIECES, 3)) };
                text = String::from_utf16(&[&old[..start], &come, &old[end..]].concat()).unwrap();
                let [start, end, come] = [start, end, come.len()].map(|at| u32::try_from(at).unwrap());
                screen.type_in(start, end, come);
                let (from, to) = touched.unwrap_or((start, end));
                touched = Some((from.min(start), to.max(end) - (end - start) + come));
            }
            let caret = (rng.random_range(0..=length(&text)), rng.random_range(0..=length(&text)));
            let known = painter.applied(applied);
            assert_eq!(known.is_some(), applied > 0);
            let sheet = painter.paint(&text, step, touched, caret);
            // 有时候算完已经晚了，这一次不用。
            if step < 29 && rng.random_bool(0.3) {
                continue;
            }
            screen.apply(&sheet.lines);
            (applied, touched) = (sheet.ticket, None);
            let mut fresh = Screen(vec![(None, 0); length(&text) as usize]);
            let whole = painted(&text, caret);
            fresh.apply(&whole);
            if let Some(at) = screen.0.iter().zip(&fresh.0).position(|(a, b)| a != b) {
                panic!("{text:?}，第 {at} 个字\n屏幕上 {:?}\n应该是 {:?}", screen.0[at], fresh.0[at]);
            }
            redrawn += sheet.lines.len();
            total += whole.len();
        }
    }
    assert!(redrawn * 2 < total, "多数时候只重涂一小半：{redrawn} / {total}");
}

/// 十万字的一篇，打一个字、挪一下光标要多久。只在需要看数时跑。
#[test]
#[ignore = "只量时间"]
fn 长文档的耗时() {
    let page = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。能控制的只有三样：[水质](水质.md)、水温、时间。\n\n- 绿茶\n- 白茶\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n";
    for times in [10, 100, 1000] {
        let text = page.repeat(times);
        let mut painter = Painter::default();
        let first = painter.paint(&text, 0, None, (5, 5));
        let mut spent = [Duration::ZERO; 2];
        let mut applied = first.ticket;
        let mut now = text.clone();
        for _ in 0..20 {
            now.insert(text.find("同一").unwrap(), '字');
            let started = Instant::now();
            painter.applied(applied);
            let sheet = painter.paint(&now, 1, Some((7, 8)), (9, 9));
            spent[0] += started.elapsed();
            assert_eq!(sheet.lines.len(), 2, "只涂这一行，和光标离开的标题");
            let started = Instant::now();
            painter.applied(sheet.ticket);
            applied = painter.paint(&now, 1, None, (2, 2)).ticket;
            spent[1] += started.elapsed();
        }
        let [typing, moving] = spent.map(|spent| spent / 20);
        println!("{} 字，{} 行：打一个字 {typing:?}，挪光标 {moving:?}", text.chars().count(), first.lines.len());
    }
}
