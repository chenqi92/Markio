use super::{Page, Replace, Typed, length};
use crate::look::{BulletKind, Line, LineKind};

/// 回车。
pub fn enter(text: &str, caret: (u32, u32)) -> Option<Typed> {
    let page = Page::new(text);
    let at = page.line_at(caret.0);
    let line = page.line(at);
    // 光标在记号前面，或者选了几行，都照平常的来。
    if !page.holds(caret) || caret.0 < page.look.inner[at] || caret.1 > page.tail(at) {
        return None;
    }
    if page.is_table(at) {
        return next_row(&page, at);
    }
    let newline = page.newline();
    if page.is_verbatim(at) {
        let inner = page.look.inner[at];
        let rest = page.text(inner, caret.0);
        let indent = &rest[..rest.len() - rest.trim_start_matches([' ', '\t']).len()];
        return Some(insert_at(caret, format!("{newline}{}{indent}", page.margin(at, inner))));
    }
    if page.is_empty(at) {
        return leave(&page, at, caret);
    }
    if let Some(bullet) = &line.bullet {
        let margin = page.text(line.start, bullet.start);
        let sign = next_sign(&page.text(bullet.start, bullet.end), &bullet.kind);
        let mut edits = vec![Replace::new(caret.0, caret.1, format!("{newline}{margin}{sign}"))];
        let caret = caret.0 + length(&edits[0].text);
        if bullet.kind == BulletKind::Number {
            renumber(&page, at, &mut edits);
        }
        return Some(Typed { edits, select: (caret, caret) });
    }
    // 另起一段要空一行。还在引用、列表里，新的一段也留在里面。
    let margin = page.margin(at, page.look.inner[at]);
    let gap = if line.quote > 0 { margin.trim_end().to_owned() } else { String::new() };
    Some(insert_at(caret, format!("{newline}{gap}{newline}{margin}")))
}

fn insert_at((start, end): (u32, u32), text: String) -> Typed {
    let caret = start + length(&text);
    Typed { edits: vec![Replace::new(start, end, text)], select: (caret, caret) }
}

/// 下一项的记号。勾过的任务，下一项是没勾的。
fn next_sign(sign: &str, kind: &BulletKind) -> String {
    match kind {
        BulletKind::Dot => sign.to_owned(),
        BulletKind::Task { .. } => {
            let open = sign.find('[').unwrap_or(sign.len());
            format!("{}[ ] ", &sign[..open])
        }
        BulletKind::Number => {
            let digits = sign.len() - sign.trim_start_matches(|c: char| c.is_ascii_digit()).len();
            let next = sign[..digits].parse::<u64>().map_or(1, |n| n + 1);
            format!("{next}{}", &sign[digits..])
        }
    }
}

/// 中间多了一项，后面原来接着数的跟着加一。
fn renumber(page: &Page, at: usize, edits: &mut Vec<Replace>) {
    let Line { quote, level, .. } = *page.line(at);
    let number = |line: usize| {
        let bullet = page.line(line).bullet.filter(|bullet| bullet.kind == BulletKind::Number)?;
        let sign = page.text(bullet.start, bullet.end);
        let digits = sign.len() - sign.trim_start_matches(|c: char| c.is_ascii_digit()).len();
        Some((bullet.start, u32::try_from(digits).ok()?, sign[..digits].parse::<u64>().ok()?))
    };
    let Some((_, _, mut last)) = number(at) else { return };
    let mut next = page.item_end(at);
    while let Some(line) = page.look.lines.get(next).filter(|line| line.quote == quote && line.level == level) {
        let Some((start, digits, value)) = line.bullet.and_then(|_| number(next)) else { return };
        if value != last + 1 {
            return;
        }
        last = value;
        edits.push(Replace::new(start, start + digits, (value + 1).to_string()));
        next = page.item_end(next);
    }
}

/// 空着的一项、空着的一行引用里又按了回车：退出一层。
fn leave(page: &Page, at: usize, caret: (u32, u32)) -> Option<Typed> {
    let line = page.line(at);
    if line.bullet.is_some() {
        return outdent(page, at, caret).or_else(|| drop_sign(page, at, caret));
    }
    if line.quote > 0 {
        return drop_quote(page, at, caret);
    }
    None
}

