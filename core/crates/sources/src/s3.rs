//! 兼容 S3 的对象存储：AWS、MinIO、R2、各家云的对象存储。
//!
//! 对象存储没有文件夹，也不能改名，列表是平铺的键名。版本就是 ETag。写入时能不能
//! 由对方核对版本，第一次用时实测，见 `probe`。读到的内容要和标记、大小都对得上，说写成
//! 了的也要看着像真的成了：中间的代理和登录页什么都答得出来。

use std::collections::HashMap;
use std::fmt;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, RwLock};

use async_trait::async_trait;
use bytes::Bytes;
use markio_base::{Clock, Code, ContentHash, Error, RelPath, Result, SystemClock};
use reqwest::Method;
use reqwest::header::{ETAG, IF_MATCH, IF_NONE_MATCH, LAST_MODIFIED};

use crate::webdav::http::{Answer, http_date};
use crate::webdav::scope;
use crate::webdav::trial::Stuck;
use crate::{Capabilities, Expect, Listing, Object, Receipt, Source, Version, WriteSafety};

mod client;
mod list;
mod probe;
mod sign;

use client::{Ask, Client, content_type};

pub use crate::webdav::{Limits, Secret};
pub use probe::Findings;
pub use sign::Keys;

/// 读的时候一直有人在改，试这么多次还对不齐就算了。
const MOST_READS: usize = 4;

/// 桶放在网址的哪里。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Addressing {
    /// `https://端点/桶/键`。自己架的服务大多用这种。
    #[default]
    Path,
    /// `https://桶.端点/键`。大的云厂商大多用这种，有的只认这种。
    VirtualHost,
}

/// 文档放在哪个桶的哪个前缀下。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Place {
    /// 例如 `https://s3.us-east-1.amazonaws.com`，不含桶名。
    pub endpoint: String,
    /// 不分区域的服务可以填 `auto` 或 `us-east-1`。
    pub region: String,
    pub bucket: String,
    /// 只同步这个“文件夹”，空的就是整个桶。
    pub prefix: String,
    pub addressing: Addressing,
}

#[derive(Debug, Clone, Default)]
pub struct S3Options {
    pub limits: Limits,
    /// 允许用 `http://` 连别的机器。文档会明文传输，要用户点头才开。
    pub allow_insecure_http: bool,
    /// 只读地用：什么都不写，连探测的临时对象也不写。
    pub read_only: bool,
    /// 上次探测的结果。换过桶或端点的会自动作废。
    pub findings: Option<Findings>,
}

/// 桶里的一个前缀。
#[derive(Clone)]
pub struct S3(Arc<Inner>);

struct Inner {
    client: Client,
    read_only: bool,
    place: ContentHash,
    findings: RwLock<Option<Findings>>,
    /// 同一时刻只探测一次。
    probing: tokio::sync::Mutex<()>,
    /// 上次看到的样子。
    memory: Mutex<HashMap<RelPath, Mark>>,
}

impl Inner {
    fn memory(&self) -> MutexGuard<'_, HashMap<RelPath, Mark>> {
        self.memory.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// 一个对象是哪一版、有多大。
#[derive(Debug, Clone, PartialEq, Eq)]
struct Mark {
    tag: String,
    size: u64,
}

impl fmt::Debug for S3 {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("S3")
            .field("place", &self.fingerprint())
            .field("findings", &self.findings())
            .finish_non_exhaustive()
    }
}

impl S3 {
    /// 只检查写法，不联网。
    pub fn open(place: Place, keys: Keys, options: S3Options) -> Result<Self> {
        Self::open_with_clock(place, keys, options, Box::new(SystemClock))
    }

    /// 签名里带着时间，测试时要能拨动。
    pub fn open_with_clock(place: Place, keys: Keys, options: S3Options, clock: Box<dyn Clock>) -> Result<Self> {
        let client = Client::new(&place, keys, options.limits, options.allow_insecure_http, clock)?;
        let place = ContentHash::of(fingerprint(&client).as_bytes());
        Ok(Self(Arc::new(Inner {
            client,
            read_only: options.read_only,
            place,
            findings: RwLock::new(options.findings.filter(|f| f.is_for(place))),
            probing: tokio::sync::Mutex::default(),
            memory: Mutex::default(),
        })))
    }

    /// 已知的探测结果，没探测过是 `None`。每次同步完存下来，下次启动放进选项里，就不用
    /// 从头再测。结论有期限，过期了会自动重测。
    pub fn findings(&self) -> Option<Findings> {
        *self.0.findings.read().unwrap_or_else(PoisonError::into_inner)
    }

    /// 不等过期，马上重新探测一遍。换过密钥、改过权限以后用。
    pub async fn probe(&self) -> Result<Findings> {
        let _one_at_a_time = self.0.probing.lock().await;
        self.measure().await
    }

