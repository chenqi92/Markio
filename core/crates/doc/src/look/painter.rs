use super::{Bullet, BulletKind, Cell, Line, Look, Run, look};

/// 一个编辑视图一份。记着屏幕上现在的样子，每次只给出不一样的几行。
///
/// 长文档可以放到别的线程上算。算完时文字可能又变了，那一次的结果就不能用，所以每次都要
/// 说清楚屏幕上现在是哪一次的结果。
#[derive(Debug, Default)]
pub struct Painter {
    on_screen: Option<State>,
    offered: Option<State>,
    last_ticket: u64,
}

#[derive(Debug, Clone)]
struct State {
    ticket: u64,
    revision: u64,
    look: Look,
    /// 位置都从各行开头数起，前面增减了字也还能比。
    rows: Vec<Line>,
}

/// 要重新涂的几行，从前往后，不一定挨着。
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Sheet {
    /// 涂到屏幕上以后，下一次带着它来。
    pub ticket: u64,
    pub lines: Vec<Line>,
}

impl Painter {
    /// 屏幕上是哪一次的结果，返回那时文字的版本。还没涂过、对不上时是空的，要整篇重涂。
    pub fn applied(&mut self, ticket: u64) -> Option<u64> {
        if self.offered.as_ref().is_some_and(|state| state.ticket == ticket) {
            self.on_screen = self.offered.take();
        }
        self.on_screen = self.on_screen.take().filter(|state| state.ticket == ticket);
        self.on_screen.as_ref().map(|state| state.revision)
    }

    /// `touched` 是屏幕上那一次以后改过的一段，按现在的位置算，没改过就是空的。新打的字
    /// 还没有样子，所以这一段总是重涂。`caret` 是选区的两头。
    pub fn paint(&mut self, text: &str, revision: u64, touched: Option<(u32, u32)>, caret: (u32, u32)) -> Sheet {
        // 只是光标动了，不用重新解析。
        let look = match &self.on_screen {
            Some(state) if touched.is_none() => state.look.clone(),
            _ => look(text),
        };
        let rows = rows(&look, caret);
        let line_at = |at: u32| look.lines.partition_point(|line| line.start <= at).saturating_sub(1);
        let touched = touched.map(|(from, to)| line_at(from)..line_at(to) + 1);
        let is_new = |at: usize| {
            let Some(old) = &self.on_screen else { return true };
            let then = match &touched {
                Some(touched) if touched.contains(&at) => return true,
                // 改动前面的从头数，后面的从尾数。
                Some(touched) if at >= touched.end => (at + old.rows.len()).checked_sub(rows.len()),
                _ => Some(at),
            };
            then.and_then(|then| old.rows.get(then)) != Some(&rows[at])
        };
        let changed = (0..rows.len()).filter(|&at| is_new(at));
        let lines = changed.map(|at| shift(&rows[at], |place| place + look.lines[at].start)).collect();
        self.last_ticket += 1;
        let ticket = self.last_ticket;
        self.offered = Some(State { ticket, revision, look, rows });
        Sheet { ticket, lines }
    }
}

fn rows(look: &Look, caret: (u32, u32)) -> Vec<Line> {
    let mut rows: Vec<Line> = look.lines.iter().map(from_its_start).collect();
    for mark in &look.marks {
        // 选了一大段时只看两头：全选不该让整篇的标记一起冒出来。
        let near = [caret.0, caret.1].iter().any(|at| (mark.from..=mark.to).contains(at));
        let line = mark.line as usize;
        let start = look.lines[line].start;
        let span = (mark.start - start, mark.end - start);
        let row = &mut rows[line];
        let marks = if near { &mut row.shown } else { &mut row.hidden };
        match marks.last_mut() {
            Some(last) if last.1 >= span.0 => last.1 = last.1.max(span.1),
            _ => marks.push(span),
        }
    }
    rows
}

pub(super) fn from_its_start(line: &Line) -> Line {
    shift(line, |at| at - line.start)
}

fn shift(line: &Line, place: impl Fn(u32) -> u32) -> Line {
    let bullet = line.bullet.map(|bullet| Bullet {
        start: place(bullet.start),
        end: place(bullet.end),
        kind: match bullet.kind {
            BulletKind::Task { done, mark } => BulletKind::Task { done, mark: place(mark) },
            other => other,
        },
    });
    let run = |run: &Run| Run { start: place(run.start), end: place(run.end), kind: run.kind.clone() };
    Line {
        start: place(line.start),
        end: place(line.end),
        kind: line.kind.clone(),
        quote: line.quote,
        level: line.level,
        bullet,
        runs: line.runs.iter().map(run).collect(),
        hidden: line.hidden.iter().map(|&(start, end)| (place(start), place(end))).collect(),
        shown: line.shown.iter().map(|&(start, end)| (place(start), place(end))).collect(),
        cells: line.cells.iter().map(|c| Cell { start: place(c.start), end: place(c.end), align: c.align }).collect(),
    }
}
