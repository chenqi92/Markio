//! 三方合并。
//!
//! 以行为单位，规矩按笔记的用法定，和代码仓库的合并有三处不同：
//!
//! - 相邻的两行各改各的，不算冲突。任务列表里两台设备各勾一条很常见。
//! - 两边在同一处各添了新内容，都留下，对方的在前。
//! - 一边删、一边改，留下改过的。
//!
//! 剩下真正合不上的，结果里先用对方的写法，连同双方原文一起交出去，由调用方
//! 保证本地那一份另存下来。
//!
//! 手写块另有一套：按笔合，不按行合，是同一张纸就合得上。

use std::collections::HashSet;
use std::ops::Range;

use markio_ink::{Drawing, StrokeId};
use similar::{Algorithm, DiffOp, capture_diff_slices};
use unicode_segmentation::UnicodeSegmentation;

/// 超过这个大小就不逐行合并，直接留两份。
pub const MAX_TEXT: usize = 4 * 1024 * 1024;

/// 手写按笔合，不怕大。写满四十页才有这么大。
const MAX_INK: usize = 24 * 1024 * 1024;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Merged {
    pub text: String,
    /// 合不上的地方。空的就是全部合好了。
    pub clashes: Vec<Clash>,
}

/// 合不上的一处。`at` 是它在合并结果里的字节区间，那里暂时放着对方的写法。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Clash {
    pub at: Range<usize>,
    pub base: String,
    pub local: String,
    pub remote: String,
    /// 按句子能合上时给出的建议。只供预览，不自动写入。
    pub suggestion: Option<String>,
}

/// 合好的内容，和合不上的地方。
pub type Woven = (Vec<u8>, Vec<Clash>);

/// 合并三份文件内容。不是 UTF-8 文字、太大，或者合并后属性区坏掉时返回 `None`，
/// 调用方应当两份都留。
///
/// 比较时不计较换行符和 BOM，写回时恢复：本地改过格式就用本地的，否则用对方的。
pub fn merge_bytes(base: &[u8], local: &[u8], remote: &[u8]) -> Option<Woven> {
    if Drawing::is_ink(local) || Drawing::is_ink(remote) {
        return Some((merge_ink(Some(base), local, remote)?, vec![]));
    }
    if [base, local, remote].iter().any(|b| b.len() > MAX_TEXT) {
        return None;
    }
    let (base, local, remote) = (Plain::read(base)?, Plain::read(local)?, Plain::read(remote)?);
    let merged = merge_text(&base.text, &local.text, &remote.text);
    if breaks_front_matter(&merged.text, &[&local.text, &remote.text]) {
        return None;
    }
    let style = if local.style == base.style { remote.style } else { local.style };
    let clashes = merged.clashes;
    Some((style.write(&merged.text), clashes))
}

/// 两台设备各自新建了同名文件，没有共同的起点。
///
/// 手机和电脑各写了一篇当天的日记时，两份多半出自同一个模板，合在一起才是想要
/// 的结果。相同的行不到一半，就当成碰巧重名的两篇，返回 `None`。
pub fn merge_twins(local: &[u8], remote: &[u8]) -> Option<Vec<u8>> {
    if Drawing::is_ink(local) || Drawing::is_ink(remote) {
        return merge_ink(None, local, remote);
    }
    if local.len() > MAX_TEXT || remote.len() > MAX_TEXT {
        return None;
    }
    let (l, r) = (Plain::read(local)?, Plain::read(remote)?);
    let (mine, theirs) = (lines(&l.text), lines(&r.text));
    let mut shared = String::new();
    let mut same = 0;
    for op in capture_diff_slices(Algorithm::Patience, &mine, &theirs) {
        if let DiffOp::Equal { old_index, len, .. } = op {
            let part = &mine[old_index..old_index + len];
            same += part.iter().filter(|line| !line.trim().is_empty()).count();
            shared.push_str(&part.concat());
        }
    }
    let solid = |all: &[&str]| all.iter().filter(|line| !line.trim().is_empty()).count();
    let smaller = solid(&mine).min(solid(&theirs));
    if smaller == 0 || same * 2 < smaller {
        return None;
    }
    let (bytes, clashes) = merge_bytes(shared.as_bytes(), l.text.as_bytes(), r.text.as_bytes())?;
    if !clashes.is_empty() {
        return None;
    }
    let text = String::from_utf8(bytes).ok()?;
    Some(r.style.write(&text))
}

/// 我写过去的被人盖掉了，照对方当时看到的那一版补回去。
///
/// 只补我添的和改的。我删掉的不再删一遍，否则两台设备会为了同一段来回改个没完。
pub(crate) fn restore_mine(before: &[u8], mine: &[u8], theirs: &[u8]) -> Option<Woven> {
    if Drawing::is_ink(mine) {
        return merge_bytes(&common(before, mine)?, mine, theirs);
    }
    if before.len().max(mine.len()) > MAX_TEXT {
        return None;
    }
    let (old, new) = (Plain::read(before)?, Plain::read(mine)?);
    let (old_lines, new_lines) = (lines(&old.text), lines(&new.text));
    let mut kept = Joined::default();
    for op in capture_diff_slices(Algorithm::Patience, &old_lines, &new_lines) {
        match op {
            DiffOp::Equal { .. } | DiffOp::Delete { .. } => kept.extend(&old_lines[op.old_range()]),
            DiffOp::Insert { .. } | DiffOp::Replace { .. } => kept.extend(&new_lines[op.new_range()]),
        }
    }
    merge_bytes(before, &new.style.write(&kept.0), theirs)
}