    async fn traits(&self) -> Result<Findings> {
        if self.0.read_only {
            return Ok(Findings::read_only(self.0.place));
        }
        let known = || self.findings().filter(|f| f.is_fresh(self.0.client.now()));
        if let Some(known) = known() {
            return Ok(known);
        }
        let _one_at_a_time = self.0.probing.lock().await;
        match known() {
            Some(known) => Ok(known),
            None => self.measure().await,
        }
    }

    /// 单独开一个任务去测：调用方中途不等了，也要把临时对象收拾干净。
    async fn measure(&self) -> Result<Findings> {
        let inner = Arc::clone(&self.0);
        let found = match tokio::spawn(async move { inner.client.measure(inner.place).await }).await {
            Ok(found) => found,
            Err(e) => return Err(Error::internal(format!("探测中断：{e}"))),
        };
        let Stuck { why, littered } = match found {
            Ok(found) => {
                self.set_findings(Some(found));
                return Ok(found);
            }
            Err(stuck) => stuck,
        };
        // 密钥不对、被限流，说的是整个来源现在用不了。别的只要看得见，就先当只读用：写不进去，
        // 不该连看也不让看。
        let hopeless = matches!(why.code(), Code::Unauthorized | Code::RateLimited);
        if hopeless || self.0.client.check_bucket().await.is_err() {
            return Err(why);
        }
        tracing::warn!("现在写不进去，先当只读用：{why}");
        let mut found = Findings::read_only(self.0.place);
        // 平时不记住，下次重新测。留下了删不掉的临时对象时要记住，不然测一次多一个。
        if littered {
            found = found.give_up_for_today(self.0.client.now());
            self.set_findings(Some(found));
        }
        Ok(found)
    }

    fn set_findings(&self, found: Option<Findings>) {
        *self.0.findings.write().unwrap_or_else(PoisonError::into_inner) = found;
    }

    async fn writable(&self) -> Result<Findings> {
        let traits = self.traits().await?;
        if traits.safety() == WriteSafety::ReadOnly {
            return Err(Error::new(Code::Forbidden, "这个来源现在只能读，不能写"));
        }
        Ok(traits)
    }

    /// 现在的版本，没有这个对象时是 `None`。
    async fn peek(&self, path: &RelPath) -> Result<Option<String>> {
        let client = &self.0.client;
        let answer = client.send(Ask::new(Method::HEAD, &client.key(path)?)).await.map_err(|e| e.context(path))?;
        match answer.status.as_u16() {
            200 => version_of(&answer, path).map(Some),
            404 => Ok(None),
            _ => Err(client.refusal(&answer, &format!("查看 {path}"))),
        }
    }

    /// 同上，说没有的时候多问一句：是对象没了，还是整个桶都没了。
    async fn head(&self, path: &RelPath) -> Result<Option<String>> {
        match self.peek(path).await? {
            Some(tag) => Ok(Some(tag)),
            None => self.check_bucket().await.map(|()| None),
        }
    }

    /// 现在是哪一版、有多大。问列表而不是用 HEAD：什么请求都被登录页截住时，HEAD 和 GET 会
    /// 说得一模一样，列表它却冒充不了。
    async fn mark(&self, path: &RelPath) -> Result<Mark> {
        if let Some((tag, size)) = self.0.client.look_up(path).await? {
            return Ok(Mark { tag, size });
        }
        match self.head(path).await? {
            None => Err(Error::not_found(format!("{path} 不在了"))),
            Some(_) => Err(Error::conflict(format!("{path} 在列表里还看不到，稍后再试"))),
        }
    }

    /// 桶没了的话，每个对象看上去都像被删了，不能当真。
    async fn check_bucket(&self) -> Result<()> {
        self.0.client.check_bucket().await.map_err(|e| match e.code() {
            Code::NotFound => Error::offline("桶不见了，可能刚被删掉或者改了名"),
            _ => e,
        })
    }

    /// 顺手收掉以前探测留下的临时对象。收不掉不要紧，下次还会看到。
    async fn sweep(&self, litter: &[RelPath]) {
        for path in litter {
            let Ok(key) = self.0.client.key(path) else { return };
            if !self.0.client.send(Ask::new(Method::DELETE, &key)).await.is_ok_and(|a| a.is_done()) {
                return;
            }
        }
    }

    async fn expect_current(&self, path: &RelPath, expect: &Version) -> Result<()> {
        match self.head(path).await? {
            None => Err(Error::not_found(format!("{path} 不在了"))),
            Some(now) if now == expect.token() => Ok(()),
            Some(_) => Err(Error::conflict(format!("{path} 在这期间被改过"))),
        }
    }

