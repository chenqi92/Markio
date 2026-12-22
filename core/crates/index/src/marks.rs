//! 标出命中的字，截出要显示的一小段。

use markio_doc::Span;
use unicode_segmentation::UnicodeSegmentation;

use crate::Snippet;
use crate::cut::Cut;
use crate::phrase::Phrase;

/// 截多宽。一个汉字算两格，在手机上大约是三四行。
const WIDTH: usize = 160;
/// 命中的地方前面最多留多宽。
const LEAD: usize = 40;

/// 要标出来的一处，和它是第几个词。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct Mark {
    pub span: Span,
    pub phrase: usize,
}

/// 每个词出现在哪些地方，按位置排好。整个对不上的拆开来找。
pub(crate) fn marks(text: &str, phrases: &[Phrase]) -> Vec<Mark> {
    let cut = Cut::of(text);
    let words: Vec<_> = cut.words().collect();
    let find = |wanted: &Phrase, phrase: usize| -> Vec<Mark> {
        wanted.find(&cut, &words).map(|found| Mark { span: cut.span(found), phrase }).collect()
    };
    let mut marks = Vec::new();
    for (at, phrase) in phrases.iter().enumerate() {
        let whole = find(phrase, at);
        let parts = if whole.is_empty() { phrase.parts() } else { Vec::new() };
        marks.extend(whole);
        marks.extend(parts.iter().flat_map(|part| find(part, at)));
    }
    marks.sort_by_key(|mark| (mark.span.start, mark.span.end));
    marks
}

/// 盖住同一处的、紧挨着的并成一个。
pub(crate) fn merged(marks: &[Mark]) -> Vec<Span> {
    let mut spans: Vec<Span> = Vec::new();
    for Mark { span, .. } in marks {
        match spans.last_mut() {
            Some(last) if span.start <= last.end => last.end = last.end.max(span.end),
            _ => spans.push(*span),
        }
    }
    spans
}

/// 截出词最全的一段。空白并成一个空格，前后截掉的地方补上省略号。
pub(crate) fn snippet(text: &str, marks: &[Mark]) -> Snippet {
    let start = fullest(text, marks).map_or(0, |at| lead(text, at));
    let mut out = Writer::new(start > 0);
    let mut spans = merged(marks).into_iter().peekable();
    for (at, letter) in text[start..].grapheme_indices(true).map(|(at, letter)| (start + at, letter)) {
        while spans.next_if(|span| span.end <= at).is_some() {}
        let span = spans.peek().filter(|span| span.start < at + letter.len());
        if !out.push(letter, span.map(|span| span.start)) {
            return out.cut(letter);
        }
    }
    out.done()
}

/// 从哪一处开始截，看得到的词最全。
fn fullest(text: &str, marks: &[Mark]) -> Option<usize> {
    let mut wide = 0;
    let mut starts = vec![0; marks.len()];
    for (at, pair) in marks.windows(2).enumerate() {
        wide += width(text.get(pair[0].span.start..pair[1].span.start).unwrap_or_default());
        starts[at + 1] = wide;
    }
    let (mut best, mut most, mut end) = (None, 0, 0);
    let mut seen = vec![0_usize; marks.iter().map(|mark| mark.phrase + 1).max().unwrap_or(0)];
    for (at, mark) in marks.iter().enumerate() {
        while end < marks.len() && starts[end] - starts[at] < WIDTH - LEAD {
            seen[marks[end].phrase] += 1;
            end += 1;
        }
        let distinct = seen.iter().filter(|count| **count > 0).count();
        if distinct > most {
            (best, most) = (Some(mark.span.start), distinct);
        }
        seen[mark.phrase] -= 1;
    }
    best
}

/// 命中的地方往前留一点，能从一句话的开头起最好，至少不从英文单词当中起。
fn lead(text: &str, at: usize) -> usize {
    let (mut word, mut sentence, mut wide) = (at, None, 0);
    let mut is_after_word = text[at..].starts_with(is_word);
    for (before, letter) in text[..at].grapheme_indices(true).rev() {
        let after = before + letter.len();
        wide += width(letter);
        if wide > LEAD {
            return sentence.unwrap_or(word);
        }
        let is_word = letter.starts_with(is_word);
        if !(is_word && is_after_word) {
            word = after;
        }
        if letter.starts_with(['。', '！', '？', '；', '!', '?', ';', '\n', '\r']) {
            sentence = Some(after);
        }
        is_after_word = is_word;
    }
    0
}

/// 边截边写，记着已经多宽、哪里要标。
struct Writer {
    text: String,
    marks: Vec<Span>,
    wide: usize,
    /// 有一段空白还没写。
    is_blank: bool,
    /// 上一个字标在原文的哪一处里。同一处的接着标，另一处的另起一个。
    open: Option<usize>,
}

impl Writer {
    fn new(is_cut: bool) -> Self {
        let text = if is_cut { CUT.to_owned() } else { String::new() };
        Self { text, marks: Vec::new(), wide: 0, is_blank: false, open: None }
    }

    /// 放不下了返回 `false`。
    fn push(&mut self, letter: &str, mark: Option<usize>) -> bool {
        if letter.chars().all(|c| c.is_whitespace() || c.is_control()) {
            self.is_blank = self.wide > 0;
            return true;
        }
        let wide = width(letter) + usize::from(self.is_blank);
        if self.wide + wide > WIDTH {
            return false;
        }
        self.wide += wide;
        if std::mem::take(&mut self.is_blank) {
            self.text.push(' ');
        }
        let start = self.text.len();
        self.text.push_str(letter);
        match self.marks.last_mut().filter(|_| mark == self.open) {
            Some(last) if mark.is_some() => last.end = self.text.len(),
            _ if mark.is_some() => self.marks.push(Span::new(start, self.text.len())),
            _ => {}
        }
        self.open = mark;
        true
    }

    /// 后面还有，停在 `next` 前面。英文单词只剩半个的不要，除非正好是要标的。
    fn cut(mut self, next: &str) -> Snippet {
        if !self.is_blank && next.starts_with(is_word) {
            let whole = self.text.trim_end_matches(is_word).trim_end().len();
            if whole > self.marks.last().map_or(CUT.len(), |mark| mark.end) {
                self.text.truncate(whole);
            }
        }
        self.text.push_str(CUT);
        self.done()
    }

    fn done(self) -> Snippet {
        Snippet { text: self.text, marks: self.marks }
    }
}

const CUT: &str = "…";
/// 从这里起的字大多占两格。
const WIDE: char = '\u{1100}';

fn width(text: &str) -> usize {
    text.chars().map(|c| if c < WIDE { 1 } else { 2 }).sum()
}

/// 按词分写的字。断在当中，剩下的半个看不出是什么词。
fn is_word(c: char) -> bool {
    c.is_alphanumeric() && c < WIDE
}