/// 我上次没传完，那边可能只有前半截，还可能被人接着改过。少掉的不能当成是别人删的。
pub(crate) fn merge_unfinished(before: &[u8], mine: &[u8], theirs: &[u8]) -> Option<Woven> {
    let whole = mend(mine, theirs);
    let theirs = whole.as_deref().unwrap_or(theirs);
    merge_bytes(&common(before, theirs)?, mine, theirs)
}

/// 断在半路的那一行照我写的补完整，免得合出来一行整的、一行半截的。
fn mend(mine: &[u8], theirs: &[u8]) -> Option<Vec<u8>> {
    if Drawing::is_ink(mine) || mine.len().max(theirs.len()) > MAX_TEXT {
        return None;
    }
    let (mine, theirs) = (Plain::read(mine)?, Plain::read(theirs)?);
    let (own, mut there) = (lines(&mine.text), lines(&theirs.text));
    let (half, whole) = half_line(&own, &there)?;
    let whole = if own[whole].ends_with('\n') { own[whole].to_owned() } else { format!("{}\n", own[whole]) };
    there[half] = &whole;
    Some(theirs.style.write(&there.concat()))
}

/// 写到一行中间断了，那一行只剩前半截；别处接着往下写，它就夹在了中间。返回它是 `theirs` 的
/// 第几行、原来是 `mine` 的第几行。
///
/// 几行开头都一样时，取上一行也对得上的，再不行取最靠前的。
fn half_line(mine: &[&str], theirs: &[&str]) -> Option<(usize, usize)> {
    let bare = |line: &str| line.trim_end_matches('\n').len();
    let set = |all: &[&str]| all.iter().map(|line| line[..bare(line)].to_owned()).collect::<HashSet<_>>();
    let (known, there) = (set(mine), set(theirs));
    theirs.iter().enumerate().find_map(|(at, half)| {
        let half = &half[..bare(half)];
        if half.is_empty() || known.contains(half) {
            return None;
        }
        let begins = |line: &str| line.starts_with(half) && !there.contains(&line[..bare(line)]);
        let mut whole = (0..mine.len()).filter(|i| begins(mine[*i])).peekable();
        let first = *whole.peek()?;
        let follows = |i: &usize| at > 0 && *i > 0 && mine[i - 1] == theirs[at - 1];
        Some((at, whole.find(follows).unwrap_or(first)))
    })
}

/// `from` 里还留在 `other` 里的部分。
fn common(from: &[u8], other: &[u8]) -> Option<Vec<u8>> {
    if Drawing::is_ink(from) {
        let (mut drawing, still) = (Drawing::from_svg(from).ok()?, strokes(other)?);
        drawing.strokes.retain(|stroke| still.contains(&stroke.id));
        return drawing.to_svg().ok().map(String::into_bytes);
    }
    if from.len().max(other.len()) > MAX_TEXT {
        return None;
    }
    let (from, other) = (Plain::read(from)?, Plain::read(other)?);
    let (old, new) = (lines(&from.text), lines(&other.text));
    let same = capture_diff_slices(Algorithm::Patience, &old, &new)
        .into_iter()
        .filter(|op| matches!(op, DiffOp::Equal { .. }))
        .map(|op| old[op.old_range()].concat());
    Some(from.style.write(&same.collect::<String>()))
}

/// 从一份到另一份要动多少个字，手写按笔数。看不懂的是 `None`。
pub(crate) fn distance(from: &[u8], to: &[u8]) -> Option<usize> {
    if Drawing::is_ink(to) {
        return Some(strokes(from)?.symmetric_difference(&strokes(to)?).count());
    }
    let (kept, old) = carried(&Plain::small(from)?, &Plain::small(to)?);
    Some(kept.iter().chain(&old).filter(|same| !**same).count())
}

/// 我从 `before` 改到 `mine`，写进去的字在 `theirs` 里是不是不见了。接着我写的往下改、改
/// 几个错字都不算；有哪一行新写的字少了三分之一才算。
pub(crate) fn overwrote(before: &[u8], mine: &[u8], theirs: &[u8]) -> Option<bool> {
    loss(before, mine, theirs).map(|loss| loss.third)
}

/// 新写的字丢了多少。
struct Loss {
    /// 有哪一行丢了三分之一。
    third: bool,
    /// 丢得最多的一行丢了几个字。手写按笔数。
    most: usize,
}

