use std::ops::Range;

use crate::sentences::sentences;
use crate::terms::terms;

/// 一份草稿最多摘这么多句，再多访客也不看。
const MOST: usize = 5;
/// 一份材料不超过这么多句时整段都要，只摘一句常常没头没尾。
const WHOLE: usize = 3;

/// 不用模型的草稿：从材料里挑出和问题最相关的原句，一个字不改。
///
/// `sources` 是搜索给出的材料，最相关的在前。返回第几份材料的哪一句，按材料的顺序
/// 排好。一份都不相关时返回空的，界面就直说“没有写过”。
pub fn draft(question: &str, sources: &[&str]) -> Vec<(usize, Range<usize>)> {
    let asked = terms(question);
    let wanted = asked.words.len() + asked.numbers.len();
    if wanted == 0 {
        return vec![];
    }
    let overlap = |text: &str| {
        let said = terms(text);
        asked.words.intersection(&said.words).count() + asked.numbers.intersection(&said.numbers).count()
    };
    let scores: Vec<usize> = sources.iter().map(|text| overlap(text)).collect();
    let best = scores.iter().copied().max().unwrap_or(0);
    let mut picked = vec![];
    for (i, text) in sources.iter().enumerate() {
        // 只沾到一点边的材料不用，免得答非所问。
        if scores[i] == 0 || scores[i] * 5 < best * 2 {
            continue;
        }
        let all = sentences(text);
        let from = (0..all.len()).rev().max_by_key(|k| overlap(&text[all[*k].clone()])).unwrap_or(0);
        let part = if all.len() <= WHOLE { &all[..] } else { &all[from..(from + 2).min(all.len())] };
        picked.extend(part.iter().map(|span| (i, span.clone())));
    }
    picked.truncate(MOST);
    picked
}
