use super::*;

fn p(path: &str) -> RelPath {
    RelPath::parse(path).unwrap()
}

/// `files` 用空格隔开。唯一的写成路径，多个用 `|` 隔开，找不到是空的。
fn go(files: &str, from: &str, target: &str) -> String {
    let catalog: Catalog = files.split(' ').map(p).collect();
    show(resolve(target, &p(from), &catalog).unwrap())
}

fn show(resolution: Resolution) -> String {
    match resolution {
        Resolution::Found(path) => path.to_string(),
        Resolution::Ambiguous(paths) => paths.iter().map(RelPath::as_str).collect::<Vec<_>>().join("|"),
        Resolution::Missing => String::new(),
    }
}

#[test]
fn 先相对再从根再全库() {
    let files = "茶.md a/茶.md a/b/茶.md a/笔记.md c/水.md";
    assert_eq!(go(files, "a/笔记.md", "茶"), "a/茶.md");
    assert_eq!(go(files, "c/水.md", "茶"), "茶.md");
    assert_eq!(go(files, "a/笔记.md", "b/茶"), "a/b/茶.md");
    assert_eq!(go(files, "c/水.md", "b/茶"), "a/b/茶.md");
    assert_eq!(go(files, "a/b/茶.md", "水"), "c/水.md");
    assert_eq!(go(files, "a/b/茶.md", ""), "a/b/茶.md", "空的就是本文");
}

#[test]
fn 写明从哪里算起的不到别处找() {
    let files = "茶.md a/茶.md a/笔记.md c/水.md";
    assert_eq!(go(files, "a/笔记.md", "/茶.md"), "茶.md");
    assert_eq!(go(files, "a/笔记.md", "../茶"), "茶.md");
    assert_eq!(go(files, "a/笔记.md", "./茶"), "a/茶.md");
    assert_eq!(go(files, "c/水.md", "./茶"), "");
    assert_eq!(go(files, "a/笔记.md", "/水"), "");
    assert_eq!(go(files, "a/笔记.md", "../../茶.md"), "", "越过根");
    assert_eq!(go(files, "a/笔记.md", "../c/./水.md"), "c/水.md");
    assert_eq!(go(files, "a/笔记.md", "..\\c\\水.md"), "c/水.md");
}

#[test]
fn 扩展名可以省略() {
    let files = "v1.0.md 图.png 旧.markdown 茶.md 茶.markdown 画.excalidraw.md 无扩展名";
    assert_eq!(go(files, "x.md", "v1.0"), "v1.0.md");
    assert_eq!(go(files, "x.md", "旧"), "旧.markdown");
    assert_eq!(go(files, "x.md", "茶"), "茶.md", "几种扩展名都有时，`.md` 优先");
    assert_eq!(go(files, "x.md", "茶.markdown"), "茶.markdown");
    assert_eq!(go(files, "x.md", "画.excalidraw"), "画.excalidraw.md");
    assert_eq!(go(files, "x.md", "图"), "", "附件要写全");
    assert_eq!(go(files, "x.md", "无扩展名"), "无扩展名");
}

#[test]
fn 写法不同也认得出_但一字不差的优先() {
    let files = "Tea.md tea.md Caf\u{e9}.md 读书/ΑΒΓ.MD";
    assert_eq!(go(files, "x.md", "tea"), "tea.md");
    assert_eq!(go(files, "x.md", "Tea"), "Tea.md");
    assert_eq!(go(files, "x.md", "TEA"), "Tea.md|tea.md");
    assert_eq!(go(files, "x.md", "Cafe\u{301}"), "Caf\u{e9}.md");
    assert_eq!(go(files, "x.md", "CAFE\u{301}.MD"), "Caf\u{e9}.md");
    assert_eq!(go(files, "x.md", "αβγ"), "读书/ΑΒΓ.MD");
}

#[test]
fn 几个都合适就都列出来_近的在前() {
    let files = "a/茶.md b/c/茶.md b/茶.md b/d/笔记.md";
    assert_eq!(go(files, "b/d/笔记.md", "茶"), "b/茶.md|b/c/茶.md|a/茶.md");
    assert_eq!(go(files, "b/d/笔记.md", "c/茶"), "b/c/茶.md");
}

#[test]
fn 别名排在最后() {
    let mut catalog: Catalog = ["读书/茶经.md", "水.md"].into_iter().map(p).collect();
    catalog.add_alias("茶之为书", p("读书/茶经.md"));
    catalog.add_alias("TCP/IP", p("水.md"));
    catalog.add_alias("水", p("读书/茶经.md"));
    let go = |target: &str| show(resolve(target, &p("x.md"), &catalog).unwrap());
    assert_eq!(go("茶之为书"), "读书/茶经.md");
    assert_eq!(go("tcp/ip"), "水.md");
    assert_eq!(go("水"), "水.md", "真名优先");
    catalog.add_alias("茶之为书", p("水.md"));
    assert_eq!(show(resolve("茶之为书", &p("x.md"), &catalog).unwrap()), "水.md|读书/茶经.md");
}

#[test]
fn 编码过的双链() {
    let files = "C#.md 100%25.md a.md";
    assert_eq!(go(files, "x.md", "C%23"), "C#.md");
    assert_eq!(go(files, "x.md", "100%25"), "100%25.md", "原样找得到就不解码");
    assert_eq!(go(files, "x.md", "%FF%zz"), "");
}

#[test]
fn 奇怪的目标只是找不到() {
    let files = "a/b.md x.md";
    for target in
        ["/", "./", "..", ".", "a/", "a/.", "//", "\\", "a/..", "\0", "\u{7f}", "%", "[[", "a/../..", "b.md/.."]
    {
        assert_eq!(go(files, "a/b.md", target), "", "{target:?}");
    }
    let long = "长".repeat(5000);
    assert_eq!(go(files, "a/b.md", &long), "");
    assert_eq!(go(files, "x.md", "a//b.md"), "a/b.md");
}

#[test]
fn 补的扩展名都算文档() {
    for extension in EXTENSIONS {
        assert!(p(&format!("a.{extension}")).is_markdown());
    }
}
