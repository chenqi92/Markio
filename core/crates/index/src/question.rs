//! 从一句问话里挑出要找的词。

use std::ops::Range;

use crate::asking::{is_empty_english, is_half, solid, without_asking};
use crate::cut::{Cut, Run, Script, fold};
use crate::field::Field;
use crate::phrase::Phrase;

/// 再长的问题，后面的不看。
const LONGEST: usize = 400;
/// 最多找这么多个词。每个词占一位，一块里有哪些词正好放进一个整数。
const MOST: usize = 64;

/// 一句问话里要找的。
#[derive(Debug, Default)]
pub(crate) struct Question {
    pub terms: Vec<Term>,
    pub units: Vec<Unit>,
}

/// 到文档里去找的一个词。
#[derive(Debug, PartialEq)]
pub(crate) struct Term {
    /// 同一个词的几种写法，有一种就算。
    pub forms: Vec<Phrase>,
}

/// 问题里的一个汉字，或者一个英文词。答案里讲到了几成，按它们来数。
///
/// 不按两字组数：“数据库备份”拆出来的“库备”不是词，答案里没有它不要紧，“库”和“备”在
/// “据库”“备份”里都有着落。
#[derive(Debug, PartialEq)]
pub(crate) struct Unit {
    /// 有其中一个词，就算讲到了。
    pub terms: Range<usize>,
    pub kind: Kind,
    /// 几个字。
    pub size: usize,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Kind {
    /// 一串汉字里的一个。
    Letter(char),
    /// 前后都不挨着实在的字。
    Alone(char),
    /// 英文词、数字。一个抵两个汉字。
    Word,
}

impl Question {
    pub fn parse(text: &str) -> Self {
        let start: String = text.chars().take(LONGEST).collect();
        let cut = Cut::of(&without_asking(&fold(&start)));
        let mut question = Self::default();
        for run in cut.runs() {
            let letters: Vec<char> = cut.letters(run.range.clone()).collect();
            match run.script {
                Script::Dense => question.letters(&letters),
                Script::Spaced => question.word(&cut, run),
            }
        }
        question
    }

    /// 单独的一个字。
    pub fn is_alone(&self, term: usize) -> bool {
        self.units.iter().any(|unit| unit.terms.contains(&term) && matches!(unit.kind, Kind::Alone(_)))
    }

    fn word(&mut self, cut: &Cut, run: &Run) {
        for word in run.words() {
            let word: String = cut.letters(word).collect();
            if !is_empty_english(&word) {
                let size = word.chars().count();
                self.add(vec![Term { forms: forms(&word) }], [Unit { terms: 0..1, kind: Kind::Word, size }]);
            }
        }
    }

    /// 虚字把一串汉字隔成几段，每一段切成两字组。
    fn letters(&mut self, letters: &[char]) {
        let solid = solid(letters);
        let mut end = 0;
        for part in solid.chunk_by(|a, b| a == b) {
            let start = end;
            end += part.len();
            match (&letters[start..end], part) {
                (_, [false, ..]) => {}
                ([only], _) => {
                    let unit = Unit { terms: 0..1, kind: Kind::Alone(*only), size: 1 };
                    self.add(vec![Term::letters(&[*only])], [unit]);
                }
                _ => {
                    let is_near = |at: usize| letters.get(at).is_some_and(|c| is_half(*c));
                    let before = usize::from(start.checked_sub(1).is_some_and(is_near));
                    self.part(&letters[start - before..end + usize::from(is_near(end))], before, end - start);
                }
            }
        }
    }

    /// 一段实在的字。前后可能多带一个字，“去京都”里的“都”不计分量，但“京都”要拿来找。
    fn part(&mut self, letters: &[char], first: usize, count: usize) {
        let terms: Vec<Term> = letters.windows(2).map(Term::letters).collect();
        let most = terms.len();
        // 一个字前后两个词里都有它，两头的只有一个。
        let units = letters.iter().enumerate().skip(first).take(count).map(|(at, c)| {
            let terms = at.saturating_sub(1)..(at + 1).min(most);
            Unit { terms, kind: Kind::Letter(*c), size: 1 }
        });
        self.add(terms, units);
    }

    /// 问了两遍的只算一遍。`units` 里词的下标从 `terms` 的开头算起。
    fn add(&mut self, terms: Vec<Term>, units: impl IntoIterator<Item = Unit>) {
        let is_asked = self.terms.windows(terms.len()).any(|asked| asked == terms);
        if is_asked || self.terms.len() + terms.len() > MOST {
            return;
        }
        let first = self.terms.len();
        self.terms.extend(terms);
        let shift = |unit: Unit| Unit { terms: first + unit.terms.start..first + unit.terms.end, ..unit };
        self.units.extend(units.into_iter().map(shift));
    }
}

impl Term {
    fn letters(letters: &[char]) -> Self {
        let text: String = letters.iter().collect();
        Self { forms: Phrase::exact(&Cut::of(&text)).into_iter().collect() }
    }

