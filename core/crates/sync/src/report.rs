use markio_base::{Error, RelPath};

use crate::pair::Blocked;
use crate::state::Side;

/// 对一篇文档做了什么。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Action {
    /// 对方的内容写进了本地。
    Pulled(RelPath),
    /// 本地的内容写回了对方。
    Pushed(RelPath),
    /// 两边都改过，合在一起了。
    Merged(RelPath),
    /// 有合不上的地方。`copy` 是本地那一份另存的位置。
    Clashed { path: RelPath, copy: RelPath },
    /// 对方改了名，本地跟着改。
    RenamedLocal { from: RelPath, to: RelPath },
    /// 本地改了名，对方跟着改。
    RenamedRemote { from: RelPath, to: RelPath },
    /// 对方删了，本地移进回收站。
    TrashedLocal(RelPath),
    /// 本地删了，对方也删掉。
    RemovedRemote(RelPath),
    /// 一边删、一边改，改过的留了下来。
    Restored(RelPath),
}

/// 一下子少了太多文件，先不删，等人确认。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Held {
    /// 是哪一边少了。
    pub missing_on: Side,
    pub paths: Vec<RelPath>,
    /// 一共同步着多少篇。
    pub total: usize,
}

#[derive(Debug, Clone, Default)]
pub struct Report {
    pub started_ms: i64,
    pub finished_ms: i64,
    pub actions: Vec<Action>,
    /// 本地改过、但这个来源不让写或者还没开启写回。
    pub waiting: Vec<RelPath>,
    /// 名字撞在一起，或者反复写不进去。
    pub blocked: Vec<Blocked>,
    pub held: Vec<Held>,
    /// 单篇的失败，不影响别的。
    pub errors: Vec<(RelPath, Error)>,
    /// 提前停下的原因：断网、登录失效、限流、用户取消。
    pub stopped: Option<Error>,
    /// 有一边没列全。这一轮没有删任何东西。
    pub partial: bool,
    /// 两边的目录列一遍花了多久。
    pub listing_ms: i64,
    /// 对方不能在写入的同一步核对版本，写过去的要隔这么久再看一眼，才知道有没有被盖掉。
    pub look_again_ms: Option<i64>,
}

impl Report {
    /// 两边已经完全一致，没有任何悬着的事。
    pub fn is_clean(&self) -> bool {
        self.stopped.is_none()
            && !self.partial
            && self.errors.is_empty()
            && self.held.is_empty()
            && self.blocked.is_empty()
            && self.waiting.is_empty()
    }
}
