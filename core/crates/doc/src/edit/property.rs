//! 改属性。只动那一个字段，引号、列表的写法和换行符都照原来的样子。

use markio_base::{Error, Result};

use super::{Edit, apply};
use crate::front::scalar::{Quote, write_text};
use crate::front::{self, Entry, Front, Item, Shape};
use crate::{Span, Value};

/// 改一个字段，没有就加上；整篇没有属性时在最前面加一块。值没变就没有改动。
pub fn set_field(text: &str, key: &str, value: &Value) -> Result<Vec<Edit>> {
    let newline = newline_of(text);
    let front = front::parse(text);
    let edits = match front.as_ref().map(|front| (front, front.entry(key))) {
        Some((_, Some(entry))) if entry.value == *value => return Ok(Vec::new()),
        Some((front, Some(entry))) => change(text, &front.entries, entry, value, newline)?,
        Some((front, None)) => vec![Edit::insert(front.close, field(&front.entries, key, value, newline)? + newline)],
        None => {
            let field = field(&[], key, value, newline)?;
            let start = if text.starts_with('\u{FEFF}') { '\u{FEFF}'.len_utf8() } else { 0 };
            vec![Edit::insert(start, format!("---{newline}{field}{newline}---{newline}"))]
        }
    };
    verify(text, front.as_ref(), &edits, key, Some(value))?;
    Ok(edits)
}

/// 删一个字段，连同那几行。删完什么都不剩时，把整块属性也去掉。
pub fn remove_field(text: &str, key: &str) -> Result<Vec<Edit>> {
    let Some(front) = front::parse(text) else { return Ok(Vec::new()) };
    let (gone, kept): (Vec<_>, Vec<_>) = front.entries.iter().partition(|entry| entry.key == key);
    if gone.is_empty() {
        return Ok(Vec::new());
    }
    if kept.is_empty() && !front.has_other_lines {
        let whole = vec![Edit::new(Span::new(front.span.start, front.body), "")];
        // 正文本身以 `---` 开头时，去掉整块会让正文变成属性，那就留一块空的。
        if verify(text, Some(&front), &whole, key, None).is_ok() {
            return Ok(whole);
        }
    }
    let edits: Vec<_> = gone.iter().map(|entry| Edit::new(entry.lines, "")).collect();
    verify(text, Some(&front), &edits, key, None)?;
    Ok(edits)
}

/// 改完再读一遍：这个字段得是要的值，别的字段和正文不能变。
///
/// 写得进去不等于读得回来，例如带换行的 `Raw` 可能把后面的字段也吞掉。
fn verify(text: &str, before: Option<&Front>, edits: &[Edit], key: &str, value: Option<&Value>) -> Result<()> {
    let changed = apply(text, edits)?;
    let after = front::parse(&changed);
    let others = |front: Option<&Front>| -> Vec<(String, Value)> {
        let entries = front.into_iter().flat_map(|front| &front.entries);
        entries.filter(|entry| entry.key != key).map(|entry| (entry.key.clone(), entry.value.clone())).collect()
    };
    let body = |text: &str, front: Option<&Front>| {
        let start = if text.starts_with('\u{FEFF}') { '\u{FEFF}'.len_utf8() } else { 0 };
        text[front.map_or(start, |front| front.body)..].to_owned()
    };
    let read = after.as_ref().and_then(|front| front.entry(key)).map(|entry| &entry.value);
    let good = read == value
        && others(after.as_ref()) == others(before)
        && body(&changed, after.as_ref()) == body(text, before);
    if good { Ok(()) } else { Err(Error::invalid("这样改以后属性就读不对了，请直接改原文")) }
}

/// 整篇用的换行符，以第一处为准。
fn newline_of(text: &str) -> &'static str {
    match text.find('\n') {
        Some(at) if text[..at].ends_with('\r') => "\r\n",
        _ => "\n",
    }
}

/// 新加的一行（列表可能是几行），不含最后的换行。
fn field(entries: &[Entry], key: &str, value: &Value, newline: &str) -> Result<String> {
    if key.trim().is_empty() || key.chars().any(char::is_control) {
        return Err(Error::invalid("属性的名字不能是空的，也不能有换行"));
    }
    let quote = if key.contains(':') { Quote::Double } else { Quote::None };
    let key = write_text(key, quote, false);
    Ok(format!("{key}:{}", after_colon(entries, value, Quote::None, newline)?))
}