    /// 没有条件护着的，写完再看一眼是不是刚写完就被别人盖掉了。对方没说新版本是什么
    /// 的，把内容读回来比。
    async fn confirm(&self, path: &RelPath, bytes: &Bytes, told: Option<String>) -> Result<String> {
        let ours = match told {
            Some(tag) => self.head(path).await?.filter(|now| *now == tag),
            None => {
                let now = self.read(path).await?;
                (now.bytes == *bytes).then(|| now.version.token().to_owned())
            }
        };
        ours.ok_or_else(|| Error::conflict(format!("{path} 刚写进去就变了，可能有人同时在改")))
    }

    /// 说写成了，又不像真的。读回来看：在的话算成，不在就是被登录页截住了。
    async fn settle(&self, path: &RelPath, bytes: &Bytes, answer: &Answer) -> Result<Receipt> {
        match self.read(path).await {
            Ok(now) if now.bytes == *bytes => {
                Ok(Receipt { version: now.version, modified_ms: now.modified_ms, id: now.id })
            }
            _ => Err(answer.refusal(&format!("写入 {path}"))),
        }
    }

    async fn get(&self, path: &RelPath) -> Result<Answer> {
        let client = &self.0.client;
        let (key, most) = (client.key(path)?, client.wire.limits().max_file);
        let answer = client.send(Ask { most, ..Ask::new(Method::GET, &key) }).await.map_err(|e| e.context(path))?;
        if answer.status != 200 {
            let error = client.refusal(&answer, &format!("读取 {path}"));
            // 说的可能是桶没了。
            return Err(if error.is(Code::NotFound) {
                self.check_bucket().await.err().unwrap_or(error)
            } else {
                error
            });
        }
        answer.check_plain().map_err(|e| e.context(path))?;
        if !answer.is_framed() {
            return Err(Error::offline(format!("{path}：没说内容有多长，断在一半也看不出来")));
        }
        Ok(answer)
    }

    /// 对方说没有，或者前提不成立。看看究竟是桶没了、对象没了、被改过，还是它连对的条
    /// 件也拒绝。
    async fn explain_refusal(&self, path: &RelPath, expect: Expect<'_>) -> Error {
        let now = match self.head(path).await {
            Ok(now) => now,
            Err(e) => return e,
        };
        let held = match (expect, &now) {
            (Expect::Version(_), None) => return Error::not_found(format!("{path} 不在了")),
            (Expect::Version(v), Some(tag)) => tag == v.token(),
            (Expect::Absent, now) => now.is_none(),
        };
        if held {
            // 前提明明成立却被拒：要么刚好撞上别人在写，要么服务器换了脾气，重测一遍才知道。
            self.set_findings(None);
        }
        Error::conflict(format!("{path} 已经有别的改动"))
    }
}

/// 不含密钥：密钥会轮换，桶还是那个桶。
fn fingerprint(client: &Client) -> String {
    format!("s3:{}{}", client.root(), client.prefix)
}

/// 去掉弱标记和全是零的标记。后者是有的网关给“不是经它写入的文件”的统一占位，内容
/// 再怎么变都是它。
fn tag_of(text: &str) -> Option<String> {
    let core = text.trim().trim_matches('"');
    let real = !core.starts_with("W/") && core.split('-').next().is_some_and(|hex| hex.bytes().any(|b| b != b'0'));
    let safe = core.bytes().all(|b| b.is_ascii_graphic() && b != b'"');
    (real && safe).then(|| format!("\"{core}\""))
}

fn version_of(answer: &Answer, path: &RelPath) -> Result<String> {
    let tag = answer.header(&ETAG).and_then(tag_of);
    tag.ok_or_else(|| match answer.is_web_page() {
        true => Error::corrupt(format!("{path}：服务器给的是网页，不是这个文件")),
        false => Error::unsupported(format!("{path}：服务器没有给出版本标记")),
    })
}

fn modified_ms(answer: &Answer) -> Option<i64> {
    answer.header(&LAST_MODIFIED).and_then(http_date).map(|s| s.saturating_mul(1000))
}

#[async_trait]
impl Source for S3 {
    fn fingerprint(&self) -> String {
        fingerprint(&self.0.client)
    }

    fn in_scope(&self, path: &RelPath) -> bool {
        scope::in_scope(path)
    }

    async fn capabilities(&self) -> Result<Capabilities> {
        Ok(Capabilities {
            write: self.traits().await?.safety(),
            torn_writes: false,
            rename: false,
            trash: false,
            max_file: Some(self.0.client.wire.limits().max_file),
            folds_case: false,
        })
    }