/// 退格。
pub fn backspace(text: &str, caret: (u32, u32)) -> Option<Typed> {
    let page = Page::new(text);
    if !page.holds(caret) || caret.0 != caret.1 {
        return None;
    }
    let (at, caret_at) = (page.line_at(caret.0), caret.0);
    let line = page.line(at);
    if page.is_table(at) {
        // 格子的开头再往前就是竖线，删了整张表会散。
        let cell = line.cells.iter().position(|cell| cell.start == caret_at)?;
        let to = cell.checked_sub(1).map_or(caret_at, |before| line.cells[before].end);
        return Some(Typed::go(to, to));
    }
    let inner = page.look.inner[at];
    if caret_at == inner && line.bullet.is_some() {
        return outdent(&page, at, caret).or_else(|| drop_sign(&page, at, caret));
    }
    if matches!(line.kind, LineKind::Heading(_)) && caret_at > inner {
        let sign = page.text(inner, caret_at);
        if sign.trim_end().chars().all(|c| c == '#') {
            return Some(Typed::keeping(vec![Replace::new(inner, caret_at, "")], caret));
        }
    }
    if caret_at == inner && line.quote > 0 && line.level == 0 {
        return drop_quote(&page, at, caret);
    }
    // 上面隔着一个空行就是另一段，一次并过去。
    if caret_at == line.start && at >= 2 && page.line(at - 1).kind == LineKind::Gap && !page.is_verbatim(at) {
        let above = at - 2;
        let is_text = matches!(page.line(above).kind, LineKind::Body | LineKind::Heading(_) | LineKind::Blank);
        let joins = page.is_blank_line(at) || is_text;
        if joins && !page.is_verbatim(above) && !page.is_table(above) {
            return Some(Typed::keeping(vec![Replace::new(page.tail(above), caret_at, "")], caret));
        }
    }
    None
}

/// Tab 和 Shift-Tab：列表里换一层，表格里换一格，代码里缩进。别处什么也不做：正文行首的
/// 空格会把一段变成代码。
pub fn tab(text: &str, caret: (u32, u32), deeper: bool) -> Option<Typed> {
    let page = Page::new(text);
    if !page.holds(caret) {
        return None;
    }
    let at = page.line_at(caret.0);
    if page.is_table(at) {
        return Some(next_cell(&page, at, caret.0, deeper).unwrap_or(Typed::go(caret.0, caret.1)));
    }
    if page.is_verbatim(at) {
        return Some(shift_code(&page, caret, deeper));
    }
    let moved =
        page.item_of(at).and_then(|item| if deeper { indent(&page, item, caret) } else { outdent(&page, item, caret) });
    Some(moved.unwrap_or(Typed::go(caret.0, caret.1)))
}

/// 代码里没选字就在光标处空出四格，选了就整行整行地挪。
fn shift_code(page: &Page, caret: (u32, u32), deeper: bool) -> Typed {
    const STEP: &str = "    ";
    if deeper && caret.0 == caret.1 {
        return insert_at(caret, STEP.to_owned());
    }
    let lines = (page.line_at(caret.0)..=page.line_at(caret.1)).filter(|&at| page.is_verbatim(at));
    let edits = lines.filter_map(|at| {
        let inner = page.look.inner[at];
        if deeper {
            return (!page.is_empty(at)).then(|| Replace::new(inner, inner, STEP));
        }
        let head = page.text(inner, page.tail(at));
        let spaces = head.len() - head.trim_start_matches(' ').len();
        let width = if head.starts_with('\t') { 1 } else { spaces.min(STEP.len()) };
        (width > 0).then(|| Replace::new(inner, inner + u32::try_from(width).unwrap_or(0), ""))
    });
    Typed::keeping(edits.collect(), caret)
}

