use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};

use super::*;

/// `|` 是光标，`‹ ›` 是选区。
fn read(marked: &str) -> (String, (u32, u32)) {
    let at = |sign: char| marked.find(sign).map(|at| length(&marked[..at].replace(['|', '‹', '›'], "")));
    let clean = marked.replace(['|', '‹', '›'], "");
    let caret = at('|').map(|at| (at, at)).or_else(|| at('‹').zip(at('›'))).unwrap();
    (clean, caret)
}

fn units(text: &str) -> Vec<u16> {
    text.encode_utf16().collect()
}

fn apply(text: &str, typed: &Typed) -> String {
    let mut units = units(text);
    for edit in typed.edits.iter().rev() {
        units.splice(edit.start as usize..edit.end as usize, edit.text.encode_utf16());
    }
    String::from_utf16(&units).expect("切在了字中间")
}

fn show(text: &str, typed: &Typed) -> String {
    let mut units = units(&apply(text, typed));
    let (start, end) = (typed.select.0 as usize, typed.select.1 as usize);
    if start == end {
        units.insert(start, u16::try_from(u32::from('|')).unwrap());
    } else {
        units.insert(end, 0x203A);
        units.insert(start, 0x2039);
    }
    String::from_utf16(&units).unwrap()
}

fn on(marked: &str, press: impl Fn(&str, (u32, u32)) -> Option<Typed>) -> String {
    let (text, caret) = read(marked);
    press(&text, caret).map_or_else(|| "照平常".to_owned(), |typed| show(&text, &typed))
}

/// 表里的竖线会和光标混，用 `¦` 代替。
fn table(marked: &str, press: impl Fn(&str, (u32, u32)) -> Option<Typed>) -> String {
    let at = length(&marked[..marked.find('^').unwrap()]);
    let text = marked.replace('^', "");
    let typed = press(&text, (at, at)).expect("表格里都有自己的做法");
    let (start, end) = typed.select;
    let mut units = units(&apply(&text, &typed));
    if start == end {
        units.insert(start as usize, u16::from(b'^'));
    } else {
        units.insert(end as usize, u16::from(b'>'));
        units.insert(start as usize, u16::from(b'<'));
    }
    String::from_utf16(&units).unwrap()
}

#[test]
fn 回车另起一段列表接着往下写() {
    assert_eq!(on("茶|水", enter), "茶\n\n|水");
    assert_eq!(on("茶|\n\n水", enter), "茶\n\n|\n\n水");
    assert_eq!(on("# 题|", enter), "# 题\n\n|");
    assert_eq!(on("- 绿茶|", enter), "- 绿茶\n- |");
    assert_eq!(on("  * 绿|茶", enter), "  * 绿\n  * |茶");
    assert_eq!(on("- [x] 买茶|", enter), "- [x] 买茶\n- [ ] |");
    assert_eq!(on("1. 温杯|\n2. 投茶\n3. 冲水\n", enter), "1. 温杯\n2. |\n3. 投茶\n4. 冲水\n");
    assert_eq!(on("1. 温杯|\n   - 用沸水\n2. 投茶", enter), "1. 温杯\n2. |\n   - 用沸水\n3. 投茶");
    assert_eq!(on("> 山水上|", enter), "> 山水上\n>\n> |");
    assert_eq!(on("> - 山水|", enter), "> - 山水\n> - |");
    assert_eq!(on("- 茶\n  后半|句", enter), "- 茶\n  后半\n\n  |句");
    assert_eq!(on("```\n  a|\n```", enter), "```\n  a\n  |\n```");
    assert_eq!(on("|- 茶", enter), "照平常");
    assert_eq!(on("上|\r\n下\r\n", enter), "上\r\n\r\n|\r\n下\r\n");
}

#[test]
fn 空着的一项再按回车就退出来() {
    assert_eq!(on("- 茶\n- |", enter), "- 茶\n\n|");
    assert_eq!(on("- 茶\n  - 绿\n  - |", enter), "- 茶\n  - 绿\n- |");
    assert_eq!(on("> 山\n> |", enter), "> 山\n\n|");
    assert_eq!(on("> 山\n>\n> |", enter), "> 山\n>\n|");
    assert_eq!(on("> - 山\n> - |", enter), "> - 山\n>\n> |");
    assert_eq!(on("茶\n|", enter), "照平常");
}

#[test]
fn 退格先去掉记号再并到上一段() {
    assert_eq!(on("- |茶", backspace), "|茶");
    assert_eq!(on("- 水\n- |茶", backspace), "- 水\n\n|茶");
    assert_eq!(on("- 水\n  - |茶", backspace), "- 水\n- |茶");
    assert_eq!(on("- [ ] |茶", backspace), "|茶");
    assert_eq!(on("## |茶", backspace), "|茶");
    assert_eq!(on("> |茶", backspace), "|茶");
    assert_eq!(on("> 水\n> |茶", backspace), "> 水\n\n|茶");
    assert_eq!(on("水\n\n|茶", backspace), "水|茶");
    assert_eq!(on("水\n\n|", backspace), "水|");
    assert_eq!(on("水|茶", backspace), "照平常");
    assert_eq!(on("```\na\n```\n\n|茶", backspace), "照平常", "不并进代码块");
}

