//! 写、删、改名。
//!
//! 动手之前总要先看一眼，条件也总要带上。两样各管一头：服务器认条件的话，看完以后才冒
//! 出来的改动由它拦；可它今天认，明天换了版本、多了一层代理就可能不认了，那时全靠这一眼。
//!
//! 动完手，说成了的也不全信。登录过期、连着要认证的无线网时，什么请求都会得到一个 200。

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use reqwest::Method;
use reqwest::header::{CONTENT_TYPE, HeaderName, HeaderValue, IF_MATCH, IF_NONE_MATCH};
use tokio::time::sleep;

use super::Inner;
use super::bench::STRONG_AFTER;
use super::files::{READ_BACK_LIMIT, media_type};
use super::http::{Answer, Call};
use super::mend::is_unsure;
use super::multistatus::records;
use super::probe::Findings;
use super::session::{Reply, header, verb};
use super::version::{Look, matches, unclear};
use crate::{Expect, Receipt, Version};

/// 说不清改名以后是哪一版时用它。它和谁都对不上，引擎下一轮自然会重新读。
const UNSURE: &str = "?";

pub(super) type Guard = Option<(HeaderName, HeaderValue)>;

impl Inner {
    /// 看一眼眼前是不是 `expect` 说的那样，再定写入时带什么条件。
    async fn guard(&self, traits: &Findings, path: &RelPath, expect: Expect<'_>) -> Result<Guard> {
        let version = match expect {
            Expect::Absent if self.peek(path).await?.is_nothing() => {
                return Ok(traits.guards_create.then(|| (IF_NONE_MATCH, HeaderValue::from_static("*"))));
            }
            Expect::Absent => return Err(already_there(path)),
            Expect::Version(version) => version,
        };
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
        let mut attempt = self.attempt(traits, path, &bytes, expect);
        let told = self.put_or_explain(path, &bytes, &guard, expect).await;
        attempt.stopped();
        let done = match told {
            Ok(answer) => self.confirm(path, &bytes, traits, &answer, guard.is_some()).await,
            Err(e) if is_unsure(&e) => self.recover(&attempt, traits, expect, e).await,
            Err(e) => Err(e),
        };
        attempt.settle(done)
    }

    async fn put_or_explain(&self, path: &RelPath, bytes: &Bytes, guard: &Guard, expect: Expect<'_>) -> Result<Answer> {
        let mut reply = self.put(path, bytes, guard).await?;
        if matches!(reply.answer.status.as_u16(), 404 | 409) && expect == Expect::Absent {
            // 记得有的上级文件夹，可能刚被别人删了。
            self.folders().clear();
            self.make_parents(path).await?;
            reply = self.put(path, bytes, guard).await?;
        }
        match reply.answer.status.as_u16() {
            _ if reply.is_done() => Ok(reply.answer),
            412 => Err(self.explain_refusal(path, expect).await),
            404 => Err(self.missing(path).await),
            405 if matches!(self.stat(path).await, Ok(None)) => {
                Err(Error::conflict(format!("{path} 那个位置是文件夹")))
            }
            _ => Err(reply.answer.refusal(&format!("写入 {path}"))),
        }
    }

    pub(super) async fn put(&self, path: &RelPath, bytes: &Bytes, guard: &Guard) -> Result<Reply> {
        let call = self.put_call(path, bytes, guard)?;
        self.session.send(call).await.map_err(|e| e.context(format!("写入 {path}")))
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
            (Expect::Absent, Some(_)) => return already_there(path),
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
        self.receipt(path, look, hash)
    }

    pub(super) fn receipt(&self, path: &RelPath, look: Look, hash: ContentHash) -> Result<Receipt> {
        let version = look.version(Some(hash)).ok_or_else(|| unclear(path))?;
        Ok(Receipt { version, modified_ms: self.modified_ms(&look), id: look.id })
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
            let reply = self.session.send(call).await.map_err(|e| e.context(&doing))?;
            match reply.answer.status.as_u16() {
                // 405 是已经有了。
                405 => {}
                _ if reply.is_done() => {}
                404 | 409 => return Err(self.missing(&folder).await),
                _ if matches!(self.stat(&folder).await, Ok(None)) => {}
                _ => return Err(reply.answer.refusal(&doing)),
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
        let reply = self.session.send(self.session.call(verb("MKCOL")?, root.clone())).await?;
        match reply.answer.status.as_u16() {
            405 => Ok(()),
            _ if reply.is_done() => Ok(()),
            _ if reply.is_doubtful() => self.propfind(root, "0", doing).await.map(drop),
            404 | 409 => Err(Error::not_found(format!("{doing}：上一级文件夹也不存在"))),
            _ => Err(reply.answer.refusal(doing)),
        }
    }

    pub(super) async fn remove(&self, traits: &Findings, path: &RelPath, expect: &Version) -> Result<()> {
        // 不看就删还有一层风险：那里要是换成了文件夹，会连里面的一起删掉。
        let tag = self.current(path, expect).await?.condition.filter(|_| traits.guards_remove);
        let doing = format!("删除 {path}");
        let call = self.delete_call(path, tag.as_deref())?;
        let reply = self.session.send(call).await.map_err(|e| e.context(&doing))?;
        match reply.answer.status.as_u16() {
            207 => check_each(&reply, &doing)?,
            200..=299 => {}
            404 | 410 => return Err(self.missing(path).await),
            412 => return Err(self.explain_refusal(path, Expect::Version(expect)).await),
            _ => return Err(reply.answer.refusal(&doing)),
        }
        if !reply.is_done() && !self.peek(path).await?.is_nothing() {
            return Err(hollow(&doing));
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
            let itself = traits.folds_case && from.folded_key() == to.folded_key();
            if !itself && !self.peek(to).await?.is_nothing() {
                return Err(already_there(to));
            }
            self.make_parents(to).await?;
            if itself {
                self.respell(from, to, tag).await?;
            } else {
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
        let reply = self.session.send(call).await.map_err(|e| e.context(&doing))?;
        match reply.answer.status.as_u16() {
            207 => check_each(&reply, &doing)?,
            200..=299 => {}
            404 => return Err(self.missing(from).await),
            412 => return Err(Error::conflict(format!("{doing}：目标已经存在，或者文件刚被改过"))),
            _ => return Err(reply.answer.refusal(&doing)),
        }
        let went = reply.is_done() || (self.peek(from).await?.is_nothing() && !self.peek(to).await?.is_nothing());
        if went { Ok(()) } else { Err(hollow(&doing)) }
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
        Ok(Receipt { version, modified_ms: self.modified_ms(&look), id: look.id })
    }
}

pub(super) fn already_there(path: &RelPath) -> Error {
    Error::conflict(format!("{path} 已经存在"))
}

/// 说成了，再去看却没有。
fn hollow(doing: &str) -> Error {
    Error::corrupt(format!("{doing}：服务器说成了，其实没有。可能是登录过期了，或者网络要先认证"))
}

/// 207 里逐条说了结果，有一条没成就不算成。
fn check_each(reply: &Reply, doing: &str) -> Result<()> {
    match records(&reply.answer, doing)?.iter().find_map(|r| r.failed) {
        Some(status) => Err(Error::new(Code::Forbidden, format!("{doing}：没有完成（{status}）"))),
        None => Ok(()),
    }
}
