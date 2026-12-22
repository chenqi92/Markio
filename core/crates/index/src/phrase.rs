//! 连着出现的几个词。

use std::ops::Range;

use crate::cut::{Cut, Run, Script};
use crate::field::Field;

/// 一个短语最多这么多个词，再长的只看前面。
const MOST: usize = 64;
/// 不加引号的一串汉字，长度在这中间的可以拆开找。
const LOOSE: Range<usize> = 4..13;

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Phrase {
    words: Vec<String>,
    /// 最后一个只是开头：单个汉字后面还会有别的字，英文词可能还没打完。
    open: bool,
    /// 找不到时可以拆开来找，见 [`parts`](Self::parts)。
    loose: bool,
}

impl Phrase {
    /// 整段文字一字不差地连着。
    pub fn exact(cut: &Cut) -> Option<Self> {
        Self::of(cut, cut.runs(), false)
    }

    /// 没加引号的一项拆成几个，每个都要有。`typing`：最后一个英文词可能还没打完。
    ///
    /// 中英文之间、标点两边拆开：“NAS备份”也要找得到“备份到 NAS”。数字和单个字母不拆，
    /// “第3章”“C语言”拆开就不是那个意思了。
    pub fn split(cut: &Cut, text: &str, typing: bool) -> Vec<Self> {
        let runs = cut.runs();
        // 后面跟着标点，就是打完了。
        let typing = typing && runs.last().is_some_and(|last| cut.span(last.range.clone()).end == text.len());
        let mut phrases = Vec::new();
        let mut rest = runs;
        while !rest.is_empty() {
            let end = rest.windows(2).position(|pair| is_apart(cut, &pair[0], &pair[1]));
            let (mine, others) = rest.split_at(end.map_or(rest.len(), |at| at + 1));
            let phrase = Self::of(cut, mine, typing && others.is_empty());
            phrases.extend(phrase.map(|phrase| Self { loose: can_loosen(mine), ..phrase }));
            rest = others;
        }
        phrases
    }

    fn of(cut: &Cut, runs: &[Run], typing: bool) -> Option<Self> {
        let (last, before) = runs.split_last()?;
        let mut words: Vec<_> = before.iter().flat_map(Run::words).chain(last.words()).collect();
        let open = match last.script {
            Script::Dense => last.len() == 1,
            Script::Spaced => typing && last.len() > 1,
        };
        // 两个字以上时，结尾那个单字不要：原文里后面可能还连着别的字。
        if last.script == Script::Dense && !open {
            words.pop();
        }
        let open = open && words.len() <= MOST;
        words.truncate(MOST);
        Some(Self { words: words.into_iter().map(|word| cut.letters(word).collect()).collect(), open, loose: false })
    }

    /// 写成全文检索的语法。词里只有字母、数字和汉字，加上引号就不会有别的意思。
    pub fn expression(&self, field: Field) -> String {
        let mark = field.mark().map(String::from).unwrap_or_default();
        let words: Vec<String> = self.words.iter().map(|word| format!("{mark}{word}")).collect();
        format!("\"{}\"{}", words.join(" "), if self.open { "*" } else { "" })
    }

    /// 拆成一个个两字组，不必连着。
    ///
    /// 中文打字不习惯加空格，“绿茶水温”是两个词，文档里写的却是“绿茶的水温”。不知道词的
    /// 边界在哪里，就看每个字有没有着落：绿茶、茶水、水温里少了“茶水”没关系，四个字都还
    /// 在别的两字组里。
    pub fn parts(&self) -> Vec<Self> {
        let words = self.words.iter().filter(|_| self.loose);
        words.map(|word| Self { words: vec![word.clone()], open: false, loose: false }).collect()
    }