/// 整项连同下面的往里一层，成为上一项的下级。
fn indent(page: &Page, item: usize, caret: (u32, u32)) -> Option<Typed> {
    let before = page.item_before(item)?;
    let bullet = page.line(before).bullet?;
    // 上一项的正文从哪里开始，这一项的记号就放到哪里。任务的方框不算。
    let sign = page.text(bullet.start, bullet.end);
    let width = sign.find('[').unwrap_or(sign.len());
    let edits = (item..page.item_end(item)).filter(|&line| !page.is_blank_line(line)).map(|line| {
        let at =
            if line == item { page.line(item).bullet.map_or(0, |b| b.start) } else { margin_end(page, item, line) };
        Replace::new(at, at, " ".repeat(width))
    });
    Some(Typed::keeping(edits.collect(), caret))
}

/// 往外一层。已经在最外面就是 `None`。
fn outdent(page: &Page, item: usize, caret: (u32, u32)) -> Option<Typed> {
    let line = page.line(item);
    let bullet = line.bullet?;
    let above = (0..item).rev().map(|at| page.line(at));
    let parent = above.take_while(|l| l.quote >= line.quote).find(|l| l.level < line.level && l.bullet.is_some());
    let outer = parent.and_then(|parent| parent.bullet.map(|b| b.start - parent.start));
    // 上一层的记号在第几个字，就退到那里。
    let own = bullet.start - line.start;
    let width = own.checked_sub(outer?).filter(|width| *width > 0)?;
    let edits = (item..page.item_end(item)).filter(|&at| !page.is_blank_line(at)).map(|at| {
        let end = if at == item { bullet.start } else { page.line(at).start + own };
        let start = end - width;
        let gone = (start..end.min(page.tail(at))).take_while(|&at| matches!(page.units[at as usize], 9 | 32)).count();
        Replace::new(start, start + u32::try_from(gone).unwrap_or(0), "")
    });
    Some(Typed::keeping(edits.filter(|edit| edit.end > edit.start).collect(), caret))
}

/// 这一项的后几行，外层的记号和缩进到哪里为止。
fn margin_end(page: &Page, item: usize, line: usize) -> u32 {
    let first = page.line(item);
    let own = first.bullet.map_or(0, |bullet| bullet.start - first.start);
    (page.line(line).start + own).min(page.look.inner[line])
}

/// 去掉记号，变成普通的一段。上面还有别的项时要空一行，不然会算作上一项的后半段。
fn drop_sign(page: &Page, at: usize, caret: (u32, u32)) -> Option<Typed> {
    let line = page.line(at);
    let bullet = line.bullet?;
    let follows = at > 0 && page.line(at - 1).level > 0 && !page.is_blank_line(at - 1);
    let margin = page.text(line.start, bullet.start);
    let gap = if follows { format!("{}{}{margin}", margin.trim_end(), page.newline()) } else { margin };
    Some(Typed::keeping(vec![Replace::new(line.start, bullet.end, gap)], caret))
}

/// 去掉最里面一层引用。
fn drop_quote(page: &Page, at: usize, caret: (u32, u32)) -> Option<Typed> {
    let (line, inner) = (page.line(at), page.look.inner[at]);
    let head = page.text(line.start, inner);
    let outer = &head[..head.rfind('>')?];
    let follows = at > 0 && page.line(at - 1).quote >= line.quote && !page.is_blank_line(at - 1);
    let gap = if follows { format!("{}{}{outer}", outer.trim_end(), page.newline()) } else { outer.to_owned() };
    Some(Typed::keeping(vec![Replace::new(line.start, inner, gap)], caret))
}

// ---- 表格 ----

/// 下面加一行空的，光标在第一格。最后一行本来就空着，再按就是写完了，离开表格。
fn next_row(page: &Page, at: usize) -> Option<Typed> {
    let line = page.line(at);
    let newline = page.newline();
    let margin = page.margin(at, page.look.inner[at]);
    let is_last = page.look.lines.get(at + 1).is_none_or(|next| next.kind != LineKind::Table);
    let is_empty = line.cells.iter().all(|cell| cell.start == cell.end);
    if line.kind == LineKind::Table && is_last && is_empty {
        let text = format!("{}{newline}{margin}", margin.trim_end());
        let caret = line.start + length(&text);
        return Some(Typed { edits: vec![Replace::new(line.start, page.tail(at), text)], select: (caret, caret) });
    }
    let head = (0..=at).rev().find(|&at| page.line(at).kind == LineKind::TableHead)?;
    let columns = page.line(head).cells.len();
    // 表头下面是分隔线，新的一行放在它后面。
    let above = if at == head { head + 1 } else { at };
    let to = page.tail(above);
    let text = format!("{newline}{margin}|{}", "  |".repeat(columns));
    let caret = to + length(newline) + length(&margin) + 2;
    Some(Typed { edits: vec![Replace::new(to, to, text)], select: (caret, caret) })
}

