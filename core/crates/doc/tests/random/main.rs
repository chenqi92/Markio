//! 随机拼出来的文档：不许崩溃，不许给出切不准的位置，不许改到别处，不许漏出脚本和密码。
//!
//! 平时跑几千篇；改了解析相关的代码以后，用 `MARKIO_RANDOM_ROUNDS=200000` 多跑一些。

// 测试的辅助函数断言失败也该当场停下，clippy.toml 只管得到带 `#[test]` 的函数。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod dice;
mod html;

use std::collections::HashSet;

use markio_doc::edit::{apply, remove_field, set_field, set_link_target, set_task};
use markio_doc::{Analysis, BlockKind, Link, LinkKind, Span, analyze};

use dice::{Dice, NAMES, PROPERTIES, random_value, rounds};

fn cut(text: &str, span: Span) -> &str {
    text.get(span.start..span.end).unwrap_or_else(|| panic!("{span:?} 切在了字中间或出了界：{text:?}"))
}

fn check_spans(text: &str, got: &Analysis) {
    for link in &got.links {
        cut(text, link.span);
        let target = cut(text, link.target_span);
        if matches!(link.kind, LinkKind::Wiki | LinkKind::Embed) {
            assert_eq!(target, link.target, "{text:?}");
        }
        assert!(!target.is_empty() || link.target.is_empty() || lost_definition(text), "{link:?} 没找到目标：{text:?}");
    }
    for tag in &got.tags {
        let source = cut(text, tag.span);
        assert_eq!(source.trim_matches(['#', '/']).trim(), tag.name, "{text:?}");
    }
    for task in &got.tasks {
        cut(text, task.span);
        assert!([" ", "x", "X"].contains(&cut(text, task.mark)), "{task:?} {text:?}");
        assert_eq!(cut(text, Span::new(task.mark.start - 1, task.mark.start)), "[", "{text:?}");
        assert_eq!(cut(text, Span::new(task.mark.end, task.mark.end + 1)), "]", "{text:?}");
    }
    for field in got.front.iter().flat_map(|front| &front.fields) {
        assert!(cut(text, field.span).contains(':'), "{text:?}");
    }
}

/// 提示块的标题整个是一条链接定义时，解析器收下定义却不留位置，只有这种情况找不到目标。
fn lost_definition(text: &str) -> bool {
    text.lines().any(|line| line.split_once("[!").is_some_and(|(_, rest)| rest.contains("[r]:")))
}

fn check_blocks(text: &str, got: &Analysis) {
    let mut last = 0;
    for block in &got.blocks {
        cut(text, block.span);
        assert!(block.span.start >= last, "{block:?} 和前一块重叠：{text:?}");
        last = block.span.end;
        assert!(block.section.is_none_or(|at| at < got.headings.len()));
        assert!(block.kind != BlockKind::Credential || block.text.is_empty());
    }
    let anchors: HashSet<_> = got.headings.iter().map(|h| &h.anchor).collect();
    assert_eq!(anchors.len(), got.headings.len(), "锚点重复：{text:?}");
}

#[test]
fn 随机文档的位置都切得准() {
    for seed in 1..=rounds() {
        let text = Dice::of(seed).document();
        let got = analyze(&text);
        check_spans(&text, &got);
        check_blocks(&text, &got);
    }
}

/// 改了一个以后，它变成想要的，别的都没变。
fn check_links(before: &Analysis, after: &Analysis, changed: &Link, want: &str, context: &str) {
    assert_eq!(before.links.len(), after.links.len(), "{context}");
    for (old, new) in before.links.iter().zip(&after.links) {
        assert_eq!((old.kind, &old.anchor), (new.kind, &new.anchor), "{context}");
        // 图片的说明里套着双链，而双链显示的就是目标，那说明也会跟着变。
        let wraps = old.span.start < changed.span.start && changed.span.end < old.span.end;
        assert!(old.label == new.label || wraps, "{context}");
        let want = if old.target_span == changed.target_span { want } else { &old.target };
        let same = new.target == want
            // 双链里不能直接写的字会编码，按解析规则还是找得到同一个文件。
            || (matches!(new.kind, LinkKind::Wiki | LinkKind::Embed)
                && percent_encoding::percent_decode_str(&new.target).decode_utf8_lossy() == want);
        assert!(same, "{:?} 不是 {want:?}：{context}", new.target);
    }
}