/// 冒号后面的内容，含开头的空格或换行。
fn after_colon(entries: &[Entry], value: &Value, quote: Quote, newline: &str) -> Result<String> {
    Ok(match value {
        Value::Text(text) if text.is_empty() && quote == Quote::None => String::new(),
        Value::Text(text) => format!(" {}", write_text(text, quote, false)),
        Value::Bool(flag) => format!(" {flag}"),
        Value::Number(number) if number.is_finite() => format!(" {number}"),
        Value::Number(_) => return Err(Error::invalid("属性里不能写无穷大或非数")),
        Value::List(items) => match block_indent(entries) {
            Some(indent) if !items.is_empty() => {
                let line =
                    |item: &String| format!("{newline}{}- {}", " ".repeat(indent), write_text(item, quote, true));
                items.iter().map(line).collect()
            }
            _ => {
                let items: Vec<_> = items.iter().map(|item| write_text(item, quote, true)).collect();
                format!(" [{}]", items.join(", "))
            }
        },
        // 嵌套的内容带着自己的缩进，要另起一行。
        Value::Raw { raw } if raw.starts_with([' ', '-']) => format!("{newline}{raw}"),
        Value::Raw { raw } => format!(" {raw}"),
    })
}

/// 这篇里别的列表是不是每项一行，是就照着写。
fn block_indent(entries: &[Entry]) -> Option<usize> {
    entries.iter().find_map(|entry| match entry.shape {
        Shape::BlockList { indent } => Some(indent),
        _ => None,
    })
}

fn change(text: &str, entries: &[Entry], entry: &Entry, value: &Value, newline: &str) -> Result<Vec<Edit>> {
    if let (Value::List(old), Value::List(new)) = (&entry.value, value)
        && !old.is_empty()
        && !new.is_empty()
    {
        return Ok(change_list(text, entry, new, newline));
    }
    let quote = match entry.shape {
        Shape::Scalar(quote) => quote,
        _ => Quote::None,
    };
    let written = after_colon(entries, value, quote, newline)?;
    // 一行写完的只换值，冒号后面的空格和行尾的注释都留着。
    if let (Shape::Scalar(_) | Shape::FlowList, Some(value)) = (entry.shape, written.strip_prefix(' ')) {
        return Ok(vec![Edit::new(entry.value_span, value)]);
    }
    Ok(vec![Edit::new(Span::new(entry.after_colon, entry.value_span.end), written)])
}

/// 列表只动变了的那几项，前后没变的连引号带注释都留着。两边都不是空的。
fn change_list(text: &str, entry: &Entry, new: &[String], newline: &str) -> Vec<Edit> {
    let old = &entry.items;
    let head = old.iter().zip(new).take_while(|(old, new)| old.text == **new).count();
    let most = old.len().min(new.len()) - head;
    let tail = old.iter().rev().zip(new.iter().rev()).take(most).take_while(|(old, new)| old.text == **new).count();
    let removed = &old[head..old.len() - tail];
    let quote = common_quote(text, old);
    let added: Vec<_> = new[head..new.len() - tail].iter().map(|item| write_text(item, quote, true)).collect();
    let between = match entry.shape {
        Shape::BlockList { indent } => format!("{newline}{}- ", " ".repeat(indent)),
        _ => ", ".to_owned(),
    };
    match (removed.first(), removed.last(), added.is_empty()) {
        (Some(first), Some(last), false) => {
            vec![Edit::new(Span::new(first.span.start, last.span.end), added.join(&between))]
        }
        // 只删：连同前面的分隔一起；删的是开头几项时，连同后面的分隔。
        (Some(first), Some(last), true) => {
            let span = match head.checked_sub(1) {
                Some(previous) => Span::new(item_end(text, entry, &old[previous]), item_end(text, entry, last)),
                None => Span::new(first.span.start, old[old.len() - tail].span.start),
            };
            vec![Edit::new(span, "")]
        }
        // 只加：接在前一项后面；加在最前面时，放在第一项前面。
        _ => vec![match head.checked_sub(1) {
            Some(previous) => {
                let added: String = added.iter().map(|item| format!("{between}{item}")).collect();
                Edit::insert(item_end(text, entry, &old[previous]), added)
            }
            None => {
                let added: String = added.iter().map(|item| format!("{item}{between}")).collect();
                Edit::insert(old[0].span.start, added)
            }
        }],
    }
}

/// 一项到哪里为止。每项一行的算到行尾，后面的注释跟着它走。
fn item_end(text: &str, entry: &Entry, item: &Item) -> usize {
    if !matches!(entry.shape, Shape::BlockList { .. }) {
        return item.span.end;
    }
    let rest = &text[item.span.end..];
    item.span.end + rest.find(['\r', '\n']).unwrap_or(rest.len())
}

