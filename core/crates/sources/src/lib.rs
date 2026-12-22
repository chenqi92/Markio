//! 来源：文档待的地方。
//!
//! 所有来源实现同一个 [`Source`]，同步引擎、索引、界面都不知道背后是 NAS、
//! 网盘还是服务端。接口里有两条不能绕过的规矩：
//!
//! 1. **没列全就不删。** 列目录的结果要么是 [`Listing::Complete`]，要么是
//!    [`Listing::Partial`]。完整的那种只能由 [`ListingBuilder`] 在没有任何
//!    失败时造出来，删除计划只收它。
//! 2. **写回先核对版本。** 每次写和删都带着 [`Expect`] 或 [`Version`]，说明
//!    是基于哪一版动手的。没有“直接覆盖”这个选项。

mod listing;
pub mod local;
#[cfg(feature = "s3")]
pub mod s3;
#[cfg(feature = "server")]
pub mod server;
#[cfg(feature = "testing")]
pub mod testing;
mod types;
#[cfg(feature = "webdav")]
pub mod webdav;

pub use listing::{Complete, Listing, ListingBuilder, Partial, Skipped};
pub use types::{Capabilities, Entry, Expect, Object, Receipt, Source, Version, WriteSafety};