#[test]
fn 改链接只改到那一处() {
    for seed in 1..=rounds() {
        let mut dice = Dice::of(seed);
        let text = dice.document();
        let before = analyze(&text);
        let links: Vec<_> =
            before.links.iter().filter(|l| l.kind != LinkKind::Auto && !l.target_span.is_empty()).collect();
        if links.is_empty() {
            continue;
        }
        let link = links[dice.below(links.len())];
        // 第一段带冒号的会被当成网址，那是另一回事。
        let want = format!("{}{}", dice.pick(&["./", "/茶", "茶"]), dice.join(NAMES, 6));
        let edits = match set_link_target(&text, link, &want) {
            Ok(edits) => edits,
            // 括号一半在目标里、一半在 `#标题` 里，换掉目标就配不上了；行首的反引号靠目标里的
            // 反引号才不是代码块。换不了的宁可拒绝。
            Err(_) if link.anchor.as_ref().is_some_and(|anchor| anchor.contains(')')) => continue,
            Err(_) if link.target.contains('`') => continue,
            Err(error) => panic!("{error:?} {link:?} {want:?} {text:?}"),
        };
        let changed = apply(&text, &edits).unwrap();
        check_links(&before, &analyze(&changed), link, &want, &format!("{text:?} 改成 {changed:?}"));
    }
}

#[test]
fn 勾选只改到那一处() {
    for seed in 1..=rounds() {
        let mut dice = Dice::of(seed);
        let text = format!("{}\n- [ ] {}", dice.document(), dice.document());
        let before = analyze(&text);
        if before.tasks.is_empty() {
            continue;
        }
        let at = dice.below(before.tasks.len());
        let task = &before.tasks[at];
        let changed = apply(&text, &set_task(&text, task, !task.done).unwrap()).unwrap();
        let mut want = before.clone();
        want.tasks[at].done = !task.done;
        assert_eq!(analyze(&changed), want, "{text:?}");
    }
}

#[test]
fn 改属性不影响别的() {
    for seed in 1..=rounds() {
        let mut dice = Dice::of(seed);
        let newline = dice.pick(&["\n", "\r\n"]);
        let fields: Vec<_> = (0..dice.below(8)).map(|_| dice.pick(PROPERTIES)).collect();
        let body = dice.pick(&["", "正文", "\n# 题\n", "---\n", "- x"]);
        let text = match dice.below(4) {
            0 => body.to_owned(),
            _ => format!("---{newline}{}{newline}---{newline}{body}", fields.join(newline)),
        };
        let key = dice.pick(&["a", "b", "c", "tags", "list", "d", "e", "f", "g", "新的", "带: 冒号"]);
        let value = random_value(&mut dice);
        // 原来就写坏了的（几行接不上），改动可能和坏掉的部分连成别的意思，这时要拒绝，不能硬写。
        let broken = ["看不懂", "- z", "没写完"].iter().any(|bad| text.contains(bad));
        let edits = match set_field(&text, key, &value) {
            Ok(edits) => edits,
            Err(_) if broken => continue,
            Err(error) => panic!("{error:?} {key} {value:?} {text:?}"),
        };
        let changed = apply(&text, &edits).unwrap();
        let got = analyze(&changed).front.unwrap();
        assert_eq!(got.get(key), Some(&value), "{text:?} 改成 {changed:?}");
        assert!(set_field(&changed, key, &value).unwrap().is_empty(), "同样的值再写一遍不该有改动");
        let Ok(gone) = remove_field(&changed, key) else {
            assert!(broken, "{key} {changed:?}");
            continue;
        };
        let removed = apply(&changed, &gone).unwrap();
        assert!(analyze(&removed).front.is_none_or(|front| front.get(key).is_none()), "{changed:?}");
        assert!(removed.ends_with(body), "{removed:?}");
    }
}
