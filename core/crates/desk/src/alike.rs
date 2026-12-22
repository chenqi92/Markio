use crate::terms::terms;

/// 两个问题有多像，0 到 1。
///
/// 只看说的是什么，“怎么”“能不能”“请问”不算。按字面比，不懂“迁移”和“导入”是一回事，
/// 所以只用来排在前面给人看；自动并到一起要用很高的门槛。
pub fn alike(a: &str, b: &str) -> f32 {
    let (a, b) = (terms(a), terms(b));
    let shared = a.words.intersection(&b.words).count() + a.numbers.intersection(&b.numbers).count();
    let (a, b) = (a.words.len() + a.numbers.len(), b.words.len() + b.numbers.len());
    if a == 0 || b == 0 {
        return 0.0;
    }
    // 长短差很多时，短的几乎都在长的里面也算像，但打个折。
    let (short, all) = (a.min(b) as f32, (a + b - shared) as f32);
    let shared = shared as f32;
    0.5 * shared / short + 0.5 * shared / all
}

/// 从已有的问题里找出最像的几个，像得多的排前面。
pub fn closest<'a, K>(question: &str, known: impl IntoIterator<Item = (K, &'a str)>, least: f32) -> Vec<(K, f32)> {
    let scored = known.into_iter().map(|(key, text)| (key, alike(question, text)));
    let mut found: Vec<_> = scored.filter(|(_, score)| *score >= least).collect();
    found.sort_by(|a, b| b.1.total_cmp(&a.1));
    found
}
