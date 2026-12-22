use super::*;
use crate::analyze;

fn edit(start: usize, end: usize, text: &str) -> Edit {
    Edit::new(Span::new(start, end), text)
}

#[test]
fn 几处一起改_顺序不限() {
    let text = "一二三";
    assert_eq!(apply(text, &[edit(6, 9, "c"), edit(0, 3, ""), edit(3, 3, "a"), edit(3, 3, "b")]).unwrap(), "ab二c");
    assert_eq!(apply(text, &[]).unwrap(), text);
    assert_eq!(apply(text, &[edit(9, 9, "!")]).unwrap(), "一二三!");
    assert_eq!(apply(text, &[edit(0, 3, "x"), edit(3, 6, "y")]).unwrap(), "xy三", "紧挨着不算重叠");
}

#[test]
fn 位置不对的一处也不改() {
    let text = "一二三";
    for bad in [
        vec![edit(0, 10, "")],
        vec![edit(12, 12, "")],
        vec![edit(3, 0, "")],
        vec![edit(1, 3, "")],
        vec![edit(0, 1, "")],
        vec![edit(0, 6, "a"), edit(3, 9, "b")],
        vec![edit(0, 6, "a"), edit(3, 3, "b")],
        vec![edit(usize::MAX, usize::MAX, "")],
    ] {
        let error = apply(text, &bad).unwrap_err();
        assert!(error.is(markio_base::Code::Invalid), "{bad:?}");
    }
}

#[test]
fn 勾选只改一个字() {
    let text = "- [ ] 一\r\n- [X] 二\r\n";
    let tasks = analyze(text).tasks;
    assert_eq!(set_task(text, &tasks[0], true).unwrap(), [edit(3, 4, "x")]);
    assert!(set_task(text, &tasks[0], false).unwrap().is_empty());
    assert!(set_task(text, &tasks[1], true).unwrap().is_empty(), "大写的 X 也是勾上了");
    let undone = apply(text, &set_task(text, &tasks[1], false).unwrap()).unwrap();
    assert_eq!(undone, "- [ ] 一\r\n- [ ] 二\r\n");
}

#[test]
fn 拿旧的结果去改新的文字要报冲突() {
    let text = "- [ ] 一 [[茶]]";
    let old = analyze(text);
    for newer in ["新加一行\n- [ ] 一", "- [", "", "- 「 」"] {
        let error = set_task(newer, &old.tasks[0], true).unwrap_err();
        assert!(error.is(markio_base::Code::Conflict), "{newer:?}");
    }
    assert!(set_link_target("短", &old.links[0], "水").unwrap_err().is(markio_base::Code::Conflict));
}

#[test]
fn 改链接目标() {
    let change = |text: &str, target: &str| {
        apply(text, &set_link_target(text, &analyze(text).links[0], target).unwrap()).unwrap()
    };
    assert_eq!(change("见 [[茶#源|经]]。", "读书/水"), "见 [[读书/水#源|经]]。");
    assert_eq!(change("[[#源]]", "水"), "[[水#源]]");
    assert_eq!(change("[x](<a b.md> 't')", "c d.md"), "[x](<c d.md> 't')");
    assert_eq!(change("[x]()", "水.md"), "[x](水.md)");
    assert_eq!(change("[x](茶.md)", "https://a.com/?q=茶"), "[x](https://a.com/?q=茶)");
    assert_eq!(change("![[图.png|300]]", "图/二.png"), "![[图/二.png|300]]");
    assert_eq!(change("[a][r] [b][r]\n\n[r]: x.md", "y.md"), "[a][r] [b][r]\n\n[r]: y.md");
    let text = "[x](茶.md) <https://a.com>";
    let links = analyze(text).links;
    assert!(set_link_target(text, &links[0], "茶.md").unwrap().is_empty());
    for bad in ["", " ", "a\nb"] {
        assert!(set_link_target(text, &links[0], bad).is_err());
    }
    assert!(set_link_target(text, &links[1], "水.md").unwrap_err().is(markio_base::Code::Unsupported));
}
