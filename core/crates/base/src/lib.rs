//! 所有 crate 共用的基础类型。这里不做输入输出，也不依赖任何平台接口。

mod clock;
mod error;
mod hash;
mod hold;
mod id;
mod path;

pub use clock::{Clock, ManualClock, SystemClock};
pub use error::{Code, Error, Result};
pub use hash::ContentHash;
pub use hold::looks_accidental;
pub use id::DocId;
pub use path::{PathKey, RelPath};
