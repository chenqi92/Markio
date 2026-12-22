//! 位置换算和改动。界面按 UTF-16 算位置，核心按 UTF-8，换算只在这里做。

use similar::{Algorithm, DiffOp, capture_diff_slices};

/// UTF-16 位置对应的字节位置。出界或者切在一个字中间时是 `None`。
pub(crate) fn byte_at(text: &str, utf16: u32) -> Option<usize> {
    let wanted = utf16 as usize;
    let mut passed = 0;
    // 绝大多数编辑都在文字中间，逐字走一遍比建索引简单，一兆的文章也不到一毫秒。
    for (at, c) in text.char_indices() {
        if passed >= wanted {
            return (passed == wanted).then_some(at);
        }
        passed += c.len_utf16();
    }
    (passed == wanted).then_some(text.len())
}

pub(crate) fn utf16_len(text: &str) -> u32 {
    u32::try_from(text.chars().map(char::len_utf16).sum::<usize>()).unwrap_or(u32::MAX)
}

/// 把 `at` 处的 `old` 换成 `new`。
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Patch {
    pub at: usize,
    pub old: String,
    pub new: String,
}

impl Patch {
    fn end(&self) -> usize {
        self.at + self.old.len()
    }
}

/// 一步改动。几处一起改，位置都按改之前的文字算，从前往后排，互不重叠。
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct Step(pub Vec<Patch>);

impl Step {
    /// 从 `old` 变到 `new` 要改哪几处。先逐行比，不一样的地方再逐字比，光标少动，也少撞上别人。
    pub fn between(old: &str, new: &str) -> Self {
        let (a, b): (Vec<&str>, Vec<&str>) = (old.split_inclusive('\n').collect(), new.split_inclusive('\n').collect());
        let starts: Vec<usize> = std::iter::once(0)
            .chain(a.iter().scan(0, |at, line| {
                *at += line.len();
                Some(*at)
            }))
            .collect();
        let mut out = Vec::new();
        for op in capture_diff_slices(Algorithm::Patience, &a, &b) {
            if let DiffOp::Equal { .. } = op {
                continue;
            }
            let (from, to) = (op.old_range(), op.new_range());
            let (gone, come) = (&old[starts[from.start]..starts[from.end]], b[to].concat());
            let head = common(gone.chars(), come.chars());
            let tail = common(gone[head..].chars().rev(), come[head..].chars().rev());
            closely(
                starts[from.start] + head,
                &gone[head..gone.len() - tail],
                &come[head..come.len() - tail],
                &mut out,
            );
        }
        Self(out)
    }

    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    /// 改 `text`。原来的文字和记着的对不上就一处也不改，返回 `false`。
    pub fn apply(&self, text: &mut String) -> bool {
        if !self.0.iter().all(|p| text.get(p.at..p.end()) == Some(p.old.as_str())) {
            return false;
        }
        for patch in self.0.iter().rev() {
            text.replace_range(patch.at..patch.end(), &patch.new);
        }
        true
    }

    /// 改回去要怎么改。
    pub fn inverse(&self) -> Self {
        let mut shift = 0isize;
        let back = |p: &Patch| {
            let at = p.at.saturating_add_signed(shift);
            shift += p.new.len() as isize - p.old.len() as isize;
            Patch { at, old: p.new.clone(), new: p.old.clone() }
        };
        Self(self.0.iter().map(back).collect())
    }

    /// 两步改动都是从同一份文字出发的。`other` 已经先改了，这一步该改到哪里去。
    /// 碰到同一处就是 `None`。
    ///
    /// 两边都在同一个位置插入时，`other_first` 决定谁在前，来回换算时两边要给相反的值。
    pub fn after(&self, other: &Step, other_first: bool) -> Option<Self> {
        let moved = |p: &Patch| {
            let mut shift = 0isize;
            for o in &other.0 {
                let before = o.end() <= p.at;
                let after = p.end() <= o.at;
                // 两个都是插入，而且在同一处。
                let tie = before && after;
                if before && (!tie || other_first) {
                    shift += o.new.len() as isize - o.old.len() as isize;
                } else if !before && !after {
                    return None;
                }
            }
            Some(Patch { at: p.at.saturating_add_signed(shift), ..p.clone() })
        };
        self.0.iter().map(moved).collect::<Option<_>>().map(Self)
    }
}

/// 逐字比的耗时随长度的平方涨，超过这么多字节就整块换。
const CLOSELY: usize = 6_000;

/// 两处改动之间至少隔这么多个没变的字才算两处，不然一句话会被拆得零零碎碎。
const APART: usize = 3;