/// 原来每一项都用同一种引号时，新加的也用它。
fn common_quote(text: &str, items: &[Item]) -> Quote {
    let quote_of = |item: &Item| match item.span.of(text).as_bytes().first() {
        Some(b'"') if item.span != item.inner => Quote::Double,
        Some(b'\'') if item.span != item.inner => Quote::Single,
        _ => Quote::None,
    };
    let first = items.first().map_or(Quote::None, quote_of);
    if items.iter().all(|item| quote_of(item) == first) { first } else { Quote::None }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn set(text: &str, key: &str, value: Value) -> String {
        apply(text, &set_field(text, key, &value).unwrap()).unwrap()
    }

    fn remove(text: &str, key: &str) -> String {
        apply(text, &remove_field(text, key).unwrap()).unwrap()
    }

    fn list(items: &[&str]) -> Value {
        Value::List(items.iter().map(|s| s.to_string()).collect())
    }

    fn words(text: &str) -> Value {
        Value::Text(text.into())
    }

    #[test]
    fn 没有属性时在最前面加() {
        assert_eq!(set("# 茶\n", "title", words("茶经")), "---\ntitle: 茶经\n---\n# 茶\n");
        assert_eq!(set("# 茶\r\n正文", "a", Value::Bool(true)), "---\r\na: true\r\n---\r\n# 茶\r\n正文");
        assert_eq!(set("\u{FEFF}正文", "a", Value::Number(1.5)), "\u{FEFF}---\na: 1.5\n---\n正文");
        assert_eq!(set("", "tags", list(&["茶", "a, b"])), "---\ntags: [茶, \"a, b\"]\n---\n");
    }

    #[test]
    fn 加了再删回到原样() {
        for text in
            ["# 茶\n", "", "a\r\nb", "\u{FEFF}正文", "---\n正文\n---\n", "---\nx: 1 # 注\n---\n正文", "---\n---\n正文"]
        {
            for value in [words("茶: 经"), list(&["a", "b"]), list(&[]), Value::Bool(false), words("")] {
                assert_eq!(
                    remove(&set(text, "新加", value.clone()), "新加"),
                    if text == "---\n---\n正文" { "正文" } else { text }
                );
            }
        }
    }

    #[test]
    fn 只换值_引号和注释都留着() {
        let text = "---\ntitle:  \"旧\"   # 注释\nauthor: '陆羽'\nyear: 760\n---\n正文";
        assert_eq!(set(text, "title", words("新 \"名\"")), text.replace("\"旧\"", r#""新 \"名\"""#));
        assert_eq!(set(text, "author", words("it's")), text.replace("'陆羽'", "'it''s'"));
        assert_eq!(set(text, "year", words("760")), text.replace("760", "\"760\""), "文字要加引号，否则又读成数字");
        assert_eq!(set(text, "year", Value::Number(761.0)), text.replace("760", "761"));
        assert_eq!(set(text, "year", Value::Number(760.0)), text);
    }

    #[test]
    fn 值的种类可以变() {
        let text = "---\r\na: x\r\nb:\r\n  - 1\r\n  - 2\r\nc:\r\n---\r\n";
        assert_eq!(set(text, "a", list(&["x", "z"])), text.replace("a: x", "a:\r\n  - x\r\n  - z"), "照着别的列表写");
        assert_eq!(set(text, "b", words("茶")), "---\r\na: x\r\nb: 茶\r\nc:\r\n---\r\n");
        assert_eq!(set(text, "b", list(&[])), "---\r\na: x\r\nb: []\r\nc:\r\n---\r\n");
        assert_eq!(set(text, "c", words("茶")), text.replace("c:", "c: 茶"));
        assert_eq!(set(text, "a", words("")), text.replace("a: x", "a:"));
        assert_eq!(set("---\na: |\n  x\n  y\nb: 1\n---\n", "a", words("z")), "---\na: z\nb: 1\n---\n");
    }

    #[test]
    fn 每项一行的列表只动变了的那几行() {
        let text = "---\ntags:\n  - \"茶\"  # 头\n  - \"水\"\n  - \"火\"\nx: 1\n---\n";
        let head = "---\ntags:\n  - \"茶\"  # 头\n";
        assert_eq!(set(text, "tags", list(&["茶", "水", "火", "土"])), text.replace("\"火\"", "\"火\"\n  - \"土\""));
        assert_eq!(set(text, "tags", list(&["茶", "金", "水", "火"])), text.replace("# 头", "# 头\n  - \"金\""));
        assert_eq!(
            set(text, "tags", list(&["土", "茶", "水", "火"])),
            text.replace("- \"茶\"", "- \"土\"\n  - \"茶\"")
        );
        assert_eq!(set(text, "tags", list(&["茶", "火"])), format!("{head}  - \"火\"\nx: 1\n---\n"));
        assert_eq!(set(text, "tags", list(&["茶", "水"])), format!("{head}  - \"水\"\nx: 1\n---\n"));
        assert_eq!(set(text, "tags", list(&["水", "火"])), "---\ntags:\n  - \"水\"\n  - \"火\"\nx: 1\n---\n");
        assert_eq!(set(text, "tags", list(&["茶", "金", "火"])), text.replace("水", "金"));
    }

    #[test]
    fn 写在一行的列表() {
        let text = "---\ntags: [ 茶,'水' ]\n---\n";
        let changed = |items: &[&str]| set(text, "tags", list(items));
        assert_eq!(changed(&["茶", "水", "火"]), "---\ntags: [ 茶,'水', 火 ]\n---\n");
        assert_eq!(changed(&["火", "茶", "水"]), "---\ntags: [ 火, 茶,'水' ]\n---\n");
        assert_eq!(changed(&["茶"]), "---\ntags: [ 茶 ]\n---\n");
        assert_eq!(changed(&["水"]), "---\ntags: [ '水' ]\n---\n");
        assert_eq!(changed(&["a", "b", "c"]), "---\ntags: [ a, b, c ]\n---\n");
        assert_eq!(changed(&[]), "---\ntags: []\n---\n");
        assert_eq!(set("---\ntags: []\n---\n", "tags", list(&["a"])), "---\ntags: [a]\n---\n");
    }

    #[test]
    fn 删字段() {
        let text = "---\n# 说明\na: 1\nlist:\n  - x\n\nb: 2  # 注\n---\n正文";
        assert_eq!(remove(text, "list"), "---\n# 说明\na: 1\n\nb: 2  # 注\n---\n正文");
        assert_eq!(remove(text, "b"), "---\n# 说明\na: 1\nlist:\n  - x\n\n---\n正文");
        assert_eq!(remove(text, "没有"), text);
        assert_eq!(remove("---\na: 1\n---\n正文", "a"), "正文");
        assert_eq!(remove("---\n# 说明\na: 1\n---\n正文", "a"), "---\n# 说明\n---\n正文", "注释还在，整块就留着");
        assert_eq!(remove("---\na: 1\nb: 2\na: 3\n---\n", "a"), "---\nb: 2\n---\n", "重复的一起删");
        assert_eq!(remove("---\na: 1\n---\n---\nb: 2\n---\n", "a"), "---\n---\n---\nb: 2\n---\n");
    }

    #[test]
    fn 看不懂的值原样搬() {
        let nested = Value::Raw { raw: "  name: 陆羽\n  born: 733".into() };
        let text = "---\na: 1\nz: 2\n---\n";
        let changed = set(text, "a", nested.clone());
        assert_eq!(changed, "---\na:\n  name: 陆羽\n  born: 733\nz: 2\n---\n");
        assert!(set_field(&changed, "a", &nested).unwrap().is_empty());
        assert_eq!(set(text, "a", Value::Raw { raw: "{x: 1}".into() }), "---\na: {x: 1}\nz: 2\n---\n");
    }

    #[test]
    fn 写不进去的要报错() {
        let text = "---\na: 1\nz: 2\n---\n正文";
        let raw = |raw: &str| Value::Raw { raw: raw.into() };
        for value in [raw("1\n---\n"), raw("[a\nz: 3"), raw("茶"), Value::Number(f64::NAN)] {
            assert!(set_field(text, "a", &value).is_err(), "{value:?}");
        }
        for key in ["", " ", "a\nb"] {
            assert!(set_field(text, key, &words("x")).is_err(), "{key:?}");
        }
        assert_eq!(set(text, "a: b", words("x")), "---\na: 1\nz: 2\n\"a: b\": x\n---\n正文");
    }

    #[test]
    fn 带换行和怪字符的文字也读得回来() {
        for value in ["a\nb", "a: b", "#x", " x ", "'\"\\", "true", "---", "- x", "\u{1}", "null", "𠮷"] {
            for text in ["", "---\nk: x\n---\n", "---\nk: \"x\"\n---\n", "---\nk: 'x'\n---\n"] {
                let changed = set(text, "k", words(value));
                assert_eq!(front::parse(&changed).unwrap().entry("k").unwrap().value, words(value));
            }
        }
    }
}
