//! 同步引擎。
//!
//! 单机、直连来源、有服务端，三种用法走同一套：本地一份、对方一份，中间记着
//! 两边上次说好的那一版。规矩见 `docs/v2/architecture.md`。

mod apply;
mod engine;
pub mod merge;
mod pair;
mod report;
mod state;

pub use apply::{conflict_copy, original_of};
pub use engine::{Busy, Cancel, Engine, Ids, Options, Quick};
pub use pair::Blocked;
pub use report::{Action, Held, Report};
pub use state::{Base, Binding, Conflict, KEEP_HISTORY_MS, Kept, Side, SyncState, Why};