#[test]
fn 列表里按制表键换一层() {
    let deeper = |text: &str, caret: (u32, u32)| tab(text, caret, true);
    let outer = |text: &str, caret: (u32, u32)| tab(text, caret, false);
    assert_eq!(on("- 水\n- 茶|\n  - 绿\n- 杯", deeper), "- 水\n  - 茶|\n    - 绿\n- 杯");
    assert_eq!(on("- 水\n  - 茶|\n    - 绿\n- 杯", outer), "- 水\n- 茶|\n  - 绿\n- 杯");
    assert_eq!(on("1. 水\n2. 茶|", deeper), "1. 水\n   2. 茶|");
    assert_eq!(on("- [ ] 水\n- [ ] 茶|", deeper), "- [ ] 水\n  - [ ] 茶|");
    assert_eq!(on("> - 水\n> - 茶|", deeper), "> - 水\n>   - 茶|");
    assert_eq!(on("- 茶|", deeper), "- 茶|", "第一项没有上一项可跟");
    assert_eq!(on("- 茶|", outer), "- 茶|");
    assert_eq!(on("茶|", deeper), "茶|", "正文行首加空格会变成代码");
    assert_eq!(on("```\n|a\n```", deeper), "```\n    |a\n```");
    assert_eq!(on("```\n‹a\n  b›\n```", deeper), "```\n    ‹a\n      b›\n```");
    assert_eq!(on("```\n    ‹a\n  b›\n```", outer), "```\n‹a\nb›\n```");
}

#[test]
fn 表格里回车加一行制表键换格() {
    let next = |text: &str, caret: (u32, u32)| tab(text, caret, true);
    let back = |text: &str, caret: (u32, u32)| tab(text, caret, false);
    let sheet = "| a | b |\n|---|---|\n";
    assert_eq!(table("| a^ | b |\n|---|---|\n| 1 | 2 |", enter), "| a | b |\n|---|---|\n| ^ |  |\n| 1 | 2 |");
    assert_eq!(table(&format!("{sheet}| 1^ | 2 |"), enter), format!("{sheet}| 1 | 2 |\n| ^ |  |"));
    assert_eq!(table(&format!("{sheet}| 1 | 2 |\n|  |^  |"), enter), format!("{sheet}| 1 | 2 |\n\n^"));
    assert_eq!(table(&format!("{sheet}| 1^ | 2 |"), next), format!("{sheet}| 1 | <2> |"));
    assert_eq!(table("| a | b^ |\n|---|---|\n| 1 | 2 |", next), format!("{sheet}| <1> | 2 |"));
    assert_eq!(table(&format!("{sheet}| 1 | 2^ |"), next), format!("{sheet}| 1 | 2 |\n| ^ |  |"));
    assert_eq!(table(&format!("{sheet}| 1^ | 2 |"), back), "| a | <b> |\n|---|---|\n| 1 | 2 |");
    assert_eq!(table(&format!("{sheet}| 1 | ^2 |"), backspace), format!("{sheet}| 1^ | 2 |"));
}

#[test]
fn 加上样式再按一次去掉() {
    let strong = |text: &str, caret: (u32, u32)| toggle(text, caret, Style::Strong);
    let slant = |text: &str, caret: (u32, u32)| toggle(text, caret, Style::Emphasis);
    let mark = |text: &str, caret: (u32, u32)| toggle(text, caret, Style::Highlight);
    assert_eq!(on("用‹山水›上", strong), "用**‹山水›**上");
    assert_eq!(on("用**‹山水›**上", strong), "用‹山水›上");
    assert_eq!(on("用‹**山水**›上", strong), "用‹山水›上");
    assert_eq!(on("用‹ 山水 ›上", mark), "用‹ ==山水== ›上");
    assert_eq!(on("用|上", strong), "用**|**上");
    assert_eq!(on("用**|**上", strong), "用|上");
    assert_eq!(on("用**山|水**上", strong), "用山|水上");
    assert_eq!(on("‹用**山水**上›", strong), "**‹用山水上›**");
    assert_eq!(on("‹用**山›水**上", slant), "*‹用**山›水***上");
    assert_eq!(on("‹甲\n\n- 乙›", strong), "**‹甲**\n\n- **乙›**");
    assert_eq!(on("```\n‹a›\n```", strong), "照平常");
}

#[test]
fn 换成标题列表引用() {
    let to = |block| move |text: &str, caret: (u32, u32)| set_block(text, caret, block);
    assert_eq!(on("茶|", to(Block::Heading(2))), "## 茶|");
    assert_eq!(on("## 茶|", to(Block::Heading(2))), "茶|");
    assert_eq!(on("- 茶|", to(Block::Heading(1))), "# 茶|");
    assert_eq!(on("‹甲\n乙\n丙›", to(Block::Number)), "1. ‹甲\n2. 乙\n3. 丙›");
    assert_eq!(on("- ‹甲\n- 乙›", to(Block::Task)), "- [ ] ‹甲\n- [ ] 乙›");
    assert_eq!(on("‹甲\n\n乙›", to(Block::Quote)), "> ‹甲\n>\n> 乙›");
    assert_eq!(on("> ‹甲\n>\n> 乙›", to(Block::Quote)), "‹甲\n\n乙›");
    assert_eq!(on("- 甲|\n- 乙", to(Block::Body)), "甲|\n- 乙");
    assert_eq!(on("|", to(Block::Dot)), "- |");
}