fn loss(before: &[u8], mine: &[u8], theirs: &[u8]) -> Option<Loss> {
    if Drawing::is_ink(mine) {
        let (before, mine, theirs) = (strokes(before).unwrap_or_default(), strokes(mine)?, strokes(theirs)?);
        let most = mine.difference(&before).filter(|id| !theirs.contains(id)).count();
        return Some(Loss { third: most > 0, most });
    }
    let (before, mine, theirs) = (Plain::small(before)?, Plain::small(mine)?, Plain::small(theirs)?);
    let (_, old) = carried(&before, &mine);
    let (still, _) = carried(&mine, &theirs);
    let mut loss = Loss { third: false, most: 0 };
    let (mut written, mut gone) = (0, 0);
    for (at, c) in mine.chars().enumerate() {
        if !old[at] && !c.is_whitespace() {
            written += 1;
            gone += usize::from(!still[at]);
            loss.most = loss.most.max(gone);
        }
        if c == '\n' {
            loss.third |= gone > 0 && gone * 3 >= written;
            (written, gone) = (0, 0);
        }
    }
    loss.third |= gone > 0 && gone * 3 >= written;
    Some(loss)
}

/// 对方那一份不是接着我写的往下改，而是换成了另一篇：留下的字不到三分之一，长一点的几行一行
/// 都认不出来。
///
/// 只看长的行，标题、日期这样的短行，两篇不相干的也常常一样。
pub(crate) fn is_another(mine: &[u8], theirs: &[u8]) -> bool {
    if Drawing::is_ink(mine) {
        let sheet = |ink: &[u8]| Drawing::from_svg(ink).ok().map(|ink| ink.sheet);
        return sheet(mine).zip(sheet(theirs)).is_none_or(|(mine, theirs)| mine != theirs);
    }
    let Some((mine, theirs)) = Plain::small(mine).zip(Plain::small(theirs)) else { return false };
    let (kept, _) = carried(&mine, &theirs);
    let mut still = kept.iter();
    let count = |line: &&str| {
        let words = line.chars().zip(still.by_ref()).filter(|(c, _)| !c.is_whitespace());
        words.fold((0, 0), |(all, same), (_, kept)| (all + 1, same + usize::from(*kept)))
    };
    let counts: Vec<(usize, usize)> = lines(&mine).iter().map(count).collect();
    let longest = counts.iter().map(|(all, _)| *all).max().unwrap_or(0);
    let (all, same) = counts.iter().fold((0, 0), |sum, line| (sum.0 + line.0, sum.1 + line.1));
    same * 3 < all && counts.iter().filter(|(all, _)| all * 2 >= longest).all(|(all, same)| same * 3 < all * 2)
}

/// 我从 `before` 改成 `mine` 写过去，没等到回音。`theirs` 要是在我这一版上接着改的，返回又改
/// 了多少。
///
/// 拿不准就当没写成：最多是同一句话出现两遍，认错了却会丢掉一句。`could_be_cut` 的来源会断在
/// 半路，后半篇没了、有一行只剩前半截，都不能算写成了。
pub(crate) fn landed(before: &[u8], mine: &[u8], theirs: &[u8], could_be_cut: bool) -> Option<usize> {
    // 差一个字也不算：别处可能同时写了很像的一句，“买 2 盒”和“买 3 盒”是两件事。
    if loss(before, mine, theirs)?.most > 0 {
        return None;
    }
    let is_cut = |(mine, theirs): (String, String)| {
        !has_ending(&mine, &theirs) || half_line(&lines(&mine), &lines(&theirs)).is_some()
    };
    if could_be_cut && Plain::small(mine).zip(Plain::small(theirs)).is_some_and(is_cut) {
        return None;
    }
    let far = distance(mine, theirs)?;
    (far < distance(before, theirs)?).then_some(far)
}

fn strokes(ink: &[u8]) -> Option<HashSet<StrokeId>> {
    Some(Drawing::from_svg(ink).ok()?.strokes.iter().map(|stroke| stroke.id).collect())
}

/// 逐字比一遍：前一份的每个字在后一份里还在不在，后一份的每个字是不是前一份就有的。
fn carried(from: &str, to: &str) -> (Vec<bool>, Vec<bool>) {
    let (old, new) = (lines(from), lines(to));
    let (mut kept, mut had) = (Vec::with_capacity(from.len()), Vec::with_capacity(to.len()));
    for op in capture_diff_slices(Algorithm::Patience, &old, &new) {
        let [gone, come] =
            [&old[op.old_range()], &new[op.new_range()]].map(|part| part.concat().chars().collect::<Vec<_>>());
        let same = matches!(op, DiffOp::Equal { .. });
        // 整大段换掉时逐字比太慢，也没有意义。
        if same || gone.is_empty() || come.is_empty() || gone.len() + come.len() > 8_000 {
            kept.resize(kept.len() + gone.len(), same);
            had.resize(had.len() + come.len(), same);
            continue;
        }
        for op in capture_diff_slices(Algorithm::Myers, &gone, &come) {
            let same = matches!(op, DiffOp::Equal { .. });
            kept.resize(kept.len() + op.old_range().len(), same);
            had.resize(had.len() + op.new_range().len(), same);
        }
    }
    (kept, had)
}

