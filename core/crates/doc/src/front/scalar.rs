//! 一个值的读和写。写出来的必须能被别的 YAML 工具读懂，也必须能被自己读回同样的值。

use crate::Value;

/// 值外面用的引号。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Quote {
    None,
    Single,
    Double,
}

/// 引号里的内容和它的长度（含两边引号）。没有在这段里结束时是 `None`。
pub(crate) fn unquote(source: &str) -> Option<(String, usize, Quote)> {
    match source.as_bytes().first()? {
        b'\'' => unquote_single(source).map(|(text, len)| (text, len, Quote::Single)),
        b'"' => unquote_double(source).map(|(text, len)| (text, len, Quote::Double)),
        _ => None,
    }
}

fn unquote_single(source: &str) -> Option<(String, usize)> {
    let bytes = source.as_bytes();
    let mut at = 1;
    loop {
        at += bytes.get(at..)?.iter().position(|&b| b == b'\'')?;
        if bytes.get(at + 1) != Some(&b'\'') {
            return Some((source[1..at].replace("''", "'"), at + 1));
        }
        at += 2;
    }
}

fn unquote_double(source: &str) -> Option<(String, usize)> {
    let mut out = String::new();
    let mut chars = source.char_indices().skip(1);
    while let Some((at, c)) = chars.next() {
        match c {
            '"' => return Some((out, at + 1)),
            '\\' => {
                let (_, escape) = chars.next()?;
                let digits = match escape {
                    'x' => 2,
                    'u' => 4,
                    'U' => 8,
                    _ => {
                        out.push(simple_escape(escape));
                        continue;
                    }
                };
                let hex: String = chars.by_ref().take(digits).map(|(_, c)| c).collect();
                out.push(u32::from_str_radix(&hex, 16).ok().and_then(char::from_u32)?);
            }
            _ => out.push(c),
        }
    }
    None
}

fn simple_escape(c: char) -> char {
    match c {
        'n' => '\n',
        't' => '\t',
        'r' => '\r',
        '0' => '\0',
        'e' => '\u{1B}',
        'a' => '\u{7}',
        'b' => '\u{8}',
        other => other,
    }
}

/// 不带引号的值是什么类型。
///
/// 数字只认写回去还是同一串字的：`1.10`、`007`、`1e3` 都当文字，否则版本号和
/// 编号一显示就变样。
pub(crate) fn typed(plain: &str) -> Value {
    match plain {
        "true" | "True" | "TRUE" => Value::Bool(true),
        "false" | "False" | "FALSE" => Value::Bool(false),
        "~" | "null" | "Null" | "NULL" => Value::Raw { raw: plain.to_owned() },
        _ => match number(plain) {
            Some(number) => Value::Number(number),
            None => Value::Text(plain.to_owned()),
        },
    }
}

fn number(plain: &str) -> Option<f64> {
    if !plain.bytes().all(|b| b.is_ascii_digit() || matches!(b, b'-' | b'.')) {
        return None;
    }
    plain.parse::<f64>().ok().filter(|n| n.is_finite() && n.to_string() == plain)
}

/// 写一段文字。能照原来的引号写就照着写，写不了才换。
pub(crate) fn write_text(text: &str, quote: Quote, in_list: bool) -> String {
    match quote {
        Quote::None if is_plain_safe(text, in_list) => text.to_owned(),
        Quote::Single if !text.chars().any(char::is_control) => format!("'{}'", text.replace('\'', "''")),
        _ => write_double(text),
    }
}

fn write_double(text: &str) -> String {
    let mut out = String::with_capacity(text.len() + 2);
    out.push('"');
    for c in text.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if c.is_control() || matches!(c, '\u{FEFF}' | '\u{2028}' | '\u{2029}') => {
                out.push_str(&format!("\\u{:04X}", u32::from(c)));
            }
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

/// 不加引号会不会被读成别的东西。`in_list` 是写在 `[…]` 里，多几个字符要避开。
fn is_plain_safe(text: &str, in_list: bool) -> bool {
    let Some(first) = text.chars().next() else { return false };
    let risky_start = "-?:,[]{}#&*!|>'\"%@`=".contains(first) || first.is_whitespace();
    let risky_inside = text.contains(": ")
        || text.contains(" #")
        || text.contains("\t#")
        || text.ends_with(':')
        || text.ends_with(char::is_whitespace)
        || text.chars().any(|c| c.is_control() || matches!(c, '\u{FEFF}' | '\u{2028}' | '\u{2029}'))
        || (in_list && text.contains([',', '[', ']', '{', '}']));
    // 看起来像布尔、空值、数字的文字要加引号，不然读回来就变类型了。
    let other_type = !matches!(typed(text), Value::Text(_))
        || matches!(text.to_ascii_lowercase().as_str(), "yes" | "no" | "on" | "off" | "y" | "n")
        || text.parse::<f64>().is_ok();
    !risky_start && !risky_inside && !other_type
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 引号里的内容() {
        assert_eq!(unquote("'it''s' x"), Some(("it's".into(), 7, Quote::Single)));
        let source = r#""a\"b\\\n\u8336\x41""#;
        assert_eq!(unquote(source), Some(("a\"b\\\n茶A".into(), source.len(), Quote::Double)));
        for open in ["'没完", "\"没完", "\"\\u12", "\"\\", "''' ", "plain", ""] {
            assert_eq!(unquote(open), None, "{open}");
        }
    }

    #[test]
    fn 类型认得准() {
        assert_eq!(typed("true"), Value::Bool(true));
        assert_eq!(typed("42"), Value::Number(42.0));
        assert_eq!(typed("-3.5"), Value::Number(-3.5));
        assert_eq!(typed("~"), Value::Raw { raw: "~".into() });
        for text in ["1.10", "007", "1e3", "2026-12-22", "+5", "1.", "12345678901234567890", "是", "yes", "-", "."] {
            assert_eq!(typed(text), Value::Text(text.into()), "{text}");
        }
    }

    #[test]
    fn 写出来都能原样读回() {
        let texts = [
            "茶经",
            "a: b",
            "a #b",
            "#茶",
            "- x",
            "true",
            "42",
            "1.10",
            "",
            " 空格",
            "it's",
            "\"引号\"",
            "a\nb",
            "a,b",
            "yes",
            "a:",
            "\u{1}",
            "C:\\x",
            "[x]",
            "https://a.com/x#y",
            "@me",
            "'",
            "''",
        ];
        for text in texts {
            for quote in [Quote::None, Quote::Single, Quote::Double] {
                let written = write_text(text, quote, true);
                let read = match unquote(&written) {
                    Some((read, len, _)) if len == written.len() => read,
                    Some(_) => panic!("{written} 没有读完"),
                    None => match typed(&written) {
                        Value::Text(read) => read,
                        other => panic!("{written} 读成了 {other:?}"),
                    },
                };
                assert_eq!(read, text, "{written}");
            }
        }
    }

    #[test]
    fn 尽量不加引号() {
        assert_eq!(write_text("茶经 第一章", Quote::None, false), "茶经 第一章");
        assert_eq!(write_text("a, b", Quote::None, false), "a, b");
        assert_eq!(write_text("a, b", Quote::None, true), "\"a, b\"");
        assert_eq!(write_text("it's", Quote::Single, false), "'it''s'");
        assert_eq!(write_text("a\nb", Quote::Single, false), "\"a\\nb\"");
    }
}
