use std::ops::Range;

const ENDS: &[char] = &['。', '！', '？', '!', '?', '…', '；', ';'];
/// 跟在句号后面、仍然属于这一句的。
const CLOSERS: &[char] = &['”', '’', '」', '』', '）', ')', '】', ']', '》', '"', '\''];
/// 后面带点但不是一句结束的英文缩写。
const SHORT: &[&str] = &["e.g", "i.e", "etc", "vs", "mr", "mrs", "ms", "dr", "no", "st", "inc", "ltd", "approx"];

/// 把一段话切成句子，返回每一句在原文里的字节范围，不含前后空白。
pub fn sentences(text: &str) -> Vec<Range<usize>> {
    let chars: Vec<(usize, char)> = text.char_indices().collect();
    let mut found = vec![];
    let (mut start, mut i) = (0, 0);
    while i < chars.len() {
        let (at, c) = chars[i];
        i += 1;
        if c == '\n' {
            push(text, start..at, &mut found);
            start = at + 1;
            continue;
        }
        if !(ENDS.contains(&c) || (c == '.' && ends_here(text, &chars, i - 1))) {
            continue;
        }
        while chars.get(i).is_some_and(|(_, n)| ENDS.contains(n) || CLOSERS.contains(n) || *n == '.') {
            i += 1;
        }
        let end = chars.get(i).map_or(text.len(), |(at, _)| *at);
        push(text, start..end, &mut found);
        start = end;
    }
    push(text, start..text.len(), &mut found);
    found
}

/// 英文句点后面要有空白或者到头了，前面不能是缩写。`1.5`、`a.md` 都不算。
fn ends_here(text: &str, chars: &[(usize, char)], dot: usize) -> bool {
    let next = chars.get(dot + 1).map(|(_, c)| *c);
    if next.is_some_and(|c| !c.is_whitespace() && !CLOSERS.contains(&c)) {
        return false;
    }
    let before = &text[..chars[dot].0];
    let word = before.rsplit(|c: char| c.is_whitespace() || c == '(').next().unwrap_or_default();
    let initial = word.len() == 1 && word.chars().all(|c| c.is_ascii_uppercase());
    !initial && !SHORT.contains(&word.to_lowercase().as_str())
}

fn push(text: &str, range: Range<usize>, found: &mut Vec<Range<usize>>) {
    let part = &text[range.clone()];
    let start = range.start + (part.len() - part.trim_start().len());
    let end = start + part.trim().len();
    if part.chars().any(char::is_alphanumeric) {
        found.push(start..end);
    } else if let Some(last) = found.last_mut()
        && start < end
    {
        // 只剩标点的零头并进上一句。
        last.end = end;
    }
}
