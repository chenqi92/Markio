//! 读、写、删、改名。
//!
//! 服务器认条件请求，就把“我是基于哪一版”交给它在同一步里核对。不认的，只能先看
//! 一眼再动手，动完再读回来确认。

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use reqwest::Method;
use reqwest::header::{CONTENT_TYPE, ETAG, HeaderName, HeaderValue, IF_MATCH, IF_NONE_MATCH, LAST_MODIFIED};
use tokio::time::sleep;

use super::Inner;
use super::http::{Answer, Call, http_date};
use super::mend::is_unsure;
use super::multistatus::{Kind, records};
use super::probe::{Findings, STRONG_AFTER};
use super::session::{header, verb};
use super::version::{Look, Tag, matches, same_stamp, unclear};
use crate::{Expect, Object, Receipt, Version};

/// 再大的文件，写完以后不整篇读回来比，只核对大小和版本。
pub(super) const READ_BACK_LIMIT: u64 = 16 * 1024 * 1024;
/// 读的时候一直有人在改，试这么多次还对不齐就算了。
const MOST_READS: usize = 4;
/// 说不清改名以后是哪一版时用它。它和谁都对不上，引擎下一轮自然会重新读。
const UNSURE: &str = "?";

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

type Guard = Option<(HeaderName, HeaderValue)>;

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
        Ok(Object { bytes: got.bytes, version, modified_ms: got.look.modified_ms(), id: got.look.id })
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
    /// GET 自报的标记不能全信：可能转去了别的主机，也可能撞上登录页。它和列目录时
    /// 看到的一致才算数，否则再问一次。`ours` 是刚写进去的内容，读回来一样也算数。
    pub(super) async fn fetch(&self, path: &RelPath, ours: Option<&Bytes>) -> Result<Fetched> {
        let known = self.recall(path);
        let id = known.as_ref().and_then(|m| m.look.id.clone());
        let mut before = known.map(|m| m.look);
        for _ in 0..MOST_READS {
            let (bytes, claimed) = self.get(path).await?;
            let done = |look: Look| {
                let hash = ContentHash::of(&bytes);
                self.remember(path, look.clone(), Some(hash));
                Ok(Fetched { bytes: bytes.clone(), look, hash })
            };
            if let Some(look) = &claimed {
                let truthful = ours == Some(&bytes) && self.known_traits().is_some_and(|t| t.get_agrees);
                if truthful || before.as_ref().is_some_and(|b| b.same(look)) {
                    return done(Look { id: id.clone(), ..look.clone() });
                }
            }
            let after = self.stat_file(path).await?;
            if after.size == bytes.len() as u64 {
                // 读之前和读之后是同一版，中间读到的就是它。落没落定要按读之前算。
                let same = claimed.into_iter().chain(before).find(|b| b.same(&after));
                if let Some(look) = same {
                    return done(Look { settled: look.settled, ..after });
                }
            } else if before.as_ref().is_some_and(|b| b.same(&after)) {
                // 文件没变，读到的却不一样大：拿到的是登录页之类的东西，再读也没用。
                return Err(Error::corrupt(format!("{path}：读到的内容和服务器说的大小不一样")));
            }
            before = Some(after);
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
        let look = self.claimed(answer, answer.body.len() as u64);
        let trusted = reply.direct && answer.is_framed();
        Ok((reply.answer.body, trusted.then_some(look)))
    }

    /// 回应头里说的是哪一版。
    fn claimed(&self, answer: &Answer, size: u64) -> Look {
        let tag = answer.header(&ETAG).and_then(Tag::parse);
        let modified = answer.header(&LAST_MODIFIED).and_then(http_date);
        Look::new(tag, modified, size, self.moment(answer), self.known_traits().is_none_or(|t| t.trust_tags))
    }

    /// 看一眼那个位置。文件夹返回 `None`，什么都没有报 `NotFound`。
    pub(super) async fn stat(&self, path: &RelPath) -> Result<Option<Look>> {
        let doing = format!("查看 {path}");
        let (all, at) = match self.propfind(self.session.address.file(path)?, "0", &doing).await {
            Err(e) if e.is(Code::NotFound) => return Err(self.missing(path).await),
            other => other?,
        };
        let [record] = all.as_slice() else {
            return Err(Error::corrupt(format!("{doing}：只问了一个文件，却答了 {} 条", all.len())));
        };
        match (record.failed, record.kind, record.size) {
            (Some(404 | 410), ..) => Err(self.missing(path).await),
            (Some(status), ..) => Err(Error::corrupt(format!("{doing}：服务器说没查成（{status}）"))),
            (_, Kind::Folder, _) => Ok(None),
            (_, _, Some(size)) => Ok(Some(self.look_of(record, size, at))),
            _ => Err(Error::unsupported(format!("{doing}：服务器没有说明文件大小"))),
        }
    }

    pub(super) async fn stat_file(&self, path: &RelPath) -> Result<Look> {
        self.stat(path).await?.ok_or_else(|| Error::conflict(format!("{path} 那个位置是文件夹")))
    }

    /// 文件不在时，先弄清楚是这一个不在，还是整个来源都不见了。NAS 的盘没挂上时，
    /// 每个文件看上去都像被删了。
    async fn missing(&self, path: &RelPath) -> Error {
        match self.propfind(self.session.address.root().clone(), "0", "查看根目录").await {
            Ok(_) => Error::not_found(format!("{path} 不在了")),
            Err(e) if e.is(Code::NotFound) => Error::offline("来源的文件夹整个不见了，可能是磁盘没有挂上"),
            Err(e) => e,
        }
    }

    /// 确认眼前就是 `expect` 那一版。没有强标记的，把内容读回来一起比。
    async fn current(&self, path: &RelPath, expect: &Version) -> Result<Look> {
        let moved_on = || Error::conflict(format!("{path} 在这期间被改过"));
        let known = self.recall(path);
        if expect.is_strong() || known.as_ref().is_none_or(|m| m.look.size > READ_BACK_LIMIT) {
            let look = self.stat_file(path).await?;
            let huge = look.size > READ_BACK_LIMIT;
            if expect.is_strong() || huge {
                let same = if huge { same_stamp(expect, &look) } else { matches(expect, &look, None) };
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

    /// 写入时要带的条件。服务器不认条件的，在这里先看一眼。
    async fn guard(&self, traits: &Findings, path: &RelPath, expect: Expect<'_>) -> Result<Guard> {
        let version = match expect {
            Expect::Absent if traits.guards_create => {
                return Ok(Some((IF_NONE_MATCH, HeaderValue::from_static("*"))));
            }
            Expect::Absent => {
                return match self.stat(path).await {
                    Ok(_) => Err(Error::conflict(format!("{path} 已经存在"))),
                    Err(e) if e.is(Code::NotFound) => Ok(None),
                    Err(e) => Err(e),
                };
            }
            Expect::Version(version) => version,
        };
        if let (Version::Strong(tag), true) = (version, traits.guards_replace) {
            return Ok(Some((IF_MATCH, header(tag)?)));
        }
        let mut look = self.current(path, version).await?;
        if traits.guards_replace && traits.warms_up && look.condition.is_none() {
            // 刚写过的文件只有弱标记，拿不来当条件。等它转强，写入才能由对方核对。
            sleep(STRONG_AFTER).await;
            look = self.current(path, version).await?;
        }
        let tag = look.condition.filter(|_| traits.guards_replace);
        tag.map(|t| Ok((IF_MATCH, header(&t)?))).transpose()
    }

    pub(super) async fn write(
        &self,
        traits: &Findings,
        path: &RelPath,
        bytes: Bytes,
        expect: Expect<'_>,
    ) -> Result<Receipt> {
        let max = self.session.wire.limits().max_file;
        if bytes.len() as u64 > max {
            return Err(Error::new(Code::TooLarge, format!("{path} 超过上限（{} MB）", max / 1024 / 1024)));
        }
        let guard = self.guard(traits, path, expect).await?;
        if expect == Expect::Absent {
            self.make_parents(path).await?;
        }
        let attempt = self.attempt(path, &bytes, expect);
        let done = match self.put_or_explain(path, &bytes, &guard, expect).await {
            Ok(answer) => self.confirm(path, &bytes, traits, &answer, guard.is_some()).await,
            Err(e) if is_unsure(&e) => self.recover(path, &bytes, traits, e).await,
            Err(e) => Err(e),
        };
        attempt.settle(done)
    }

    async fn put_or_explain(&self, path: &RelPath, bytes: &Bytes, guard: &Guard, expect: Expect<'_>) -> Result<Answer> {
        let mut answer = self.put(path, bytes, guard).await?;
        if matches!(answer.status.as_u16(), 404 | 409) && expect == Expect::Absent {
            // 记得有的上级文件夹，可能刚被别人删了。
            self.folders().clear();
            self.make_parents(path).await?;
            answer = self.put(path, bytes, guard).await?;
        }
        match answer.status.as_u16() {
            _ if answer.is_done() => Ok(answer),
            412 => Err(self.explain_refusal(path, expect).await),
            404 => Err(self.missing(path).await),
            405 if matches!(self.stat(path).await, Ok(None)) => {
                Err(Error::conflict(format!("{path} 那个位置是文件夹")))
            }
            _ => Err(answer.refusal(&format!("写入 {path}"))),
        }
    }

    pub(super) async fn put(&self, path: &RelPath, bytes: &Bytes, guard: &Guard) -> Result<Answer> {
        let call = self.put_call(path, bytes, guard)?;
        Ok(self.session.send(call).await.map_err(|e| e.context(format!("写入 {path}")))?.answer)
    }

    pub(super) fn put_call(&self, path: &RelPath, bytes: &Bytes, guard: &Guard) -> Result<Call> {
        let mut call = self.session.call(Method::PUT, self.session.address.file(path)?);
        call.headers.insert(CONTENT_TYPE, HeaderValue::from_static(media_type(path)));
        if let Some((name, value)) = guard {
            call.headers.insert(name.clone(), value.clone());
        }
        call.body = Some(bytes.clone());
        Ok(call)
    }

    /// 对方说前提不成立。看看究竟是文件没了、被改过，还是它连对的条件也拒绝。
    async fn explain_refusal(&self, path: &RelPath, expect: Expect<'_>) -> Error {
        let there = match self.stat_file(path).await {
            Ok(look) => Some(look),
            Err(e) if e.is(Code::NotFound) => None,
            Err(e) => return e,
        };
        let wronged = match (expect, &there) {
            (Expect::Absent, None) => true,
            (Expect::Version(_), None) => return Error::not_found(format!("{path} 不在了")),
            (Expect::Version(v), Some(look)) => v.is_strong() && matches(v, look, None),
            (Expect::Absent, Some(_)) => return Error::conflict(format!("{path} 已经存在")),
        };
        if wronged {
            // 前提明明成立却被拒，说明服务器换了脾气，之前测的不算数了。
            self.forget_traits();
        }
        Error::conflict(format!("{path} 在这期间被改过"))
    }

    /// 写完以后确认写进去的就是我们的内容，并弄清楚新的版本。
    async fn confirm(
        &self,
        path: &RelPath,
        bytes: &Bytes,
        traits: &Findings,
        answer: &Answer,
        guarded: bool,
    ) -> Result<Receipt> {
        let hash = ContentHash::of(bytes);
        let id = answer.header(&HeaderName::from_static("oc-fileid")).map(str::to_owned);
        let id = id.or_else(|| self.recall(path).and_then(|m| m.look.id));
        let claimed = self.claimed(answer, bytes.len() as u64);
        let look = if guarded && traits.put_reports && claimed.strong.is_some() {
            claimed
        } else if bytes.len() as u64 > READ_BACK_LIMIT {
            let look = self.stat_file(path).await?;
            if look.size != bytes.len() as u64 {
                return Err(Error::conflict(format!("{path} 写完以后大小对不上")));
            }
            look
        } else {
            let got = self.fetch(path, Some(bytes)).await?;
            if got.hash != hash {
                return Err(Error::conflict(format!("{path} 刚写进去就变了，可能有人同时在改")));
            }
            got.look
        };
        let look = Look { id: look.id.clone().or(id), ..look };
        self.remember(path, look.clone(), Some(hash));
        let version = look.version(Some(hash)).ok_or_else(|| unclear(path))?;
        Ok(Receipt { version, modified_ms: look.modified_ms(), id: look.id })
    }

    /// 从上往下建好每一级文件夹。根目录不归我们建：它不见了多半是地址或磁盘有问题。
    pub(super) async fn make_parents(&self, path: &RelPath) -> Result<()> {
        let mut missing = Vec::new();
        let mut at = path.parent();
        while let Some(folder) = at.filter(|f| !self.folders().contains(f)) {
            at = folder.parent();
            missing.push(folder);
        }
        for folder in missing.into_iter().rev() {
            let call = self.session.call(verb("MKCOL")?, self.session.address.folder(Some(&folder))?);
            let doing = format!("新建文件夹 {folder}");
            let answer = self.session.send(call).await.map_err(|e| e.context(&doing))?.answer;
            match answer.status.as_u16() {
                // 405 是已经有了。
                405 => {}
                _ if answer.is_done() => {}
                404 | 409 => return Err(self.missing(&folder).await),
                _ if matches!(self.stat(&folder).await, Ok(None)) => {}
                _ => return Err(answer.refusal(&doing)),
            }
            self.folders().insert(folder);
        }
        Ok(())
    }

    pub(super) async fn create_root(&self) -> Result<()> {
        let (root, doing) = (self.session.address.root().clone(), "新建来源的文件夹");
        match self.propfind(root.clone(), "0", doing).await {
            Err(e) if e.is(Code::NotFound) => {}
            other => return other.map(drop),
        }
        let answer = self.session.send(self.session.call(verb("MKCOL")?, root)).await?.answer;
        match answer.status.as_u16() {
            405 => Ok(()),
            _ if answer.is_done() => Ok(()),
            404 | 409 => Err(Error::not_found(format!("{doing}：上一级文件夹也不存在"))),
            _ => Err(answer.refusal(doing)),
        }
    }

    pub(super) async fn remove(&self, traits: &Findings, path: &RelPath, expect: &Version) -> Result<()> {
        // 对方不替我们核对时必须先看一眼：DELETE 一个文件夹会连里面的一起删掉。
        let tag = match expect {
            Version::Strong(tag) if traits.guards_remove => Some(tag.clone()),
            _ => self.current(path, expect).await?.condition.filter(|_| traits.guards_remove),
        };
        let doing = format!("删除 {path}");
        let call = self.delete_call(path, tag.as_deref())?;
        let answer = self.session.send(call).await.map_err(|e| e.context(&doing))?.answer;
        match answer.status.as_u16() {
            207 => {
                if let Some(status) = records(&answer, &doing)?.iter().find_map(|r| r.failed) {
                    return Err(Error::new(Code::Forbidden, format!("{doing}：没有删掉（{status}）")));
                }
            }
            _ if answer.is_done() => {}
            404 | 410 => return Err(self.missing(path).await),
            412 => return Err(self.explain_refusal(path, Expect::Version(expect)).await),
            _ => return Err(answer.refusal(&doing)),
        }
        self.memory().remove(path);
        self.loose_ends().remove(path);
        Ok(())
    }

    pub(super) fn delete_call(&self, path: &RelPath, tag: Option<&str>) -> Result<Call> {
        let mut call = self.session.call(Method::DELETE, self.session.address.file(path)?);
        if let Some(tag) = tag {
            call.headers.insert(IF_MATCH, header(tag)?);
        }
        Ok(call)
    }

    pub(super) async fn rename(
        &self,
        traits: &Findings,
        from: &RelPath,
        to: &RelPath,
        expect: &Version,
    ) -> Result<Receipt> {
        if !traits.moves {
            return Err(Error::unsupported("这个服务器不能直接改名"));
        }
        let look = self.current(from, expect).await?;
        let hash = self.recall(from).filter(|m| m.look.same(&look)).and_then(|m| m.hash);
        let tag = look.condition.as_deref().filter(|_| traits.guards_move);
        if from != to {
            self.make_parents(to).await?;
            if traits.folds_case && from.folded_key() == to.folded_key() {
                self.respell(from, to, tag).await?;
            } else {
                if !traits.spares_target && self.exists(to).await? {
                    return Err(Error::conflict(format!("{to} 已经存在")));
                }
                self.relocate(from, to, tag).await?;
            }
            self.memory().remove(from);
            self.loose_ends().remove(from);
        }
        self.moved(to, &look, hash).await
    }

    /// 只改大小写。在不分大小写的服务器上，新名字“已经存在”，其实就是它自己，所以
    /// 借一个中间名字分两步走。中间名字看得见，万一断在中间，人也找得回来。
    async fn respell(&self, from: &RelPath, to: &RelPath, tag: Option<&str>) -> Result<()> {
        let via = from.with_suffix(&format!("（改名中 {:08x}）", rand::random::<u32>()))?;
        self.relocate(from, &via, tag).await?;
        if let Err(e) = self.relocate(&via, to, None).await {
            if let Err(stuck) = self.relocate(&via, from, None).await {
                tracing::warn!("{from} 改名没有完成，内容还在 {via}：{stuck}");
            }
            return Err(e);
        }
        Ok(())
    }

    async fn relocate(&self, from: &RelPath, to: &RelPath, tag: Option<&str>) -> Result<()> {
        let doing = format!("把 {from} 改名为 {to}");
        let call = self.move_call(from, to, tag)?;
        let answer = self.session.send(call).await.map_err(|e| e.context(&doing))?.answer;
        match answer.status.as_u16() {
            207 => match records(&answer, &doing)?.iter().find_map(|r| r.failed) {
                Some(status) => Err(Error::new(Code::Forbidden, format!("{doing}：没有完成（{status}）"))),
                None => Ok(()),
            },
            _ if answer.is_done() => Ok(()),
            404 => Err(self.missing(from).await),
            412 => Err(Error::conflict(format!("{doing}：目标已经存在，或者文件刚被改过"))),
            _ => Err(answer.refusal(&doing)),
        }
    }

    pub(super) fn move_call(&self, from: &RelPath, to: &RelPath, tag: Option<&str>) -> Result<Call> {
        let address = &self.session.address;
        let mut call = self.session.call(verb("MOVE")?, address.file(from)?);
        call.headers.insert("Destination", header(address.file(to)?.as_str())?);
        call.headers.insert("Overwrite", HeaderValue::from_static("F"));
        if let Some(tag) = tag {
            call.headers.insert(IF_MATCH, header(tag)?);
        }
        Ok(call)
    }

    /// 改名以后是哪一版。内容核对不了的，宁可说不清，也不能把别人刚写的认成自己的。
    async fn moved(&self, to: &RelPath, was: &Look, hash: Option<ContentHash>) -> Result<Receipt> {
        let mut look = self.stat_file(to).await?;
        let mut known = look.same(was);
        if known {
            self.remember(to, look.clone(), hash);
        } else if hash.is_some() && look.size <= READ_BACK_LIMIT {
            let got = self.fetch(to, None).await?;
            known = hash == Some(got.hash);
            look = got.look;
        }
        let version = look.version(hash).filter(|_| known).unwrap_or(Version::Weak(UNSURE.into()));
        Ok(Receipt { version, modified_ms: look.modified_ms(), id: look.id })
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
