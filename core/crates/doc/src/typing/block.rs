use super::{Page, Replace, Typed};
use crate::look::{BulletKind, LineKind};

/// 一段是什么。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Block {
    Body,
    /// 1 到 6。
    Heading(u8),
    Dot,
    Number,
    Task,
    Quote,
}

/// 把选中的几段换成 `block`。都已经是了就换回正文。
pub fn set_block(text: &str, caret: (u32, u32), block: Block) -> Option<Typed> {
    let page = Page::new(text);
    if !page.holds(caret) {
        return None;
    }
    let (first, last) = (page.line_at(caret.0), page.line_at(caret.1));
    let can_change = |at: &usize| {
        let blank = page.is_blank_line(*at) && first != last;
        !page.is_verbatim(*at) && !page.is_table(*at) && !blank && page.line(*at).kind != LineKind::Rule
    };
    let lines: Vec<usize> = (first..=last).filter(can_change).collect();
    if lines.is_empty() {
        return None;
    }
    let target = if lines.iter().all(|&at| is_already(&page, at, block)) { Block::Body } else { block };
    if block == Block::Quote {
        return Some(quote(&page, &lines, target == Block::Quote, caret));
    }
    let mut number = 0;
    let edits = lines.iter().filter_map(|&at| {
        let (start, end) = sign(&page, at);
        number += 1;
        let new = match target {
            Block::Heading(level) => format!("{} ", "#".repeat(usize::from(level.clamp(1, 6)))),
            Block::Dot => "- ".to_owned(),
            Block::Number => format!("{number}. "),
            Block::Task => "- [ ] ".to_owned(),
            Block::Body | Block::Quote => String::new(),
        };
        (page.text(start, end) != new).then(|| Replace::new(start, end, new))
    });
    Some(Typed::keeping(edits.collect(), caret))
}

/// 这一行开头表示它是什么的记号：`## `、`- `、`1. `、`- [ ] `。
fn sign(page: &Page, at: usize) -> (u32, u32) {
    let line = page.line(at);
    if let Some(bullet) = line.bullet {
        return (bullet.start, bullet.end);
    }
    let inner = page.look.inner[at];
    if let LineKind::Heading(_) = line.kind {
        let source = page.text(inner, page.tail(at));
        let rest = source.trim_start_matches('#');
        if rest.len() < source.len() {
            let width = source.len() - rest.trim_start_matches([' ', '\t']).len();
            return (inner, inner + u32::try_from(width).unwrap_or(0));
        }
    }
    (inner, inner)
}

fn is_already(page: &Page, at: usize, block: Block) -> bool {
    let line = page.line(at);
    let bullet = line.bullet.map(|bullet| bullet.kind);
    match block {
        Block::Body => false,
        Block::Heading(level) => line.kind == LineKind::Heading(level),
        Block::Dot => bullet == Some(BulletKind::Dot),
        Block::Number => bullet == Some(BulletKind::Number),
        Block::Task => matches!(bullet, Some(BulletKind::Task { .. })),
        Block::Quote => line.quote > 0,
    }
}

/// 引用要连着中间的空行一起加，不然会断成几块。
fn quote(page: &Page, lines: &[usize], add: bool, caret: (u32, u32)) -> Typed {
    let (first, last) = (lines[0], lines[lines.len() - 1]);
    let edit = |at: usize| {
        let (start, inner) = (page.line(at).start, page.look.inner[at]);
        if add {
            return Some(Replace::new(start, start, if page.is_blank_line(at) && first != last { ">" } else { "> " }));
        }
        let head = page.text(start, inner);
        let from = head.find('>')?;
        let width = if head[from + 1..].starts_with([' ', '\t']) { 2 } else { 1 };
        let start = start + u32::try_from(from).unwrap_or(0);
        Some(Replace::new(start, start + width, ""))
    };
    Typed::keeping((first..=last).filter_map(edit).collect(), caret)
}
