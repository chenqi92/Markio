//! WebDAV 来源的测试。对面是 `server` 里那台脾气可调的服务器，只在本机里跑。

#![cfg(feature = "webdav")]
// 这里是测试代码，断言失败就该当场停下。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod contract;
mod deceit;
mod endless;
#[path = "../support/http.rs"]
mod http;
mod listing;
mod login;
mod probing;
mod proxy;
mod reading;
mod server;
mod writing;

use markio_base::{Code, Error, RelPath};

fn p(text: &str) -> RelPath {
    RelPath::parse(text).unwrap()
}

fn code<T: std::fmt::Debug>(result: Result<T, Error>) -> Code {
    result.unwrap_err().code()
}
