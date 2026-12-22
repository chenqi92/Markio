/// `[[目标#标题|显示]]` 拆开以后的样子。位置从这段文字的开头算。
#[derive(Debug, PartialEq, Eq)]
pub(crate) struct WikiLink<'a> {
    pub embed: bool,
    pub target: &'a str,
    pub target_at: usize,
    pub anchor: Option<&'a str>,
    pub label: Option<String>,
}

/// `source` 是包括方括号的整段。写在表格里的 `\|` 和普通的 `|` 一样看待。
/// 跨行的、目标和标题都空着的，不是双链。
pub(crate) fn parse(source: &str) -> Option<WikiLink<'_>> {
    let embed = source.starts_with('!');
    let open = usize::from(embed) + 2;
    let inner = source.get(open - 2..)?.strip_prefix("[[")?.strip_suffix("]]")?;
    if inner.contains(['\n', '\r']) {
        return None;
    }
    let (place, label) = match inner.split_once('|') {
        Some((place, label)) => (place.strip_suffix('\\').unwrap_or(place), label.trim()),
        None => (inner, ""),
    };
    let (path, anchor) = place.split_once('#').unwrap_or((place, ""));
    let (target, anchor) = (path.trim(), anchor.trim());
    if target.is_empty() && anchor.is_empty() {
        return None;
    }
    let blank = if target.is_empty() { 0 } else { path.len() - path.trim_start().len() };
    Some(WikiLink {
        embed,
        target,
        target_at: open + blank,
        anchor: (!anchor.is_empty()).then_some(anchor),
        label: (!label.is_empty()).then(|| label.replace("\\|", "|")),
    })
}

/// 没写显示文字时给人看的样子。
pub(crate) fn display(target: &str, anchor: Option<&str>) -> String {
    match anchor {
        Some(anchor) if target.is_empty() => anchor.to_owned(),
        Some(anchor) => format!("{target} > {anchor}"),
        None => target.to_owned(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 拆开各部分() {
        let link = parse("![[ 图/茶.png#x | 说明\\|300 ]]").unwrap();
        assert_eq!((link.embed, link.target, link.anchor), (true, "图/茶.png", Some("x")));
        assert_eq!((link.label.as_deref(), link.target_at), (Some("说明|300"), 4));
        let link = parse("[[a\\|b]]").unwrap();
        assert_eq!((link.target, link.label.as_deref()), ("a", Some("b")));
        let link = parse("[[#只有标题]]").unwrap();
        assert_eq!((link.target, link.target_at, link.anchor), ("", 2, Some("只有标题")));
    }

    #[test]
    fn 不成样子的不算() {
        for bad in ["[[]]", "[[ ]]", "[[|a]]", "[[#]]", "[[a\nb]]", "[a]", "[[a]", "", "!"] {
            assert_eq!(parse(bad), None, "{bad:?}");
        }
    }

    #[test]
    fn 显示文字() {
        assert_eq!(display("茶", None), "茶");
        assert_eq!(display("茶", Some("源")), "茶 > 源");
        assert_eq!(display("", Some("源")), "源");
    }
}
