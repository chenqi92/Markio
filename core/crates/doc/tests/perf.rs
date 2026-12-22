//! 计时。平时不跑，改了解析或渲染以后手动跑，要用发布构建：
//!
//! `cargo test -p markio-doc --release --test perf -- --ignored --nocapture`

// 测试的辅助函数断言失败也该当场停下，clippy.toml 只管得到带 `#[test]` 的函数。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::fmt::Write;
use std::time::{Duration, Instant};

use markio_base::RelPath;
use markio_doc::links::{Catalog, Rename, retarget};
use markio_doc::render::{Address, LinkRequest, RenderOptions};
use markio_doc::{analyze, render};

/// 一篇像样的中文长文，各种写法都有。
fn chinese(bytes: usize) -> String {
    let mut text = String::from("---\ntitle: 茶经校注\ntags: [茶, 唐代]\n---\n");
    let mut chapter = 0;
    while text.len() < bytes {
        chapter += 1;
        write!(
            text,
            "## 第 {chapter} 章 煮水\n\n\
             其沸，如鱼目，微有声，为一沸；缘边如涌泉连珠，为二沸；腾波鼓浪，为三沸。**已上，水老，不可食也。**初沸，则水合量，\
             调之以盐味，见 [[读书/茶经#五之煮|《茶经》]] 和 [原文](../读书/茶经.md)，#茶/煮水 #唐代 的写法不同。\n\n\
             第二沸出水一瓢，以竹筴环激汤心，则量末当中心而下。有顷，势若奔涛溅沫，以所出水止之，而育其华也。\
             凡酌，置诸碗，令沫饽均。详见 https://example.com/tea/{chapter}，价格 $5 到 $10，公式 $E=mc^2$，==沫饽==汤之华也[^{chapter}]。\n\n\
             - [ ] 备水\n- [x] 备茶\n  - 炙茶\n  - 碾茶\n\n\
             > [!tip] 火候\n> 其火用炭，次用劲薪。\n\n\
             | 器 | 用途 |\n| --- | --- |\n| 风炉 | 生火 |\n| 鍑 | 煮水 |\n\n\
             ```rust\nfn boil(times: u32) -> bool {{ times <= 3 }}\n```\n\n\
             [^{chapter}]: 华之薄者曰沫，厚者曰饽。\n\n"
        )
        .unwrap();
    }
    text
}

fn best(times: usize, work: impl Fn()) -> Duration {
    let once = |_| {
        let start = Instant::now();
        work();
        start.elapsed()
    };
    (0..times).map(once).min().unwrap_or_default()
}

fn address(request: &LinkRequest<'_>) -> Address {
    if request.target.contains("没有") { Address::Missing } else { Address::found(format!("/{}", request.target)) }
}

#[test]
#[ignore = "计时，手动跑"]
fn 长文要多久() {
    for size in [10_000, 100_000, 1_000_000] {
        let text = chinese(size);
        let analyzing = best(5, || drop(analyze(&text)));
        let rendering = best(5, || drop(render(&text, &RenderOptions::private(&address))));
        // 文档自己搬家，里面的相对链接全都要改。
        let [tea, at, to] =
            ["读书/茶经.md", "笔记/长文.md", "草稿/2026/长文.md"].map(|path| RelPath::parse(path).unwrap());
        let (links, files) = (analyze(&text).links, Catalog::from_iter([tea, at.clone()]));
        let rename = Rename::new(at.clone(), to);
        let edits = || retarget(&text, &links, &at, &rename, &files).unwrap();
        let moving = best(5, || drop(edits()));
        println!(
            "{:>8} 字节：分析 {analyzing:>10.1?}，渲染 {rendering:>10.1?}，搬家改 {} 个链接 {moving:>10.1?}",
            text.len(),
            edits().len()
        );
    }
}

