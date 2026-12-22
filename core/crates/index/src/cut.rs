//! 把文字切成索引里的词。写入、查询、高亮用的是同一套切法，结果才对得上。
//!
//! 汉字之间没有空格，切成重叠的两字组，一段的最后一个字再单独算一个词：“中文检索”是
//! 中文、文检、检索、索。查两个字以上时，连着的两字组正好拼出原来的字，不会多也不会少；
//! 查单个字时找以它开头的词，有了结尾那个单字，一段末尾的字也找得到。
//!
//! 英文和数字按词切。比较之前先折叠：不分大小写、全角半角、有没有重音。
//!
//! 改了切法，要把 [`LAYOUT`](crate::store::LAYOUT) 加一，旧的索引才会重建。

use std::ops::Range;

use markio_doc::Span;
use unicode_normalization::UnicodeNormalization;
use unicode_normalization::char::is_combining_mark;

/// 再长的词也只认前面这么多个字。粘进来的密钥、编码过的图片会连成几万个字母，整个存下来
/// 没有用处。
const LONGEST: usize = 64;

/// 切好的一段文字。
pub(crate) struct Cut {
    letters: Vec<Letter>,
    runs: Vec<Run>,
}

/// 折叠以后的一个字，和它在原来那段文字里的位置。
struct Letter {
    c: char,
    span: Span,
}

/// 连在一起的同一类文字，记的是 `letters` 的下标。
#[derive(Debug, Clone)]
pub(crate) struct Run {
    pub script: Script,
    pub range: Range<usize>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Script {
    /// 词和词之间不打空格的：汉字、假名、韩文、泰文这些。
    Dense,
    /// 按词分写的字母和数字。
    Spaced,
}

impl Run {
    /// 这一段切成哪几个词。
    pub fn words(&self) -> impl Iterator<Item = Range<usize>> + use<> {
        let Range { start, end } = self.range;
        let (step, longest) = match self.script {
            Script::Dense => (1, 2),
            Script::Spaced => (end - start, LONGEST),
        };
        (start..end).step_by(step).map(move |at| at..end.min(at + longest))
    }

    pub fn len(&self) -> usize {
        self.range.len()
    }
}

impl Cut {
    pub fn of(text: &str) -> Self {
        let mut cut = Self { letters: Vec::with_capacity(text.len() / 3), runs: Vec::new() };
        let mut last = None;
        each_folded(text, |c, span| {
            let script = script(c);
            if let Some(script) = script {
                let at = cut.letters.len();
                match cut.runs.last_mut().filter(|_| last == Some(script)) {
                    Some(run) => run.range.end = at + 1,
                    None => cut.runs.push(Run { script, range: at..at + 1 }),
                }
                cut.letters.push(Letter { c, span });
            }
            last = script;
        });
        cut
    }

    pub fn runs(&self) -> &[Run] {
        &self.runs
    }

    /// 按出现顺序的每个词。
    pub fn words(&self) -> impl Iterator<Item = Range<usize>> + '_ {
        self.runs.iter().flat_map(Run::words)
    }

    /// 折叠以后的字。
    pub fn letters(&self, range: Range<usize>) -> impl ExactSizeIterator<Item = char> + '_ {
        self.letters[range].iter().map(|letter| letter.c)
    }

    pub fn has(&self, wanted: char) -> bool {
        self.letters.iter().any(|letter| letter.c == wanted)
    }

    /// 这几个字在原来那段文字里的位置。
    pub fn span(&self, range: Range<usize>) -> Span {
        let letters = &self.letters[range];
        let start = letters.first().map_or(0, |letter| letter.span.start);
        Span::new(start, letters.last().map_or(start, |letter| letter.span.end))
    }

    /// 写成全文索引要的样子：词和词用空格隔开。`mark` 加在每个词前面，用来把另一类词分开存。
    pub fn write(&self, mark: Option<char>, out: &mut String) {
        for word in self.words() {
            out.extend(mark);
            out.extend(self.letters(word));
            out.push(' ');
        }
    }
}

