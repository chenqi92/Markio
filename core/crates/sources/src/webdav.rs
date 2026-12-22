//! WebDAV：NAS、Nextcloud、坚果云，以及各种把网盘转成 WebDAV 的工具。
//!
//! 这类服务器的脾气差别很大，有的地方规范写了也不照做，所以这里不信它自称的，
//! 只信实测和核对：
//!
//! - 逐层列目录，哪一层没问清楚就说没列全，见 `walk`；链接绕了圈的见 `rings`；
//! - 读和写都要三样对得上：版本、大小、内容，见 `files` 和 `edit`；
//! - 有没有强版本标记、标记可不可信，见 `version`；
//! - 写入时能不能由对方核对版本，第一次用时实测，见 `probe` 和 `bench`；
//! - 上传断在一半会留下残件，要补完，见 `mend`；
//! - 账号密码只发给用户填的那个地址，见 `session`。

use std::collections::{HashMap, HashSet};
use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, RwLock};

use async_trait::async_trait;
use bytes::Bytes;
use markio_base::{Clock, Code, ContentHash, Error, RelPath, Result, SystemClock};

use crate::{Capabilities, Expect, Listing, Object, Receipt, Source, Version, WriteSafety};

mod address;
mod auth;
mod bench;
mod edit;
mod files;
pub(crate) mod host;
pub(crate) mod http;
mod mend;
mod multistatus;
pub(crate) mod pages;
mod probe;
pub(crate) mod pulse;
mod rings;
pub(crate) mod scope;
mod session;
pub(crate) mod trial;
mod version;
mod walk;
pub(crate) mod xml;

#[cfg(feature = "s3")]
pub(crate) use files::media_type;

pub use auth::Auth;
pub use http::{Limits, Secret};
pub use probe::Findings;

#[derive(Debug, Clone, Default)]
pub struct WebDavOptions {
    pub limits: Limits,
    /// 允许用 `http://` 连别的机器。密码和文档会明文传输，要用户点头才开。
    pub allow_insecure_http: bool,
    /// 只读地用：什么都不写，连探测的临时文件也不写。
    pub read_only: bool,
    /// 上次探测的结果。换过地址或账号的会自动作废。
    pub findings: Option<Findings>,
}

/// 一个 WebDAV 文件夹。
#[derive(Clone)]
pub struct WebDav(Arc<Inner>);

struct Inner {
    session: session::Session,
    clock: Box<dyn Clock>,
    skew: version::Skew,
    read_only: bool,
    /// 地址加账号的摘要，用来认出探测结果是不是这个地方的。
    place: ContentHash,
    findings: RwLock<Option<Findings>>,
    /// 同一时刻只探测一次。
    probing: tokio::sync::Mutex<()>,
    /// 这次运行里，亲眼见过它把东西列出来。
    has_listed: AtomicBool,
    memory: Mutex<HashMap<RelPath, files::Memory>>,
    /// 确定存在的文件夹，写新文件时不用再问。
    folders: Mutex<HashSet<RelPath>>,
    /// 断在一半、还没补完的写入。
    loose_ends: Mutex<HashMap<RelPath, mend::Loose>>,
}

impl fmt::Debug for WebDav {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let known = self.0.known_traits();
        f.debug_struct("WebDav").field("place", &self.fingerprint()).field("findings", &known).finish_non_exhaustive()
    }
}

impl WebDav {
    /// `address` 是要同步的那个文件夹的网址。这里只检查写法，不联网。
    pub fn open(address: &str, auth: Auth, options: WebDavOptions) -> Result<Self> {
        Self::open_with_clock(address, auth, options, Box::new(SystemClock))
    }

    /// 结论有期限，修改时间也要换算到本机的钟，测试时要能拨动。
    pub fn open_with_clock(address: &str, auth: Auth, options: WebDavOptions, clock: Box<dyn Clock>) -> Result<Self> {
        auth.check()?;
        let address = address::Address::parse(address, options.allow_insecure_http)?;
        let place = ContentHash::of(fingerprint(&address, &auth).as_bytes());
        let wire = http::Wire::new(options.limits)?;
        Ok(Self(Arc::new(Inner {
            session: session::Session::new(address, auth, wire, options.allow_insecure_http),
            clock,
            skew: version::Skew::default(),
            read_only: options.read_only,
            place,
            findings: RwLock::new(options.findings.filter(|f| f.is_for(place))),
            probing: tokio::sync::Mutex::default(),
            has_listed: AtomicBool::new(false),
            memory: Mutex::default(),
            folders: Mutex::default(),
            loose_ends: Mutex::default(),
        })))
    }

    /// 已知的探测结果，没探测过是 `None`。每次同步完存下来，下次启动放进选项里，就不用
    /// 从头再测。结论有期限，过期了会自动重测。
    pub fn findings(&self) -> Option<Findings> {
        self.0.known_traits()
    }

    /// 不等过期，马上重新探测一遍。服务器升级过、权限变过以后用。
    pub async fn probe(&self) -> Result<Findings> {
        let _one_at_a_time = self.0.probing.lock().await;
        self.measure().await
    }

    /// 建好根文件夹。只在用户添加来源、明确要新建时调用；同步过程中根目录不见了，
    /// 绝不能自己建一个空的顶上。
    pub async fn create_root(&self) -> Result<()> {
        self.0.create_root().await
    }