/// 把一块换掉的地方逐字比开。`at` 是这一块在原文里的位置。
fn closely(at: usize, gone: &str, come: &str, out: &mut Vec<Patch>) {
    if gone.is_empty() || come.is_empty() || gone.len().max(come.len()) > CLOSELY {
        out.push(Patch { at, old: gone.to_owned(), new: come.to_owned() });
        return;
    }
    let (a, b): (Vec<char>, Vec<char>) = (gone.chars().collect(), come.chars().collect());
    let mut same = String::new();
    let mut now: Option<Patch> = None;
    let mut passed = at;
    for op in capture_diff_slices(Algorithm::Myers, &a, &b) {
        let (from, to) = (&a[op.old_range()], &b[op.new_range()]);
        let old: String = from.iter().collect();
        passed += old.len();
        if let DiffOp::Equal { .. } = op {
            same = old;
            continue;
        }
        let close = same.chars().count() < APART && !same.contains('\n');
        match &mut now {
            Some(patch) if close => {
                patch.old.push_str(&same);
                patch.new.push_str(&same);
                patch.old.push_str(&old);
                patch.new.extend(to);
            }
            _ => {
                out.extend(now.take());
                now = Some(Patch { at: passed - old.len(), old, new: to.iter().collect() });
            }
        }
        same.clear();
    }
    out.extend(now);
}

fn common(a: impl Iterator<Item = char>, b: impl Iterator<Item = char>) -> usize {
    a.zip(b).take_while(|(x, y)| x == y).map(|(x, _)| x.len_utf8()).sum()
}

#[cfg(test)]
mod tests {
    use rand::rngs::StdRng;
    use rand::{RngExt, SeedableRng};

    use super::*;

    #[test]
    fn 位置两边算得一样() {
        let text = "茶a😀\r\n经";
        assert_eq!(
            (0..=8).map(|i| byte_at(text, i)).collect::<Vec<_>>(),
            [
                Some(0),
                Some(3),
                Some(4),
                None, // 表情占两个单位，不能从中间切开。
                Some(8),
                Some(9),
                Some(10),
                Some(13),
                None
            ]
        );
        assert_eq!(utf16_len(text), 7);
    }

    fn scramble(rng: &mut StdRng, text: &str) -> String {
        let mut lines: Vec<String> = text.split_inclusive('\n').map(str::to_owned).collect();
        for _ in 0..rng.random_range(0..4) {
            let at = rng.random_range(0..=lines.len());
            let words = ["茶", "水😀", "a", "\n", "经文\n", ""];
            let word = words[rng.random_range(0..words.len())].to_owned();
            match rng.random_range(0..3) {
                0 => lines.insert(at, word),
                1 if at < lines.len() => drop(lines.remove(at)),
                _ if at < lines.len() => lines[at].insert_str(0, &word),
                _ => lines.push(word),
            }
        }
        lines.concat()
    }

    #[test]
    fn 随便改成什么都能算出差别也改得回来() {
        let mut rng = StdRng::seed_from_u64(1);
        let mut text = "一\n二二\n三a三\n".repeat(3);
        for _ in 0..3_000 {
            let next = scramble(&mut rng, &text);
            let step = Step::between(&text, &next);
            let mut now = text.clone();
            assert!(step.apply(&mut now) && now == next, "{text:?} → {next:?}：{step:?}");
            assert!(step.inverse().apply(&mut now) && now == text);
            text = next;
        }
    }

    #[test]
    fn 挨着的几行分开算一句话里零碎的算一处() {
        let step = Step::between("一甲丙\n二\n三\n", "一\n二，前面\n三\n");
        assert_eq!(
            step.0.iter().map(|p| (p.old.as_str(), p.new.as_str())).collect::<Vec<_>>(),
            [("甲丙", ""), ("", "，前面")]
        );
        let step = Step::between("我们去喝茶吧\n", "他们要喝水吧\n");
        assert_eq!(step.0, [Patch { at: 0, old: "我们去喝茶".into(), new: "他们要喝水".into() }]);
        // 整篇换掉也得很快。
        let (old, new) = ("茶水".repeat(200_000), "山川".repeat(200_000));
        let begun = std::time::Instant::now();
        assert_eq!(Step::between(&old, &new).0.len(), 1);
        assert!(begun.elapsed().as_secs() < 2);
    }

    #[test]
    fn 先改谁后改谁结果一样() {
        let mut rng = StdRng::seed_from_u64(2);
        let (mut met, mut apart) = (0, 0);
        for _ in 0..5_000 {
            let text = scramble(&mut rng, &"一\n二二\n三a三\n四四四四\n".repeat(3));
            let (mine, theirs) = (scramble(&mut rng, &text), scramble(&mut rng, &text));
            let (mine, theirs) = (Step::between(&text, &mine), Step::between(&text, &theirs));
            let (Some(late_mine), Some(late_theirs)) = (mine.after(&theirs, true), theirs.after(&mine, false)) else {
                met += 1;
                continue;
            };
            let (mut a, mut b) = (text.clone(), text.clone());
            assert!(theirs.apply(&mut a) && late_mine.apply(&mut a));
            assert!(mine.apply(&mut b) && late_theirs.apply(&mut b));
            assert_eq!(a, b, "{text:?}\n{mine:?}\n{theirs:?}");
            apart += 1;
        }
        assert!(met > 100 && apart > 1_000, "{met} {apart}");
    }
}
