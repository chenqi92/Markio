//! 渲染出来的 HTML 干不干净。

use markio_doc::render::{Address, LinkRequest, RenderOptions};
use markio_doc::{analyze, render};

use crate::dice::{Dice, MARKUP, PIECES, rounds};

const TAGS: &[&str] = &[
    "a",
    "abbr",
    "address",
    "article",
    "aside",
    "b",
    "bdi",
    "bdo",
    "blockquote",
    "br",
    "caption",
    "center",
    "cite",
    "code",
    "col",
    "colgroup",
    "dd",
    "del",
    "details",
    "dfn",
    "div",
    "dl",
    "dt",
    "em",
    "figcaption",
    "figure",
    "font",
    "footer",
    "h1",
    "h2",
    "h3",
    "h4",
    "h5",
    "h6",
    "header",
    "hr",
    "i",
    "img",
    "input",
    "ins",
    "kbd",
    "li",
    "main",
    "mark",
    "ol",
    "p",
    "pre",
    "q",
    "rp",
    "rt",
    "ruby",
    "s",
    "samp",
    "section",
    "small",
    "span",
    "strike",
    "strong",
    "sub",
    "summary",
    "sup",
    "table",
    "tbody",
    "td",
    "tfoot",
    "th",
    "thead",
    "time",
    "tr",
    "tt",
    "u",
    "ul",
    "var",
    "wbr",
];
const VOID: &[&str] = &["br", "col", "hr", "img", "input", "wbr"];
const ATTRIBUTES: &[&str] = &[
    "align", "alt", "checked", "class", "color", "colspan", "datetime", "dir", "disabled", "height", "href", "id",
    "lang", "open", "rel", "reversed", "rowspan", "span", "src", "start", "title", "type", "valign", "value", "width",
];

/// 不借用里面的任何代码，自己把标签一个个拆开核对。
fn check_html(html: &str, context: &str) {
    assert!(!html.contains('\0'), "{context}");
    let mut open = Vec::new();
    let mut pieces = html.split('<');
    assert!(!pieces.next().unwrap_or_default().contains('>'), "{context}");
    for piece in pieces {
        let (tag, text) = piece.split_once('>').unwrap_or_else(|| panic!("标签没写完：{context}"));
        assert!(!text.contains('>'), "{context}");
        if let Some(name) = tag.strip_prefix('/') {
            assert_eq!(open.pop(), Some(name), "标签不成对：{context}");
            continue;
        }
        let (name, mut rest) = tag.split_once(' ').unwrap_or((tag, ""));
        assert!(TAGS.contains(&name), "不该有 {name}：{context}");
        while !rest.is_empty() {
            let (attribute, after) = rest.split_once("=\"").unwrap_or_else(|| panic!("{rest}：{context}"));
            let (value, after) = after.split_once('"').unwrap_or_else(|| panic!("{rest}：{context}"));
            check_attribute(attribute, &value.to_lowercase(), context);
            rest = after.trim_start();
        }
        if !VOID.contains(&name) {
            open.push(name);
        }
    }
    assert!(open.is_empty(), "{open:?} 没有关：{context}");
}

fn check_attribute(name: &str, value: &str, context: &str) {
    assert!(ATTRIBUTES.contains(&name) || name.starts_with("data-"), "不该有 {name}：{context}");
    if matches!(name, "href" | "src") {
        // 浏览器认协议名之前会去掉这些字。
        let clean: String = value.chars().filter(|&c| c > ' ').collect();
        let bad = ["javascript:", "vbscript:", "data:text", "data:image/svg"];
        assert!(!bad.iter().any(|bad| clean.starts_with(bad)), "{value}：{context}");
    }
}

