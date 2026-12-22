//! 汉字、标点这些分类，解析、标签、折行都用同一套。

use unicode_normalization::UnicodeNormalization;

/// 汉字、假名、注音。写的时候词和词之间不加空格。
pub(crate) fn is_han_or_kana(c: char) -> bool {
    matches!(c,
        '\u{3005}'..='\u{3007}' | '\u{3021}'..='\u{3029}' | '\u{3040}'..='\u{30FF}' | '\u{3100}'..='\u{312F}'
        | '\u{31A0}'..='\u{31BF}' | '\u{31F0}'..='\u{31FF}' | '\u{3400}'..='\u{4DBF}' | '\u{4E00}'..='\u{9FFF}'
        | '\u{F900}'..='\u{FAFF}' | '\u{FF66}'..='\u{FF9F}' | '\u{20000}'..='\u{3FFFD}')
}

pub(crate) fn is_hangul(c: char) -> bool {
    matches!(c, '\u{1100}'..='\u{11FF}' | '\u{3130}'..='\u{318F}' | '\u{AC00}'..='\u{D7AF}')
}

/// 中文标点，含全角符号和排版用的引号、破折号、省略号。
pub(crate) fn is_cjk_punctuation(c: char) -> bool {
    matches!(c,
        '\u{3000}'..='\u{3004}' | '\u{3008}'..='\u{3020}' | '\u{302A}'..='\u{303F}'
        | '\u{FF01}'..='\u{FF0F}' | '\u{FF1A}'..='\u{FF20}' | '\u{FF3B}'..='\u{FF40}' | '\u{FF5B}'..='\u{FF65}'
        | '\u{FFE0}'..='\u{FFE6}' | '\u{FE30}'..='\u{FE4F}'
        | '\u{2014}' | '\u{2018}'..='\u{201F}' | '\u{2026}')
}

/// 两行接起来时中间不该有空格的字。韩文按词分写，不算。
pub(crate) fn joins_without_space(c: char) -> bool {
    is_han_or_kana(c) || is_cjk_punctuation(c)
}

/// 比较名字用的写法：合并重音，再统一成小写。和 `RelPath::folded_key` 一致。
pub(crate) fn fold(text: &str) -> String {
    text.nfc().flat_map(char::to_lowercase).collect()
}

/// 不大于 `at` 的最近一个字边界。
pub(crate) fn floor_boundary(text: &str, at: usize) -> usize {
    let mut at = at.min(text.len());
    while !text.is_char_boundary(at) {
        at -= 1;
    }
    at
}

#[cfg(test)]
mod tests {
    use super::*;
    use markio_base::RelPath;

    #[test]
    fn 中文标点和汉字分得开() {
        for c in "，。、；：？！（）【】《》“”‘’…—「」～".chars() {
            assert!(is_cjk_punctuation(c) && !is_han_or_kana(c), "{c}");
        }
        for c in "茶々〇ひカ𠮷".chars() {
            assert!(is_han_or_kana(c) && !is_cjk_punctuation(c), "{c}");
        }
        assert!(is_hangul('차') && !joins_without_space('차') && !joins_without_space('a'));
    }

    #[test]
    fn 折叠规则和路径的键一致() {
        for name in ["Cafe\u{301}.MD", "茶.Md", "İstanbul.md"] {
            assert_eq!(fold(name), RelPath::parse(name).unwrap().folded_key().as_str());
        }
    }

    #[test]
    fn 退到字边界() {
        assert_eq!((floor_boundary("茶a", 2), floor_boundary("茶a", 3), floor_boundary("茶a", 9)), (0, 3, 4));
    }
}
