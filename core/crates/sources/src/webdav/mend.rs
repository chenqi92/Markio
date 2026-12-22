//! 断在一半的上传，要补完。
//!
//! 有的服务器边收边写，连接一断就留下半截文件。别的设备会把它当成新版本拿走，合并
//! 时缺的后半篇就像是被人删掉的。所以断了以后连得上就当场补；连不上，或者调用方中途
//! 不等了，就先记下，下次列目录之前补。
//!
//! 补写会盖掉眼前的内容，所以动手前要有凭据，证明那半截真是我们留下的。光看“是不是
//! 我们那篇的开头”不够：别人在另一台设备上删掉了结尾的几行，看上去一模一样。先要亲眼见
//! 过这个服务器会留下半截，那里的修改时间还要正好落在我们传的那一会儿。

use std::collections::HashMap;
use std::sync::{MutexGuard, PoisonError};

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use reqwest::header::IF_MATCH;

use super::Inner;
use super::edit::already_there;
use super::files::{Fetched, READ_BACK_LIMIT, There};
use super::probe::Findings;
use super::session::header;
use super::version::{matches, same_stamp};
use crate::{Expect, Receipt, Version};

/// 账上的正文一直占着内存，手机上不能由着它涨。
const MOST_HELD: usize = 32 * 1024 * 1024;
/// 修改时间只精确到秒，服务器落盘也会慢一点。
const SLACK: i64 = 3;

/// 说不准写成了什么样的一次写入。里面有正文，所以不给打印。
#[derive(Clone)]
pub(super) struct Loose {
    bytes: Bytes,
    /// 是基于哪一版写的，新建的没有。
    was: Option<Version>,
    /// 从什么时候传到什么时候，按服务器给文件盖时间的那只钟，Unix 秒。
    began: i64,
    ended: i64,
}

impl Loose {
    /// 眼前的是不是它留下的半截。
    fn left(&self, now: &Fetched) -> bool {
        let half = now.bytes.len() < self.bytes.len() && self.bytes.starts_with(&now.bytes);
        let untouched = self.was.as_ref().is_some_and(|was| matches(was, &now.look, Some(now.hash)));
        let (from, to) = (self.began.saturating_sub(SLACK), self.ended.saturating_add(SLACK));
        half && !untouched && now.look.modified.is_some_and(|at| (from..=to).contains(&at))
    }
}

/// 正在写的一篇。直到确定了结果才放手，中途被扔掉就留在账上。
pub(super) struct Attempt<'a> {
    dav: &'a Inner,
    path: &'a RelPath,
    loose: Loose,
    /// 传完了，或者断了。
    over: bool,
    /// 没有结果的话要不要记账。不会留下半截的服务器，没有什么要补的。
    keep: bool,
}

impl Attempt<'_> {
    /// 不再往外传了。之后那里要是变了，就不是我们写的。
    pub fn stopped(&mut self) {
        (self.loose.ended, self.over) = (self.dav.file_time(), true);
    }

    /// 有了结果就从账上划掉。
    pub fn settle<T>(mut self, done: Result<T>) -> Result<T> {
        self.keep &= done.as_ref().is_err_and(is_unsure);
        done
    }
}

impl Drop for Attempt<'_> {
    fn drop(&mut self) {
        if !self.keep {
            return;
        }
        if !self.over {
            self.stopped();
        }
        let mut all = self.dav.loose_ends();
        all.insert(self.path.clone(), self.loose.clone());
        // 太多了先扔最大的：小的多半是文档，半截会被别的设备合并进去；附件不会合并。
        while all.values().map(|l| l.bytes.len()).sum::<usize>() > MOST_HELD {
            let Some(biggest) = all.iter().max_by_key(|(_, l)| l.bytes.len()).map(|(path, _)| path.clone()) else {
                return;
            };
            all.remove(&biggest);
        }
    }
}

