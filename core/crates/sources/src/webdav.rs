//! WebDAV：NAS、Nextcloud、坚果云，以及各种把网盘转成 WebDAV 的工具。
//!
//! 这类服务器的脾气差别很大，有的地方规范写了也不照做，所以这里不信它自称的，
//! 只信实测和核对：
//!
//! - 逐层列目录，哪一层没问清楚就说没列全，见 `walk`；
//! - 有没有强版本标记、标记可不可信，见 `version`；
//! - 写入时能不能由对方核对版本，第一次用时实测，见 `probe`；
//! - 上传断在一半会留下残件，要补完，见 `mend`；
//! - 账号密码只发给用户填的那个地址，见 `session`。

use std::collections::{HashMap, HashSet};
use std::fmt;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, RwLock};

use async_trait::async_trait;
use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};

use crate::{Capabilities, Expect, Listing, Object, Receipt, Source, Version, WriteSafety};

mod address;
mod auth;
mod files;
pub(crate) mod http;
mod mend;
mod multistatus;
mod probe;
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
    read_only: bool,
    /// 地址加账号的摘要，用来认出探测结果是不是这个地方的。
    place: ContentHash,
    findings: RwLock<Option<Findings>>,
    /// 同一时刻只探测一次。
    probing: tokio::sync::Mutex<()>,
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
        auth.check()?;
        let address = address::Address::parse(address, options.allow_insecure_http)?;
        let place = ContentHash::of(fingerprint(&address, &auth).as_bytes());
        let wire = http::Wire::new(options.limits)?;
        Ok(Self(Arc::new(Inner {
            session: session::Session::new(address, auth, wire, options.allow_insecure_http),
            read_only: options.read_only,
            place,
            findings: RwLock::new(options.findings.filter(|f| f.is_for(place))),
            probing: tokio::sync::Mutex::default(),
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
        let known = || self.0.known_traits().filter(Findings::is_fresh);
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
        let troubled = |e: &Error| matches!(e.code(), Code::TooLarge | Code::Offline | Code::Corrupt);
        match found {
            Ok(found) => {
                *self.0.findings.write().unwrap_or_else(PoisonError::into_inner) = Some(found);
                Ok(found)
            }
            // 看得见、写不了：空间满了，或者一写就出错。先当只读用，但不记住，下次重新测。
            Err(e) if troubled(&e) && self.0.learn_alias().await.is_ok() => {
                tracing::warn!("现在写不进去，先当只读用：{e}");
                Ok(Findings::read_only(self.0.place))
            }
            Err(e) => Err(e),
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
            torn_writes: true,
            rename: traits.moves,
            trash: false,
            max_file: Some(self.0.session.wire.limits().max_file),
            folds_case: traits.folds_case,
        })
    }

    async fn list(&self) -> Result<Listing> {
        self.0.scan().await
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
