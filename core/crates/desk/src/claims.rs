use std::ops::Range;

use serde::{Deserialize, Serialize};

use crate::sentences::sentences;
use crate::terms::{Clause, Terms, terms};

/// 回复里的一句话，以及它站不站得住。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Claim {
    /// 在回复里的字节范围。
    pub span: Range<usize>,
    pub support: Support,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case", tag = "kind")]
pub enum Support {
    /// 第几份材料里的哪一句。
    Backed { source: usize, span: Range<usize> },
    /// 客气话，不需要依据。
    Courtesy,
    /// 说了一件事，但材料里没有。
    Bare,
}

/// 一句话里至少这么多内容能在同一处找到，才算有依据。
const ENOUGH: f32 = 0.6;

/// 先长后短，去掉时才不会剩半截。
const COURTESY: &[&str] = &[
    "还有其他问题",
    "还有别的问题",
    "如果还有问题",
    "还有问题",
    "有问题",
    "其他问题",
    "不好意思",
    "耐心等待",
    "使用愉快",
    "请稍等",
    "对不起",
    "不客气",
    "没关系",
    "联系我们",
    "告诉我们",
    "告诉我",
    "回复我",
    "找我们",
    "你好",
    "您好",
    "谢谢",
    "感谢",
    "抱歉",
    "稍等",
    "久等",
    "随时",
    "收到",
    "好的",
    "再见",
    "理解",
    "支持",
    "反馈",
    "来信",
    "耐心",
    "祝",
    "如果",
    "欢迎",
    "可以",
    "直接",
    "hello",
    "hi",
    "hey",
    "thank you",
    "thanks",
    "sorry",
    "let me know",
    "feel free",
    "best regards",
    "regards",
    "for your patience",
    "for writing",
    "if you have",
    "any other",
    "questions",
    "question",
];

/// 逐句核对。`sources` 是引用的材料，每份是一段原文。
pub fn check(reply: &str, sources: &[&str]) -> Vec<Claim> {
    let known: Vec<(usize, Range<usize>, Terms)> = sources
        .iter()
        .enumerate()
        .flat_map(|(i, text)| sentences(text).into_iter().map(move |s| (i, s.clone(), terms(&text[s]))))
        .collect();
    let judge = |span: Range<usize>| {
        let said = &reply[span.clone()];
        let support = match best(&terms(said), &known) {
            Some((source, span)) => Support::Backed { source, span },
            None if courteous(said) => Support::Courtesy,
            None => Support::Bare,
        };
        Claim { span, support }
    };
    sentences(reply).into_iter().map(judge).collect()
}

fn best(said: &Terms, known: &[(usize, Range<usize>, Terms)]) -> Option<(usize, Range<usize>)> {
    if said.words.is_empty() && said.numbers.is_empty() {
        return None;
    }
    let mut top: Option<(f32, usize, Range<usize>)> = None;
    for (i, (source, span, one)) in known.iter().enumerate() {
        // 一句话的依据可能跨着相邻两句。
        let next = known.get(i + 1).filter(|n| n.0 == *source);
        for pair in [None, next].into_iter().take(1 + usize::from(next.is_some())) {
            let score = score(said, one, pair.map(|n| &n.2));
            let end = pair.map_or(span.end, |n| n.1.end);
            if score >= ENOUGH && top.as_ref().is_none_or(|t| score > t.0 + 0.001) {
                top = Some((score, *source, span.start..end));
            }
        }
    }
    top.map(|(_, source, span)| (source, span))
}

fn score(said: &Terms, one: &Terms, two: Option<&Terms>) -> f32 {
    let has = |pick: fn(&Terms) -> &std::collections::BTreeSet<String>, w: &String| {
        pick(one).contains(w) || two.is_some_and(|t| pick(t).contains(w))
    };
    // 数字必须都对得上，正反必须一致。这两样错了，话再像也不算有依据。
    if !said.numbers.iter().all(|n| has(|t| &t.numbers, n)) {
        return 0.0;
    }
    let known: Vec<&Clause> = one.clauses.iter().chain(two.iter().flat_map(|t| &t.clauses)).collect();
    if said.clauses.iter().any(|c| contradicts(c, &known)) {
        return 0.0;
    }
    if said.words.is_empty() {
        return 1.0;
    }
    let shared = said.words.iter().filter(|w| has(|t| &t.words, w)).count();
    shared as f32 / said.words.len() as f32
}

/// 说的是同一件事，却一个肯定一个否定。
fn contradicts(said: &Clause, known: &[&Clause]) -> bool {
    let shared = |k: &Clause| said.words.intersection(&k.words).count();
    let closest = known.iter().max_by_key(|k| shared(k));
    closest.is_some_and(|k| shared(k) * 5 >= said.words.len() * 2 && shared(k) > 0 && k.negative != said.negative)
}

/// 去掉客气话以后什么都不剩才算。“谢谢，明天给你退款”里有一句承诺，不能放过。
fn courteous(said: &str) -> bool {
    let mut rest = said.to_lowercase();
    for word in COURTESY {
        rest = rest.replace(word, " ");
    }
    let left = terms(&rest);
    rest.len() < said.len() && left.numbers.is_empty() && left.words.iter().all(|w| w.is_ascii() && w.len() <= 3)
}
