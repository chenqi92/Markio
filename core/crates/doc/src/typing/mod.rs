//! 按下回车、退格、Tab，点了加粗、标题这些按钮，文字该怎么改。
//!
//! 都定在这里，四端才会一个样。没有特别的就返回 `None`，照系统平常的来。位置按 UTF-16 算。
//!
//! 回车是另起一段，不是换行：Markdown 里只换一行，前后还是同一段。

mod block;
mod inline;
mod keys;

pub use block::{Block, set_block};
pub use inline::{Style, toggle};
pub use keys::{backspace, check, enter, insert, tab};

use crate::look::{Line, LineKind, Look, look};

/// 一次按键要改的地方。
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Typed {
    /// 从前往后，互不重叠，位置都按改之前的算。
    pub edits: Vec<Replace>,
    /// 改完以后选区的两头。
    pub select: (u32, u32),
}

/// 把 `start` 到 `end` 换成 `text`。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Replace {
    pub start: u32,
    pub end: u32,
    pub text: String,
}

/// 一篇文字和它的样子。
struct Page {
    units: Vec<u16>,
    look: Look,
}

impl Page {
    fn new(text: &str) -> Self {
        Self { units: text.encode_utf16().collect(), look: look(text) }
    }

    /// 选区要在文字里面，不能切开一个字。
    fn holds(&self, (start, end): (u32, u32)) -> bool {
        let whole = |at: u32| match self.units.get(at as usize) {
            Some(unit) => !(0xDC00..0xE000).contains(unit),
            None => at as usize == self.units.len(),
        };
        start <= end && whole(start) && whole(end)
    }

    fn line_at(&self, at: u32) -> usize {
        self.look.lines.partition_point(|line| line.start <= at).saturating_sub(1)
    }

    fn line(&self, at: usize) -> &Line {
        &self.look.lines[at]
    }

    /// 这一行到哪里为止，不含换行符。
    fn tail(&self, at: usize) -> u32 {
        let Line { start, mut end, .. } = *self.line(at);
        while end > start && matches!(self.units[end as usize - 1], 10 | 13) {
            end -= 1;
        }
        end
    }

    fn text(&self, start: u32, end: u32) -> String {
        String::from_utf16_lossy(&self.units[start as usize..end as usize])
    }

    fn is_blank(&self, start: u32, end: u32) -> bool {
        self.units[start as usize..end as usize].iter().all(|unit| [9, 10, 13, 32].contains(unit))
    }

    /// 引用、列表记号和缩进过去以后，剩下的内容。
    fn is_empty(&self, at: usize) -> bool {
        self.is_blank(self.look.inner[at], self.tail(at))
    }

    /// 正文是原样照抄的，里面的记号不当记号。
    fn is_verbatim(&self, at: usize) -> bool {
        use LineKind::{Code, Credential, Fence, Front, Html, Math};
        matches!(self.line(at).kind, Code | Credential | Fence | Front | Html | Math)
    }

    fn is_table(&self, at: usize) -> bool {
        matches!(self.line(at).kind, LineKind::TableHead | LineKind::TableRule | LineKind::Table)
    }

    fn is_blank_line(&self, at: usize) -> bool {
        matches!(self.line(at).kind, LineKind::Gap | LineKind::Blank)
    }

    /// 换行符照这一篇原来的写法。
    fn newline(&self) -> &'static str {
        let first = self.units.iter().position(|unit| *unit == 10);
        if first.is_some_and(|at| at > 0 && self.units[at - 1] == 13) { "\r\n" } else { "\n" }
    }

    /// 从行首到 `to`，引用的记号照抄，别的都换成空格：下一行用它开头，还在同一层里。
    fn margin(&self, at: usize, to: u32) -> String {
        let text = self.text(self.line(at).start, to);
        text.chars().map(|c| if matches!(c, '>' | '\t') { c } else { ' ' }).collect()
    }

    /// 列表里的一项，连同它下面的，到哪一行为止（不含）。
    fn item_end(&self, at: usize) -> usize {
        let Line { quote, level, .. } = *self.line(at);
        let rest = &self.look.lines[at + 1..];
        let more = rest.iter().take_while(|line| {
            line.quote >= quote && (line.level > level || line.level == level && line.bullet.is_none())
        });
        at + 1 + more.count()
    }

    /// 同一个列表里的上一项。
    fn item_before(&self, at: usize) -> Option<usize> {
        let Line { quote, level, .. } = *self.line(at);
        for before in (0..at).rev() {
            let line = self.line(before);
            if line.level < level || line.quote < quote {
                return None;
            }
            if line.level == level && line.bullet.is_some() {
                return Some(before);
            }
        }
        None
    }

    /// 这一行所在的那一项，从哪一行开始。
    fn item_of(&self, at: usize) -> Option<usize> {
        let level = self.line(at).level;
        if level == 0 {
            return None;
        }
        (0..=at).rev().find(|&line| self.line(line).level == level && self.line(line).bullet.is_some())
    }
}

/// 改完以后，原来在 `at` 的光标到了哪里。正好插在光标上的，光标在新字后面。
fn after(edits: &[Replace], at: u32) -> u32 {
    let mut shift = 0i64;
    for edit in edits {
        let come = i64::from(length(&edit.text));
        if edit.end <= at {
            shift += come - i64::from(edit.end - edit.start);
        } else if edit.start < at {
            return u32::try_from(i64::from(edit.start) + shift + come).unwrap_or_default();
        }
    }
    u32::try_from(i64::from(at) + shift).unwrap_or_default()
}

fn length(text: &str) -> u32 {
    text.chars().map(|c| if c.len_utf16() == 2 { 2 } else { 1 }).sum()
}

impl Replace {
    fn new(start: u32, end: u32, text: impl Into<String>) -> Self {
        Self { start, end, text: text.into() }
    }
}

impl Typed {
    /// 光标跟着文字走。
    fn keeping(mut edits: Vec<Replace>, (start, end): (u32, u32)) -> Self {
        edits.sort_by_key(|edit| (edit.start, edit.end));
        let select = (after(&edits, start), after(&edits, end));
        Self { edits, select }
    }

    /// 只挪光标。
    fn go(start: u32, end: u32) -> Self {
        Self { edits: Vec::new(), select: (start, end) }
    }
}

#[cfg(test)]
mod tests;
