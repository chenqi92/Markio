//! 一块文字讲到了问题的几成。

use std::ops::Range;

use crate::cut::Cut;
use crate::question::{Kind, Question};
use crate::seen::rarity;

/// 只在题目、小节标题里讲到的字，排先后时打的折扣。
const ABOVE: f32 = 0.8;
/// 单独一个字意思不定，“泡”可能是泡茶，也可能是气泡，只算一半。
const ALONE: f32 = 0.5;
/// 夹在词和词中间、不知道属于谁的字，相当于别的字的几成。
const BETWEEN: f32 = 0.15;
/// 从来没写过的词，里面的字分开出现，算讲到了一半：问的是“用多少度的水泡”，写的是“八十度
/// 的水，能泡三次”。
const APART: f32 = 0.5;
/// 比旁边的两字组少见这么多倍的，多半是两个词的接缝，自己不是词。
const SEAM: usize = 20;
/// 散得再开，也只扣这么多。
const SPREAD: f32 = 0.25;

pub(crate) struct Judge<'q> {
    question: &'q Question,
    shares: Vec<Share>,
}

/// 问题里的一个字占多大分量。
#[derive(Debug, Clone, Copy)]
struct Share {
    /// 有其中一个词就算讲到了，一个词一位。
    any: u64,
    /// 占全部的几成。
    weight: f32,
    /// 没有词可找时，看这个字自己在不在，在的话算几成。
    letter: Option<(char, f32)>,
}

/// 读完一块看到的。
pub(crate) struct Reading {
    /// 有哪些词。
    pub own: u64,
    /// 只能一个字一个字看的，讲到了几成。
    pub letters: f32,
    /// 挨得有多近：正好连在一起是一，散得越开越小。
    pub close: f32,
}

impl<'q> Judge<'q> {
    /// `counts` 是每个词在多少块里有，没去找的是 `None`；`all` 是一共多少块。
    pub fn new(question: &'q Question, counts: &[Option<usize>], all: usize) -> Self {
        let mut shares = shares(question, counts, all);
        let sum = shares.iter().map(|share| share.weight).sum::<f32>().max(f32::MIN_POSITIVE);
        shares.iter_mut().for_each(|share| share.weight /= sum);
        Self { question, shares }
    }

    /// 有这些词，算讲到了几成。
    pub fn cover(&self, terms: u64) -> f32 {
        self.shares.iter().filter(|share| share.any & terms != 0).map(|share| share.weight).sum()
    }

    /// 排先后用。自己讲到的算全，只有标题讲到的打折。
    pub fn score(&self, own: u64, above: u64) -> f32 {
        ABOVE * self.cover(own | above) + (1.0 - ABOVE) * self.cover(own)
    }

    pub fn read(&self, text: &str) -> Reading {
        let cut = Cut::of(text);
        let words: Vec<_> = cut.words().collect();
        let mut found = Vec::new();
        for (at, term) in self.question.terms.iter().enumerate() {
            let places = term.forms.iter().flat_map(|form| form.find(&cut, &words));
            found.extend(places.map(|place| (place, at)));
        }
        let own = found.iter().fold(0, |own, (_, term)| own | bit(*term));
        let letters = self.shares.iter().filter_map(|share| {
            let (letter, credit) = share.letter?;
            cut.has(letter).then_some(share.weight * credit)
        });
        let letters = letters.sum();
        let units = self.question.units.iter().zip(&self.shares).filter(|(_, share)| share.any & own != 0);
        let size: usize = units.map(|(unit, _)| unit.size).sum();
        let close = shortest(found, own.count_ones()).map_or(1.0, |length| (size as f32 / length as f32).min(1.0));
        Reading { own, letters, close: 1.0 - SPREAD + SPREAD * close }
    }
}

pub(crate) fn bit(term: usize) -> u64 {
    1 << term
}

/// 问题里的每个字有多重：越少见越重。
///
/// 取平方，少见的词没讲到，光有几个常见的词就不会被当成回答了问题。
fn shares(question: &Question, counts: &[Option<usize>], all: usize) -> Vec<Share> {
    let square = |count: usize| rarity(all, count).powi(2);
    let count = |term: usize| counts.get(term).copied().flatten();
    let share = |terms: &Range<usize>, weight: f32| {
        Some(Share { any: terms.clone().fold(0, |any, term| any | bit(term)), weight, letter: None })
    };
    let known = question.units.iter().map(|unit| match unit.kind {
        Kind::Word => share(&unit.terms, 2.0 * square(count(unit.terms.start).unwrap_or(0))),
        Kind::Alone(_) => count(unit.terms.start).and_then(|count| share(&unit.terms, ALONE * square(count))),
        Kind::Letter(_) => {
            let words = unit.terms.clone().filter(|term| is_word(question, *term, count));
            words.filter_map(count).max().and_then(|count| share(&unit.terms, square(count)))
        }
    });
    let known: Vec<Option<Share>> = known.collect();
    let weights: Vec<f32> = known.iter().flatten().map(|share| share.weight).collect();
    let light = BETWEEN * weights.iter().sum::<f32>() / weights.len().max(1) as f32;

    // 哪个词都不沾的字：连着剩下几个，是从来没写过的词，最重；只剩一个，是夹在词和词中间的。
    let is_left = |at: usize| known.get(at).is_some_and(Option::is_none);
    let is_joined = |at: usize| {
        let pair = question.units.get(at).zip(question.units.get(at + 1));
        is_left(at) && is_left(at + 1) && pair.is_some_and(|(a, b)| b.terms.start < a.terms.end)
    };
    let left = |at: usize| match question.units.get(at).map(|unit| unit.kind) {
        Some(Kind::Letter(c)) if is_joined(at) || at.checked_sub(1).is_some_and(is_joined) => {
            Share { any: 0, weight: square(0), letter: Some((c, APART)) }
        }
        Some(Kind::Letter(c) | Kind::Alone(c)) => Share { any: 0, weight: light, letter: Some((c, 1.0)) },
        Some(Kind::Word) | None => Share { any: 0, weight: 0.0, letter: None },
    };
    known.iter().enumerate().map(|(at, share)| share.unwrap_or_else(|| left(at))).collect()
}

/// 这个两字组是不是词。没写过的不是，比旁边的少见太多的是接缝。
fn is_word(question: &Question, term: usize, count: impl Fn(usize) -> Option<usize>) -> bool {
    let near = question.units.iter().filter(|unit| unit.terms.contains(&term)).flat_map(|unit| unit.terms.clone());
    let most = near.filter_map(&count).max().unwrap_or(0);
    count(term).is_some_and(|count| count > 0 && count * SEAM >= most)
}

/// 每个词都出现至少一次的最短一段有多长。`distinct` 是有几个不同的词。
fn shortest(mut found: Vec<(Range<usize>, usize)>, distinct: u32) -> Option<usize> {
    found.sort_by_key(|(place, _)| place.start);
    let mut inside = [0_usize; u64::BITS as usize];
    let (mut start, mut missing, mut best) = (0, distinct, None);
    for (place, term) in &found {
        missing -= u32::from(inside[*term] == 0);
        inside[*term] += 1;
        while missing == 0 {
            let (first, leaving) = &found[start];
            let length = place.end.saturating_sub(first.start).max(1);
            best = Some(best.map_or(length, |best: usize| best.min(length)));
            inside[*leaving] -= 1;
            missing += u32::from(inside[*leaving] == 0);
            start += 1;
        }
    }
    best
}
