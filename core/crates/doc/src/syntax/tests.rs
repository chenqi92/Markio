use super::tree::{Doc, Kind};
use super::*;

/// 每个节点一行：缩进表示层级，后面是切出来的原文。
fn outline(doc: &Doc<'_>) -> Vec<String> {
    let mut ends: Vec<usize> = Vec::new();
    let mut out = Vec::new();
    for (at, node) in doc.nodes.iter().enumerate() {
        while ends.last().is_some_and(|&end| at >= end) {
            ends.pop();
        }
        let name = match &node.kind {
            Kind::Text(text) => format!("文字 {text}"),
            Kind::Link(link) => format!("链接 {}", link.target.path),
            other => format!("{other:?}").split([' ', '(', '{']).next().unwrap_or_default().to_owned(),
        };
        out.push(format!("{}{name}|{}", "  ".repeat(ends.len()), node.span.of(doc.source)));
        ends.push(node.end);
    }
    out
}

#[test]
fn 网址后面的中文照常解析() {
    let doc = parse("见 https://example.com，**重点** #标签、https://b.com。");
    assert_eq!(
        outline(&doc),
        [
            "Paragraph|见 https://example.com，**重点** #标签、https://b.com。",
            "  文字 见 |见 ",
            "  链接 https://example.com|https://example.com",
            "    文字 https://example.com|https://example.com",
            "  文字 ，|，",
            "  Strong|**重点**",
            "    文字 重点|重点",
            "  文字  #标签、| #标签、",
            "  链接 https://b.com|https://b.com",
            "    文字 https://b.com|https://b.com",
            "  文字 。|。",
        ]
    );
}

#[test]
fn 提示块标题里文字的位置正好是那几个字() {
    let title = |text: &str| -> Vec<String> {
        let doc = parse(text);
        let at = doc.nodes.iter().position(|node| matches!(node.kind, Kind::CalloutTitle)).unwrap();
        let inside = &doc.nodes[at + 1..doc.nodes[at].end];
        inside.iter().map(|node| format!("{:?}|{}", node.kind, node.span.of(doc.source))).collect()
    };
    assert_eq!(title("> [!tip]  泡法 `水`  \n> 正文"), [r#"Text("泡法 ")|泡法 "#, r#"Code("水")|`水`"#]);
    assert_eq!(title("> [!tip]     泡法\n> 正文"), [r#"Text("泡法")|泡法"#]);
    assert_eq!(title("> [!tip]  1. 准备\n> 正文"), [r#"Text("1. ")|1. "#, r#"Text("准备")|准备"#]);
    assert_eq!(title("> [!tip]  ---  \n> 正文"), [r#"Text("---")|---"#]);
}
