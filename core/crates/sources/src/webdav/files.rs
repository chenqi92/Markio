//! 读一个文件，看一眼某个位置。
//!
//! 对方说的大小、版本、内容，三样对得上才算读到了。连接会断、代理会截、登录页会冒出
//! 来，光看 200 什么都说明不了。

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use reqwest::Method;
use reqwest::header::{ETAG, LAST_MODIFIED};

use super::Inner;
use super::http::{Answer, http_date};
use super::multistatus::Kind;
use super::version::{Look, Tag, matches, same_stamp, unclear};
use crate::{Object, Version};

/// 再大的文件，写完以后不整篇读回来比，只核对大小和版本。
pub(super) const READ_BACK_LIMIT: u64 = 16 * 1024 * 1024;
/// 读的时候一直有人在改，试这么多次还对不齐就算了。
const MOST_READS: usize = 4;

/// 上次看到的样子，以及那时的内容。
#[derive(Debug, Clone)]
pub(super) struct Memory {
    pub look: Look,
    pub hash: Option<ContentHash>,
}

/// 读到的内容，和它确切属于哪一版。
pub(super) struct Fetched {
    pub bytes: Bytes,
    pub look: Look,
    pub hash: ContentHash,
}

/// 某个位置上有什么。
pub(super) enum There {
    Nothing,
    Folder,
    File(Look),
}

impl There {
    pub fn is_nothing(&self) -> bool {
        matches!(self, There::Nothing)
    }
}

impl Inner {
    pub(super) fn recall(&self, path: &RelPath) -> Option<Memory> {
        self.memory().get(path).cloned()
    }

    pub(super) fn remember(&self, path: &RelPath, look: Look, hash: Option<ContentHash>) {
        self.memory().insert(path.clone(), Memory { look, hash });
    }

    pub(super) async fn read(&self, path: &RelPath) -> Result<Object> {
        let got = self.fetch(path, None).await?;
        let version = got.look.version(Some(got.hash)).ok_or_else(|| unclear(path))?;
        Ok(Object { bytes: got.bytes, version, modified_ms: self.modified_ms(&got.look), id: got.look.id })
    }

    pub(super) async fn exists(&self, path: &RelPath) -> Result<bool> {
        match self.stat(path).await {
            Ok(there) => Ok(there.is_some()),
            Err(e) if e.is(Code::NotFound) => Ok(false),
            Err(e) => Err(e),
        }
    }

    /// 读一遍，并且弄清楚读到的是哪一版。
    ///
    /// GET 自报的标记不能全信：可能转去了别的主机，也可能撞上登录页。它和列目录时看到
    /// 的一致，大小也对得上，才算数，否则再问一次。只对标记不够：后端写到一半出错的，回
    /// 应头早就发出去了，标记是对的，正文却少一截。`ours` 是刚写进去的内容，读回来一样
    /// 也算数。
    pub(super) async fn fetch(&self, path: &RelPath, ours: Option<&Bytes>) -> Result<Fetched> {
        let known = self.recall(path);
        let id = known.as_ref().and_then(|m| m.look.id.clone());
        let mut before = known.map(|m| m.look);
        for _ in 0..MOST_READS {
            let (bytes, claimed) = self.get(path).await?;
            let got = bytes.len() as u64;
            let done = |look: Look| {
                let hash = ContentHash::of(&bytes);
                self.remember(path, look.clone(), Some(hash));
                Ok(Fetched { bytes: bytes.clone(), look, hash })
            };
            if let Some(look) = &claimed {
                let truthful = ours == Some(&bytes) && self.known_traits().is_some_and(|t| t.get_agrees);
                if truthful || before.as_ref().is_some_and(|b| b.same(look) && b.size == got) {
                    return done(Look { id: id.clone(), ..look.clone() });
                }
            }
            let after = self.stat_file(path).await?;
            // 读之前和读之后是同一版，中间读到的就是它。落没落定要按读之前算。
            let same = claimed.into_iter().chain(before).find(|b| b.same(&after));
            match same {
                Some(look) if after.size == got => return done(Look { settled: look.settled, ..after }),
                Some(_) => {
                    let whole = after.size;
                    return Err(Error::corrupt(format!("{path}：收到 {got} 字节，服务器说应该有 {whole} 字节")));
                }
                None => before = Some(after),
            }
        }
        Err(Error::conflict(format!("{path} 一直在变，稍后再试")))
    }

