use super::{Page, Replace, Typed};
use crate::look::{LineKind, RunKind};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Style {
    Strong,
    Emphasis,
    Strike,
    Highlight,
    Code,
}

impl Style {
    const ALL: [Self; 5] = [Self::Strong, Self::Emphasis, Self::Strike, Self::Highlight, Self::Code];

    fn sign(self) -> &'static str {
        match self {
            Self::Strong => "**",
            Self::Emphasis => "*",
            Self::Strike => "~~",
            Self::Highlight => "==",
            Self::Code => "`",
        }
    }

    fn run(self) -> RunKind {
        match self {
            Self::Strong => RunKind::Strong,
            Self::Emphasis => RunKind::Emphasis,
            Self::Strike => RunKind::Strike,
            Self::Highlight => RunKind::Highlight,
            Self::Code => RunKind::Code,
        }
    }
}

/// 给选中的字加上样式，已经有了就去掉。没有选字时插入一对记号，光标停在中间。
///
/// 样式不能跨段，选了几行就一行行地加。
pub fn toggle(text: &str, caret: (u32, u32), style: Style) -> Option<Typed> {
    let page = Page::new(text);
    if !page.holds(caret) {
        return None;
    }
    let mut edits = Vec::new();
    for (start, end) in pieces(&page, caret) {
        if let Some(outer) = covering(&page, (start, end), style) {
            edits.extend(unwrap(&page, outer, style));
        } else {
            wrap(&page, (start, end), style, &mut edits);
        }
    }
    if !edits.is_empty() {
        return Some(select_words(&page, edits, caret, style));
    }
    let at = page.line_at(caret.0);
    if caret.0 != caret.1 || page.is_verbatim(at) || caret.0 < page.look.inner[at] {
        return None;
    }
    let width = u32::try_from(style.sign().len()).unwrap_or(1);
    // 刚插入的一对空记号，再按一次就收回去。
    let around = caret.0.checked_sub(width).map(|from| (from, (caret.0 + width).min(page.tail(at))));
    if let Some((from, to)) = around.filter(|&(from, to)| page.text(from, to) == style.sign().repeat(2)) {
        return Some(Typed { edits: vec![Replace::new(from, to, "")], select: (from, from) });
    }
    let middle = caret.0 + width;
    Some(Typed { edits: vec![Replace::new(caret.0, caret.0, style.sign().repeat(2))], select: (middle, middle) })
}

/// 选区在每一行里占的那一段，去掉两头的空格和各种记号。没有选字时，光标正在哪一段样式里就
/// 是哪一段。
fn pieces(page: &Page, (from, to): (u32, u32)) -> Vec<(u32, u32)> {
    let mut found = Vec::new();
    for at in page.line_at(from)..=page.line_at(to) {
        if page.is_verbatim(at) || page.line(at).kind == LineKind::TableRule {
            continue;
        }
        let (start, end) = (from.max(page.look.inner[at]), to.min(page.tail(at)));
        // 表格里一格一格地加。
        let cells = &page.line(at).cells;
        let parts = if cells.is_empty() {
            vec![(start, end)]
        } else {
            cells.iter().map(|c| (c.start.max(start), c.end.min(end))).collect()
        };
        for (mut start, mut end) in parts {
            if from == to && (start..=end).contains(&from) {
                found.push((from, from));
                continue;
            }
            let blank = |at: u32| matches!(page.units[at as usize], 9 | 32);
            while start < end && blank(start) {
                start += 1;
            }
            while end > start && blank(end - 1) {
                end -= 1;
            }
            if start < end {
                found.push((start, end));
            }
        }
    }
    found
}

/// 已经盖住这一段的同一种样式。
fn covering(page: &Page, (start, end): (u32, u32), style: Style) -> Option<(u32, u32)> {
    let line = page.line(page.line_at(start));
    let runs = line.runs.iter().filter(|run| run.kind == style.run());
    // 光标正好在两头外面不算在里面，不然没法接着写不带样式的字。
    let covers = |run: &&crate::look::Run| {
        if start == end { run.start < start && end < run.end } else { run.start <= start && end <= run.end }
    };
    runs.filter(covers).map(|run| (run.start, run.end)).next_back()
}

fn unwrap(page: &Page, (start, end): (u32, u32), style: Style) -> Vec<Replace> {
    let source = page.text(start, end);
    let is_sign = |c: char| style.sign().contains(c) || c == '_' && style.sign().contains('*');
    let most = match style {
        Style::Emphasis => 1,
        Style::Code => usize::MAX,
        _ => 2,
    };
    // 样式跨了行，这一行里就只有一头有记号。不是记号的字一个也不能删。
    let head = source.chars().take_while(|&c| is_sign(c)).take(most).count();
    let tail = source.chars().rev().take_while(|&c| is_sign(c)).take(most).count();
    let [head, tail] = [head, tail].map(|width| u32::try_from(width).unwrap_or(0));
    if head + tail > end - start {
        return Vec::new();
    }
    let edits = [Replace::new(start, start + head, ""), Replace::new(end - tail, end, "")];
    edits.into_iter().filter(|edit| edit.end > edit.start).collect()
}

/// 两头加上记号。里面原来同样的样式先去掉，免得套成两层。
fn wrap(page: &Page, (mut start, mut end): (u32, u32), style: Style, edits: &mut Vec<Replace>) {
    if start == end {
        return;
    }
    let line = page.line(page.line_at(start));
    for run in line.runs.iter().filter(|run| Style::ALL.iter().any(|s| s.run() == run.kind)) {
        // 选区切开了另一段样式，就把那一段整个包进来。
        if run.start < end && start < run.end && !(run.start <= start && end <= run.end) {
            (start, end) = (start.min(run.start), end.max(run.end));
        }
    }
    for run in line.runs.iter().filter(|run| run.kind == style.run() && start <= run.start && run.end <= end) {
        edits.extend(unwrap(page, (run.start, run.end), style));
    }
    let sign = style.sign();
    edits.push(Replace::new(start, start, sign));
    edits.push(Replace::new(end, end, sign));
}

/// 加完、去完以后，选中的还是原来那几个字，不含记号。
fn select_words(page: &Page, mut edits: Vec<Replace>, caret: (u32, u32), style: Style) -> Typed {
    // 同一处又删又加的，先删后加。
    edits.sort_by_key(|edit| (edit.start, edit.end, edit.text.is_empty()));
    let mut merged: Vec<Replace> = Vec::new();
    for edit in edits {
        match merged.last_mut() {
            Some(last) if last.end == edit.start && last.end > last.start && edit.start == edit.end => {
                last.text.push_str(&edit.text);
            }
            Some(last) if last.start == edit.start && last.start == last.end => {
                *last = Replace::new(last.start, edit.end, format!("{}{}", last.text, edit.text));
            }
            _ => merged.push(edit),
        }
    }
    let mut typed = Typed::keeping(merged, caret);
    if caret.0 == caret.1 {
        return typed;
    }
    let width = u32::try_from(style.sign().len()).unwrap_or(1);
    let grown = typed.edits.iter().any(|edit| edit.end == caret.1 && !edit.text.is_empty());
    // 末尾刚加的记号不选进来。
    if grown && caret.1 <= page.tail(page.line_at(caret.1)) {
        typed.select.1 = typed.select.1.saturating_sub(width).max(typed.select.0);
    }
    typed
}
