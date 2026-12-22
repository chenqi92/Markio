//! 把一句话拆成可以比较的小块：汉字取相邻两个字，西文取整个词，数字单独拿出来。

use std::collections::BTreeSet;

#[derive(Debug, Default, Clone, PartialEq, Eq)]
pub struct Terms {
    pub words: BTreeSet<String>,
    /// 数字连同它的单位，“15 分钟”和“15 篇”不是一回事。
    pub numbers: BTreeSet<String>,
    /// 逗号隔开的每一小截。一句里常常一半肯定一半否定，正反要分开比。
    pub clauses: Vec<Clause>,
}

#[derive(Debug, Default, Clone, PartialEq, Eq)]
pub struct Clause {
    pub words: BTreeSet<String>,
    pub negative: bool,
}

/// 只说明这是一句问话，不说明问的是什么。先长后短，去掉时才不会剩半截。
const ASKING: &[&str] = &[
    "能不能够",
    "可不可以",
    "请问一下",
    "是不是",
    "能不能",
    "会不会",
    "有没有",
    "要不要",
    "为什么",
    "怎么样",
    "怎么办",
    "什么时候",
    "请问",
    "你好",
    "您好",
    "怎么",
    "如何",
    "怎样",
    "可以",
    "可否",
    "能否",
    "是否",
    "为何",
    "什么",
    "哪里",
    "哪儿",
    "多久",
    "多少",
    "谢谢",
    "麻烦",
    "一下",
    "这个",
    "那个",
    "我想",
    "想要",
    "想问",
    "how do i",
    "how to",
    "can i",
    "is there",
    "does it",
    "please",
];
/// 到处都有的虚字，带着它的两字组没有意义。
const EMPTY: &str =
    "的了是在和与就都也还又很把被让给到吗呢吧啊呀么之其而且或但则因所以于这那我你他她它们个会能要有没不";
const NEGATIVE: &[&str] =
    &["不", "没", "无法", "未", "别", "勿", "禁止", " not ", "n't ", " no ", " never ", " without ", " cannot "];
/// 带着否定的字、说的却不是否定。
const NOT_NEGATIVE: &[&str] = &[
    "不同",
    "不过",
    "不仅",
    "不但",
    "不管",
    "差不多",
    "不断",
    "没错",
    "要不",
    "不久",
    "不少",
    "不会丢",
    "未来",
    "分别",
    "特别",
    "级别",
    "类别",
    "区别",
    "识别",
    "别的",
    "别人",
    "不妨",
];

pub fn terms(text: &str) -> Terms {
    let plain = fold(text);
    let chars: Vec<char> = plain.chars().collect();
    let digit = |i: Option<usize>| i.and_then(|i| chars.get(i)).is_some_and(char::is_ascii_digit);
    // `1,000` 里的逗号不隔开分句。
    let inside = |i: usize| chars[i] == ',' && digit(i.checked_sub(1)) && digit(Some(i + 1));
    let plain: String = chars.iter().enumerate().filter(|(i, _)| !inside(*i)).map(|(_, c)| c).collect();
    let mut found = Terms::default();
    for part in plain.split([',', '、', ';', ':', '。', '!', '?', '(', ')', '\n']) {
        let clause = clause(part, &mut found.numbers);
        found.words.extend(clause.words.iter().cloned());
        if !clause.words.is_empty() {
            found.clauses.push(clause);
        }
    }
    found
}

fn clause(text: &str, numbers: &mut BTreeSet<String>) -> Clause {
    let mut plain = text.to_owned();
    let mut signs = format!(" {plain} ");
    for word in NOT_NEGATIVE.iter().chain(&["能不能", "是不是", "会不会", "有没有", "可不可以", "要不要"])
    {
        signs = signs.replace(word, " ");
    }
    let negative = NEGATIVE.iter().any(|w| signs.contains(w));
    for word in ASKING {
        plain = plain.replace(word, " ");
    }
    let mut words = BTreeSet::new();
    let chars: Vec<char> = plain.chars().collect();
    let mut i = 0;
    while i < chars.len() {
        let kind = Kind::of(chars[i]);
        let end =
            (i..chars.len()).find(|k| Kind::of(chars[*k]) != kind && !joins(&chars, *k, kind)).unwrap_or(chars.len());
        match kind {
            Kind::Han => {
                for pair in chars[i..end].windows(2) {
                    if !pair.iter().any(|c| EMPTY.contains(*c)) {
                        words.insert(pair.iter().collect());
                    }
                }
                if end - i == 1 && !EMPTY.contains(chars[i]) {
                    words.insert(chars[i].to_string());
                }
            }
            Kind::Letter => drop(words.insert(stem(&chars[i..end].iter().collect::<String>()))),
            Kind::Digit => {
                let number: String = chars[i..end].iter().collect();
                numbers.insert(number + &unit(&chars[end..]));
            }
            Kind::Other => {}
        }
        i = end;
    }
    Clause { words, negative }
}

#[derive(PartialEq, Clone, Copy)]
enum Kind {
    Han,
    Letter,
    Digit,
    Other,
}

impl Kind {
    fn of(c: char) -> Self {
        match c {
            '0'..='9' => Kind::Digit,
            '\u{3400}'..='\u{9fff}' | '\u{f900}'..='\u{faff}' | '\u{20000}'..='\u{3ffff}' => Kind::Han,
            '\u{3040}'..='\u{30ff}' | '\u{ac00}'..='\u{d7af}' => Kind::Han,
            c if c.is_alphanumeric() => Kind::Letter,
            _ => Kind::Other,
        }
    }
}

/// 小数点、版本号里的点，连字符连着的词，算在一起。
fn joins(chars: &[char], at: usize, kind: Kind) -> bool {
    let next = chars.get(at + 1).map(|c| Kind::of(*c));
    match kind {
        Kind::Digit => chars[at] == '.' && next == Some(Kind::Digit),
        Kind::Letter => Kind::of(chars[at]) == Kind::Digit || (chars[at] == '-' && next == Some(Kind::Letter)),
        _ => false,
    }
}

/// 全角变半角，大写变小写，常见的中文数字单位不动。
fn fold(text: &str) -> String {
    text.chars()
        .map(|c| match c {
            '\u{ff01}'..='\u{ff5e}' => char::from_u32(u32::from(c) - 0xfee0).unwrap_or(c),
            '\u{3000}' => ' ',
            c => c,
        })
        .flat_map(char::to_lowercase)
        .collect()
}

/// 数字后面的单位：一两个汉字，或者一个西文词，或者百分号、度。
fn unit(rest: &[char]) -> String {
    let rest = if rest.first() == Some(&' ') { &rest[1..] } else { rest };
    match rest.first().map(|c| (Kind::of(*c), *c)) {
        Some((Kind::Han, first)) => match (first, rest.get(1)) {
            ('分', Some('钟')) | ('小', Some('时')) | ('个', Some('月')) => rest[..2].iter().collect(),
            _ => first.to_string(),
        },
        Some((Kind::Letter, _)) => rest.iter().take_while(|c| Kind::of(**c) == Kind::Letter).collect(),
        Some((_, sign @ ('%' | '℃' | '°'))) => sign.to_string(),
        _ => String::new(),
    }
}

/// 英文单复数当一个词。
fn stem(word: &str) -> String {
    match word.strip_suffix('s') {
        Some(short) if short.len() > 2 && !short.ends_with('s') && word.is_ascii() => short.to_owned(),
        _ => word.to_owned(),
    }
}
