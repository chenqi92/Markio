//! Markio 的服务端。
//!
//! 放在自己的机器上，一个可执行文件。库就是磁盘上的普通文件夹，不装服务端、
//! 直接用别的编辑器打开也一样能用；数据库里只有成员、版本历史和变更记录。
//!
//! 分成里外两半：[`inside`] 只给成员用，手里有全部文档；[`outside`] 给所有人用，手里
//! 只有发布出去的。两半是两个进程，可以放在两台机器上。

mod articles;
mod attach;
pub mod config;
mod confine;
mod courier;
mod db;
mod desk;
mod http;
pub mod inside;
mod libraries;
mod library;
mod limits;
pub mod link;
mod members;
pub mod outside;
mod presence;
mod publish;
mod shelf;

pub use articles::{Article, Articles, Settings};
pub use attach::Attached;
pub use config::Config;
pub use confine::confine;
pub use courier::{Courier, Status};
pub use db::Db;
pub use desk::Desk;
pub use inside::Inside;
pub use library::{Change, Library, Who};
pub use members::{Member, Role};
pub use outside::Outside;
pub use publish::Publisher;
