//! 编辑视图照着涂的样子。

use std::sync::{Arc, Mutex, PoisonError};

use markio_doc::look::{Painter, Sheet};

use crate::Session;

/// 一个编辑视图一支。同一篇开在两个窗口里，各自的光标不同，露出来的标记也不同。
pub struct Brush {
    session: Arc<Session>,
    painter: Mutex<Painter>,
}

/// 这一版文字里要重新涂的几行。文字又变了就不能用，丢掉再要一次。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Painted {
    pub revision: u64,
    pub sheet: Sheet,
}

impl Brush {
    pub fn new(session: Arc<Session>) -> Self {
        Self { session, painter: Mutex::default() }
    }

    /// `applied` 是屏幕上那一次的 `ticket`，还没涂过就是 0。`caret` 是选区的两头。
    pub fn paint(&self, applied: u64, caret: (u32, u32)) -> Painted {
        let mut painter = self.painter.lock().unwrap_or_else(PoisonError::into_inner);
        let before = painter.applied(applied);
        let (revision, text, touched) = self.session.text_since(before.unwrap_or(0));
        Painted { revision, sheet: painter.paint(&text, revision, touched, caret) }
    }
}
