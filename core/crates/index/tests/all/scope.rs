//! 每一种查询都守着范围。

use markio_index::{Index, Place, Scope, Visibility};

use crate::common::{self, HOME, doc, file, from, id, path, public};

/// 一篇内部的和两篇公开的，互相连着，提到彼此。
fn library() -> Index {
    let index = Index::in_memory().unwrap();
    let inside = "---\ntags: [机密/合同, 公开过的]\n---\n# 底价表\n\n底价是八折，见 [[价目表]]。\n\n- [ ] 改底价\n";
    let outside =
        "# 价目表\n\n价目按年付。底价表不外传，见 [[底价表]] 和 [图](内部图.png)。 #公开过的\n\n- [ ] 更新价目\n";
    let guide = "# 使用指南\n\n先看 [[价目表]]，再看价目表的附注。\n";
    index
        .put(&[
            doc("销售/底价表.md", inside),
            public(doc("网站/价目表.md", outside)),
            public(from("帮助中心", doc("指南.md", guide))),
        ])
        .unwrap();
    index.put_attachments(&[file("网站/内部图.png")]).unwrap();
    index
}

fn titles(hits: &[markio_index::Hit]) -> Vec<&str> {
    let mut titles: Vec<_> = hits.iter().map(|hit| hit.doc.title.as_str()).collect();
    titles.sort_unstable();
    titles
}

#[test]
fn 只看公开的时_内部文档像不存在一样() {
    let index = library();
    let scope = Scope::public();
    assert_eq!(titles(&index.search("底价", 10, &Scope::all()).unwrap()), ["价目表", "底价表"]);
    assert_eq!(titles(&index.search("底价", 10, &scope).unwrap()), ["价目表"]);
    assert!(index.search("八折", 10, &scope).unwrap().is_empty());
    assert!(index.search("tag:机密", 10, &scope).unwrap().is_empty());
    assert!(index.search("path:销售", 10, &scope).unwrap().is_empty());
    assert!(index.passages("底价打几折？八折吗", 10, &scope).unwrap().iter().all(|p| p.doc.title == "价目表"));

    let tags: Vec<_> = index.tags(&scope).unwrap().into_iter().map(|tag| (tag.name, tag.docs)).collect();
    assert_eq!(tags, [("公开过的".to_owned(), 1)], "标签名和数目都不能带出内部的");
    assert!(index.tagged("机密", 10, &scope).unwrap().is_empty());
    assert_eq!(index.tagged("公开过的", 10, &scope).unwrap().len(), 1);
    let tasks: Vec<_> = index.open_tasks(10, &scope).unwrap().into_iter().map(|task| task.task.text).collect();
    assert_eq!(tasks, ["更新价目"]);
}

#[test]
fn 链接指到看不见的文档时_和断了的一样() {
    let index = library();
    let (inside, outside) = (id(HOME, "销售/底价表.md"), id(HOME, "网站/价目表.md"));
    let scope = Scope::public();
    let links = index.links_from(outside, &scope).unwrap();
    assert_eq!(links.len(), 2);
    assert!(links.iter().all(|link| link.to.is_empty()), "附件没公开，也看不见");
    let broken: Vec<_> = index.broken_links(10, &scope).unwrap().into_iter().map(|link| link.target).collect();
    assert_eq!(broken, ["底价表", "内部图.png"]);
    assert!(index.broken_links(10, &Scope::all()).unwrap().is_empty());

    assert!(index.links_from(inside, &scope).unwrap().is_empty());
    assert!(index.links_to(inside, 10, &scope).unwrap().is_empty());
    assert!(index.mentions(inside, 10, &scope).unwrap().is_empty());
    let from: Vec<_> = index.links_to(outside, 10, &scope).unwrap().into_iter().map(|link| link.from.title).collect();
    assert_eq!(from, ["使用指南"]);
    assert_eq!(index.links_to(outside, 10, &Scope::all()).unwrap().len(), 2);
    assert_eq!(index.mentions(outside, 10, &scope).unwrap().len(), 1);

    let catalog = index.catalog(HOME, &scope).unwrap();
    let found = markio_doc::links::resolve("底价表", &path("网站/价目表.md"), &catalog).unwrap();
    assert_eq!(found, markio_doc::links::Resolution::Missing);
}

#[test]
fn 限定来源和文件夹() {
    let index = library();
    let within = |places: Vec<Place>| Scope::within(Visibility::Internal, places);
    let search =
        |scope: &Scope| index.search("价目", 10, scope).unwrap().into_iter().map(|h| h.doc.title).collect::<Vec<_>>();
    assert_eq!(search(&within(vec![Place::source("帮助中心")])), ["使用指南"]);
    assert_eq!(search(&within(vec![Place::under(HOME, path("网站"))])), ["价目表"]);
    assert_eq!(search(&within(vec![Place::under(HOME, path("网站/价目表.md"))])), ["价目表"], "也可以是一篇");
    assert_eq!(search(&within(vec![Place::source("帮助中心"), Place::under(HOME, path("销售"))])).len(), 2);
    assert!(search(&within(vec![Place::under("帮助中心", path("网站"))])).is_empty(), "别的来源的同名文件夹不算");
    assert!(search(&within(vec![])).is_empty(), "一处都没给，就什么都看不到");
    let both = Scope::within(Visibility::Public, [Place::source(HOME)]);
    assert_eq!(search(&both), ["价目表"], "两个条件都要满足");
}

#[test]
fn 文件夹的名字要整个对上() {
    let index =
        common::index(&[("工作/a.md", "正文"), ("工作2/b.md", "正文"), ("工作.md", "正文"), ("工%/c.md", "正文")]);
    let search = |folder: &str| -> Vec<String> {
        let scope = Scope::within(Visibility::Internal, [Place::under(HOME, path(folder))]);
        index.search("正文", 10, &scope).unwrap().into_iter().map(|hit| hit.doc.path.to_string()).collect()
    };
    assert_eq!(search("工作"), ["工作/a.md"]);
    assert_eq!(search("工%"), ["工%/c.md"], "不是通配符");
    assert_eq!(search("工作.md"), ["工作.md"]);
}

#[test]
fn 来源的名字是什么都不会出错() {
    let index = Index::in_memory().unwrap();
    let odd = ["", "'; DROP TABLE doc; --", "\"]", "网盘\0", "null"];
    for source in odd {
        index.put(&[from(source, doc("a.md", "正文"))]).unwrap();
    }
    for source in odd {
        let scope = Scope::within(Visibility::Internal, [Place::source(source)]);
        let hits = index.search("正文", 10, &scope).unwrap();
        assert_eq!(hits.iter().map(|hit| hit.doc.source.as_str()).collect::<Vec<_>>(), [source]);
        assert_eq!(index.known(source).unwrap().len(), 1);
    }
    assert_eq!(index.search("正文", 10, &Scope::all()).unwrap().len(), odd.len());
}

#[test]
fn 范围存成文本再读回来还是一样的() {
    let scope = Scope::within(Visibility::Public, [Place::source("a"), Place::under("b", path("c/d"))]);
    let text = serde_json::to_string(&scope).unwrap();
    assert_eq!(serde_json::from_str::<Scope>(&text).unwrap(), scope);
}