    async fn list(&self) -> Result<Listing> {
        let (listing, litter) = self.0.client.list().await?;
        let seen = listing.entries().iter().map(|e| {
            let mark = Mark { tag: e.version.token().to_owned(), size: e.size };
            (e.path.clone(), mark)
        });
        *self.0.memory() = seen.collect();
        if !self.0.read_only && self.findings().is_some_and(|f| f.can_sweep()) {
            self.sweep(&litter).await;
        }
        Ok(listing)
    }

    /// 标记和大小都对得上才算读到了。
    ///
    /// 光有标记不够：后端传到一半出错的，回应头早就发出去了，标记是对的，正文却少一截。登录
    /// 页也可能带着自己的标记。
    async fn read(&self, path: &RelPath) -> Result<Object> {
        let mut before = self.0.memory().get(path).cloned();
        for _ in 0..MOST_READS {
            let answer = self.get(path).await?;
            let got = Mark { tag: version_of(&answer, path)?, size: answer.body.len() as u64 };
            if before.as_ref() != Some(&got) {
                let now = self.mark(path).await?;
                if now.tag == got.tag && now.size != got.size {
                    let (got, whole) = (got.size, now.size);
                    return Err(Error::corrupt(format!("{path}：收到 {got} 字节，服务器说应该有 {whole} 字节")));
                }
                if now != got {
                    if before.is_some_and(|b| b.tag == now.tag) {
                        return Err(Error::corrupt(format!("{path}：下载到的不是这个文件，可能要先登录")));
                    }
                    before = Some(now);
                    continue;
                }
            }
            let version = Version::Strong(got.tag.clone());
            self.0.memory().insert(path.clone(), got);
            return Ok(Object { version, modified_ms: modified_ms(&answer), id: None, bytes: answer.body });
        }
        Err(Error::conflict(format!("{path} 一直在变，稍后再试")))
    }

    async fn exists(&self, path: &RelPath) -> Result<bool> {
        self.head(path).await.map(|now| now.is_some())
    }

    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        let client = &self.0.client;
        let (key, max) = (client.key(path)?, client.wire.limits().max_file);
        if bytes.len() as u64 > max {
            return Err(Error::new(Code::TooLarge, format!("{path} 超过上限（{} MB）", max / 1024 / 1024)));
        }
        let traits = self.writable().await?;
        // 条件带上，但还是先看一眼：昨天测的时候它认条件，今天不一定还认。
        let guard = match expect {
            Expect::Absent if self.peek(path).await?.is_some() => {
                return Err(Error::conflict(format!("{path} 已经存在")));
            }
            Expect::Absent => traits.guards_create.then_some((IF_NONE_MATCH, "*")),
            Expect::Version(v) => {
                self.expect_current(path, v).await?;
                traits.guards_replace.then_some((IF_MATCH, v.token()))
            }
        };
        let guarded = guard.is_some();
        let headers = guard.into_iter().chain([content_type(path)]).collect();
        let body = Some(bytes.clone());
        let answer = client.send(Ask { headers, body, ..Ask::new(Method::PUT, &key) }).await;
        let answer = answer.map_err(|e| e.context(format!("写入 {path}")))?;
        if answer.is_doubtful() {
            return self.settle(path, &bytes, &answer).await;
        }
        if !answer.is_done() {
            // 409 是正好撞上别人在写，条件本身还没有判定，不用去查。
            return Err(match answer.status.as_u16() {
                404 | 412 => self.explain_refusal(path, expect).await,
                _ => client.refusal(&answer, &format!("写入 {path}")),
            });
        }
        let tag = match answer.header(&ETAG).and_then(tag_of) {
            Some(tag) if guarded => tag,
            told => self.confirm(path, &bytes, told).await?,
        };
        self.0.memory().insert(path.clone(), Mark { tag: tag.clone(), size: bytes.len() as u64 });
        Ok(Receipt { version: Version::Strong(tag), modified_ms: modified_ms(&answer), id: None })
    }

    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        let client = &self.0.client;
        let traits = self.writable().await?;
        // 删一个不存在的对象，对方也说成功，所以总要先看一眼。
        self.expect_current(path, expect).await?;
        let headers = if traits.guards_remove { vec![(IF_MATCH, expect.token())] } else { Vec::new() };
        let answer = client.send(Ask { headers, ..Ask::new(Method::DELETE, &client.key(path)?) }).await;
        let answer = answer.map_err(|e| e.context(format!("删除 {path}")))?;
        match answer.status.as_u16() {
            _ if answer.is_done() => {}
            404 | 412 => return Err(self.explain_refusal(path, Expect::Version(expect)).await),
            _ if answer.is_doubtful() && self.peek(path).await?.is_none() => {}
            _ => return Err(client.refusal(&answer, &format!("删除 {path}"))),
        }
        self.0.memory().remove(path);
        Ok(())
    }
}
