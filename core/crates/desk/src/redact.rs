use std::sync::LazyLock;

use regex_lite::Regex;
use serde::{Deserialize, Serialize};

/// 遮掉的是哪一种。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Private {
    Secret,
    Email,
    Phone,
    IdCard,
    BankCard,
}

impl Private {
    fn label(self) -> &'static str {
        match self {
            Private::Secret => "〔密钥〕",
            Private::Email => "〔邮箱〕",
            Private::Phone => "〔手机号〕",
            Private::IdCard => "〔证件号〕",
            Private::BankCard => "〔卡号〕",
        }
    }
}

/// 宁可多遮，不可漏掉：发给模型之前、把访客原话写进文章草稿之前都要过一遍。
pub fn redact(text: &str) -> (String, Vec<Private>) {
    let mut out = text.to_owned();
    let mut found = vec![];
    for rule in RULES.iter() {
        out = rule.apply(&out, &mut found);
    }
    found.sort_unstable();
    found.dedup();
    (out, found)
}

struct Rule {
    kind: Private,
    pattern: Regex,
    /// 只遮第几个括号里的内容，前面的“密码：”留着，看得出这里原来有什么。
    group: usize,
    really: fn(&str) -> bool,
}

impl Rule {
    fn apply(&self, text: &str, found: &mut Vec<Private>) -> String {
        let mut out = String::with_capacity(text.len());
        let mut done = 0;
        for hit in self.pattern.captures_iter(text) {
            let Some(part) = hit.get(self.group) else { continue };
            // 前后还连着数字的，是更长的一串里的一段，不是这种号码。
            let edge = |c: Option<char>| {
                self.group == 0 && self.kind != Private::Secret && c.is_some_and(|c| c.is_ascii_digit())
            };
            let apart = !edge(text[..part.start()].chars().next_back()) && !edge(text[part.end()..].chars().next());
            if part.start() < done || !apart || !(self.really)(part.as_str()) {
                continue;
            }
            out.push_str(&text[done..part.start()]);
            out.push_str(self.kind.label());
            done = part.end();
            found.push(self.kind);
        }
        out.push_str(&text[done..]);
        out
    }
}

type Row = (Private, &'static str, usize, fn(&str) -> bool);

static RULES: LazyLock<Vec<Rule>> = LazyLock::new(|| {
    let always: fn(&str) -> bool = |_| true;
    let table: [Row; 9] = [
        (
            Private::Secret,
            r"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)",
            0,
            always,
        ),
        (
            Private::Secret,
            r"\b(?:sk|pk|rk|ghp|gho|ghs|glpat|xox[abprs]|mk|AKIA|ASIA|AIza)[-_]?[A-Za-z0-9_\-]{12,}",
            0,
            always,
        ),
        (Private::Secret, r"\beyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]*", 0, always),
        (Private::Secret, r"[a-zA-Z][a-zA-Z0-9+.\-]*://[^\s/@:]+:([^\s/@]+)@", 1, always),
        (
            Private::Secret,
            r#"(?i)(?:密码|口令|密钥|令牌|验证码|password|passwd|pwd|secret|token|api[_ -]?key|access[_ -]?key)\s*(?:是|为|[:：=])\s*["'“]?([!#-&(-+\--:<-~]{3,})"#,
            1,
            always,
        ),
        (Private::Email, r"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+", 0, always),
        (Private::IdCard, r"\d{17}[\dXx]", 0, id_card),
        (Private::Phone, r"(?:\+?86[ -]?)?1[3-9]\d[ -]?\d{4}[ -]?\d{4}", 0, always),
        (Private::BankCard, r"\d(?:[ -]?\d){12,18}", 0, luhn),
    ];
    let rule =
        |(kind, pattern, group, really)| Regex::new(pattern).ok().map(|pattern| Rule { kind, pattern, group, really });
    table.into_iter().filter_map(rule).collect()
});

/// 身份证最后一位是校验码，对不上的只是碰巧十八位数。
fn id_card(text: &str) -> bool {
    const WEIGHT: [u32; 17] = [7, 9, 10, 5, 8, 4, 2, 1, 6, 3, 7, 9, 10, 5, 8, 4, 2];
    let digits: Vec<u32> =
        text.chars().filter_map(|c| if c.eq_ignore_ascii_case(&'x') { Some(10) } else { c.to_digit(10) }).collect();
    let sum: u32 = digits.iter().zip(WEIGHT).map(|(d, w)| d * w).sum();
    digits.last() == Some(&((12 - sum % 11) % 11))
}

fn luhn(text: &str) -> bool {
    let digits: Vec<u32> = text.chars().filter_map(|c| c.to_digit(10)).collect();
    let sum: u32 =
        digits.iter().rev().enumerate().map(|(i, d)| if i % 2 == 1 { (d * 2) / 10 + (d * 2) % 10 } else { *d }).sum();
    (13..=19).contains(&digits.len()) && sum.is_multiple_of(10) && digits.iter().any(|d| *d != digits[0])
}