/// 折叠成比较用的样子，标点保留。
pub(crate) fn fold(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    each_folded(text, |c, _| out.push(c));
    out
}

/// 逐个给出折叠以后的字，和它来自原文哪一段。看不见的字符直接略过，从网页上粘来的文字里
/// 常常夹着，不能让它们把一个词隔成两半。
fn each_folded(text: &str, mut take: impl FnMut(char, Span)) {
    let mut chars = text.char_indices().peekable();
    while let Some((start, c)) = chars.next() {
        let mut end = start + c.len_utf8();
        let alone = end;
        while let Some((at, mark)) = chars.next_if(|&(_, next)| sticks(next)) {
            end = at + mark.len_utf8();
        }
        let span = Span::new(start, end);
        if end == alone && is_plain(c) {
            take(c.to_ascii_lowercase(), span);
            continue;
        }
        let visible = text[start..end].chars().filter(|&c| !is_invisible(c));
        let folded = visible.nfkd().flat_map(char::to_lowercase).filter(|&c| !is_accent(c)).nfc();
        for c in folded {
            match without_accent(c) {
                Some(letters) => letters.chars().for_each(|c| take(c, span)),
                None => take(c, span),
            }
        }
    }
}

/// 折叠以后还是它自己的字，不用走一遍归一化。绝大多数文字都在这里。
fn is_plain(c: char) -> bool {
    c.is_ascii()
        || matches!(c, '\u{3041}'..='\u{3096}' | '\u{30A1}'..='\u{30FA}' | '\u{3400}'..='\u{4DBF}'
            | '\u{4E00}'..='\u{9FFF}' | '\u{AC00}'..='\u{D7A3}')
}

/// 跟在前一个字后面、合起来才是一个字的：附标，韩文拆开写的中声和终声，半角假名的浊点。
fn sticks(c: char) -> bool {
    !c.is_ascii() && (matches!(c, '\u{1160}'..='\u{11FF}' | '\u{FF9E}' | '\u{FF9F}') || is_combining_mark(c))
}

/// 拉丁、希腊、西里尔字母用的重音。假名的浊点、泰文的元音不在其中，去掉就成了别的字。
fn is_accent(c: char) -> bool {
    matches!(c, '\u{300}'..='\u{36F}' | '\u{1AB0}'..='\u{1AFF}' | '\u{1DC0}'..='\u{1DFF}' | '\u{20D0}'..='\u{20FF}')
}

/// 重音和字母连成一体、拆不开的几个。
fn without_accent(c: char) -> Option<&'static str> {
    Some(match c {
        'ß' => "ss",
        'æ' => "ae",
        'œ' => "oe",
        'ø' => "o",
        'đ' => "d",
        'ł' => "l",
        'ı' => "i",
        'ς' => "σ",
        _ => return None,
    })
}

/// 软连字符、零宽空格、方向标记、字形选择符。
fn is_invisible(c: char) -> bool {
    matches!(c, '\u{AD}' | '\u{200B}'..='\u{200F}' | '\u{202A}'..='\u{202E}' | '\u{2060}'..='\u{2064}'
        | '\u{FE00}'..='\u{FE0F}' | '\u{FEFF}')
}

/// 标点、空白、符号不属于任何一类，只起隔开的作用。
fn script(c: char) -> Option<Script> {
    match c {
        '0'..='9' | 'a'..='z' => Some(Script::Spaced),
        '\u{4E00}'..='\u{9FFF}' => Some(Script::Dense),
        c if c.is_ascii() || !(c.is_alphanumeric() || is_combining_mark(c)) => None,
        c if is_dense(c) => Some(Script::Dense),
        _ => Some(Script::Spaced),
    }
}