/// 出了这种错，那里成了什么样就说不准：断线、看不懂的回应，还有写到一半空间满了。
pub(super) fn is_unsure(e: &Error) -> bool {
    matches!(e.code(), Code::Offline | Code::Corrupt | Code::TooLarge)
}

fn is_hopeless(e: &Error) -> bool {
    matches!(e.code(), Code::Offline | Code::RateLimited | Code::Unauthorized | Code::TooLarge)
}

impl Inner {
    pub(super) fn loose_ends(&self) -> MutexGuard<'_, HashMap<RelPath, Loose>> {
        self.loose_ends.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub(super) fn attempt<'a>(
        &'a self,
        traits: &Findings,
        path: &'a RelPath,
        bytes: &Bytes,
        expect: Expect<'_>,
    ) -> Attempt<'a> {
        // 以前没写完的，由这一次取代。
        self.loose_ends().remove(path);
        let was = match expect {
            Expect::Absent => None,
            Expect::Version(version) => Some(version.clone()),
        };
        let now = self.file_time();
        // 太大的不记：占着内存，读回来比也太费。
        let keep = traits.tears && bytes.len() as u64 <= READ_BACK_LIMIT;
        let loose = Loose { bytes: bytes.clone(), was, began: now, ended: now };
        Attempt { dav: self, path, loose, over: false, keep }
    }

    /// 没得到准信：对方那里可能没变，可能已经写好，也可能只剩半截。
    pub(super) async fn recover(
        &self,
        attempt: &Attempt<'_>,
        traits: &Findings,
        expect: Expect<'_>,
        lost: Error,
    ) -> Result<Receipt> {
        let (path, bytes) = (attempt.path, &attempt.loose.bytes);
        if bytes.len() as u64 > READ_BACK_LIMIT {
            return self.recover_huge(path, bytes, expect, lost).await;
        }
        let Ok(mut now) = self.fetch(path, None).await else { return Err(lost) };
        if attempt.keep && attempt.loose.left(&now) {
            now = self.rewrite(path, bytes, traits, now).await.map_err(|_| lost.clone())?;
        }
        if now.bytes == *bytes {
            return self.receipt(path, now.look, now.hash);
        }
        Err(match expect {
            Expect::Version(was) if matches(was, &now.look, Some(now.hash)) => lost,
            // 我们的没写进去，那里已经是别人的了。照实说，引擎才会去合并，而不是一直重试。
            Expect::Version(_) => Error::conflict(format!("{path} 在这期间被改过")),
            Expect::Absent => already_there(path),
        })
    }

    /// 太大的不读回来，只看大小对不对、是不是换了一版。
    async fn recover_huge(&self, path: &RelPath, bytes: &Bytes, expect: Expect<'_>, lost: Error) -> Result<Receipt> {
        let Ok(There::File(look)) = self.peek(path).await else { return Err(lost) };
        let same = matches!(expect, Expect::Version(was) if same_stamp(was, &look));
        if same || look.size != bytes.len() as u64 {
            return Err(lost);
        }
        self.receipt(path, look, ContentHash::of(bytes))
    }

    /// 用整篇盖掉眼前这半截，返回盖完以后的样子。
    async fn rewrite(&self, path: &RelPath, bytes: &Bytes, traits: &Findings, half: Fetched) -> Result<Fetched> {
        let tag = half.look.condition.filter(|_| traits.guards_replace);
        let guard = tag.map(|t| Ok::<_, Error>((IF_MATCH, header(&t)?))).transpose()?;
        let reply = self.put(path, bytes, &guard).await?;
        if !reply.is_done() {
            return Err(reply.answer.refusal(&format!("补写 {path}")));
        }
        // 前一次有没有生效说不准，回应里的标记不能直接用，读回来为准。
        self.fetch(path, Some(bytes)).await
    }

    /// 把账上没写完的补完。没补成的继续留着，下次再看。
    pub(super) async fn finish_loose_ends(&self) {
        let Some(traits) = self.known_traits() else { return };
        let all: Vec<_> = self.loose_ends().iter().map(|(path, loose)| (path.clone(), loose.clone())).collect();
        for (path, loose) in all {
            match self.finish(&path, loose, &traits).await {
                // 这几种接着试下一篇也是白试。
                Err(e) if is_hopeless(&e) => return,
                Err(e) if !e.is(Code::NotFound) => tracing::warn!("上次没传完的 {path} 还没补上：{e}"),
                _ => drop(self.loose_ends().remove(&path)),
            }
        }
    }

    async fn finish(&self, path: &RelPath, loose: Loose, traits: &Findings) -> Result<()> {
        let now = self.fetch(path, None).await?;
        if loose.left(&now) && self.rewrite(path, &loose.bytes, traits, now).await?.bytes != loose.bytes {
            return Err(Error::conflict(format!("{path} 刚补完就变了")));
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::super::version::Look;
    use super::super::{Auth, WebDav, WebDavOptions};
    use super::*;

    #[test]
    fn 账上攒得太多先扔最大的() {
        let dav = WebDav::open("http://127.0.0.1:1/", Auth::Anonymous, WebDavOptions::default()).unwrap();
        let tears = Findings::read_only(dav.0.place);
        let held = |dav: &WebDav| {
            let mut names: Vec<_> = dav.0.loose_ends().keys().map(ToString::to_string).collect();
            names.sort();
            names
        };
        for (name, megabytes) in [("a.md", 1), ("b.png", 15), ("c.png", 14), ("d.md", 2), ("太大.png", 17)] {
            let bytes = Bytes::from(vec![0; megabytes * 1024 * 1024]);
            drop(dav.0.attempt(&tears, &RelPath::parse(name).unwrap(), &bytes, Expect::Absent));
        }
        assert_eq!(held(&dav), ["a.md", "b.png", "c.png", "d.md"], "正好装下，单个太大的不记");

        drop(dav.0.attempt(&tears, &RelPath::parse("e.md").unwrap(), &Bytes::from_static(b"1"), Expect::Absent));
        assert_eq!(held(&dav), ["a.md", "c.png", "d.md", "e.md"]);

        let again = RelPath::parse("a.md").unwrap();
        dav.0.attempt(&tears, &again, &Bytes::from_static(b"2"), Expect::Absent).settle(Ok(())).unwrap();
        assert_eq!(held(&dav), ["c.png", "d.md", "e.md"], "这一次写成了，旧账跟着划掉");
    }

    #[test]
    fn 不会留下半截的服务器不记账() {
        let dav = WebDav::open("http://127.0.0.1:1/", Auth::Anonymous, WebDavOptions::default()).unwrap();
        let whole = Findings { tears: false, ..Findings::read_only(dav.0.place) };
        drop(dav.0.attempt(&whole, &RelPath::parse("a.md").unwrap(), &Bytes::from_static(b"1"), Expect::Absent));
        assert!(dav.0.loose_ends().is_empty());
    }

    #[test]
    fn 有凭据的才算我们留下的半截() {
        let look = |modified| Look { strong: None, condition: None, modified, size: 3, settled: true, id: None };
        let now = |text: &'static str, modified| Fetched {
            bytes: Bytes::from_static(text.as_bytes()),
            look: look(modified),
            hash: ContentHash::of(text.as_bytes()),
        };
        let loose = Loose {
            bytes: Bytes::from_static(b"abcdef"),
            was: Some(Version::Weak("100-3".into())),
            began: 100,
            ended: 160,
        };
        for at in [97, 130, 163] {
            assert!(loose.left(&now("abc", Some(at))) && loose.left(&now("", Some(at))), "{at}");
        }
        assert!(!loose.left(&now("abc", Some(100))), "还是原来那一版，根本没写进去");
        assert!(!loose.left(&now("abc", Some(96))) && !loose.left(&now("abc", Some(164))), "不是那一会儿写的");
        assert!(!loose.left(&now("abc", None)), "没有时间就没有凭据");
        assert!(!loose.left(&now("abd", Some(130))) && !loose.left(&now("abcdef", Some(130))));
    }
}
