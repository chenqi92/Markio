//! 链接图：出链、反向链接、断链、未链接的提及。

use std::collections::{BTreeMap, BTreeSet};

use markio_doc::links::{Resolution, resolve};
use markio_doc::{Field, FrontMatter, Link, LinkKind, Span, Value};
use markio_index::{Document, Index, LinkRef, Scope, Snippet};
use serde::Deserialize;

use crate::common::{HOME, doc, file, from, id, index, path, public};

/// 指到哪里：路径用 `|` 隔开，断了的是空的。
fn goal(link: &LinkRef) -> String {
    link.to.iter().map(|doc| doc.path.as_str()).collect::<Vec<_>>().join("|")
}

fn from_doc(index: &Index, at: &str) -> Vec<String> {
    index.links_from(id(HOME, at), &Scope::all()).unwrap().iter().map(goal).collect()
}

/// 哪几篇指向它。
fn to_doc(index: &Index, at: &str) -> Vec<String> {
    let links = index.links_to(id(HOME, at), usize::MAX, &Scope::all()).unwrap();
    let mut from: Vec<String> = links.iter().map(|link| link.from.path.to_string()).collect();
    from.sort();
    from
}

fn broken(index: &Index) -> Vec<String> {
    let links = index.broken_links(usize::MAX, &Scope::all()).unwrap();
    links.iter().map(|link| format!("{} -> {}", link.from.path, link.target)).collect()
}

fn mentioned(index: &Index, at: &str) -> Vec<String> {
    let mentions = index.mentions(id(HOME, at), usize::MAX, &Scope::all()).unwrap();
    mentions.iter().map(|mention| marked(&mention.snippet)).collect()
}

fn marked(snippet: &Snippet) -> String {
    let mut out = String::new();
    let mut last = 0;
    for mark in &snippet.marks {
        out += &format!("{}[{}]", &snippet.text[last..mark.start], &snippet.text[mark.start..mark.end]);
        last = mark.end;
    }
    out + &snippet.text[last..]
}

#[test]
fn 出链和反向链接() {
    let index = index(&[
        ("茶/绿茶.md", "# 绿茶\n\n见 [[红茶]]、[水温](../水温.md#高低) 和 https://example.com 。\n\n[[#保存]]\n"),
        ("茶/红茶.md", "# 红茶\n\n![[绿茶#保存|怎么保存]]\n"),
        ("水温.md", "# 水温\n"),
    ]);
    assert_eq!(from_doc(&index, "茶/绿茶.md"), ["茶/红茶.md", "水温.md"], "网址和本篇内的跳转不算");
    assert_eq!(to_doc(&index, "茶/绿茶.md"), ["茶/红茶.md"]);
    assert_eq!(to_doc(&index, "水温.md"), ["茶/绿茶.md"]);

    let link = &index.links_to(id(HOME, "茶/绿茶.md"), 10, &Scope::all()).unwrap()[0];
    assert_eq!(
        (link.target.as_str(), link.anchor.as_deref(), link.label.as_deref()),
        ("绿茶", Some("保存"), Some("怎么保存"))
    );
    assert_eq!(marked(&link.snippet), "[怎么保存]");
    let link = &index.links_to(id(HOME, "水温.md"), 10, &Scope::all()).unwrap()[0];
    assert_eq!(link.span.of("# 绿茶\n\n见 [[红茶]]、[水温](../水温.md#高低) 和"), "[水温](../水温.md#高低)");
    assert_eq!(marked(&link.snippet), "见 红茶、[水温] 和 https://example.com 。");
}

#[test]
fn 目标后来才出现也接得上() {
    let index = index(&[("a.md", "[[计划]] 和 ![图](图/1.png)")]);
    assert_eq!(broken(&index), ["a.md -> 计划", "a.md -> 图/1.png"]);

    index.put(&[doc("项目/计划.md", "# 计划")]).unwrap();
    assert_eq!(broken(&index), ["a.md -> 图/1.png"]);
    assert_eq!(to_doc(&index, "项目/计划.md"), ["a.md"]);

    index.put_attachments(&[file("图/1.png")]).unwrap();
    assert!(broken(&index).is_empty());
    assert_eq!(to_doc(&index, "图/1.png"), ["a.md"], "附件被谁用了也查得到");
}