    /// 内容，以及 GET 自己说它是哪一版。说法不能信时是 `None`。
    pub(super) async fn get(&self, path: &RelPath) -> Result<(Bytes, Option<Look>)> {
        let mut call = self.session.call(Method::GET, self.session.address.file(path)?);
        call.most = self.session.wire.limits().max_file;
        let reply = self.session.send(call).await.map_err(|e| e.context(path))?;
        let answer = &reply.answer;
        match answer.status.as_u16() {
            200 | 204 => {}
            404 | 410 => {
                // 下载地址可能在别的机器上，那边说没有，不等于文件真的没了。
                self.stat(path).await?;
                return Err(Error::corrupt(format!("{path}：服务器说有这个文件，却下载不到")));
            }
            _ => return Err(answer.refusal(&format!("读取 {path}"))),
        }
        answer.check_plain().map_err(|e| e.context(path))?;
        let trusted = reply.direct && answer.is_framed();
        let look = trusted.then(|| self.claimed(answer, answer.body.len() as u64));
        Ok((reply.answer.body, look))
    }

    /// 回应头里说的是哪一版。
    pub(super) fn claimed(&self, answer: &Answer, size: u64) -> Look {
        let tag = answer.header(&ETAG).and_then(Tag::parse);
        let modified = answer.header(&LAST_MODIFIED).and_then(http_date);
        Look::new(tag, modified, size, self.moment(answer), self.known_traits().is_none_or(|t| t.trust_tags))
    }

    /// 看一眼那个位置上有什么。
    pub(super) async fn peek(&self, path: &RelPath) -> Result<There> {
        let doing = format!("查看 {path}");
        let (all, at) = match self.propfind(self.session.address.file(path)?, "0", &doing).await {
            Err(e) if e.is(Code::NotFound) => return Ok(There::Nothing),
            other => other?,
        };
        let [record] = all.as_slice() else {
            return Err(Error::corrupt(format!("{doing}：只问了一个文件，却答了 {} 条", all.len())));
        };
        match (record.failed, record.kind, record.size) {
            (Some(404 | 410), ..) => Ok(There::Nothing),
            (Some(status), ..) => Err(Error::corrupt(format!("{doing}：服务器说没查成（{status}）"))),
            (_, Kind::Folder, _) => Ok(There::Folder),
            (_, _, Some(size)) => Ok(There::File(self.look_of(record, size, at))),
            _ => Err(Error::unsupported(format!("{doing}：服务器没有说明文件大小"))),
        }
    }

    /// 文件夹返回 `None`，什么都没有报 `NotFound`。
    pub(super) async fn stat(&self, path: &RelPath) -> Result<Option<Look>> {
        match self.peek(path).await? {
            There::Nothing => Err(self.missing(path).await),
            There::Folder => Ok(None),
            There::File(look) => Ok(Some(look)),
        }
    }

    pub(super) async fn stat_file(&self, path: &RelPath) -> Result<Look> {
        self.stat(path).await?.ok_or_else(|| Error::conflict(format!("{path} 那个位置是文件夹")))
    }

    /// 文件不在时，先弄清楚是这一个不在，还是整个来源都不见了。NAS 的盘没挂上时，
    /// 每个文件看上去都像被删了。
    pub(super) async fn missing(&self, path: &RelPath) -> Error {
        match self.propfind(self.session.address.root().clone(), "0", "查看根目录").await {
            Ok(_) => Error::not_found(format!("{path} 不在了")),
            Err(e) if e.is(Code::NotFound) => Error::offline("来源的文件夹整个不见了，可能是磁盘没有挂上"),
            Err(e) => e,
        }
    }

    /// 确认眼前就是 `expect` 那一版。没有强标记的，把内容读回来一起比。
    pub(super) async fn current(&self, path: &RelPath, expect: &Version) -> Result<Look> {
        let moved_on = || Error::conflict(format!("{path} 在这期间被改过"));
        let known = self.recall(path);
        if expect.is_strong() || known.as_ref().is_none_or(|m| m.look.size > READ_BACK_LIMIT) {
            let look = self.stat_file(path).await?;
            let huge = look.size > READ_BACK_LIMIT;
            if expect.is_strong() || huge {
                let same = matches(expect, &look, None) || huge && same_stamp(expect, &look);
                return if same { Ok(look) } else { Err(moved_on()) };
            }
        }
        let now = self.fetch(path, None).await?;
        // 标记一样、内容却和记得的不一样，就是同一秒里被别人等长地改过。
        let swapped = known.is_some_and(|m| m.look.same(&now.look) && m.hash.is_some_and(|h| h != now.hash));
        if swapped || !matches(expect, &now.look, Some(now.hash)) {
            return Err(moved_on());
        }
        Ok(now.look)
    }
}

/// 写对类型，网盘的网页版和别的软件才能直接预览。
pub(crate) fn media_type(path: &RelPath) -> &'static str {
    match path.extension().as_deref() {
        Some("md" | "markdown" | "mdown" | "mkd") => "text/markdown; charset=utf-8",
        Some("txt") => "text/plain; charset=utf-8",
        Some("json") => "application/json",
        Some("png") => "image/png",
        Some("jpg" | "jpeg") => "image/jpeg",
        Some("gif") => "image/gif",
        Some("webp") => "image/webp",
        Some("svg") => "image/svg+xml",
        Some("pdf") => "application/pdf",
        _ => "application/octet-stream",
    }
}