/// 前后一格，整格选中。最后一格再往后就加一行。
fn next_cell(page: &Page, at: usize, caret: u32, forward: bool) -> Option<Typed> {
    let cells = |at: usize| page.look.lines.get(at).map(|line| &line.cells[..]).unwrap_or_default();
    let is_row =
        |at: usize| matches!(page.look.lines.get(at).map(|l| &l.kind), Some(LineKind::Table | LineKind::TableHead));
    let here = cells(at).iter().rposition(|cell| cell.start <= caret);
    let go = |cell: &crate::look::Cell| Typed::go(cell.start, cell.end);
    if forward {
        let next = here.map_or(0, |here| here + 1);
        if let Some(cell) = cells(at).get(next) {
            return Some(go(cell));
        }
        let below = (at + 1..=at + 2).find(|&line| is_row(line));
        return below.and_then(|line| cells(line).first().map(go)).or_else(|| next_row(page, at));
    }
    if let Some(cell) = here.and_then(|here| here.checked_sub(1)).and_then(|before| cells(at).get(before)) {
        return Some(go(cell));
    }
    let above = (at.saturating_sub(2)..at).rev().find(|&line| is_row(line))?;
    cells(above).last().map(go)
}

// ---- 别的 ----

/// 点了任务前面的方框。
pub fn check(text: &str, at: u32) -> Option<Typed> {
    let page = Page::new(text);
    let line = page.line(page.line_at(at));
    let BulletKind::Task { done, mark } = line.bullet?.kind else { return None };
    let sign = if done { " " } else { "x" };
    Some(Typed { edits: vec![Replace::new(mark, mark + 1, sign)], select: (at, at) })
}

/// 把 `block` 单独放成一段：图片、手写、表格都这么放。光标停在它后面的新一段。
pub fn insert(text: &str, caret: (u32, u32), block: &str) -> Option<Typed> {
    let page = Page::new(text);
    if !page.holds(caret) {
        return None;
    }
    let newline = page.newline();
    let at = page.line_at(caret.1);
    let is_empty = page.is_blank_line(at) && page.line(at).quote == 0;
    // 空着的一行直接用掉，否则放到这一段后面。
    let (from, to, above) = if is_empty {
        let is_apart = at == 0 || page.is_blank_line(at - 1);
        (page.line(at).start, page.tail(at), if is_apart { String::new() } else { newline.to_owned() })
    } else {
        let end = last_of_block(&page, at);
        (end, end, newline.repeat(2))
    };
    // 光标自己占一段，前后都隔开：挨着图片写，图片就不再单独成段了。
    let below = page.look.lines.get(page.line_at(to) + 1);
    let is_apart = below.is_none_or(|line| matches!(line.kind, LineKind::Gap | LineKind::Blank));
    let text = format!("{above}{block}{}", newline.repeat(2));
    let caret = from + length(&text);
    let text = if is_apart { text } else { text + newline };
    Some(Typed { edits: vec![Replace::new(from, to, text)], select: (caret, caret) })
}

/// 光标所在的一段、一张表、一个代码块、整个列表，到哪里结束。
fn last_of_block(page: &Page, at: usize) -> u32 {
    let whole = |line: &Line| line.level > 0 || line.quote > 0;
    let mut last = at;
    while let Some(next) = page.look.lines.get(last + 1) {
        let continues = match next.kind {
            LineKind::Blank | LineKind::Gap => whole(next) || page.is_verbatim(last) && page.is_verbatim(at),
            _ => !page.is_blank_line(last) || whole(next),
        };
        if !continues {
            break;
        }
        last += 1;
    }
    page.tail(last)
}