#[test]
fn 随机文档渲染出来都干净() {
    let answer = |request: &LinkRequest<'_>| match request.target.len() % 4 {
        0 => Address::Missing,
        1 => Address::Hidden,
        // 照抄目标，看检查拦不拦得住。
        _ => Address::found(request.target),
    };
    for seed in 1..=rounds() {
        let mut dice = Dice::of(seed);
        let text: String =
            (0..1 + dice.below(12)).map(|_| dice.join(if seed % 2 == 0 { MARKUP } else { PIECES }, 4)).collect();
        let remote_images = dice.below(2) == 0;
        let own = render(&text, &RenderOptions { remote_images, id_prefix: "x-", ..RenderOptions::private(&answer) });
        check_html(&own, &format!("{text:?} 得到 {own}"));
        // 没被引用的脚注不输出，里面的任务也就看不到。
        let (shown, all) = (own.matches("data-task=").count(), analyze(&text).tasks.len());
        assert!(shown == all || (shown < all && text.contains("[^1]:")), "任务对不上：{text:?} 得到 {own}");
        let public = render(&text, &RenderOptions::public(&answer));
        check_html(&public, &format!("{text:?} 得到 {public}"));
        for hint in ["mk-missing", "mk-hidden", "mk-credential", "data-target", "data-task", "<!--"] {
            assert!(!public.contains(hint), "公开时不该有 {hint}：{text:?} 得到 {public}");
        }
    }
}

#[test]
fn 账号块插在哪里都不漏出来() {
    const PASSWORD: &str = "hunter2";
    let answer = |request: &LinkRequest<'_>| Address::found(request.target);
    for seed in 1..=rounds() {
        let mut dice = Dice::of(seed);
        let pieces = if seed % 2 == 0 { MARKUP } else { PIECES };
        let (before, after) = (dice.join(pieces, 20), dice.join(pieces, 20));
        let (fence, showing) = [("```", ["````", "~~~"]), ("~~~", ["~~~~", "```"])][dice.below(2)];
        // 用更长的、或者另一种围栏包起来的，是在演示写法，照常显示。
        if showing.iter().any(|fence| before.contains(fence) || after.contains(fence)) {
            continue;
        }
        let (first, rest) =
            [("", ""), ("> ", "> "), ("- ", "  "), ("    ", "    "), ("\t", "\t"), ("> - ", ">   "), ("1. ", "   ")]
                [dice.below(7)];
        let ending = if dice.below(2) == 0 { format!("{fence}\n") } else { String::new() };
        let head = dice.pick(&["", "起\n\n", "---\nk: v\n"]);
        let text =
            format!("{head}{before}\n{first}{fence}server\n{rest}password: {PASSWORD} #x\n{rest}{ending}{after}");
        let found = serde_json::to_string(&analyze(&text)).unwrap();
        assert!(!found.contains(PASSWORD), "{text:?} 得到 {found}");
        for options in [RenderOptions::private(&answer), RenderOptions::public(&answer)] {
            let html = render(&text, &options);
            assert!(!html.contains(PASSWORD), "{text:?} 得到 {html}");
        }
    }
}

/// 指向内部文档的各种写法。显示的文字要么没写，要么就是那篇的名字。
const SECRET_LINKS: &[&str] = &[
    "[[库/密档]]",
    "[[密档#节]]",
    "[[库/密档|密档]]",
    "![[库/密档]]",
    "![[密档.png]]",
    "![[库/密档.png|密档]]",
    "[x](库/密档.md)",
    "[密档](库/密档.md \"密档\")",
    "[*密*档][s]",
    "[![密档](https://a.com/b.png)](密档.md)",
    "![密档](库/密档.png)",
    "![](库/密档.png)",
    "<a href=\"库/密档.md\" title=密档>密档</a>",
    "<img src=密档.png alt=密档>",
];

#[test]
fn 公开时内部文档的名字不漏() {
    let answer = |request: &LinkRequest<'_>| match request.target.contains("密档") {
        true if request.target.ends_with(".md") => Address::Missing,
        true => Address::Hidden,
        false => Address::found("/x"),
    };
    let mut checked = 0;
    for seed in 1..=rounds() {
        let mut dice = Dice::of(seed);
        let pieces = if seed % 2 == 0 { MARKUP } else { PIECES };
        let link = dice.pick(SECRET_LINKS);
        let definition = if link.ends_with("[s]") { "\n\n[s]: 库/密档.md" } else { "" };
        let before = dice.join(pieces, 12);
        let text = format!("{before}{link}{}{definition}", dice.join(pieces, 12));
        // 落进代码、公式、注释里的，被前面的字拆散的，都不是链接，照原样显示。
        let found = analyze(&text).links;
        if !found.iter().any(|link| link.target.contains("密档") && link.span.start == before.len()) {
            continue;
        }
        checked += 1;
        let html = render(&text, &RenderOptions::public(&answer));
        assert!(!html.contains("密档"), "{text:?} 得到 {html}");
    }
    assert!(checked * 2 > rounds(), "多半没检查到：{checked}");
}
