//! 断在一半的上传，要补完。
//!
//! 有的服务器边收边写，连接一断就留下半截文件。别的设备会把它当成新版本拿走，合并
//! 时缺的后半篇就像是被人删掉的。所以断了以后连得上就当场补；连不上，或者调用方中途
//! 不等了，就先记下，下次列目录之前补。

use std::collections::HashMap;
use std::sync::{MutexGuard, PoisonError};

use bytes::Bytes;
use markio_base::{Code, Error, RelPath, Result};
use reqwest::header::IF_MATCH;

use super::Inner;
use super::files::{Fetched, READ_BACK_LIMIT};
use super::probe::Findings;
use super::session::header;
use super::version::{matches, unclear};
use crate::{Expect, Receipt, Version};

/// 账上的正文一直占着内存，手机上不能由着它涨。
const MOST_HELD: usize = 32 * 1024 * 1024;

/// 说不准写成了什么样的一次写入。里面有正文，所以不给打印。
#[derive(Clone)]
pub(super) struct Loose {
    bytes: Bytes,
    /// 是基于哪一版写的，新建的没有。
    was: Option<Version>,
}

/// 正在写的一篇。直到确定了结果才放手，中途被扔掉就留在账上。
pub(super) struct Attempt<'a> {
    dav: &'a Inner,
    path: &'a RelPath,
    loose: Option<Loose>,
}

impl Attempt<'_> {
    /// 有了结果就从账上划掉。
    pub fn settle<T>(mut self, done: Result<T>) -> Result<T> {
        if !done.as_ref().is_err_and(is_unsure) {
            self.loose = None;
        }
        done
    }
}

impl Drop for Attempt<'_> {
    fn drop(&mut self) {
        let Some(loose) = self.loose.take() else { return };
        let mut all = self.dav.loose_ends();
        all.insert(self.path.clone(), loose);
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

    pub(super) fn attempt<'a>(&'a self, path: &'a RelPath, bytes: &Bytes, expect: Expect<'_>) -> Attempt<'a> {
        // 以前没写完的，由这一次取代。
        self.loose_ends().remove(path);
        let was = match expect {
            Expect::Absent => None,
            Expect::Version(version) => Some(version.clone()),
        };
        // 太大的不记：占着内存，读回来比也太费。
        let small = bytes.len() as u64 <= READ_BACK_LIMIT;
        Attempt { dav: self, path, loose: small.then(|| Loose { bytes: bytes.clone(), was }) }
    }

    /// 写到一半断了：对方那里可能没变，可能已经写好，也可能只剩半截。
    pub(super) async fn recover(
        &self,
        path: &RelPath,
        bytes: &Bytes,
        traits: &Findings,
        lost: Error,
    ) -> Result<Receipt> {
        let Ok(mut now) = self.fetch(path, None).await else { return Err(lost) };
        if now.bytes != *bytes && bytes.starts_with(&now.bytes) {
            now = self.rewrite(path, bytes, traits, now).await.map_err(|_| lost.clone())?;
        }
        if now.bytes != *bytes {
            return Err(lost);
        }
        let version = now.look.version(Some(now.hash)).ok_or_else(|| unclear(path))?;
        Ok(Receipt { version, modified_ms: now.look.modified_ms(), id: now.look.id })
    }

    /// 用整篇盖掉眼前这半截，返回盖完以后的样子。
    async fn rewrite(&self, path: &RelPath, bytes: &Bytes, traits: &Findings, half: Fetched) -> Result<Fetched> {
        let tag = half.look.condition.filter(|_| traits.guards_replace);
        let guard = tag.map(|t| Ok::<_, Error>((IF_MATCH, header(&t)?))).transpose()?;
        let answer = self.put(path, bytes, &guard).await?;
        if !answer.is_done() {
            return Err(answer.refusal(&format!("补写 {path}")));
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

    /// 只有那里确实是我们的半截时才动手。
    async fn finish(&self, path: &RelPath, loose: Loose, traits: &Findings) -> Result<()> {
        let now = self.fetch(path, None).await?;
        let untouched = loose.was.is_some_and(|was| matches(&was, &now.look, Some(now.hash)));
        let half = now.bytes.len() < loose.bytes.len() && loose.bytes.starts_with(&now.bytes);
        if half && !untouched && self.rewrite(path, &loose.bytes, traits, now).await?.bytes != loose.bytes {
            return Err(Error::conflict(format!("{path} 刚补完就变了")));
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::super::{Auth, WebDav, WebDavOptions};
    use super::*;

    #[test]
    fn 账上攒得太多先扔最大的() {
        let dav = WebDav::open("http://127.0.0.1:1/", Auth::Anonymous, WebDavOptions::default()).unwrap();
        let held = |dav: &WebDav| {
            let mut names: Vec<_> = dav.0.loose_ends().keys().map(ToString::to_string).collect();
            names.sort();
            names
        };
        for (name, megabytes) in [("a.md", 1), ("b.png", 15), ("c.png", 14), ("d.md", 2), ("太大.png", 17)] {
            let bytes = Bytes::from(vec![0; megabytes * 1024 * 1024]);
            drop(dav.0.attempt(&RelPath::parse(name).unwrap(), &bytes, Expect::Absent));
        }
        assert_eq!(held(&dav), ["a.md", "b.png", "c.png", "d.md"], "正好装下，单个太大的不记");

        drop(dav.0.attempt(&RelPath::parse("e.md").unwrap(), &Bytes::from_static(b"1"), Expect::Absent));
        assert_eq!(held(&dav), ["a.md", "c.png", "d.md", "e.md"]);

        let again = RelPath::parse("a.md").unwrap();
        dav.0.attempt(&again, &Bytes::from_static(b"2"), Expect::Absent).settle(Ok(())).unwrap();
        assert_eq!(held(&dav), ["c.png", "d.md", "e.md"], "这一次写成了，旧账跟着划掉");
    }
}
