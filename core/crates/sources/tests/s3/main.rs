//! S3 来源的测试。对面是 `server` 里那个会校验签名的小对象存储，只在本机里跑。

#![cfg(feature = "s3")]
// 这里是测试代码，断言失败就该当场停下。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod contract;
mod deceit;
#[path = "../support/http.rs"]
mod http;
mod listing;
mod objects;
mod server;
mod signing;

use markio_base::{Code, Error, RelPath};

fn p(text: &str) -> RelPath {
    RelPath::parse(text).unwrap()
}

fn code<T: std::fmt::Debug>(result: Result<T, Error>) -> Code {
    result.unwrap_err().code()
}