    /// 在切好的文字里出现在哪几处，记的是第几个字到第几个字。`words` 是这段文字的词。
    pub fn find<'s>(&'s self, cut: &'s Cut, words: &'s [Range<usize>]) -> impl Iterator<Item = Range<usize>> + 's {
        words.windows(self.words.len().max(1)).filter_map(move |window| {
            let mut pairs = window.iter().zip(&self.words).enumerate();
            let same = pairs.all(|(at, (word, wanted))| {
                let mut letters = cut.letters(word.clone());
                let is_open = self.open && at + 1 == self.words.len();
                wanted.chars().all(|c| letters.next() == Some(c)) && (is_open || letters.next().is_none())
            });
            let (first, last) = (window.first()?, window.last()?);
            same.then(|| first.start..last.start + self.words.last().map_or(0, |word| word.chars().count()))
        })
    }
}

fn is_apart(cut: &Cut, left: &Run, right: &Run) -> bool {
    let word = match (left.script, right.script) {
        // `docker-compose`、`v1.2.3` 当中的符号只是写法。
        (Script::Spaced, Script::Spaced) => return false,
        (Script::Dense, Script::Dense) => return true,
        (Script::Spaced, Script::Dense) => left,
        (Script::Dense, Script::Spaced) => right,
    };
    let is_weak = word.len() == 1 || cut.letters(word.range.clone()).all(|c| c.is_ascii_digit());
    let (end, start) = (cut.span(left.range.clone()).end, cut.span(right.range.clone()).start);
    !(is_weak && end == start)
}

fn can_loosen(runs: &[Run]) -> bool {
    matches!(runs, [only] if only.script == Script::Dense && LOOSE.contains(&only.len()))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn found(query: &str, text: &str) -> Vec<String> {
        let cut = Cut::of(text);
        let words: Vec<_> = cut.words().collect();
        let phrases = Phrase::split(&Cut::of(query), query, true);
        let ranges = phrases.iter().flat_map(|phrase| phrase.find(&cut, &words).collect::<Vec<_>>());
        ranges.map(|range| cut.span(range).of(text).to_owned()).collect()
    }

    #[test]
    fn 找到的正好是要找的几个字() {
        assert_eq!(found("茶叶", "好茶叶，茶叶水温"), ["茶叶", "茶叶"]);
        assert_eq!(found("数据库", "数据库的数据"), ["数据库"]);
        assert_eq!(found("茶", "绿茶，茶叶茶"), ["茶", "茶", "茶"], "单个字只标它自己");
        assert_eq!(found("dock", "Docker 和 docker-compose"), ["Dock", "dock"], "没打完的标打出来的部分");
        assert_eq!(found("docker-compose", "Docker Compose"), ["Docker Compose"]);
        assert_eq!(found("第3章", "见第3章节"), ["第3章"]);
    }

    #[test]
    fn 长的词不会从中间认出来() {
        assert!(found("备份", "备。份").is_empty());
        assert!(found("据库", "数据 库").is_empty());
        assert!(found("cat ", "concat category").iter().all(|word| word == "cat"), "最后一个词可以只是开头");
        let exact = Phrase::exact(&Cut::of("cat")).unwrap();
        let cut = Cut::of("concat category");
        assert_eq!(exact.find(&cut, &cut.words().collect::<Vec<_>>()).count(), 0);
    }

    #[test]
    fn 只有不长不短的一串汉字能拆开找() {
        let parts = |query: &str| {
            let phrases = Phrase::split(&Cut::of(query), query, true);
            phrases.iter().map(|phrase| phrase.parts().len()).collect::<Vec<_>>()
        };
        assert_eq!(parts("绿茶水温"), [3]);
        assert_eq!(parts("数据库"), [0], "三个字当中没有能断开的地方");
        assert_eq!(parts("绿茶水温 docker"), [3, 0]);
        assert_eq!(parts(&"长".repeat(13)), [0], "这么长多半是整句粘进来的");
        assert!(Phrase::exact(&Cut::of("绿茶水温")).unwrap().parts().is_empty(), "加了引号的不拆");
    }
}
