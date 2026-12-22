use crate::{Drawing, Eraser, Stroke, StrokeId, erase, merge};

/// 纸上变了什么。界面照着它增减笔画，不用整张重画；反过来再做一遍就是撤销。
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Step {
    pub removed: Vec<Stroke>,
    pub added: Vec<Stroke>,
}

impl Step {
    pub fn is_empty(&self) -> bool {
        self.removed.is_empty() && self.added.is_empty()
    }

    fn reversed(self) -> Self {
        Self { removed: self.added, added: self.removed }
    }

    /// 同一次动作的后续。先添后去的笔画两边都不用记。
    fn join(&mut self, next: Self) {
        for stroke in next.removed {
            match self.added.iter().position(|s| s.id == stroke.id) {
                Some(at) => drop(self.added.remove(at)),
                None => self.removed.push(stroke),
            }
        }
        self.added.extend(next.added);
    }
}

/// 正在写的一张纸：能撤销，写到一半也能收下别的设备刚写的。
#[derive(Debug, Clone)]
pub struct Paper {
    drawing: Drawing,
    done: Vec<Step>,
    undone: Vec<Step>,
}

impl Paper {
    pub fn new(drawing: Drawing) -> Self {
        Self { drawing, done: vec![], undone: vec![] }
    }

    pub fn drawing(&self) -> &Drawing {
        &self.drawing
    }

    /// 写到边上了就把纸加长。只长不缩。
    pub fn grow(&mut self, width: f32, height: f32) {
        self.drawing.width = self.drawing.width.max(width);
        self.drawing.height = self.drawing.height.max(height);
    }

    /// `by` 是谁认的、哪一版。
    pub fn recognize(&mut self, text: Option<String>, by: &str) {
        self.drawing.recognized = text.map(|text| crate::Recognized { text, by: by.to_owned(), stale: false });
    }

    pub fn draw(&mut self, stroke: Stroke) -> Step {
        let step = self.apply(Step { removed: vec![], added: vec![stroke.settled()] });
        self.remember(step.clone(), false);
        step
    }

    /// `same` 表示还是同一次擦除，橡皮没有离开过纸面，撤销时一起回来。
    pub fn erase(&mut self, path: &[(f32, f32)], radius: f32, how: Eraser, same: bool) -> Step {
        let (removed, pieces) = erase(&mut self.drawing, path, radius, how);
        let added = self.drawing.strokes.iter().filter(|s| pieces.contains(&s.id)).cloned().collect();
        let step = Step { removed, added };
        self.remember(step.clone(), same);
        step
    }

    pub fn undo(&mut self) -> Option<Step> {
        let step = self.done.pop()?;
        let back = self.apply(step.clone().reversed());
        self.undone.push(step);
        Some(back)
    }

    pub fn redo(&mut self) -> Option<Step> {
        let step = self.undone.pop()?;
        let again = self.apply(step.clone());
        self.done.push(step);
        Some(again)
    }

    pub fn can_undo(&self) -> bool {
        !self.done.is_empty()
    }

    pub fn can_redo(&self) -> bool {
        !self.undone.is_empty()
    }

    /// 别的设备也写了这张纸。`base` 是双方上一次一样时的样子。没存的笔画都还在，撤销
    /// 也还是只撤自己写的。不是同一张纸就是 `None`，这里什么也不动。
    pub fn absorb(&mut self, base: &Drawing, theirs: &Drawing) -> Option<Step> {
        let merged = merge(base, &self.drawing, theirs)?;
        let has = |d: &Drawing, id: StrokeId| d.strokes.binary_search_by_key(&id, |s| s.id).is_ok();
        let gone = |from: &Drawing, to: &Drawing| from.strokes.iter().filter(|s| !has(to, s.id)).cloned().collect();
        let step = Step { removed: gone(&self.drawing, &merged), added: gone(&merged, &self.drawing) };
        self.drawing = merged;
        Some(step)
    }

    /// 照着做，返回真正发生了的部分：要去掉的那笔可能已经被别的设备擦了。
    fn apply(&mut self, step: Step) -> Step {
        let removed = step.removed.into_iter().filter_map(|s| self.drawing.remove(s.id)).collect();
        let before = self.drawing.strokes.len();
        let mut added = vec![];
        for stroke in step.added {
            self.drawing.add(stroke.clone());
            if self.drawing.strokes.len() > before + added.len() {
                added.push(stroke);
            }
        }
        Step { removed, added }
    }

    fn remember(&mut self, step: Step, same: bool) {
        if step.is_empty() {
            return;
        }
        self.undone.clear();
        match self.done.last_mut() {
            Some(last) if same => last.join(step),
            _ => self.done.push(step),
        }
    }
}