/// 像不像只传了前半截：结尾的几行没了，剩下的最后一行又断在半路。新出现的文件没有之前的样子
/// 可以比，只看是不是断在一个字的中间。
pub(crate) fn looks_cut(before: &[u8], theirs: &[u8]) -> bool {
    if theirs.is_empty() || before.is_empty() {
        let inside_a_word = |e: std::str::Utf8Error| e.error_len().is_none() && e.valid_up_to() > 0;
        return !before.is_empty() || std::str::from_utf8(theirs).is_err_and(inside_a_word);
    }
    let (Ok(before), theirs) = (std::str::from_utf8(before), std::str::from_utf8(theirs)) else { return false };
    let Ok(theirs) = theirs else { return true };
    let last = theirs.rsplit('\n').next().unwrap_or_default();
    let broken = before.ends_with('\n') || before.lines().any(|line| line != last && line.starts_with(last));
    !last.is_empty() && broken && !has_ending(before, theirs)
}

/// `whole` 的最后一行在 `theirs` 里还有没有。没有的话，可能是只传了前半截。
fn has_ending(whole: &str, theirs: &str) -> bool {
    let ending = whole.trim_end().rsplit('\n').next().unwrap_or_default().trim_end();
    theirs.lines().any(|line| line.trim_end() == ending)
}

/// 都得是完全读得懂的同一张纸。有一份被别的软件改写过，读出来就会少几笔，照着合会把别的
/// 设备上的也擦掉，所以两份都留。
fn merge_ink(base: Option<&[u8]>, local: &[u8], remote: &[u8]) -> Option<Vec<u8>> {
    let read = |bytes: &[u8]| (bytes.len() <= MAX_INK).then(|| Drawing::from_svg(bytes).ok()).flatten();
    let (local, remote) = (read(local)?, read(remote)?);
    let base = match base {
        Some(base) => read(base)?,
        None => local.untouched(),
    };
    markio_ink::merge(&base, &local, &remote)?.to_svg().ok().map(String::into_bytes)
}

