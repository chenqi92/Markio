//! 标签和任务。

use markio_doc::edit;
use markio_index::{Document, Index, Scope};

use crate::common::{HOME, doc, id, index};

fn tags(index: &Index) -> Vec<String> {
    index.tags(&Scope::all()).unwrap().iter().map(|tag| format!("{} {}", tag.name, tag.docs)).collect()
}

fn tagged(index: &Index, tag: &str) -> Vec<String> {
    index.tagged(tag, 10, &Scope::all()).unwrap().into_iter().map(|doc| doc.path.to_string()).collect()
}

#[test]
fn 标签按篇计数_下级算在上级里() {
    let index = index(&[
        ("a.md", "#读书/唐代 #读书/唐代 #读书/宋代"),
        ("b.md", "---\ntags: [读书, Rust]\n---\n"),
        ("c.md", "#rust #RUST/async"),
        ("d.md", "#Rust"),
    ]);
    assert_eq!(tags(&index), ["Rust 3", "读书 2", "RUST/async 1", "读书/唐代 1", "读书/宋代 1"]);
    assert_eq!(tagged(&index, "读书").len(), 2);
    assert_eq!(tagged(&index, "#读书/唐代"), ["a.md"]);
    assert_eq!(tagged(&index, "RUST").len(), 3);
    assert!(tagged(&index, "唐代").is_empty(), "下级要连着上级写");
    assert!(tagged(&index, "").is_empty());
    assert_eq!(index.tagged("读书", 1, &Scope::all()).unwrap().len(), 1);
}

#[test]
fn 标签没人用了就没有了() {
    let index = index(&[("a.md", "#茶 #水")]);
    index.put(&[doc("a.md", "#茶")]).unwrap();
    assert_eq!(tags(&index), ["茶 1"]);
    index.remove(&[id(HOME, "a.md")]).unwrap();
    assert!(tags(&index).is_empty());
}

#[test]
fn 没做完的任务_能拿去勾选() {
    let text = "# 待办\n\n- [ ] 买茶\n  - [ ] 绿茶\n- [x] 换水\n- [ ] 寄信\n";
    let index = Index::in_memory().unwrap();
    let dated = |at: &str, text: &str, modified_ms| Document { modified_ms, ..doc(at, text) };
    index.put(&[dated("旧.md", "- [ ] 旧的", 1), dated("新.md", text, 2), dated("无.md", "- 不是任务", 3)]).unwrap();
    let tasks = index.open_tasks(10, &Scope::all()).unwrap();
    let texts: Vec<_> = tasks.iter().map(|task| task.task.text.as_str()).collect();
    assert_eq!(texts, ["买茶", "绿茶", "寄信", "旧的"], "新改的文档在前，做完的不在里面");
    assert_eq!(index.open_tasks(2, &Scope::all()).unwrap().len(), 2);

    let edits = edit::set_task(text, &tasks[1].task, true).unwrap();
    let done = edit::apply(text, &edits).unwrap();
    assert!(done.contains("- [x] 绿茶") && done.contains("- [ ] 买茶"));
    index.put(&[dated("新.md", &done, 4)]).unwrap();
    assert_eq!(index.open_tasks(10, &Scope::all()).unwrap().len(), 3);
}
