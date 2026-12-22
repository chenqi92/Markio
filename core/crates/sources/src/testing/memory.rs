use std::collections::BTreeMap;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use async_trait::async_trait;
use bytes::Bytes;
use markio_base::{Clock, Error, RelPath, Result};

use crate::{Capabilities, Entry, Expect, Listing, ListingBuilder, Object, Receipt, Source, Version, WriteSafety};

/// 一次操作要出什么岔子。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Fault {
    /// 请求没到对面，什么都没发生。
    Lost,
    /// 对面已经做完，但回应丢了。
    ReplyLost,
    /// 只写进去前半截就断了。先写到一旁、收全了再换上去的服务上，等于什么都没写。
    Cut,
    /// 列目录列到一半断了。
    PartialList,
    /// 对面声称一切正常，却给了一份空列表。真实服务出过这种事。
    EmptyList,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum WriteMode {
    #[default]
    Atomic,
    /// 核对和写入分两步，别人能插进来。
    CompareThenWrite,
}

type FaultPlan = Box<dyn FnMut(&'static str, &str) -> Option<Fault> + Send>;

#[derive(Default)]
struct State {
    files: BTreeMap<RelPath, Stored>,
    next_version: u64,
    faults: Option<FaultPlan>,
    reads: usize,
    writes: usize,
}

#[derive(Clone)]
struct Stored {
    bytes: Bytes,
    version: u64,
    id: u64,
    modified_ms: Option<i64>,
}

/// 内存里的远端。克隆出来的都指向同一份内容，正好给几台“设备”共用。
#[derive(Clone, Default)]
pub struct MemorySource {
    name: String,
    mode: WriteMode,
    torn_writes: bool,
    rename: bool,
    ids: bool,
    folds_case: bool,
    clock: Option<Arc<dyn Clock>>,
    state: Arc<Mutex<State>>,
}

impl MemorySource {
    pub fn new(name: &str) -> Self {
        Self { name: name.to_owned(), rename: true, ids: true, ..Self::default() }
    }

    pub fn write_mode(mut self, mode: WriteMode) -> Self {
        self.mode = mode;
        self
    }

    /// 上传断了会留下前半截。
    pub fn tearing(mut self) -> Self {
        self.torn_writes = true;
        self
    }

    /// 像多数 WebDAV 那样，不给稳定编号。
    pub fn without_ids(mut self) -> Self {
        self.ids = false;
        self
    }

    pub fn without_rename(mut self) -> Self {
        self.rename = false;
        self
    }

    /// 给每个文件记上修改时间。
    pub fn telling_time(mut self, clock: Arc<dyn Clock>) -> Self {
        self.clock = Some(clock);
        self
    }

    fn time(&self) -> Option<i64> {
        self.clock.as_ref().map(|clock| clock.now_ms())
    }

    pub fn folding_case(mut self) -> Self {
        self.folds_case = true;
        self
    }

    /// 每次操作前问一次要不要出错。参数是操作名和路径。
    pub fn set_faults(&self, plan: impl FnMut(&'static str, &str) -> Option<Fault> + Send + 'static) {
        self.lock().faults = Some(Box::new(plan));
    }

    pub fn clear_faults(&self) {
        self.lock().faults = None;
    }

    /// 绕过接口直接看内容，给断言用。
    pub fn dump(&self) -> BTreeMap<String, Bytes> {
        self.lock().files.iter().map(|(p, f)| (p.to_string(), f.bytes.clone())).collect()
    }

    /// 别的程序在远端直接改了文件。
    pub fn put_directly(&self, path: &str, bytes: impl Into<Bytes>) {
        if let Ok(path) = RelPath::parse(path) {
            let mut state = self.lock();
            state.next_version += 1;
            let version = state.next_version;
            let id = state.files.get(&path).map_or(version, |f| f.id);
            state.files.insert(path, Stored { bytes: bytes.into(), version, id, modified_ms: self.time() });
        }
    }

    pub fn remove_directly(&self, path: &str) {
        self.lock().files.retain(|p, _| p.as_str() != path);
    }

    pub fn traffic(&self) -> (usize, usize) {
        let state = self.lock();
        (state.reads, state.writes)
    }

    fn lock(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn fault(&self, op: &'static str, path: &str) -> Option<Fault> {
        let mut state = self.lock();
        let plan = state.faults.as_mut()?;
        plan(op, path)
    }

    fn id_of(&self, stored: &Stored) -> Option<String> {
        self.ids.then(|| format!("id-{}", stored.id))
    }
}

fn version(n: u64) -> Version {
    Version::Strong(format!("v{n}"))
}

fn lost(op: &str) -> Error {
    Error::offline(format!("{op}：连接中断"))
}

impl State {
    fn check(&self, path: &RelPath, expect: Expect<'_>) -> Result<()> {
        match (expect, self.files.get(path)) {
            (Expect::Absent, None) => Ok(()),
            (Expect::Absent, Some(_)) => Err(Error::conflict(format!("{path} 已经存在"))),
            (Expect::Version(_), None) => Err(Error::not_found(format!("{path} 不在了"))),
            (Expect::Version(v), Some(f)) if version(f.version) == *v => Ok(()),
            (Expect::Version(_), Some(_)) => Err(Error::conflict(format!("{path} 在这期间被改过"))),
        }
    }

    fn folded_twin(&self, path: &RelPath) -> bool {
        self.files.keys().any(|p| p != path && p.folded_key() == path.folded_key())
    }
}

#[async_trait]
impl Source for MemorySource {
    fn fingerprint(&self) -> String {
        format!("memory:{}", self.name)
    }

    async fn capabilities(&self) -> Result<Capabilities> {
        Ok(Capabilities {
            write: match self.mode {
                WriteMode::Atomic => WriteSafety::Atomic,
                WriteMode::CompareThenWrite => WriteSafety::CompareThenWrite,
            },
            torn_writes: self.torn_writes,
            rename: self.rename,
            trash: false,
            max_file: None,
            folds_case: self.folds_case,
        })
    }

    async fn list(&self) -> Result<Listing> {
        let fault = self.fault("list", "");
        tokio::task::yield_now().await;
        if matches!(fault, Some(Fault::Lost | Fault::ReplyLost)) {
            return Err(lost("列目录"));
        }
        let mut out = ListingBuilder::new();
        if fault == Some(Fault::EmptyList) {
            return Ok(out.finish());
        }
        let state = self.lock();
        let total = state.files.len();
        for (i, (path, f)) in state.files.iter().enumerate() {
            if fault == Some(Fault::PartialList) && i >= total / 2 {
                break;
            }
            out.push(Entry {
                path: path.clone(),
                size: f.bytes.len() as u64,
                modified_ms: f.modified_ms,
                version: version(f.version),
                id: self.id_of(f),
                hash: None,
            });
        }
        if fault == Some(Fault::PartialList) {
            out.fail("后半部分", lost("列目录"));
        }
        Ok(out.finish())
    }

    async fn read(&self, path: &RelPath) -> Result<Object> {
        let fault = self.fault("read", path.as_str());
        tokio::task::yield_now().await;
        if fault.is_some() {
            return Err(lost("读取"));
        }
        let mut state = self.lock();
        state.reads += 1;
        let f = state.files.get(path).ok_or_else(|| Error::not_found(format!("{path} 不在了")))?;
        Ok(Object {
            bytes: f.bytes.clone(),
            version: version(f.version),
            modified_ms: f.modified_ms,
            id: self.id_of(f),
        })
    }

    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        let fault = self.fault("write", path.as_str());
        if fault == Some(Fault::Lost) || (fault == Some(Fault::Cut) && !self.torn_writes) {
            return Err(lost("写入"));
        }
        if self.mode == WriteMode::CompareThenWrite {
            self.lock().check(path, expect)?;
            tokio::task::yield_now().await;
        }
        let receipt = {
            let mut state = self.lock();
            if self.mode == WriteMode::Atomic {
                state.check(path, expect)?;
            }
            if self.folds_case && state.folded_twin(path) {
                return Err(Error::conflict(format!("{path} 和已有的文件只差大小写")));
            }
            state.writes += 1;
            state.next_version += 1;
            let n = state.next_version;
            let id = state.files.get(path).map_or(n, |f| f.id);
            let bytes = if fault == Some(Fault::Cut) { bytes.slice(..bytes.len() / 2) } else { bytes };
            let stored = Stored { bytes, version: n, id, modified_ms: self.time() };
            let receipt = Receipt { version: version(n), modified_ms: stored.modified_ms, id: self.id_of(&stored) };
            state.files.insert(path.clone(), stored);
            receipt
        };
        tokio::task::yield_now().await;
        if fault.is_some() { Err(lost("写入")) } else { Ok(receipt) }
    }

    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        let fault = self.fault("remove", path.as_str());
        if fault == Some(Fault::Lost) {
            return Err(lost("删除"));
        }
        {
            let mut state = self.lock();
            state.check(path, Expect::Version(expect))?;
            state.writes += 1;
            state.files.remove(path);
        }
        tokio::task::yield_now().await;
        if fault.is_some() { Err(lost("删除")) } else { Ok(()) }
    }

    async fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        if !self.rename {
            return Err(Error::unsupported("这个来源不能直接改名"));
        }
        let fault = self.fault("rename", from.as_str());
        if fault == Some(Fault::Lost) {
            return Err(lost("改名"));
        }
        let receipt = {
            let mut state = self.lock();
            state.check(from, Expect::Version(expect))?;
            state.check(to, Expect::Absent)?;
            state.writes += 1;
            state.next_version += 1;
            let n = state.next_version;
            let Some(mut f) = state.files.remove(from) else {
                return Err(Error::not_found(format!("{from} 不在了")));
            };
            f.version = n;
            let receipt = Receipt { version: version(n), modified_ms: f.modified_ms, id: self.id_of(&f) };
            state.files.insert(to.clone(), f);
            receipt
        };
        tokio::task::yield_now().await;
        if fault.is_some() { Err(lost("改名")) } else { Ok(receipt) }
    }
}
