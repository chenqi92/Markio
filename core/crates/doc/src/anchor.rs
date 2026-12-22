//! 标题的跳转锚点。
//!
//! 规则和 GitHub 一致：转小写，只留字母（含汉字）、附标、数字、连接符、连字符，
//! 空格变成连字符。旧文档里写好的 `#锚点` 因此都还能跳。

use std::collections::{HashMap, HashSet};

use finl_unicode::categories::CharacterCategories;

use crate::Heading;
use crate::chars::fold;

/// 一段标题文字对应的锚点，不管有没有重复。给别的文档的标题算地址时用。
pub fn slug(text: &str) -> String {
    text.to_lowercase().chars().filter(|&c| is_kept(c)).map(|c| if c == ' ' { '-' } else { c }).collect()
}

/// `[[文档#标题]]`、`[文字](#锚点)` 里 `#` 后面的部分指哪个标题，返回下标。
///
/// 要在同一篇里找很多次时用 [`Index`]，免得每次都把标题从头看一遍。
pub fn find(headings: &[Heading], wanted: &str) -> Option<usize> {
    Index::new(headings).find(wanted)
}

/// 一篇文档的标题表。写锚点和写标题的原文都认。
#[derive(Debug, Default)]
pub struct Index {
    anchors: HashMap<String, usize>,
    /// 同名的标题按出现顺序排。
    texts: HashMap<String, Vec<usize>>,
}

impl Index {
    pub fn new(headings: &[Heading]) -> Self {
        let mut index = Self::default();
        for (at, heading) in headings.iter().enumerate() {
            index.anchors.entry(heading.anchor.clone()).or_insert(at);
            index.texts.entry(fold(heading.text.trim())).or_default().push(at);
        }
        index
    }

    /// `#第二章#小结` 先找到“第二章”，再从那里往后找“小结”。
    pub fn find(&self, wanted: &str) -> Option<usize> {
        // 标题里可能本来就有井号，例如“C# 入门”，所以先当一整个找。
        self.after(0, wanted.trim()).or_else(|| {
            let mut parts = wanted.split('#').map(str::trim).filter(|part| !part.is_empty());
            let first = self.after(0, parts.next()?)?;
            parts.try_fold(first, |at, part| self.after(at + 1, part))
        })
    }

    /// 从第 `from` 个标题往后找。
    fn after(&self, from: usize, wanted: &str) -> Option<usize> {
        let by_anchor = |anchor: &str| self.anchors.get(anchor).copied().filter(|&at| at >= from);
        let by_text = || {
            let same = self.texts.get(&fold(wanted))?;
            same.get(same.partition_point(|&at| at < from)).copied()
        };
        if wanted.is_empty() {
            return None;
        }
        by_anchor(wanted).or_else(by_text).or_else(|| by_anchor(&slug(wanted)))
    }
}

/// 对应 GitHub 用的 `\p{Word}`、连字符、空格。圈码、上标数字不在其中。
fn is_kept(c: char) -> bool {
    c.is_alphabetic() || c.is_number_decimal() || c.is_mark() || c.is_punctuation_connector() || matches!(c, ' ' | '-')
}

/// 给同一篇文档的标题依次发锚点，重复的加 `-1`、`-2`。
#[derive(Debug, Default)]
pub struct Anchors {
    used: HashSet<String>,
    /// 同一个锚点下次从几开始试，免得一千个同名标题每次都从头数。
    next: HashMap<String, usize>,
}

impl Anchors {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn assign(&mut self, heading: &str) -> String {
        let base = slug(heading);
        // 只有表情或标点的标题算出来是空的，空锚点跳不过去，也从 -1 开始编。
        let mut serial = self.next.get(&base).copied().unwrap_or(usize::from(base.is_empty()));
        let anchor = loop {
            let candidate = if serial == 0 { base.clone() } else { format!("{base}-{serial}") };
            serial += 1;
            if !self.used.contains(&candidate) {
                break candidate;
            }
        };
        self.next.insert(base, serial);
        self.used.insert(anchor.clone());
        anchor
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 和_github_的规则一致() {
        for (heading, want) in [
            ("一之源", "一之源"),
            ("Getting Started", "getting-started"),
            ("What's new?", "whats-new"),
            ("1.2 安装（可选）", "12-安装可选"),
            ("茶 & 水", "茶--水"),
            ("snake_case 和 kebab-case", "snake_case-和-kebab-case"),
            ("\u{1F375} 茶", "-茶"),
            ("① 准备", "-准备"),
            ("x² 与 y", "x-与-y"),
            ("Установка", "установка"),
            ("Café", "café"),
            ("第１章", "第１章"),
            ("C++ / C#", "c--c"),
        ] {
            assert_eq!(slug(heading), want, "{heading}");
        }
    }

    #[test]
    fn 重复的依次编号() {
        let mut anchors = Anchors::new();
        let got: Vec<_> = ["用法", "用法", "用法-1", "用法"].iter().map(|h| anchors.assign(h)).collect();
        assert_eq!(got, ["用法", "用法-1", "用法-1-1", "用法-2"]);
    }

    #[test]
    fn 编号要避开本来就叫这个名字的标题() {
        let mut anchors = Anchors::new();
        let got: Vec<_> = ["a-1", "a", "a"].iter().map(|h| anchors.assign(h)).collect();
        assert_eq!(got, ["a-1", "a", "a-2"]);
    }

    #[test]
    fn 算出来是空的也要有锚点() {
        let mut anchors = Anchors::new();
        assert_eq!((anchors.assign("\u{1F375}"), anchors.assign("！！")), ("-1".into(), "-2".into()));
    }

    #[test]
    fn 按锚点或原文找标题() {
        let headings = crate::analyze("# 茶\n## 小结\n# 水 Boil\n## 小结\n### `x_y` 用法！\n# C# 入门\n").headings;
        for (wanted, at) in [
            ("小结", Some(1)),
            ("小结-1", Some(3)),
            ("水 Boil#小结", Some(3)),
            ("水 boil", Some(2)),
            ("水-boil", Some(2)),
            ("x_y 用法！", Some(4)),
            ("x_y-用法", Some(4)),
            ("小结#水 Boil", Some(2)),
            ("水 Boil#小结#x_y 用法！", Some(4)),
            ("C# 入门", Some(5)),
            ("水 Boil#茶", None),
            ("没有", None),
            ("！", None),
            ("", None),
            ("#", None),
            ("^块", None),
        ] {
            assert_eq!(find(&headings, wanted), at, "{wanted}");
        }
    }

    #[test]
    fn 几万个同名标题不会越来越慢() {
        let mut anchors = Anchors::new();
        let last = (0..50_000).map(|_| anchors.assign("用法")).last();
        assert_eq!(last.as_deref(), Some("用法-49999"));
    }
}