    async fn traits(&self) -> Result<Findings> {
        if self.0.read_only {
            return Ok(Findings::read_only(self.0.place));
        }
        let known = || self.0.known_traits().filter(|f| f.is_fresh(self.0.now()));
        if let Some(known) = known() {
            return Ok(known);
        }
        let _one_at_a_time = self.0.probing.lock().await;
        match known() {
            Some(known) => Ok(known),
            None => self.measure().await,
        }
    }

    /// 单独开一个任务去测：调用方中途不等了，也要把临时文件收拾干净。
    async fn measure(&self) -> Result<Findings> {
        let inner = Arc::clone(&self.0);
        let found = match tokio::spawn(async move { inner.measure().await }).await {
            Ok(found) => found,
            Err(e) => return Err(Error::internal(format!("探测中断：{e}"))),
        };
        let keep = |found: Findings| {
            self.0.has_listed.fetch_or(found.lists, Ordering::Relaxed);
            *self.0.findings.write().unwrap_or_else(PoisonError::into_inner) = Some(found);
            Ok(found)
        };
        let trial::Stuck { why, littered } = match found {
            Ok(found) => return keep(found),
            Err(stuck) => stuck,
        };
        // 登录不上、被限流，说的是整个来源现在用不了。别的只要看得见，就先当只读用：写不进去，
        // 不该连看也不让看。
        if matches!(why.code(), Code::Unauthorized | Code::RateLimited) || self.0.learn_alias().await.is_err() {
            return Err(why);
        }
        tracing::warn!("现在写不进去，先当只读用：{why}");
        let found = Findings::read_only(self.0.place);
        // 平时不记住，下次重新测。留下了删不掉的临时文件时要记住，不然测一次多一堆。
        if littered { keep(found.give_up_for_today(self.0.now())) } else { Ok(found) }
    }

    /// 根目录列出来是空的。真的是空的，还是对方没列出来？中间的代理弄丢了 `Depth` 的话，回
    /// 应里就只有文件夹自己，和空文件夹一模一样。
    async fn doubt_empty(&self) -> Option<Error> {
        let unproven = || Error::corrupt("什么都没列出来，又没法确认这里真的是空的");
        match self.0.still_has_files().await {
            Ok(false) => {}
            Ok(true) => return Some(Error::corrupt("列出来是空的，可是原来的文件还在")),
            Err(e) => return Some(e),
        }
        if self.0.has_listed.load(Ordering::Relaxed) {
            return None;
        }
        if self.0.read_only {
            return Some(unproven());
        }
        match self.probe().await {
            Ok(found) if found.lists => None,
            Ok(_) => Some(unproven()),
            Err(e) => Some(e),
        }
    }

    async fn writable(&self) -> Result<Findings> {
        let traits = self.traits().await?;
        if traits.safety() == WriteSafety::ReadOnly {
            return Err(Error::new(Code::Forbidden, "这个来源现在只能读，不能写"));
        }
        Ok(traits)
    }
}

impl Inner {
    /// Unix 秒。
    fn now(&self) -> i64 {
        self.clock.now_ms().div_euclid(1000)
    }

    fn known_traits(&self) -> Option<Findings> {
        *self.findings.read().unwrap_or_else(PoisonError::into_inner)
    }

    fn forget_traits(&self) {
        *self.findings.write().unwrap_or_else(PoisonError::into_inner) = None;
    }

    fn memory(&self) -> MutexGuard<'_, HashMap<RelPath, files::Memory>> {
        self.memory.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn folders(&self) -> MutexGuard<'_, HashSet<RelPath>> {
        self.folders.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// 不含密码。同一个地址换个账号，看到的可能是两套文件，所以账号也算在内。
fn fingerprint(address: &address::Address, auth: &Auth) -> String {
    format!("webdav:{}#{}", address.root(), auth.account())
}

#[async_trait]
impl Source for WebDav {
    fn fingerprint(&self) -> String {
        format!("webdav:{}#{}", self.0.session.address.root(), self.0.session.account())
    }

    fn in_scope(&self, path: &RelPath) -> bool {
        scope::in_scope(path)
    }

    async fn capabilities(&self) -> Result<Capabilities> {
        let traits = self.traits().await?;
        Ok(Capabilities {
            write: traits.safety(),
            torn_writes: traits.tears,
            rename: traits.moves,
            trash: false,
            max_file: Some(self.0.session.wire.limits().max_file),
            folds_case: traits.folds_case,
        })
    }

    async fn list(&self) -> Result<Listing> {
        let survey = self.0.scan().await?;
        let doubt = if survey.bare {
            self.doubt_empty().await
        } else {
            self.0.has_listed.store(true, Ordering::Relaxed);
            None
        };
        Ok(self.0.conclude(survey, doubt).await)
    }

    async fn read(&self, path: &RelPath) -> Result<Object> {
        self.0.read(path).await
    }

    async fn exists(&self, path: &RelPath) -> Result<bool> {
        self.0.exists(path).await
    }

    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        let traits = self.writable().await?;
        self.0.write(&traits, path, bytes, expect).await
    }

    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        let traits = self.writable().await?;
        self.0.remove(&traits, path, expect).await
    }

    async fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        let traits = self.writable().await?;
        self.0.rename(&traits, from, to, expect).await
    }
}