/// 合并三份文字。换行符应当已经统一成 `\n`。
pub fn merge_text(base: &str, local: &str, remote: &str) -> Merged {
    let (b, l, r) = (lines(base), lines(local), lines(remote));
    let mut out = Merged { text: String::new(), clashes: Vec::new() };
    for piece in weave(&b, &l, &r) {
        match piece {
            Piece::Agreed(text) => out.text.push_str(&text),
            Piece::Clash { base, local, remote } => {
                let start = out.text.len();
                out.text.push_str(&remote);
                let suggestion = by_sentence(&base, &local, &remote);
                out.clashes.push(Clash { at: start..out.text.len(), base, local, remote, suggestion });
            }
        }
    }
    out
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct Style {
    bom: bool,
    crlf: bool,
}

struct Plain {
    text: String,
    style: Style,
}

impl Plain {
    /// 只要文字，太大的不看。
    fn small(bytes: &[u8]) -> Option<String> {
        (bytes.len() <= MAX_TEXT).then(|| Self::read(bytes)).flatten().map(|plain| plain.text)
    }

    fn read(bytes: &[u8]) -> Option<Self> {
        let text = std::str::from_utf8(bytes).ok()?;
        if text.contains('\0') {
            return None;
        }
        let (bom, text) = text.strip_prefix('\u{feff}').map_or((false, text), |rest| (true, rest));
        let crlf = text.matches("\r\n").count();
        let lf = text.matches('\n').count() - crlf;
        // 混用时按多数算。原文件里混用的换行会被统一，这只发生在真的需要合并时。
        Some(Self { text: text.replace("\r\n", "\n"), style: Style { bom, crlf: crlf > lf } })
    }
}

impl Style {
    fn write(self, text: &str) -> Vec<u8> {
        let mut out = String::with_capacity(text.len() + 3);
        if self.bom {
            out.push('\u{feff}');
        }
        if self.crlf {
            out.push_str(&text.replace('\n', "\r\n"))
        } else {
            out.push_str(text)
        }
        out.into_bytes()
    }
}

/// 一侧相对基线的一处改动。
#[derive(Debug, Clone)]
struct Change {
    base: Range<usize>,
    new: Range<usize>,
}

#[derive(Debug, PartialEq, Eq)]
enum Piece {
    Agreed(String),
    Clash { base: String, local: String, remote: String },
}

/// 把两侧的改动按基线的顺序编到一起。
fn weave(base: &[&str], local: &[&str], remote: &[&str]) -> Vec<Piece> {
    let (left, right) = (changes(base, local), changes(base, remote));
    let mut out = Vec::new();
    let mut at = 0;
    let (mut i, mut j) = (0, 0);
    while i < left.len() || j < right.len() {
        let start = [left.get(i), right.get(j)].into_iter().flatten().map(|c| c.base.start).min().unwrap_or(at);
        push_agreed(&mut out, &base[at..start]);

        // 从最靠前的一处开始，把和它真正重叠的改动都并进来。只是挨着的不算。
        // 一边在这里插入、另一边从这里开始改时，先单独放插入的那份。
        let (first_i, first_j) = (i, j);
        let inserts = |c: Option<&Change>| c.filter(|c| c.base.start == start).map(|c| c.base.is_empty());
        let mut end = start;
        if matches!((inserts(left.get(i)), inserts(right.get(j))), (Some(true), _) | (Some(false), None | Some(false)))
        {
            end = left[i].base.end;
            i += 1;
        } else {
            end = end.max(right[j].base.end);
            j += 1;
        }
        loop {
            if left.get(i).is_some_and(|c| overlaps(start..end, &c.base)) {
                end = end.max(left[i].base.end);
                i += 1;
            } else if right.get(j).is_some_and(|c| overlaps(start..end, &c.base)) {
                end = end.max(right[j].base.end);
                j += 1;
            } else {
                break;
            }
        }
        let l = side_text(base, local, &left[first_i..i], start..end);
        let r = side_text(base, remote, &right[first_j..j], start..end);
        out.push(settle(&base[start..end], &l, &r));
        at = end;
    }
    push_agreed(&mut out, &base[at..]);
    out
}

/// 两段是不是真的碰上了。头尾相接不算；插入点落在对方改动的内部，或者两边插在
/// 同一点，才算碰上。
fn overlaps(a: Range<usize>, b: &Range<usize>) -> bool {
    if a.is_empty() && b.is_empty() { a.start == b.start } else { a.start < b.end && b.start < a.end }
}

/// 某一侧在基线 `span` 这一段上最终的样子。
fn side_text<'a>(base: &[&'a str], side: &[&'a str], mine: &[Change], span: Range<usize>) -> Vec<&'a str> {
    let mut out = Vec::new();
    let mut at = span.start;
    for change in mine {
        out.extend_from_slice(&base[at..change.base.start]);
        out.extend_from_slice(&side[change.new.clone()]);
        at = change.base.end;
    }
    out.extend_from_slice(&base[at..span.end]);
    out
}

fn settle(base: &[&str], local: &[&str], remote: &[&str]) -> Piece {
    if local == remote || remote == base {
        return Piece::Agreed(local.concat());
    }
    if local == base {
        return Piece::Agreed(remote.concat());
    }
    if base.is_empty() {
        return Piece::Agreed(both_added(local, remote));
    }
    if local.is_empty() || remote.is_empty() {
        // 一边删掉、一边改过：留下改过的。
        return Piece::Agreed(if local.is_empty() { remote.concat() } else { local.concat() });
    }
    Piece::Clash { base: base.concat(), local: local.concat(), remote: remote.concat() }
}

/// 两边在同一处各添了内容：相同的行只留一遍，其余都留，对方的在前。末行少个换行也算相同。
fn both_added(local: &[&str], remote: &[&str]) -> String {
    let bare = |lines: &[&str]| lines.iter().map(|line| line.trim_end_matches('\n').to_owned()).collect::<Vec<_>>();
    let mut out = Joined::default();
    for op in capture_diff_slices(Algorithm::Patience, &bare(remote), &bare(local)) {
        out.extend(&remote[op.old_range()]);
        if !matches!(op, DiffOp::Equal { .. }) {
            out.extend(&local[op.new_range()]);
        }
    }
    out.0
}

/// 拼接行。文件末行可能没有换行符，后面再接别的行时要补上，否则两行会连成一行。
#[derive(Default)]
struct Joined(String);

impl Joined {
    fn extend(&mut self, lines: &[&str]) {
        for line in lines {
            if !self.0.is_empty() && !self.0.ends_with('\n') {
                self.0.push('\n');
            }
            self.0.push_str(line);
        }
    }
}

fn push_agreed(out: &mut Vec<Piece>, lines: &[&str]) {
    if !lines.is_empty() {
        out.push(Piece::Agreed(lines.concat()));
    }
}

fn changes(base: &[&str], side: &[&str]) -> Vec<Change> {
    capture_diff_slices(Algorithm::Patience, base, side)
        .into_iter()
        .filter(|op| !matches!(op, DiffOp::Equal { .. }))
        .map(|op| Change { base: op.old_range(), new: op.new_range() })
        .collect()
}

/// 按行切开，换行符留在行尾，拼回去和原文一样。
fn lines(text: &str) -> Vec<&str> {
    text.split_inclusive('\n').collect()
}

/// 中文一段往往就是一行。整行合不上时再按句子试一次，能合上就当建议。
fn by_sentence(base: &str, local: &str, remote: &str) -> Option<String> {
    let cut = |text| UnicodeSegmentation::split_sentence_bounds(text).collect::<Vec<&str>>();
    let mut out = String::new();
    for piece in weave(&cut(base), &cut(local), &cut(remote)) {
        match piece {
            Piece::Agreed(text) => out.push_str(&text),
            Piece::Clash { .. } => return None,
        }
    }
    Some(out)
}

/// 两边各加了同名属性时，逐行合并会留下两个一样的键，YAML 就坏了。
fn breaks_front_matter(merged: &str, sides: &[&str]) -> bool {
    let sound = |text: &str| match front_matter_keys(text) {
        None => true,
        Some(mut keys) => {
            let total = keys.len();
            keys.sort_unstable();
            keys.dedup();
            keys.len() == total
        }
    };
    let had_one = sides.iter().all(|s| front_matter_keys(s).is_some());
    let lost_it = had_one && front_matter_keys(merged).is_none();
    lost_it || (!sound(merged) && sides.iter().all(|s| sound(s)))
}

fn front_matter_keys(text: &str) -> Option<Vec<&str>> {
    let body = text.strip_prefix("---\n")?;
    let end = body.find("\n---\n").or_else(|| body.strip_suffix("\n---").map(str::len))?;
    let keys = body[..end]
        .lines()
        .filter(|line| !line.starts_with([' ', '\t', '#', '-']))
        .filter_map(|line| line.split_once(':').map(|(key, _)| key.trim()));
    Some(keys.collect())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn clean(base: &str, local: &str, remote: &str) -> String {
        let merged = merge_text(base, local, remote);
        assert!(merged.clashes.is_empty(), "不该有冲突：{:?}", merged.clashes);
        merged.text
    }

    #[test]
    fn 看得出我写的被盖掉了() {
        let gone = |before: &str, mine: &str, theirs: &str| {
            overwrote(before.as_bytes(), mine.as_bytes(), theirs.as_bytes()).unwrap()
        };
        let (before, mine) = ("一\n今天\n三\n", "一\n今天喝了茶\n三\n新写的一行\n");
        assert!(gone(before, mine, before) && gone(before, mine, "一改\n今天\n三\n"));
        assert!(gone(before, mine, "一\n今天喝了茶\n三\n"), "只看见前一半也算");
        assert!(gone(before, mine, "一\n今天去修灯\n三\n新写的一行\n"), "同一处各写各的");
        assert!(gone("", "写了甲乙\n", "写了丙丁\n"));
        assert!(!gone(before, mine, mine) && !gone(before, mine, "一\n今天喝了茶，很香\n三\n新写了一行\n"));
        assert!(!gone("一\n二\n三\n", "一\n三\n", "一\n二\n三\n"), "只删没写，没有什么可丢");
        assert!(gone("", "- [x] 买茶\n", "- [ ] 修灯\n") && gone("- [ ] 茶\n", "- [x] 茶\n", "- [ ] 茶\n"));
        assert!(overwrote(b"", b"\0", b"a").is_none());

        let away = |a: &str, b: &str| distance(a.as_bytes(), b.as_bytes()).unwrap();
        assert_eq!((away("茶\n二\n", "茶\n二\n"), away("买茶\n修灯\n", "买水\n")), (0, 5));
    }

    #[test]
    fn 补救只补我添的和改的() {
        let restore = |before: &str, mine: &str, theirs: &str| {
            let (text, clashes) = restore_mine(before.as_bytes(), mine.as_bytes(), theirs.as_bytes()).unwrap();
            assert!(clashes.is_empty());
            String::from_utf8(text).unwrap()
        };
        assert_eq!(restore("一\n二\n三\n", "一\n二\n加\n三\n", "一改\n二\n三\n"), "一改\n二\n加\n三\n");
        assert_eq!(restore("一\n二\n三\n", "一\n三\n", "一\n二\n三\n四\n"), "一\n二\n三\n四\n", "不再删一遍");
    }

    #[test]
    fn 换成了另一篇看得出来() {
        let is = |mine: &str, theirs: &str| is_another(mine.as_bytes(), theirs.as_bytes());
        let tea = "# 标题\n\n绿茶用八十度的水，两分钟就好\n红茶要用滚水\n";
        assert!(is(tea, "# 标题\n\n旁路由要先关掉主路由的地址分配\n再改网关\n"));
        assert!(!is(tea, "# 标题\n\n绿茶用八十五度的水，两分钟就好\n"), "接着改的");
        assert!(!is(tea, &format!("{tea}白茶随意\n")));
        assert!(is(tea, ""), "清空了");
        assert!(!is("", tea) && !is("\n\n", tea));
    }

    #[test]
    fn 没等到回音的写成了没有看得出来() {
        let is = |before: &str, mine: &str, theirs: &str| {
            landed(before.as_bytes(), mine.as_bytes(), theirs.as_bytes(), true).is_some()
        };
        assert!(is("一\n\n二\n", "一\n新写的一句\n\n二\n", "一\n新写的一句\n接着写的\n二\n"));
        assert!(!is("一\n\n二\n", "一\n新写的一句\n\n二\n", "一\n接着写的\n二\n"), "没写成");
        assert!(is("一\n二\n三\n", "一\n三\n", "一\n三\n四\n"), "只删了一行也看得出来");
        assert!(!is("一\n二\n三\n", "一\n三\n", "一\n二\n三\n四\n"));
        assert!(is("", "第一次写\n", "第一次写\n别处接着写\n"), "新建的");
        assert!(!is("", "# 采购\n\n牛奶 2 盒\n", "# 采购\n\n牛奶 3 盒\n"), "别处新建的一篇只差一个字");
        assert!(!is("一\n", "一\n牛奶 2 盒\n", "一\n牛奶 3 盒\n"), "别处添的一行只差一个字");
        let (old, own) = ("很长很长的一行原来就有的字，后面", "很长很长的一行原来就有的字，后面接着写了一句\n");
        assert!(!is("", own, &format!("{old}\n别处写的\n")), "丢的那一句在一长行里也算");
        assert!(!is("一\n二\n三\n", "一\n又写了一句\n二\n三\n", "一\n又写了一句\n别处改的\n"), "后半篇不见了");
        let own = "一\n又写了一句很长的话\n二\n三\n";
        assert!(!is("一\n二\n三\n", own, "一\n又写了一句很长的\n别处写的\n二\n三\n"), "只差一个字也是断在那里");
    }

    #[test]
    fn 上次没传完时那边少掉的不算删() {
        let (before, mine) = ("一\n二\n三\n", "一\n二\n三\n四\n");
        let (text, clashes) = merge_unfinished(before.as_bytes(), mine.as_bytes(), "零\n一\n".as_bytes()).unwrap();
        assert_eq!((text, clashes.len()), ("零\n一\n二\n三\n四\n".into(), 0));
    }

    #[test]
    fn 断在一行中间的那一行会补完整() {
        let finish = |before: &str, mine: &str, theirs: &str| {
            let (text, clashes) = merge_unfinished(before.as_bytes(), mine.as_bytes(), theirs.as_bytes()).unwrap();
            assert!(clashes.is_empty());
            String::from_utf8(text).unwrap()
        };
        let (before, mine) = ("一\n二\n三\n", "一\n新写的一句\n二\n三\n");
        assert_eq!(finish(before, mine, "一\n新写的一"), mine);
        assert_eq!(finish(before, mine, "一\n新写的一\n别处写的\n二\n三\n"), "一\n新写的一句\n别处写的\n二\n三\n");
        assert_eq!(finish("一\n", "一\n二二二", "一\n二二\n三\n"), "一\n二二二\n三\n", "末行没有换行");
        assert_eq!(finish("一\r\n", "一\r\n二二二\r\n", "一\r\n二二\r\n三\r\n"), "一\r\n二二二\r\n三\r\n");
        // 开头一样的有好几行，照上一行认。
        let twice = "- 买茶\n甲\n- 买茶叶\n乙\n- 买茶具\n";
        assert_eq!(
            finish("甲\n乙\n", twice, "- 买茶\n甲\n- 买茶叶\n乙\n- 买\n别处写的\n"),
            format!("{twice}别处写的\n")
        );
    }

    #[test]
    fn 只传了一半的认得出来() {
        let whole = "# 茶\n\n第一段\n\n第二段\n\n第三段\n";
        for cut in 1..whole.len() - 1 {
            let part = &whole.as_bytes()[..cut];
            let looks_whole = part.ends_with(b"\n") || whole.trim_end().len() <= cut;
            assert_eq!(looks_cut(whole.as_bytes(), part), !looks_whole, "{cut}");
        }
        assert!(looks_cut(whole.as_bytes(), b""));
        assert!(looks_cut(b"", &whole.as_bytes()[..20]) && !looks_cut(b"", &whole.as_bytes()[..21]));
        assert!(!looks_cut(b"", b"") && !looks_cut(b"", b"\xb2\xe8\xa3\xba"), "国标编码的不算");
        // 没有结尾换行的也一样。
        assert!(looks_cut("一\n二二二\n三".as_bytes(), "一\n二二".as_bytes()));
        for edited in ["# 茶\n\n第一段\n", "# 茶\n\n第一段\n\n第三段", "新写的\n", &format!("{whole}又写到一半")]
        {
            assert!(!looks_cut(whole.as_bytes(), edited.as_bytes()), "{edited:?}");
        }
        assert!(!looks_cut("一\n二\n三".as_bytes(), "一\n改成别的".as_bytes()));
    }

    #[test]
    fn 只有一边改过就用那一边() {
        assert_eq!(clean("a\nb\n", "a\nB\n", "a\nb\n"), "a\nB\n");
        assert_eq!(clean("a\nb\n", "a\nb\n", "a\n"), "a\n");
        assert_eq!(clean("a\n", "a\n", "a\n"), "a\n");
        assert_eq!(clean("", "", ""), "");
    }

    #[test]
    fn 改在不同段落都保留() {
        let base = "一\n\n二\n\n三\n";
        assert_eq!(clean(base, "一改\n\n二\n\n三\n", "一\n\n二\n\n三改\n"), "一改\n\n二\n\n三改\n");
    }

    #[test]
    fn 相邻两行各勾一条任务() {
        let base = "- [ ] 买茶\n- [ ] 换水\n- [ ] 记账\n";
        let local = "- [x] 买茶\n- [ ] 换水\n- [ ] 记账\n";
        let remote = "- [ ] 买茶\n- [x] 换水\n- [ ] 记账\n";
        assert_eq!(clean(base, local, remote), "- [x] 买茶\n- [x] 换水\n- [ ] 记账\n");
    }

    #[test]
    fn 两边都在末尾追加() {
        assert_eq!(clean("a\n", "a\n本地\n", "a\n对方\n"), "a\n对方\n本地\n");
        assert_eq!(clean("a\n", "a\n同\n本地\n", "a\n同\n"), "a\n同\n本地\n");
        assert_eq!(clean("a\n", "a\n本地", "a\n对方"), "a\n对方\n本地", "末行没有换行也不能连成一行");
        assert_eq!(clean("a\n", "a\n同", "a\n同\n对方\n"), "a\n同\n对方\n");
        assert_eq!(clean("a\n", "a\n同\n本地\n", "a\n同"), "a\n同\n本地\n");
    }

    #[test]
    fn 没有换行的末行被两边各接一行() {
        let merged = merge_text("a", "a\n本地", "a\n对方");
        for word in ["本地", "对方"] {
            assert!(merged.text.contains(word) || merged.clashes.iter().any(|c| c.local.contains(word)));
        }
    }

    #[test]
    fn 一边删一边改留下改过的() {
        assert_eq!(clean("a\nb\nc\n", "a\nc\n", "a\nB\nc\n"), "a\nB\nc\n");
        assert_eq!(clean("a\nb\nc\n", "a\nB\nc\n", "a\nc\n"), "a\nB\nc\n");
        assert_eq!(clean("a\nb\nc\nd\n", "a\n", "a\nb\nC\nd\n"), "a\nb\nC\nd\n");
    }

    #[test]
    fn 在别人删掉的段落中间插入也不丢() {
        assert_eq!(clean("a\nb\nc\nd\n", "a\nd\n", "a\nb\n新\nc\nd\n"), "a\nb\n新\nc\nd\n");
    }

    #[test]
    fn 一边在这行前面插入一边改这行() {
        assert_eq!(clean("a\nb\n", "a\nB\n", "a\n新\nb\n"), "a\n新\nB\n");
        assert_eq!(clean("a\nb\n", "a\n新\nb\n", "a\nB\n"), "a\n新\nB\n");
        assert_eq!(clean("a\nb\n", "a\nB\n", "a\nb\n新\n"), "a\nB\n新\n");
        assert_eq!(clean("a\nb\n", "新\na\nb\n", "b\n"), "新\nb\n");
    }

    #[test]
    fn 同一行改得不一样才算冲突() {
        let merged = merge_text("头\n茶很好\n尾\n", "头\n茶很香\n尾\n", "头\n茶很苦\n尾\n加\n");
        assert_eq!(merged.text, "头\n茶很苦\n尾\n加\n", "合不上的地方先放对方的，其余照常合");
        let clash = &merged.clashes[0];
        assert_eq!((merged.clashes.len(), &merged.text[clash.at.clone()]), (1, "茶很苦\n"));
        assert_eq!((clash.base.as_str(), clash.local.as_str()), ("茶很好\n", "茶很香\n"));
    }

    #[test]
    fn 同一段改了不同的句子给出建议() {
        let base = "先烧水。再洗杯。最后投茶。\n";
        let local = "先烧水到九十度。再洗杯。最后投茶。\n";
        let remote = "先烧水。再洗杯。最后投三克茶。\n";
        let merged = merge_text(base, local, remote);
        assert_eq!(merged.clashes.len(), 1);
        assert_eq!(merged.clashes[0].suggestion.as_deref(), Some("先烧水到九十度。再洗杯。最后投三克茶。\n"));
    }

    #[test]
    fn 换行符和标记头不影响合并并照原样写回() {
        let base = b"\xef\xbb\xbfa\r\nb\r\nc\r\n";
        let (bytes, clashes) = merge_bytes(base, b"\xef\xbb\xbfA\r\nb\r\nc\r\n", b"a\nb\nC\n").unwrap();
        assert!(clashes.is_empty());
        assert_eq!(bytes, "A\nb\nC\n".as_bytes(), "本地没动格式，对方改成了 LF，就跟对方");
        let (bytes, _) = merge_bytes(b"a\nb\nc\n", b"A\r\nb\r\nc\r\n", b"a\nb\nC\n").unwrap();
        assert_eq!(bytes, b"A\r\nb\r\nC\r\n");
    }

    #[test]
    fn 二进制和坏文字交给上层留两份() {
        assert!(merge_bytes(b"a", b"\xff\xfe", b"b").is_none());
        assert!(merge_bytes(b"a\0", b"b", b"c").is_none());
    }

    #[test]
    fn 同一天的日记两台设备各写一篇就合在一起() {
        let template = "# 12 月 22 日\n\n## 今天\n\n## 想到的\n\n";
        let phone = template.replace("## 今天\n", "## 今天\n- 取快递\n");
        let mac = template.replace("## 想到的\n", "## 想到的\n- 封面换成线装\n");
        let both = String::from_utf8(merge_twins(phone.as_bytes(), mac.as_bytes()).unwrap()).unwrap();
        assert!(both.contains("- 取快递\n") && both.contains("- 封面换成线装\n"));
        assert_eq!(both.matches("## 今天").count(), 1);
        assert!(merge_twins("# 茶\n水温\n".as_bytes(), "# 路由\n旁路由\n".as_bytes()).is_none(), "碰巧重名");
    }

    #[test]
    fn 属性里同一个键加了两遍就不硬合() {
        let base = "---\ntitle: 茶\n---\n正文\n";
        let local = "---\ntitle: 茶\ntags: [泡法]\n---\n正文\n";
        let remote = "---\ntitle: 茶\ntags: [产地]\n---\n正文\n";
        assert!(merge_bytes(base.as_bytes(), local.as_bytes(), remote.as_bytes()).is_none());
        let other = "---\ntitle: 茶\nslug: tea\n---\n正文\n";
        let (bytes, clashes) = merge_bytes(base.as_bytes(), local.as_bytes(), other.as_bytes()).unwrap();
        let text = String::from_utf8(bytes).unwrap();
        assert!(clashes.is_empty() && text.contains("tags: [泡法]\n") && text.contains("slug: tea\n"));
    }
}
