//! 实测服务器认不认条件写入。
//!
//! 兼容 S3 的服务很多，支持条件写入的不多，有的直接无视。做法和 WebDAV 一样：写一
//! 个临时对象，拿错的条件去盖它，看它拦不拦。

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, Result};
use reqwest::Method;
use reqwest::header::{ETAG, HeaderName, IF_MATCH, IF_NONE_MATCH};
use serde::{Deserialize, Serialize};

use super::client::{Ask, Client};
use super::tag_of;
use crate::WriteSafety;
use crate::webdav::http::Answer;
use crate::webdav::scope::PROBE_PREFIX;
use crate::webdav::trial::{Expiry, insist};

const NOT_THIS: &str = "\"00000000000000000000000000000bad\"";
const FIRST: &[u8] = b"markio probe 1";
const SECOND: &[u8] = b"markio probe 2";
const THIRD: &[u8] = b"markio probe 3";
const FOURTH: &[u8] = b"markio probe 4";

/// 实测的结果。存下来，下次启动交回去，就不用每次都写临时对象试一遍。换了桶或者端
/// 点会自动作废；每个结论都有期限，过期会自动重测。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct Findings {
    /// 是哪个地方的结果。
    place: ContentHash,
    until: Expiry,
    writable: bool,
    /// 认 `If-None-Match: *`，不会盖掉已有的。
    pub(super) guards_create: bool,
    /// 认 `If-Match`，版本不对就拒绝覆盖。
    pub(super) guards_replace: bool,
    /// 删除时也认 `If-Match`。不认的很多，那就只能先看一眼再删，中间有很短的空档。
    pub(super) guards_remove: bool,
    /// 删得掉自己写的东西。有的密钥只许写不许删。
    removes: bool,
}

impl Findings {
    pub(super) fn read_only(place: ContentHash) -> Self {
        Self {
            place,
            until: Expiry::default(),
            writable: false,
            guards_create: false,
            guards_replace: false,
            guards_remove: false,
            removes: false,
        }
    }

    pub(super) fn is_for(&self, place: ContentHash) -> bool {
        self.place == place
    }

    pub(super) fn is_fresh(&self, now: i64) -> bool {
        self.until.holds(now)
    }

    /// 以前没收拾掉的临时对象，能不能顺手删掉。
    pub(super) fn can_sweep(&self) -> bool {
        self.writable && self.removes
    }

    pub fn safety(&self) -> WriteSafety {
        match self {
            Self { writable: false, .. } => WriteSafety::ReadOnly,
            Self { guards_create: true, guards_replace: true, .. } => WriteSafety::Atomic,
            _ => WriteSafety::CompareThenWrite,
        }
    }
}

/// 探测用的临时对象。
struct Bench<'a> {
    client: &'a Client,
    key: String,
    /// 可能写成过，最后就要收拾。
    wrote: bool,
    /// 中途出过说不清的事，结论不能当真。
    shaky: bool,
}

impl Client {
    /// 测一遍。连不上、被限流时报错，不下结论。
    pub async fn measure(&self, place: ContentHash) -> Result<Findings> {
        // 桶都看不到的话，写不进去说明不了什么。
        self.check_bucket().await?;
        let (mut out, mut shaky) = self.try_out(place).await?;
        if shaky {
            // 中途出过错，没准冤枉了它，再测一遍。
            (out, shaky) = self.try_out(place).await?;
        }
        out.until = Expiry::after(self.now(), out.safety(), shaky, out.removes);
        tracing::debug!("探测结果：{out:?}");
        Ok(out)
    }

    /// 第二项是中途有没有出过说不清的事。
    async fn try_out(&self, place: ContentHash) -> Result<(Findings, bool)> {
        let key = format!("{}.{PROBE_PREFIX}{:016x}.tmp", self.prefix, rand::random::<u64>());
        let mut bench = Bench { client: self, key, wrote: false, shaky: false };
        let found = bench.run(Findings::read_only(place)).await;
        let removes = bench.clean().await;
        Ok((Findings { removes, ..found? }, bench.shaky))
    }
}

