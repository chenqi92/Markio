//! 四端和命令行共用的一层：有哪些来源，文档怎么打开、保存、撤销，后台怎么同步。
//!
//! 界面只和 [`App`] 打交道。读写都在本机那一份上，断网照样用；原件在别处的由后台来回
//! 同步，正在写的那一篇不会被打断。

mod app;
mod brush;
mod catalog;
mod far;
mod finder;
mod home;
mod live;
mod place;
mod search;
mod secrets;
mod session;
mod sketch;
mod text;

pub use app::{App, Clash, Event, Keep, SignedIn};
pub use brush::{Brush, Painted};
pub use catalog::Card;
pub use live::Status;
pub use markio_index::{Snippet, TagCount};
pub use markio_sources::server::LibraryCard;
pub use markio_sync::{Held, Side};
pub use place::{Bucket, Folder, Origin, Place};
pub use search::{Found, Quoted, Todo};
pub use secrets::{SecretFile, Secrets};
pub use session::{Change, Key, Replace, Saved, Session};
pub use sketch::Sketch;
