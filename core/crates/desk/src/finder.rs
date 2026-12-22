use std::collections::HashMap;

use serde::{Deserialize, Serialize};

use crate::terms::{Terms, terms};

/// 小规模的查找，给帮助中心用：几百篇文章全放内存里，不落盘，重启就重建。一种语言
/// 建一份，中文的问题不去英文文章里找。
///
/// 自己的整个文档库用 `markio-index`；对外的那一半机器上只有公开的文章，不需要
/// 再摆一个数据库文件。
#[derive(Default)]
pub struct Finder {
    /// 每个词出现在哪几段里，标题里的更重。
    places: HashMap<String, Vec<(u32, f32)>>,
    lengths: Vec<f32>,
    average: f32,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Found {
    /// 第几段。
    pub passage: usize,
    pub score: f32,
    /// 问题里要紧的词，这一段里有几成。
    pub cover: f32,
}

/// 找到的东西能不能当答案。
///
/// 按字面找，问法和写法差得远时覆盖率就低，所以中间留一档：可能有关，摆出来让人
/// 自己看，不说“这就是答案”，也不说“没写过”。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Match {
    Clear,
    Maybe,
    Nothing,
}

impl Match {
    pub fn of(found: &[Found]) -> Self {
        match found.iter().map(|f| f.cover).fold(0.0, f32::max) {
            c if c >= 0.45 => Match::Clear,
            c if c > 0.0 => Match::Maybe,
            _ => Match::Nothing,
        }
    }
}

impl Finder {
    /// 每一段给出 `[文章标题, 小节标题, 正文]`。
    pub fn build<'a>(passages: impl IntoIterator<Item = [&'a str; 3]>) -> Self {
        let mut all = Self::default();
        for (i, [title, section, text]) in passages.into_iter().enumerate() {
            let mut weights: HashMap<String, f32> = HashMap::new();
            for (part, weight) in [(text, 1.0), (section, 1.2), (title, 1.6)] {
                for word in words(&terms(part)) {
                    *weights.entry(word).or_default() += weight;
                }
            }
            all.lengths.push(weights.len() as f32);
            let at = u32::try_from(i).unwrap_or(u32::MAX);
            weights.into_iter().for_each(|(word, weight)| all.places.entry(word).or_default().push((at, weight)));
        }
        all.average = all.lengths.iter().sum::<f32>() / (all.lengths.len() as f32).max(1.0);
        all
    }

    pub fn find(&self, question: &str, most: usize) -> Vec<Found> {
        let asked = words(&terms(question));
        let total: f32 = asked.iter().map(|w| self.rarity(w)).sum();
        let mut sums: HashMap<u32, (f32, f32)> = HashMap::new();
        for word in &asked {
            let rare = self.rarity(word);
            for (at, weight) in self.places.get(word).into_iter().flatten() {
                let long = self.lengths[*at as usize] / self.average;
                let sum = sums.entry(*at).or_default();
                sum.0 += rare * weight * 2.2 / (weight + 1.2 * (0.4 + 0.6 * long));
                sum.1 += rare;
            }
        }
        let mut found: Vec<Found> = sums
            .into_iter()
            .map(|(at, (score, seen))| Found { passage: at as usize, score, cover: seen / total })
            .collect();
        found.sort_by(|a, b| b.score.total_cmp(&a.score).then(a.passage.cmp(&b.passage)));
        found.truncate(most);
        found
    }

    /// 越少见的词越说明问题。哪里都没有的词最少见，正说明没写过。
    fn rarity(&self, word: &str) -> f32 {
        let (all, here) = (self.lengths.len() as f32, self.places.get(word).map_or(0, Vec::len) as f32);
        (1.0 + (all - here + 0.5) / (here + 0.5)).ln()
    }
}

fn words(terms: &Terms) -> Vec<String> {
    terms.words.iter().chain(&terms.numbers).cloned().collect()
}