#[test]
fn 目标没了链接就断_回来又接上() {
    let index = index(&[("a.md", "[[b]]"), ("b.md", "# b")]);
    index.remove(&[id(HOME, "b.md")]).unwrap();
    assert_eq!(broken(&index), ["a.md -> b"]);
    assert!(to_doc(&index, "b.md").is_empty());
    index.put(&[doc("b.md", "# b")]).unwrap();
    assert!(broken(&index).is_empty());
    assert_eq!(to_doc(&index, "b.md"), ["a.md"]);
}

#[test]
fn 手写的图是附件_重写以后还连着() {
    let at = "手写/2026-12-22-1504.svg";
    let index = index(&[("茶.md", &format!("![先温杯]({at})"))]);
    index.put_attachments(&[file(at)]).unwrap();
    assert_eq!(from_doc(&index, "茶.md"), [at]);
    // 又写了几笔，图还是那张，识别出来的字变了。
    index.put(&[doc("茶.md", &format!("![先温杯，水要九十度]({at})"))]).unwrap();
    assert_eq!(to_doc(&index, at), ["茶.md"]);
    let link = &index.links_from(id(HOME, "茶.md"), &Scope::all()).unwrap()[0];
    assert_eq!((link.kind, link.label.as_deref()), (LinkKind::Image, Some("先温杯，水要九十度")));
}

#[test]
fn 更近的同名文件出现时改指过去() {
    let index = index(&[("甲/a.md", "[[茶]]"), ("乙/茶.md", "# 茶")]);
    assert_eq!(from_doc(&index, "甲/a.md"), ["乙/茶.md"]);
    index.put(&[doc("甲/茶.md", "# 茶")]).unwrap();
    assert_eq!(from_doc(&index, "甲/a.md"), ["甲/茶.md"]);
    assert!(to_doc(&index, "乙/茶.md").is_empty());
    index.remove(&[id(HOME, "甲/茶.md")]).unwrap();
    assert_eq!(from_doc(&index, "甲/a.md"), ["乙/茶.md"]);
}

#[test]
fn 改名搬家以后重新解析() {
    let index = index(&[("甲/a.md", "[[b]] 和 [c](./c.md)"), ("甲/b.md", "[[a]]"), ("甲/c.md", "正文")]);
    assert_eq!(from_doc(&index, "甲/a.md"), ["甲/b.md", "甲/c.md"]);
    // 编号不变，位置变了。
    let mut moved = doc("甲/a.md", "[[b]] 和 [c](./c.md)");
    moved.path = path("乙/新名字.md");
    index.put(&[moved]).unwrap();
    assert_eq!(from_doc(&index, "甲/a.md"), ["甲/b.md", ""], "双链按名字还找得到，相对路径断了");
    assert_eq!(broken(&index), ["乙/新名字.md -> ./c.md", "甲/b.md -> a"]);
}

#[test]
fn 别名来了和走了都跟着变() {
    let index = index(&[("a.md", "[[小本子]]"), ("b.md", "# b")]);
    assert_eq!(broken(&index), ["a.md -> 小本子"]);
    index.put(&[doc("b.md", "---\naliases: [小本子]\n---\n# b")]).unwrap();
    assert_eq!(from_doc(&index, "a.md"), ["b.md"]);
    index.put(&[doc("b.md", "---\naliases: [大本子]\n---\n# b")]).unwrap();
    assert_eq!(broken(&index), ["a.md -> 小本子"]);
}

#[test]
fn 分不清的都列出来_近的在前() {
    let index = index(&[("甲/乙/a.md", "[[茶]]"), ("甲/茶.md", "一"), ("丙/丁/茶.md", "二")]);
    let links = index.links_from(id(HOME, "甲/乙/a.md"), &Scope::all()).unwrap();
    assert_eq!(goal(&links[0]), "甲/茶.md|丙/丁/茶.md");
    assert_eq!(to_doc(&index, "丙/丁/茶.md"), ["甲/乙/a.md"]);
    assert!(broken(&index).is_empty());
}