impl Bench<'_> {
    async fn run(&mut self, read_only: Findings) -> Result<Findings> {
        let mut out = Findings { writable: true, ..read_only };
        let if_new = Some((IF_NONE_MATCH, "*"));
        out.guards_create = self.put(FIRST, if_new.clone()).await?;
        if !out.guards_create && !self.overwrite(FIRST).await? {
            return Ok(read_only);
        }
        out.guards_create &= !self.put(SECOND, if_new).await?;
        out.guards_replace = !self.put(THIRD, Some((IF_MATCH, NOT_THIS))).await?;

        // 光听它说拒绝还不够，读回来看内容是不是真的没动。
        let now = self.read_back().await?;
        match &now.body[..] {
            FIRST => {}
            SECOND => out.guards_create = false,
            THIRD => out.guards_replace = false,
            _ => return Ok(self.garbled(read_only)),
        }
        let Some(tag) = now.header(&ETAG).and_then(tag_of) else {
            tracing::warn!("服务器不给版本标记，只能当只读用");
            return Ok(read_only);
        };
        if out.guards_replace {
            // 对的条件也要能通过，否则以后一次都写不进去。
            out.guards_replace = self.put(FOURTH, Some((IF_MATCH, &tag))).await?;
        }
        if !out.guards_replace && !self.overwrite(FOURTH).await? {
            tracing::warn!("新建的临时对象改不了，只能当只读用");
            return Ok(read_only);
        }
        let after = self.read_back().await?;
        if after.body != FOURTH {
            return Ok(self.garbled(read_only));
        }
        let Some(tag) = after.header(&ETAG).and_then(tag_of).filter(|new| *new != tag) else {
            tracing::warn!("内容变了，服务器的版本标记没变，只能当只读用");
            return Ok(read_only);
        };
        // 错的拦住、对的放行，两样都做到才算认条件。
        out.guards_remove = !self.delete(NOT_THIS).await? && self.delete(&tag).await?;
        Ok(out)
    }

    /// 读回来的不是写进去的。可能它会改动内容，也可能只是这一次被登录页截住了。
    fn garbled(&mut self, read_only: Findings) -> Findings {
        tracing::warn!("写进去的和读出来的不一样，只能当只读用");
        self.shaky = true;
        read_only
    }

    async fn send(&mut self, ask: Ask<'_>) -> Result<Answer> {
        let client = self.client;
        insist(&mut self.shaky, || client.send(ask.clone())).await
    }

    async fn write(&mut self, body: &'static [u8], rule: Option<(HeaderName, &str)>) -> Result<Answer> {
        let (key, headers) = (self.key.clone(), rule.into_iter().collect());
        let ask = Ask { headers, body: Some(Bytes::from_static(body)), ..Ask::new(Method::PUT, &key) };
        let answer = self.send(ask).await;
        // 明确被拒的才没有东西要收拾。断线、出错的，对方那边可能已经写好了。
        self.wrote |= answer.as_ref().map_or(true, |a| !a.status.is_client_error());
        answer
    }

    async fn put(&mut self, body: &'static [u8], rule: Option<(HeaderName, &str)>) -> Result<bool> {
        let answer = self.write(body, rule).await?;
        self.passed(&answer)
    }

    /// 不带条件地写。明确不让写的返回假；一直出错、说不准的不下结论。
    async fn overwrite(&mut self, body: &'static [u8]) -> Result<bool> {
        let answer = self.write(body, None).await?;
        if answer.is_done() {
            return Ok(true);
        }
        let refused = self.client.refusal(&answer, "探测");
        if !matches!(refused.code(), Code::Forbidden | Code::Unsupported | Code::Invalid) {
            return Err(refused);
        }
        tracing::warn!("写不进去：{refused}");
        Ok(false)
    }

    /// 刚写过的，应该读得到。
    async fn read_back(&mut self) -> Result<Answer> {
        let key = self.key.clone();
        let answer = self.send(Ask::new(Method::GET, &key)).await?;
        match answer.status.as_u16() {
            200 => Ok(answer),
            404 => Err(Error::offline("探测：刚写的临时对象看不见")),
            _ => Err(self.client.refusal(&answer, "探测")),
        }
    }

    async fn delete(&mut self, tag: &str) -> Result<bool> {
        let key = self.key.clone();
        let answer = self.send(Ask { headers: vec![(IF_MATCH, tag)], ..Ask::new(Method::DELETE, &key) }).await?;
        self.passed(&answer)
    }

    /// 收拾干净。对方不让删时返回假。断了线倒没关系，以后列对象时会再收一次。
    async fn clean(&mut self) -> bool {
        if !self.wrote {
            return true;
        }
        let key = self.key.clone();
        match self.send(Ask::new(Method::DELETE, &key)).await.map(|a| (a.is_done(), a.status.as_u16())) {
            Ok((true, _) | (_, 404)) => true,
            Ok((_, status)) => {
                tracing::warn!("探测用的临时对象 {key} 没有删掉（{status}）");
                !matches!(status, 403 | 405 | 501)
            }
            Err(e) => {
                tracing::warn!("探测用的临时对象 {key} 没有删掉：{e}");
                true
            }
        }
    }

    /// 做成了还是被拒了。密钥不对、限流、对方忙不过来都不算结论，原样报上去。
    fn passed(&self, answer: &Answer) -> Result<bool> {
        if answer.is_done() {
            return Ok(true);
        }
        let error = self.client.refusal(answer, "探测");
        match error.code() {
            // 不认识条件头的服务，有的说“不支持”，有的说“参数不对”，有的一再出错。
            Code::Conflict | Code::Forbidden | Code::Unsupported | Code::Invalid | Code::NotFound => Ok(false),
            Code::Offline if answer.is_hiccup() => Ok(false),
            _ => Err(error),
        }
    }
}
