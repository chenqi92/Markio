//! 客服里的判断。
//!
//! 这里不碰网络、数据库和模型，只回答几个问题：这段话有几句、每一句在文章里有没有
//! 依据、两个人问的是不是同一件事、哪些字不能发给别人。里外两半服务端、四端客户端
//! 用同一套答案，坐席看到的波浪线和访客收到的出处才不会对不上。
//!
//! 核对出处是按字面核对，不懂意思：它能抓住数字对不上、说反了、凭空多出一句，抓不住
//! 换一种说法的错。所以默认永远是人来发。

mod alike;
mod claims;
mod draft;
mod finder;
mod redact;
mod sentences;
mod terms;

pub use alike::{alike, closest};
pub use claims::{Claim, Support, check};
pub use draft::draft;
pub use finder::{Finder, Found, Match};
pub use redact::{Private, redact};
pub use sentences::sentences;