#[test]
fn 双链能指到别的来源_相对路径不能() {
    let index = index(&[("a.md", "[[云上的]] [[/云上的]] [图](云上的.md)"), ("只在本机.md", "# 只在本机")]);
    index.put(&[from("网盘", doc("深/云上的.md", "[[只在本机]]"))]).unwrap();
    let links = index.links_from(id(HOME, "a.md"), &Scope::all()).unwrap();
    assert_eq!(links.iter().map(goal).collect::<Vec<_>>(), ["深/云上的.md", "", ""]);
    assert_eq!(links[0].to[0].source, "网盘");
    assert_eq!(index.links_to(id(HOME, "只在本机.md"), 10, &Scope::all()).unwrap()[0].from.source, "网盘");
    // 本来源里有了，就不去别处找。
    index.put(&[doc("云上的.md", "# 近的")]).unwrap();
    let links = index.links_from(id(HOME, "a.md"), &Scope::all()).unwrap();
    assert!(links.iter().all(|link| link.to.len() == 1 && link.to[0].source == HOME));
}

#[test]
fn 自己指向自己的不算反向链接() {
    let index = index(&[("a.md", "# a\n\n[[a]] [[#标题]]")]);
    assert!(to_doc(&index, "a.md").is_empty());
    assert_eq!(from_doc(&index, "a.md"), ["a.md"]);
}

#[test]
fn 未链接的提及() {
    let index = index(&[
        ("茶经.md", "---\naliases: [Tea Classic]\n---\n# 茶经\n\n茶经自己提到自己不算。"),
        (
            "a.md",
            "# 甲\n\n陆羽写的茶经有三卷。\n\n- 读茶经，[[茶经]] 很好\n- 只有链接：[[茶经]]\n- 改了字的链接 [[茶经|那本书]]",
        ),
        ("b.md", "# 乙\n\n## 说说茶经\n\nThe tea classic is short, teaclassic is not a word.\n\n`茶经`\n"),
        ("c.md", "# 丙\n\n```\n茶经\n```\n\n茶叶经过这里。\n\n[茶经的网站](https://example.com/茶经)"),
    ]);
    assert_eq!(
        mentioned(&index, "茶经.md"),
        [
            "陆羽写的[茶经]有三卷。",
            "读[茶经]，茶经 很好",
            "说说[茶经]",
            "The [tea classic] is short, teaclassic is not a word.",
            "[茶经]"
        ]
    );
    let first = &index.mentions(id(HOME, "茶经.md"), 1, &Scope::all()).unwrap();
    assert_eq!((first.len(), first[0].name.as_str(), first[0].from.title.as_str()), (1, "茶经", "甲"));
    let names: Vec<_> =
        index.mentions(id(HOME, "茶经.md"), 9, &Scope::all()).unwrap().into_iter().map(|m| m.name).collect();
    assert_eq!(names[3], "tea classic", "照文里的写法给");
}

#[test]
fn 链接当中的字和旁边一样的字分得清() {
    let index = index(&[
        ("茶.md", "# 茶"),
        ("a.md", "**茶**，*茶*，[[茶]]，还是茶。"),
        ("b.md", "[[茶]]茶[[茶]]"),
        ("c.md", "[**茶**](茶.md) [茶](x.md) <https://茶.com>"),
    ]);
    assert_eq!(mentioned(&index, "茶.md"), ["[茶]，[茶]，茶，还是[茶]。", "茶[茶]茶"]);
}

#[test]
fn 题目里只有符号的没有提及() {
    let index = index(&[("a.md", "# ！！！\n\n正文"), ("b.md", "！！！ 正文")]);
    assert!(mentioned(&index, "a.md").is_empty());
}

#[test]
fn 没有这一篇时是空的() {
    let index = index(&[("a.md", "[[b]]")]);
    let nobody = id("别处", "没有.md");
    assert!(index.links_from(nobody, &Scope::all()).unwrap().is_empty());
    assert!(index.links_to(nobody, 10, &Scope::all()).unwrap().is_empty());
    assert!(index.mentions(nobody, 10, &Scope::all()).unwrap().is_empty());
    index.put_attachments(&[file("b.png")]).unwrap();
    assert!(index.mentions(id(HOME, "b.png"), 10, &Scope::all()).unwrap().is_empty(), "附件没有题目可提");
}