/// 重复很多遍容易变慢的写法。
const HOSTILE: &[&str] = &[
    "[",
    "![",
    "[[",
    "[[a",
    "[[a|b|c",
    "]",
    "[a](",
    "[a](b",
    "[a][b]",
    "![[a",
    "`",
    "`a ``b ",
    "$",
    "$a ",
    "$$",
    "$$\na\n",
    "$5 到 ",
    "*a ",
    "*a **b ",
    "**",
    "_a",
    "~",
    "~~a ",
    "3~",
    "==",
    "==a ",
    "a==b ",
    "#a ",
    "#",
    "# a\n",
    "# a\n\n",
    "> ",
    ">",
    "- ",
    "- a\n",
    "- [ ] a\n",
    "1. a\n",
    "* * ",
    "|",
    "|a",
    "a|b\n-|-\n",
    "|a|\n|-|\n|b|\n\n",
    "[^a]",
    "[^a]: b\n\n",
    "[^a] ",
    "[a]: b\n",
    "[a]: b\n\n[a]\n\n",
    "<",
    "<a ",
    "<a>",
    "<b>",
    "<b title=1>",
    "<div>",
    "<div>\n\n",
    "</div>",
    "<li>",
    "<table>",
    "<table><tr><td><b>",
    "<!--",
    "<!-- -->",
    "<script>",
    "<a href=x>",
    "<img src=a>",
    "&",
    "&amp;",
    "&#",
    "\\",
    "\\#",
    "https://a.com ",
    "https://",
    "https://a.com，",
    "www.a.com ",
    "a@b.c ",
    "://",
    "```\n",
    "```server\n",
    "```a\n```\n",
    "~~~\n",
    "> [!a]\n",
    "> [!a] b\n\n",
    ">\n",
    "    a\n",
    "\t",
    "---\n",
    "a\n---\n",
    "a\n===\n",
    "\r",
    "\r\n",
    "\u{1}",
    "\u{E000}",
    "茶，",
    "，",
    "a: b\n",
    "·",
    "<div>&nbsp;",
    "`&` ",
    "&nbsp;",
    "# a\n[a](#b)\n",
    "# a\n[[#b#c]]\n",
    "<a name=a>",
    "[a](#",
    "<p title='",
    "<!-- ",
    "<div title=\"&",
    "[x](a \"&",
    "[[没有]] ",
    "[没有](没有.md) ",
    "![没有](没有.png) ",
    "<a href=没有>",
    "<a href=没有>没有",
    "*<a href=没有> ",
    "# [[没有]]\n",
    "# <a href=没有>没有",
    "> [!a] 1. b\n\n",
    "> [!a]     b\n\n",
    "> [!a] ",
    "[^a]: ",
    "- > ",
    "[[a\n",
    "[a ![b ",
    "\0",
];

/// 一层套一层的写法，开头和结尾各重复很多遍。
const NESTED: &[(&str, &str)] = &[
    ("![", "](x)"),
    ("![", "](没有.png)"),
    ("![没有", "](没有.png)"),
    ("[", "](没有)"),
    ("*a ", " a*"),
    ("*a <a href=没有>b ", " c*"),
    ("**a ==b ", " b== a**"),
    ("<b>", "</b>"),
    ("<a href=没有><table><td>", ""),
    ("[^a ", "]"),
];

/// 分析和渲染各要多久。
fn both(open: &str, close: &str, size: usize, times: usize) -> [Duration; 2] {
    let count = size / (open.len() + close.len());
    let text = format!("{}{}", open.repeat(count), close.repeat(count));
    [best(times, || drop(analyze(&text))), best(times, || drop(render(&text, &RenderOptions::public(&address))))]
}

/// 每种写法重复到同样大小。长到八倍，时间也该长到八倍左右；平方级的会长到六十多倍。
#[test]
#[ignore = "计时，手动跑"]
fn 专门构造的输入要多久() {
    let nested = NESTED.iter().copied().chain(NESTED.iter().map(|&(open, close)| (close, open)));
    let mut slow = Vec::new();
    for (open, close) in HOSTILE.iter().map(|&unit| (unit, "")).chain(nested) {
        let measure = |times| (both(open, close, 50_000, times), both(open, close, 400_000, times));
        let out_of_proportion = |(small, large): &([Duration; 2], [Duration; 2])| {
            small.iter().zip(large).any(|(small, large)| *large > Duration::from_millis(200) && *large > *small * 24)
        };
        let mut got = measure(1);
        // 机器忙的时候量一次不准，可疑的多量几次再下结论。
        if out_of_proportion(&got) {
            got = measure(5);
        }
        let ([a, b], [c, d]) = got;
        let name = format!("{open:?} {close:?}");
        println!("{name:<32} 分析 {a:>9.1?} {c:>9.1?}  渲染 {b:>9.1?} {d:>9.1?}");
        if out_of_proportion(&got) {
            slow.push(name);
        }
    }
    assert!(slow.is_empty(), "不成比例：{slow:?}");
}
