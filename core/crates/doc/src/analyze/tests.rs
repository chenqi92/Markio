use super::*;

/// 每个链接写成一行，位置切出来的原文也一起比。
fn links(text: &str) -> Vec<String> {
    let show = |link: &Link| {
        let mut line = format!("{:?} {}", link.kind, link.target);
        if let Some(anchor) = &link.anchor {
            line += &format!("#{anchor}");
        }
        if let Some(label) = &link.label {
            line += &format!("|{label}");
        }
        format!("{line} <{}> <{}>", link.span.of(text), link.target_span.of(text))
    };
    analyze(text).links.iter().map(show).collect()
}

fn blocks(text: &str) -> Vec<(BlockKind, String)> {
    analyze(text).blocks.into_iter().map(|b| (b.kind, b.text)).collect()
}

#[test]
fn 链接的种类和位置() {
    let text = "[文字](茶.md#泡法 \"题\") ![图](<a b.png>) [引用][ref] <https://a.com/x#y> a@b.com\n\n[ref]: ./%E4%B9%99.md '名'\n";
    assert_eq!(
        links(text),
        [
            "Markdown 茶.md#泡法|文字 <[文字](茶.md#泡法 \"题\")> <茶.md>",
            "Image a b.png|图 <![图](<a b.png>)> <a b.png>",
            "Markdown ./乙.md|引用 <[引用][ref]> <./%E4%B9%99.md>",
            "Auto https://a.com/x#y <<https://a.com/x#y>> <https://a.com/x>",
            "Auto mailto:a@b.com <a@b.com> <a@b.com>",
        ]
    );
}

#[test]
fn 小节按标题划分_引用里的标题不影响外面() {
    let text = "开头\n\n# 一\n\n甲\n\n> ## 引用里\n> 乙\n\n丙\n\n## 二\n\n丁\n";
    let got = analyze(text);
    let sections: Vec<_> = got.blocks.iter().map(|b| (b.text.as_str(), b.section)).collect();
    assert_eq!(
        sections,
        [
            ("开头", None),
            ("一", Some(0)),
            ("甲", Some(0)),
            ("引用里", Some(1)),
            ("乙", Some(1)),
            ("丙", Some(0)),
            ("二", Some(2)),
            ("丁", Some(2)),
        ]
    );
    assert_eq!(got.title.as_deref(), Some("一"));
}

#[test]
fn 折行的中文接回去没有空格() {
    assert_eq!(blocks("第一行，\n第二行\nabc\ndef")[0].1, "第一行，第二行 abc def");
    assert_eq!(blocks("一  \n二<br>三")[0].1, "一 二 三");
}

#[test]
fn 图片说明里再套图片() {
    let links = analyze("![甲 ![乙](b.png)](a.png) ![丙](c.png)").links;
    let labels: Vec<_> = links.iter().map(|link| (link.target.as_str(), link.label.as_deref())).collect();
    assert_eq!(labels, [("a.png", Some("甲 乙")), ("b.png", None), ("c.png", Some("丙"))]);
    let levels = 20_000;
    let deep = format!("{}{}", "![a ".repeat(levels), "](x)".repeat(levels));
    assert_eq!(analyze(&deep).links.len(), levels, "一层套一层也走得完");
}