#[test]
fn 勾选和插入一块() {
    let (text, caret) = read("- [ ] 买|茶");
    let done = check(&text, caret.0).unwrap();
    assert_eq!(apply(&text, &done), "- [x] 买茶");
    assert_eq!(apply("- [x] 买茶", &check("- [x] 买茶", 0).unwrap()), "- [ ] 买茶");
    assert_eq!(check("茶", 0), None);
    let ink = |text: &str, caret: (u32, u32)| insert(text, caret, "![](a.svg)");
    assert_eq!(on("茶|水\n还是这段\n\n下一段", ink), "茶水\n还是这段\n\n![](a.svg)\n\n|\n\n下一段");
    assert_eq!(on("茶\n\n|\n\n下", ink), "茶\n\n![](a.svg)\n\n|\n\n下");
    assert_eq!(on("|", ink), "![](a.svg)\n\n|");
    assert_eq!(on("- 甲|\n- 乙\n\n下", ink), "- 甲\n- 乙\n\n![](a.svg)\n\n|\n\n下");
    assert_eq!(on("茶|", ink), "茶\n\n![](a.svg)\n\n|");
    assert_eq!(on("|\n茶", ink), "![](a.svg)\n\n|\n\n茶");
    assert_eq!(on("# 题|\n茶", ink), "# 题\n茶\n\n![](a.svg)\n\n|");
}

const PIECES: &[&str] = &[
    "茶",
    "水😀",
    " ",
    "\n",
    "\n",
    "\n\n",
    "\r\n",
    "**",
    "*",
    "==",
    "`",
    "```\n",
    "# ",
    "> ",
    "> ",
    "- ",
    "- ",
    "1. ",
    "2. ",
    "- [ ] ",
    "  ",
    "    ",
    "\t",
    "|",
    "| a | b |\n|---|---|\n",
    "| 1 |  |\n",
    "---\n",
    "[[茶]]",
    "\\",
];

/// 中途崩了也要知道是哪一篇。
struct Tell<'a>(&'a str, (u32, u32));

impl Drop for Tell<'_> {
    fn drop(&mut self) {
        if std::thread::panicking() {
            eprintln!("出错的一篇：{:?} {:?}", self.0, self.1);
        }
    }
}

/// 不管在什么地方按什么键：不出界、不切开字、改动不重叠，光标还在文字里，内容里的字一个不少。
#[test]
fn 随便按键都不会改坏() {
    let mut rng = StdRng::seed_from_u64(9);
    let words = |text: &str| text.chars().filter(|c| matches!(c, '茶' | '水' | '😀')).collect::<String>();
    for _ in 0..12_000 {
        let text: String = (0..rng.random_range(0..18)).map(|_| PIECES[rng.random_range(0..PIECES.len())]).collect();
        let all = units(&text);
        let mut edge = || loop {
            let at = rng.random_range(0..=all.len());
            if at == all.len() || !(0xDC00..0xE000).contains(&all[at]) {
                break u32::try_from(at).unwrap();
            }
        };
        let (a, b) = (edge(), edge());
        let same = rng.random_bool(0.5);
        let caret = if same { (a, a) } else { (a.min(b), a.max(b)) };
        let _tell = Tell(&text, caret);
        let results = [
            ("回车", enter(&text, caret)),
            ("退格", backspace(&text, caret)),
            ("往里", tab(&text, caret, true)),
            ("往外", tab(&text, caret, false)),
            ("加粗", toggle(&text, caret, Style::Strong)),
            ("代码", toggle(&text, caret, Style::Code)),
            ("标题", set_block(&text, caret, Block::Heading(2))),
            ("编号", set_block(&text, caret, Block::Number)),
            ("引用", set_block(&text, caret, Block::Quote)),
            ("插入", insert(&text, caret, "![](a.svg)")),
        ];
        for (key, typed) in results.iter().filter_map(|(key, typed)| Some((key, typed.as_ref()?))) {
            let mut from = 0;
            for edit in &typed.edits {
                assert!(
                    from <= edit.start && edit.start <= edit.end && edit.end as usize <= all.len(),
                    "{key} {text:?}"
                );
                from = edit.end;
            }
            let now = apply(&text, typed);
            let (start, end) = typed.select;
            assert!(start <= end && end <= length(&now), "{key} {text:?} {caret:?} → {now:?} {:?}", typed.select);
            let cut = units(&now);
            assert!(String::from_utf16(&cut[start as usize..end as usize]).is_ok(), "{key} {text:?}");
            // 选了字再按回车，选中的那几个本来就要换掉。
            if *key != "回车" || caret.0 == caret.1 {
                assert_eq!(words(&now), words(&text), "{key} {text:?} {caret:?}");
            }
        }
    }
}
