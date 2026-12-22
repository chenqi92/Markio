//! 放进来、覆盖、去掉。

use markio_base::DocId;
use markio_doc::{BlockKind, Span};
use markio_index::{Document, Index, Scope};

use crate::common::{HOME, doc, file, from, id, index, path, public};

fn titles(index: &Index, query: &str) -> Vec<String> {
    index.search(query, 100, &Scope::all()).unwrap().into_iter().map(|hit| hit.doc.title).collect()
}

/// 每张表都清干净了，没有留下谁也不认的行。
fn assert_empty(index: &Index) {
    assert!(index.known(HOME).unwrap().is_empty());
    assert!(index.tags(&Scope::all()).unwrap().is_empty());
    assert!(index.open_tasks(9, &Scope::all()).unwrap().is_empty());
    assert!(index.broken_links(9, &Scope::all()).unwrap().is_empty());
}

#[test]
fn 同一个编号覆盖旧的() {
    let index = index(&[("a.md", "# 旧题目\n\n旧的正文 #旧标签\n\n- [ ] 旧任务\n\n[[旧目标]]")]);
    assert_eq!(index.put(&[doc("a.md", "# 新题目\n\n新的正文")]).unwrap(), 1);
    assert!(titles(&index, "旧").is_empty());
    assert_eq!(titles(&index, "正文"), ["新题目"]);
    index.remove(&[id(HOME, "a.md")]).unwrap();
    assert_empty(&index);
}

#[test]
fn 哈希没变的跳过_可见级别和时间照样更新() {
    let index = index(&[("a.md", "正文")]);
    assert_eq!(index.put(&[doc("a.md", "正文")]).unwrap(), 0);
    assert!(index.search("正文", 9, &Scope::public()).unwrap().is_empty());
    let newer = Document { modified_ms: 7, ..public(doc("a.md", "正文")) };
    assert_eq!(index.put(&[newer]).unwrap(), 0, "不用重新切词");
    assert_eq!(index.search("正文", 9, &Scope::public()).unwrap()[0].doc.modified_ms, 7);
    index.put(&[doc("a.md", "正文")]).unwrap();
    assert!(index.search("正文", 9, &Scope::public()).unwrap().is_empty(), "撤回公开马上生效");
}

#[test]
fn 正文没变题目变了也要重新放() {
    let index = index(&[("a.md", "正文")]);
    let renamed = Document { title: "换个题目".into(), ..doc("a.md", "正文") };
    assert_eq!(index.put(&[renamed]).unwrap(), 1);
    assert_eq!(titles(&index, "换个"), ["换个题目"]);
}

#[test]
fn 换了位置还是同一篇() {
    let index = index(&[("旧/a.md", "正文")]);
    let moved = Document { path: path("新/b.md"), ..doc("旧/a.md", "正文") };
    assert_eq!(index.put(&[moved]).unwrap(), 1);
    assert_eq!(titles(&index, "path:旧"), Vec::<String>::new());
    assert_eq!(titles(&index, "path:新"), ["b"]);
    assert_eq!(index.known(HOME).unwrap().len(), 1);
}

#[test]
fn 同一个位置换了编号就是换了一篇() {
    let index = index(&[("a.md", "旧的正文"), ("b.md", "[[a]]")]);
    let other = Document { id: DocId::generate(), ..doc("a.md", "新的正文") };
    let (old, new) = (id(HOME, "a.md"), other.id);
    index.put(&[other]).unwrap();
    assert_eq!(titles(&index, "正文").len(), 1);
    assert!(index.links_to(old, 9, &Scope::all()).unwrap().is_empty());
    assert_eq!(index.links_to(new, 9, &Scope::all()).unwrap().len(), 1, "链接改指新的那篇");
    // 两篇对调位置，一批放进来。
    let swapped =
        [Document { path: path("b.md"), ..doc("a.md", "甲") }, Document { path: path("a.md"), ..doc("b.md", "乙") }];
    index.put(&swapped).unwrap();
    assert!(index.known(HOME).unwrap().len() <= 2);
}