fn is_dense(c: char) -> bool {
    matches!(c,
        // 泰文、老挝文；缅甸文；韩文字母；高棉文。
        '\u{0E00}'..='\u{0EFF}' | '\u{1000}'..='\u{109F}' | '\u{1100}'..='\u{11FF}' | '\u{1780}'..='\u{17FF}'
        // 部首、假名、注音、韩文字母、汉字扩展。
        | '\u{2E80}'..='\u{4DBF}' | '\u{AC00}'..='\u{D7FF}' | '\u{F900}'..='\u{FAFF}' | '\u{20000}'..='\u{3FFFF}')
}

#[cfg(test)]
mod tests {
    use super::*;

    fn words(text: &str) -> Vec<String> {
        let cut = Cut::of(text);
        cut.words().map(|word| cut.letters(word).collect()).collect()
    }

    #[test]
    fn 汉字切成重叠的两字组_结尾留一个单字() {
        assert_eq!(words("中文检索"), ["中文", "文检", "检索", "索"]);
        assert_eq!(words("茶"), ["茶"]);
        assert_eq!(words("备份。方案"), ["备份", "份", "方案", "案"], "标点两边不连着");
        assert_eq!(words("𠮷野家"), ["𠮷野", "野家", "家"], "四个字节的字也算一个");
    }

    #[test]
    fn 英文数字按词切() {
        assert_eq!(words("iPhone15 的 docker-compose.yml"), ["iphone15", "的", "docker", "compose", "yml"]);
        assert_eq!(words("NAS备份v2"), ["nas", "备份", "份", "v2"]);
        assert_eq!(words("--- !? ，。“”"), Vec::<String>::new());
    }

    #[test]
    fn 大小写全角重音写法不同都一样() {
        for same in ["cafe", "Café", "CAFE\u{301}", "ＣＡＦＥ", "ｃａｆé"] {
            assert_eq!(words(same), ["cafe"], "{same}");
        }
        assert_eq!(words("Đà Nẵng Straße İstanbul Søren"), ["da", "nang", "strasse", "istanbul", "soren"]);
        assert_eq!(words("①②　㎏"), ["12", "kg"]);
        assert_eq!(words("Ёлка"), words("елка"));
        assert_eq!(fold("读书／Ａ：b"), "读书/a:b");
    }

    #[test]
    fn 假名的浊点不能去掉() {
        assert_eq!(words("ガム"), ["ガム", "ム"]);
        assert_eq!(words("ｶﾞﾑ"), words("ガム"), "半角假名");
        assert_eq!(words("カ\u{3099}ム"), words("ガム"), "拆开写的浊点");
        assert_ne!(words("カム"), words("ガム"));
    }

    #[test]
    fn 韩文拆开写和合起来一样() {
        let apart: String = "한글".nfd().collect();
        assert_eq!(words(&apart), ["한글", "글"]);
    }

    #[test]
    fn 看不见的字符不会隔断一个词() {
        assert_eq!(words("服\u{200B}务\u{FE0F}器"), ["服务", "务器", "器"]);
        assert_eq!(words("mark\u{AD}down\u{FEFF}"), ["markdown"]);
    }

    #[test]
    fn 兼容区的汉字按正常的字算() {
        assert_eq!(words("\u{2F45}案"), ["方案", "案"], "从 PDF 里复制出来常是这样的部首");
        assert_eq!(words("\u{F900}"), ["豈"]);
    }

    #[test]
    fn 位置指回原文() {
        let text = "看，Cafe\u{301}㎏茶经";
        let cut = Cut::of(text);
        let spans: Vec<_> = cut.words().map(|word| cut.span(word).of(text)).collect();
        assert_eq!(spans, ["看", "Cafe\u{301}㎏", "茶经", "经"], "一个字折叠成几个时，位置是整个字");
    }

    #[test]
    fn 太长的词只认开头() {
        let long = "a".repeat(5000);
        assert_eq!(words(&long), ["a".repeat(LONGEST)]);
        assert_eq!(words(&format!("{long} b")).len(), 2);
    }

    #[test]
    fn 私用区的字符切不出来() {
        assert!(words("\u{E000}\u{E001}\u{F8FF}").is_empty(), "索引拿它们当记号用");
    }
}
