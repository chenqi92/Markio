use std::cell::RefCell;

use markio_doc::render::{Address, LinkRequest, RenderOptions, render};

use super::*;
use crate::publish::pictures::Cleaned;

fn change(path: &str) -> Change {
    let hash = Some(ContentHash::of(path.as_bytes()));
    Change { path: path.parse().unwrap(), doc: DocId::generate(), hash, size: 10, modified_ms: None, rev: 1 }
}

fn read(text: &str, files: &[&str]) -> (Draft, Vec<String>) {
    let files = Files::new(files.iter().map(|path| change(path)).collect(), vec![]);
    let (draft, wanted) = Draft::read(change("帮助/甲.md"), text.to_owned(), &files).unwrap();
    (draft, wanted.into_iter().map(|(file, _)| file.path.to_string()).collect())
}

/// 排版时会问到的每个目标，都要先从原文里找得出来。找漏一处，预览里就少报一处。
#[test]
fn 排版时问的目标都看过() {
    let text = "[[乙]] [[乙#节|别名]] ![[图.png|300]] ![[丙]] [x](乙.md) [x](a%20b.md#节) [x](<a b.md>) \
        ![说明](图.png \"题目\") [x][远] [远][] [![](图.png)](乙.md) <a href=\"a%20b.md?x=1\">y</a> <img src=\" 图.png \">\n\n\
        <div><a href=\"丁.md\">z</a><img src=\"图&#46;png\"></div>\n\n\
        # 题目 [[戊]]\n\n> [!note] 提示 [[己]]\n> [x](庚.md)\n\n| a |\n|---|\n| [[辛\\|别名]] |\n\n- [ ] [[壬]]\n\n\
        正文[^1]\n\n[^1]: 脚注 [[癸]]\n\n[远]: ./子.md \"题目\"\n";
    let asked = RefCell::new(vec![]);
    let resolve = |request: &LinkRequest<'_>| {
        asked.borrow_mut().push(request.target.to_owned());
        Address::Missing
    };
    render(text, &RenderOptions::public(&resolve));
    let asked = asked.into_inner();
    assert!(asked.len() >= 20, "{asked:?}");
    let known = read(text, &[]).0.goes();
    for target in &asked {
        assert!(known.contains_key(target), "漏了 {target}");
    }
}

#[test]
fn 每个链接指到哪里() {
    let text =
        "[[乙]] [[图]] ![](图.png) [表](名单.xlsx) [[同名]] [[没有]] [[#节]] [x](https://example.com) ![](../图.png)\n";
    let (draft, wanted) = read(text, &["帮助/乙.md", "图.png", "名单.xlsx", "一/同名.md", "二/同名.md"]);
    let leads: Vec<&str> = draft
        .targets
        .iter()
        .map(|target| match &target.leads {
            Leads::Here => "这里",
            Leads::Doc(..) => "文档",
            Leads::File(_) => "图片",
            Leads::Unfit(_) => "不能公开",
            Leads::Unsure(paths) if paths.len() == 2 => "说不准",
            Leads::Unsure(_) => "数目不对",
            Leads::Missing => "没有",
        })
        .collect();
    assert_eq!(leads, ["文档", "没有", "图片", "不能公开", "说不准", "没有", "这里", "图片"], "站外的不算");
    assert_eq!(wanted, ["图.png"], "同一张只读一遍");
    assert_eq!(draft.uses(), ["同名", "名单.xlsx", "图", "图.png", "没有"], "断了的也记着，以后补上了要重新看");
}

#[test]
fn 图片换了编号就变挪了位置不变() {
    let shown = |text: &str, path: &str, original: &str, outcome: Result<Cleaned, String>| {
        let mut draft = read(text, &[path]).0;
        let original = ContentHash::of(original.as_bytes());
        let path = path.parse().unwrap();
        draft.attached.push(Attached { path, original, size: 1, kind: FileKind::Png, outcome, body: None });
        draft.attachments()
    };
    let bad = || Err("不行".to_owned());
    let first = shown("![](图.png)", "图.png", "一", bad());
    assert_eq!(shown("![](图.png) 别的字 ![](图.png)", "图.png", "一", bad()), first);
    assert_eq!(shown("![](图.png)", "附件/图.png", "一", bad()), first, "挪了位置");
    assert_ne!(shown("![](图.png)", "图.png", "二", bad()), first, "换了一张");
    assert_ne!(read("![](图.png)", &["图.png"]).0.attachments(), first, "读不到了");
    assert_eq!(read("没有图", &[]).0.attachments(), read("[[断了]]", &[]).0.attachments());
}

#[test]
fn 太长的只看开头的属性() {
    let long = format!("---\npublish: true\ntitle: 长\n---\n[[乙]] {}", "字".repeat(LONGEST / 3));
    let (draft, wanted) = read(&long, &["乙.md"]);
    assert!(draft.too_long && draft.wish.public && draft.targets.is_empty() && wanted.is_empty());
    assert_eq!(draft.wish.title.as_deref(), Some("长"));
}