    pub fn expression(&self, field: Field) -> String {
        self.forms.iter().map(|form| form.expression(field)).collect::<Vec<_>>().join(" OR ")
    }
}

/// 英文词换成别的单复数、时态，还算同一个词。拼得不对的也没关系，文档里没有就找不到。
fn forms(word: &str) -> Vec<Phrase> {
    let mut forms = vec![word.to_owned()];
    if word.len() >= 4 && word.bytes().all(|b| b.is_ascii_alphabetic()) {
        for (ending, others) in ENDINGS {
            if let Some(stem) = word.strip_suffix(ending).filter(|stem| stem.len() >= 3) {
                forms.extend(others.iter().map(|other| format!("{stem}{other}")));
                break;
            }
        }
    }
    forms.iter().filter_map(|form| Phrase::exact(&Cut::of(form))).collect()
}

const ENDINGS: &[(&str, &[&str])] = &[
    ("ies", &["y"]),
    ("sses", &["ss"]),
    ("xes", &["x"]),
    ("ches", &["ch"]),
    ("shes", &["sh"]),
    ("ss", &["sses"]),
    ("s", &[""]),
    ("ing", &["", "e", "ed", "es", "s"]),
    ("ed", &["", "e", "ing", "es", "s"]),
    ("e", &["es", "ed", "ing"]),
    ("ch", &["ches", "ched", "ching"]),
    ("sh", &["shes", "shed", "shing"]),
    ("x", &["xes", "xed", "xing"]),
    ("y", &["ies", "ys"]),
    ("", &["s", "ed", "ing"]),
];

#[cfg(test)]
mod tests {
    use super::*;

    /// 要找的词，单个字的后面带星号。
    fn terms(text: &str) -> Vec<String> {
        let question = Question::parse(text);
        question.terms.iter().map(|term| term.forms[0].expression(Field::Body).replace('"', "")).collect()
    }

    #[test]
    fn 问法和虚字都去掉() {
        assert_eq!(terms("请问绿茶应该用多少度的水泡？"), ["绿茶", "用*", "度*", "水泡"]);
        assert_eq!(terms("怎么备份数据库"), ["备份", "份数", "数据", "据库"]);
        assert_eq!(terms("微信登录吗"), ["微信", "信登", "登录"]);
        assert_eq!(terms("會議紀要怎麼寫？"), ["會議", "議紀", "紀要", "寫*"]);
        assert_eq!(terms("性能优化有哪些要点"), ["性能", "能优", "优化", "要点"]);
        assert_eq!(terms("从机场怎么去京都"), ["从机", "机场", "去京", "京都"], "没列出来的词也找得到");
        assert_eq!(terms("怎么？什么！为什么呢"), Vec::<String>::new());
    }

    #[test]
    fn 英文去掉虚词_换个时态还算同一个词() {
        assert_eq!(terms("How do I restore a Backup on my NAS?"), ["restore", "backup", "nas"]);
        let forms = |word: &str| forms(word).iter().map(|f| f.expression(Field::Body)).collect::<Vec<_>>().join(" ");
        assert_eq!(forms("backups"), r#""backups" "backup""#);
        assert_eq!(forms("restoring"), r#""restoring" "restor" "restore" "restored" "restores" "restors""#);
        assert_eq!(forms("nas"), r#""nas""#, "太短的多半是缩写");
        assert_eq!(forms("v2ray"), r#""v2ray""#);
    }

    #[test]
    fn 每个字记着自己在哪几个词里() {
        let units = |text: &str| -> Vec<_> {
            Question::parse(text).units.iter().map(|unit| (unit.kind, unit.terms.clone())).collect()
        };
        let letters = [('数', 0..1), ('据', 0..2), ('库', 1..2), ('味', 2..3), ('道', 2..3)];
        assert_eq!(units("数据库的味道"), letters.map(|(c, terms)| (Kind::Letter(c), terms)));
        assert_eq!(units("去京都"), [(Kind::Letter('去'), 0..1), (Kind::Letter('京'), 0..2)], "“都”不计分量");
    }

    #[test]
    fn 重复的只算一遍_太长的只看前面() {
        assert_eq!(terms("备份，备份，还是备份"), ["备份"]);
        let long: String = ('\u{4E00}'..'\u{5E00}').collect();
        assert!(Question::parse(&long).terms.len() <= MOST);
        let many: String = ('\u{4E00}'..'\u{5E00}').flat_map(|c| [c, c, '，']).collect();
        assert_eq!(Question::parse(&many).terms.len(), MOST);
    }
}
