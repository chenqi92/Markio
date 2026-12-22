use std::collections::BTreeMap;

use crate::{Drawing, Recognized, Stroke, StrokeId};

/// 两台设备同时改了同一块手写。
///
/// 一笔写完就不再变，所以只需要看每一笔是谁加的、谁擦的：两边加的都留下，任何一边
/// 擦掉的就不要了。这样合永远不会冲突，也不会多出一份副本。
///
/// 三份要是同一张纸，不是就返回 `None`，两份都留。
pub fn merge(base: &Drawing, local: &Drawing, remote: &Drawing) -> Option<Drawing> {
    if base.sheet != local.sheet || local.sheet != remote.sheet {
        return None;
    }
    let by_id = |d: &Drawing| d.strokes.iter().map(|s| (s.id, s.clone())).collect::<BTreeMap<StrokeId, Stroke>>();
    let (before, mine, theirs) = (by_id(base), by_id(local), by_id(remote));
    let mut all = mine.clone();
    all.extend(theirs.clone());
    all.retain(|id, _| !before.contains_key(id) || (mine.contains_key(id) && theirs.contains_key(id)));
    let mut merged = Drawing {
        sheet: local.sheet,
        width: local.width.max(remote.width),
        height: local.height.max(remote.height),
        per_inch: local.per_inch,
        strokes: all.into_values().collect(),
        recognized: None,
    };
    merged.recognized = recognized(&merged, local, remote);
    Some(merged)
}

/// 笔迹和哪一边一样，就用哪一边认出来的字；都不一样，先把两边的都留着给搜索用，
/// 标成过期，等能识别的设备重新认。
fn recognized(merged: &Drawing, local: &Drawing, remote: &Drawing) -> Option<Recognized> {
    let same = |d: &Drawing| d.strokes.iter().map(|s| s.id).eq(merged.strokes.iter().map(|s| s.id));
    let fresh = |d: &Drawing| d.recognized.clone().filter(|r| !r.stale && same(d));
    if let Some(found) = fresh(remote).or_else(|| fresh(local)) {
        return Some(found);
    }
    let mut lines: Vec<&str> = vec![];
    for side in [remote, local] {
        for line in side.recognized.iter().flat_map(|r| r.text.lines()) {
            if !lines.contains(&line) {
                lines.push(line);
            }
        }
    }
    (!lines.is_empty()).then(|| Recognized { text: lines.join("\n"), by: String::new(), stale: true })
}