#[test]
fn 文件清单拿去就能解析链接() {
    let index = index(&[("茶/绿茶.md", "---\naliases: [龙井, 碧螺春]\n---\n"), ("a.md", "")]);
    index.put_attachments(&[file("图/1.png")]).unwrap();
    index.put(&[from("网盘", public(doc("b.md", "")))]).unwrap();
    let catalog = index.catalog(HOME, &Scope::all()).unwrap();
    let go = |target| resolve(target, &path("a.md"), &catalog).unwrap();
    assert_eq!(go("绿茶"), Resolution::Found(path("茶/绿茶.md")));
    assert_eq!(go("碧螺春"), Resolution::Found(path("茶/绿茶.md")));
    assert_eq!(go("1.png"), Resolution::Found(path("图/1.png")));
    assert_eq!(go("b"), Resolution::Missing, "别的来源不在里面");
}

#[derive(Deserialize)]
struct Suite {
    cases: Vec<Case>,
}

#[derive(Deserialize)]
struct Case {
    name: String,
    files: Vec<String>,
    #[serde(default)]
    aliases: BTreeMap<String, Vec<String>>,
    from: String,
    targets: BTreeMap<String, Vec<String>>,
}

impl Case {
    /// 直接拼出解析结果，目标里的怪字符不用先想办法写成 Markdown。
    fn document(&self, at: &str) -> Document {
        let mut document = doc(at, "");
        document.title = "题目".into();
        if let Some(names) = self.aliases.get(at) {
            let span = Span::new(0, 0);
            let field = Field { key: "aliases".into(), value: Value::List(names.clone()), span };
            document.analysis.front = Some(FrontMatter { span, fields: vec![field] });
        }
        if at == self.from {
            let link = |(at, target): (usize, &String)| Link {
                kind: LinkKind::Markdown,
                target: target.clone(),
                anchor: None,
                label: None,
                span: Span::new(at, at + 1),
                target_span: Span::new(at, at + 1),
            };
            document.analysis.links = self.targets.keys().enumerate().map(link).collect();
        }
        document
    }

    fn check(&self, index: &Index, how: &str) {
        let links = index.links_from(id(HOME, &self.from), &Scope::all()).unwrap();
        let got: BTreeMap<_, _> = links.iter().map(|link| (link.target.clone(), goal(link))).collect();
        // 空的目标指的是本篇，点了只在页内跳转，不算链接图里的一条。
        let want = self.targets.iter().filter(|(target, _)| !target.is_empty());
        let want: BTreeMap<_, _> = want.map(|(target, to)| (target.clone(), to.join("|"))).collect();
        assert_eq!(got, want, "{}（{how}）", self.name);
    }
}

#[test]
fn 和方言的一致性用例结果相同_先后放进来都一样() {
    let text = std::fs::read_to_string(concat!(env!("CARGO_MANIFEST_DIR"), "/../../dialect/resolve.json")).unwrap();
    let suite: Suite = serde_json::from_str(&text).unwrap();
    assert!(suite.cases.len() > 5);
    for case in &suite.cases {
        let all: BTreeSet<&String> = case.files.iter().chain([&case.from]).collect();
        let (documents, files): (Vec<_>, Vec<_>) = all.into_iter().partition(|at| path(at).is_markdown());
        let documents: Vec<_> = documents.into_iter().map(|at| case.document(at)).collect();
        let files: Vec<_> = files.into_iter().map(|at| file(at)).collect();
        let index = Index::in_memory().unwrap();
        index.put(&documents).unwrap();
        index.put_attachments(&files).unwrap();
        case.check(&index, "一起放");

        // 带链接的先来，目标一个个到；再全拿走，倒着放回来。
        let index = Index::in_memory().unwrap();
        let (mine, others): (Vec<_>, Vec<_>) = documents.into_iter().partition(|doc| doc.path.as_str() == case.from);
        index.put(&mine).unwrap();
        for other in &others {
            index.put(std::slice::from_ref(other)).unwrap();
        }
        files.iter().for_each(|file| index.put_attachments(std::slice::from_ref(file)).unwrap());
        case.check(&index, "链接先到");
        index.remove(&others.iter().map(|doc| doc.id).collect::<Vec<_>>()).unwrap();
        for other in others.iter().rev() {
            index.put(std::slice::from_ref(other)).unwrap();
        }
        case.check(&index, "拿走又放回来");
    }
}
