//! 从外面用这个索引，照着客户端和服务端的用法测。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]
// 测试的辅助函数断言失败也该当场停下，clippy.toml 只管得到带 `#[test]` 的函数。

mod common;
mod credentials;
mod graph;
mod lists;
mod notes;
mod passages;
mod put;
mod scope;
mod search;
mod store;