#[test]
fn 一批里有重复的_以最后一个为准() {
    let index = Index::in_memory().unwrap();
    index.put(&[doc("a.md", "第一版"), doc("a.md", "第二版")]).unwrap();
    assert!(titles(&index, "第一").is_empty());
    assert_eq!(titles(&index, "第二").len(), 1);
}

#[test]
fn 去掉以后什么都不剩() {
    let text = "---\naliases: [别名]\n---\n# 题目\n\n正文 #标签 [[没有]]\n\n- [ ] 任务\n";
    let index = index(&[("a.md", text), ("b.md", text)]);
    index.put_attachments(&[file("c.png")]).unwrap();
    let ids = [id(HOME, "a.md"), id(HOME, "c.png"), id(HOME, "没有.md")];
    assert_eq!(index.remove(&ids).unwrap(), 2, "本来就没有的不算");
    assert_eq!(index.remove(&ids).unwrap(), 0);
    assert_eq!(titles(&index, "正文").len(), 1);
    assert_eq!(index.remove(&[id(HOME, "b.md")]).unwrap(), 1);
    assert_empty(&index);
}

#[test]
fn 去掉整个来源() {
    let index = index(&[("a.md", "正文"), ("b.md", "正文")]);
    index.put(&[from("网盘", doc("a.md", "正文"))]).unwrap();
    assert_eq!(index.remove_source(HOME).unwrap(), 2);
    assert_eq!(index.remove_source(HOME).unwrap(), 0);
    assert_eq!(titles(&index, "正文").len(), 1);
}

#[test]
fn 附件变成文档_文档变成附件() {
    let index = Index::in_memory().unwrap();
    index.put_attachments(&[file("a.md")]).unwrap();
    assert_eq!(index.known(HOME).unwrap()[0].hash, None);
    assert_eq!(index.put(&[doc("a.md", "正文")]).unwrap(), 1);
    assert_eq!(titles(&index, "正文").len(), 1);
    index.put_attachments(&[file("a.md")]).unwrap();
    assert!(titles(&index, "正文").is_empty());
}

#[test]
fn 奇怪的文档不会出错() {
    let index = Index::in_memory().unwrap();
    let long = "长".repeat(200_000);
    let deep = format!("{}底", "> ".repeat(200));
    let many: String = (0..3000).map(|at| format!("- [ ] 第{at}条 [[目标{at}]] #标签{at}\n")).collect();
    for (at, text) in [("空.md", ""), ("零.md", "\0\0"), ("长.md", &long), ("深.md", &deep), ("多.md", &many)] {
        index.put(&[doc(at, text)]).unwrap();
    }
    assert_eq!(index.known(HOME).unwrap().len(), 5);
    assert_eq!(index.open_tasks(usize::MAX, &Scope::all()).unwrap().len(), 3000);
    assert_eq!(titles(&index, "\"第2999条\""), ["多"]);
}

#[test]
fn 位置和下标对不上的解析结果不会出错() {
    let index = Index::in_memory().unwrap();
    let mut document = doc("a.md", "# 甲\n\n见 [[乙]] 和 [丙](c.md)\n\n## 乙\n\n- [ ] 正文\n");
    let analysis = &mut document.analysis;
    analysis.headings.truncate(1);
    analysis.blocks.reverse();
    for (at, block) in analysis.blocks.iter_mut().enumerate() {
        block.section = Some(at + 7);
        block.span = Span::new(block.span.end, block.span.start);
    }
    for link in &mut analysis.links {
        link.span = Span::new(usize::MAX, 1);
    }
    index.put(&[document]).unwrap();
    assert_eq!(titles(&index, "正文").len(), 1);
    assert_eq!(index.broken_links(9, &Scope::all()).unwrap().len(), 2);
    let block = index.search("正文", 9, &Scope::all()).unwrap().remove(0).block.unwrap();
    assert_eq!((block.kind, block.section), (BlockKind::ListItem, Vec::<String>::new()));
}
