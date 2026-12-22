//! 字节位置换成 UTF-16 位置。

use crate::chars::floor_boundary;

const STEP: usize = 256;

/// 每隔一小段记一次，换算一次最多数这么远。整篇只有一行也不会越来越慢。
pub(super) struct Units<'a> {
    text: &'a str,
    marks: Vec<u32>,
}

impl<'a> Units<'a> {
    pub fn new(text: &'a str) -> Self {
        let mut marks = Vec::with_capacity(text.len() / STEP + 1);
        let (mut from, mut passed) = (0, 0);
        for at in (0..=text.len()).step_by(STEP) {
            let at = floor_boundary(text, at);
            passed += count(&text[from..at]);
            marks.push(passed);
            from = at;
        }
        Self { text, marks }
    }

    /// `at` 要落在字的边界上。
    pub fn at(&self, at: usize) -> u32 {
        let near = at / STEP;
        let from = floor_boundary(self.text, near * STEP);
        self.marks[near] + count(&self.text[from..at])
    }
}

fn count(text: &str) -> u32 {
    text.chars().map(|c| if c.len_utf16() == 2 { 2 } else { 1 }).sum()
}
