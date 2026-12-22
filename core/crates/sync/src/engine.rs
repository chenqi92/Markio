//! 同步引擎。
//!
//! 一篇文档的处理分两步，顺序不能反：
//!
//! 1. **并入**：对方有新版本，就先并进本地，然后把基线推进到那个版本。
//! 2. **写回**：本地和基线不同，就带着基线的版本号写给对方，成功后再推进基线。
//!
//! 基线因此永远是“对方的某一版，而且本地已经包含它”。在任何一步中断，下次都
//! 只是从这里重新算起。

use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use futures_util::StreamExt;
use futures_util::future::join;
use markio_base::{Clock, Code, ContentHash, DocId, Error, PathKey, RelPath, Result, SystemClock, looks_accidental};
use markio_sources::{Capabilities, Entry, Listing, Object, Source, Version, WriteSafety};
use tokio::sync::Notify;

use crate::apply::SECOND_LOOK_MS;
use crate::pair::{Blocked, Inputs, Item, Seen, pair};
use crate::report::{Action, Held, Report};
use crate::state::{Base, Binding, Side, SyncState, Unsure};

pub type Busy = Arc<dyn Fn(&RelPath) -> bool + Send + Sync>;

/// 新出现的文件用哪个编号。
pub type Ids = Arc<dyn Fn(&RelPath) -> DocId + Send + Sync>;

#[derive(Clone)]
pub struct Options {
    /// 写在冲突副本的文件名里，让人认得出是哪台设备的版本。
    pub device: String,
    /// 本地的修改写不写回来源。
    pub write_back: bool,
    pub parallel: usize,
    /// 正开着、有没存盘的修改，这一轮不碰它。
    pub busy: Busy,
    /// 上层自己记着文档编号时从它那里取，历史才能和它对上。
    pub ids: Ids,
}

impl Options {
    pub fn new(device: impl Into<String>) -> Self {
        Self {
            device: device.into(),
            write_back: true,
            parallel: 4,
            busy: Arc::new(|_| false),
            ids: Arc::new(|_| DocId::generate()),
        }
    }
}

/// 从别处叫停正在跑的同步。
#[derive(Debug, Clone, Default)]
pub struct Cancel(Arc<Bell>);

#[derive(Debug, Default)]
struct Bell {
    rung: AtomicBool,
    ring: Notify,
}

impl Cancel {
    pub fn cancel(&self) {
        self.0.rung.store(true, Ordering::Release);
        self.0.ring.notify_waiters();
    }

    pub fn is_cancelled(&self) -> bool {
        self.0.rung.load(Ordering::Acquire)
    }

    async fn cancelled(&self) {
        let ring = self.0.ring.notified();
        tokio::pin!(ring);
        // 先排上队再看，两步之间叫停的也听得见。
        ring.as_mut().enable();
        if !self.is_cancelled() {
            ring.await;
        }
    }

    /// 等对方回话，叫停了就不等了。
    async fn or_stop<T>(&self, work: impl Future<Output = Result<T>>) -> Result<T> {
        tokio::select! {
            biased;
            () = self.cancelled() => Err(stopped()),
            done = work => done,
        }
    }
}

fn stopped() -> Error {
    Error::new(Code::Cancelled, "已停止")
}

/// 叫停以后，正写着的几篇最多再等这么久。
const WIND_DOWN: Duration = Duration::from_secs(5);

pub struct Engine {
    pub(crate) local: Arc<dyn Source>,
    pub(crate) remote: Arc<dyn Source>,
    pub(crate) state: Arc<SyncState>,
    pub(crate) options: Options,
    pub(crate) clock: Arc<dyn Clock>,
    /// 同一对来源同一时刻只跑一轮。
    running: tokio::sync::Mutex<()>,
    /// 像是只传了一半的，第一次看见是什么时候。
    pub(crate) suspects: Mutex<HashMap<(PathKey, Version), i64>>,
}

/// 一轮同步里大家共用的东西。
pub(crate) struct Pass<'a> {
    pub binding: Binding,
    pub caps: Capabilities,
    pub writable: bool,
    pub cancel: &'a Cancel,
    pub held: HashSet<PathKey>,
    /// 写过去以后还没再看一眼的。
    pub unsure: HashMap<String, Vec<Unsure>>,
    pub local_hash: HashMap<PathKey, ContentHash>,
    pub fetched: Mutex<HashMap<PathKey, Object>>,
    halt: Mutex<Option<Error>>,
    offline: AtomicUsize,
}

/// 处理一篇文档得到的结果。
#[derive(Debug, Default)]
pub(crate) struct Outcome {
    pub actions: Vec<Action>,
    pub waiting: Option<RelPath>,
    /// 中途被别人抢先，或者多出了要接着传的文件，值得马上再来一轮。
    pub again: Option<RelPath>,
    pub blocked: Option<Blocked>,
}

/// 只写几篇的结果。
#[derive(Debug, Clone, Default)]
pub struct Quick {
    pub actions: Vec<Action>,
    /// 有说不清的，该从头同步一轮。
    pub needs_run: bool,
    /// 写过去的要隔这么久再看一眼。
    pub look_again_ms: Option<i64>,
}

const MAX_PASSES: usize = 5;

impl Engine {
    pub fn new(local: Arc<dyn Source>, remote: Arc<dyn Source>, state: Arc<SyncState>, options: Options) -> Self {
        Self::with_clock(local, remote, state, options, Arc::new(SystemClock))
    }

    pub fn with_clock(
        local: Arc<dyn Source>,
        remote: Arc<dyn Source>,
        state: Arc<SyncState>,
        options: Options,
        clock: Arc<dyn Clock>,
    ) -> Self {
        Self {
            local,
            remote,
            state,
            options,
            clock,
            running: tokio::sync::Mutex::default(),
            suspects: Mutex::default(),
        }
    }

    pub fn state(&self) -> &SyncState {
        &self.state
    }

    pub fn binding(&self) -> Result<Binding> {
        self.state.binding(&self.local.fingerprint(), &self.remote.fingerprint(), self.clock.now_ms())
    }

    /// 同步到没有事可做为止。
    ///
    /// 只有连列表都拿不到时才返回错误；单篇的失败、中途断网都记在报告里。
    pub async fn run(&self, cancel: &Cancel) -> Result<Report> {
        let _one_at_a_time = self.running.lock().await;
        let started_ms = self.clock.now_ms();
        let mut actions = Vec::new();
        for round in 1.. {
            let (mut report, again) = match self.pass(cancel).await {
                Err(e) if e.is(Code::Cancelled) => (Report { stopped: Some(e), ..Report::default() }, vec![]),
                done => done?,
            };
            actions.append(&mut report.actions);
            if !again.is_empty() && report.stopped.is_none() && round < MAX_PASSES {
                continue;
            }
            // 试了几轮还是被挡住，告诉用户，不要闷着。
            for path in again {
                report.blocked.push(Blocked { path, reason: "那个位置一直被占着，没能写进去".into() });
            }
            report.actions = actions;
            report.started_ms = started_ms;
            report.finished_ms = self.clock.now_ms();
            if report.is_clean() {
                self.state.mark_ok(self.binding()?, report.finished_ms)?;
            }
            return Ok(report);
        }
        Err(Error::internal("同步没有结束"))
    }

    /// 只把这几篇写过去，不列目录，顺便给刚写过去的再看第二眼。
    ///
    /// 边写边存时用：每存一次就把几百个文件夹问一遍，家里的 NAS 吃不消，网盘会限流。写入本身
    /// 带着版本条件，对不上、说不清的一概不动，结果里说要从头来一轮。
    pub async fn touch_up(&self, paths: &[RelPath]) -> Result<Quick> {
        let _one_at_a_time = self.running.lock().await;
        let binding = self.binding()?;
        let not_here = Quick { needs_run: true, ..Quick::default() };
        let mut bases = Vec::new();
        for path in paths.iter().filter(|path| self.local.in_scope(path) && self.remote.in_scope(path)) {
            // 新建的、改了名的，要两边都看清楚才知道怎么办。
            match self.state.base(binding, &path.key())? {
                Some(base) if base.path == *path => bases.push(base),
                _ => return Ok(not_here),
            }
        }
        let cancel = Cancel::default();
        let pass = self.quick_pass(binding, &cancel).await?;
        let mut quick = Quick::default();
        for base in bases {
            match self.write_back(&pass, &base, &base.path, &base.path).await {
                Ok(done) => quick.actions.extend(done),
                Err(e) if e.is(Code::Conflict) || e.is(Code::NotFound) => quick.needs_run = true,
                Err(e) => return Err(e),
            }
        }
        for (key, times) in &pass.unsure {
            quick.needs_run |= !self.is_still_mine(&pass, key, times).await?;
        }
        quick.look_again_ms = (!self.state.unsure(binding)?.is_empty()).then_some(SECOND_LOOK_MS);
        Ok(quick)
    }

    async fn quick_pass<'a>(&self, binding: Binding, cancel: &'a Cancel) -> Result<Pass<'a>> {
        let caps = self.remote.capabilities().await?;
        Ok(Pass {
            binding,
            writable: self.options.write_back && caps.write != WriteSafety::ReadOnly,
            caps,
            cancel,
            held: HashSet::new(),
            unsure: self.state.unsure(binding)?,
            local_hash: HashMap::new(),
            fetched: Mutex::default(),
            halt: Mutex::default(),
            offline: AtomicUsize::new(0),
        })
    }

    /// 确认“那些文件确实不要了”，下一轮就会照删。
    pub fn approve(&self, held: &Held) -> Result<()> {
        let keys: Vec<_> = held.paths.iter().map(RelPath::key).collect();
        self.state.approve(self.binding()?, held.missing_on, &keys)
    }

    /// “不是我删的，放回去”：忘掉基线，下一轮会从还有的那一边补齐。
    pub fn put_back(&self, held: &Held) -> Result<()> {
        let binding = self.binding()?;
        held.paths.iter().try_for_each(|path| self.state.forget(binding, &path.key()))
    }

    async fn pass(&self, cancel: &Cancel) -> Result<(Report, Vec<RelPath>)> {
        let started_ms = self.clock.now_ms();
        let binding = self.binding()?;
        let look = async {
            let caps = (self.remote.capabilities().await?, self.local.capabilities().await?);
            Ok((caps, join(self.local.list(), self.remote.list()).await))
        };
        let ((caps, local_caps), (local, remote)) = cancel.or_stop(look).await?;
        let (local, remote) = (local?, remote?);
        let listing_ms = self.clock.now_ms() - started_ms;
        let bases = self.state.bases(binding)?;
        let in_scope = |path: &RelPath| self.local.in_scope(path) && self.remote.in_scope(path);

        let local_hash = self.hash_locals(&local).await?;
        let fetched = Mutex::default();
        let suspects = async { Ok(self.hash_suspects(&bases, &remote, &fetched).await) };
        let remote_hash = cancel.or_stop(suspects).await?;
        let paired = pair(Inputs {
            bases,
            local: &local,
            remote: &remote,
            folds_case: local_caps.folds_case || caps.folds_case,
            in_scope: &in_scope,
            local_hash: &local_hash,
            remote_hash: &remote_hash,
        });

        let writable = self.options.write_back && caps.write != WriteSafety::ReadOnly;
        let held = self.hold_back(binding, &paired.items, &local, &remote, writable)?;
        let pass = Pass {
            binding,
            caps,
            writable,
            cancel,
            held: held.iter().flat_map(|h| h.paths.iter().map(RelPath::key)).collect(),
            unsure: self.state.unsure(binding)?,
            local_hash,
            fetched,
            halt: Mutex::default(),
            offline: AtomicUsize::new(0),
        };

        let mut blocked = paired.blocked;
        blocked.extend(paired.items.iter().filter_map(|item| out_of_sight(&pass, item, &remote)));
        let mut report = Report {
            blocked,
            held,
            partial: local.complete().is_none() || remote.complete().is_none(),
            listing_ms,
            ..Report::default()
        };
        let mut again = Vec::new();
        for group in in_order(paired.items) {
            self.work(&pass, group, &mut report, &mut again).await;
        }
        report.stopped = pass.take_halt();
        if report.stopped.is_none() && report.held.is_empty() {
            self.state.clear_approval(binding, Side::Local)?;
            self.state.clear_approval(binding, Side::Remote)?;
        }
        if local.complete().is_some() {
            self.close_settled_conflicts(binding, &local, started_ms)?;
        }
        report.look_again_ms = (!self.state.unsure(binding)?.is_empty()).then_some(SECOND_LOOK_MS);
        Ok((report, again))
    }

    async fn work(&self, pass: &Pass<'_>, items: Vec<Item>, report: &mut Report, again: &mut Vec<RelPath>) {
        let mut jobs = futures_util::stream::iter(items)
            .map(|item| async move {
                let path = item.path().cloned();
                let skip = pass.halted() || path.as_ref().is_some_and(|p| (self.options.busy)(p));
                let result = if skip { Ok(Outcome::default()) } else { self.reconcile(pass, item).await };
                (path, result)
            })
            .buffer_unordered(self.options.parallel.max(1));
        let enough = async {
            pass.cancel.cancelled().await;
            tokio::time::sleep(WIND_DOWN).await;
        };
        tokio::pin!(enough);
        loop {
            let next = tokio::select! {
                biased;
                next = jobs.next() => next,
                () = &mut enough => None,
            };
            let Some((path, result)) = next else { break };
            match (path, result) {
                (_, Ok(done)) => {
                    pass.reachable();
                    report.actions.extend(done.actions);
                    report.waiting.extend(done.waiting);
                    report.blocked.extend(done.blocked);
                    again.extend(done.again);
                }
                // 列完目录以后又有人动过。不是错误，再看一轮就好。
                (Some(path), Err(e)) if e.is(Code::Conflict) => {
                    tracing::debug!("{path}：{e}");
                    again.push(path);
                }
                (Some(path), Err(e)) => {
                    pass.note_failure(&e);
                    report.errors.push((path, e));
                }
                (None, Err(e)) => pass.note_failure(&e),
            }
        }
    }

    async fn hash_locals(&self, listing: &Listing) -> Result<HashMap<PathKey, ContentHash>> {
        let mut out = HashMap::with_capacity(listing.entries().len());
        for entry in listing.entries() {
            let hash = match entry.hash {
                Some(hash) => hash,
                None => match self.local.read(&entry.path).await {
                    Ok(object) => ContentHash::of(&object.bytes),
                    Err(_) => continue,
                },
            };
            out.insert(entry.path.key(), hash);
        }
        Ok(out)
    }

    /// 对方多出来的文件里，哪些可能是改了名的旧文档。
    ///
    /// 来源不给编号也不给哈希时只能读出来看。反正是新文件，读了马上用得到。
    async fn hash_suspects(
        &self,
        bases: &[Base],
        remote: &Listing,
        fetched: &Mutex<HashMap<PathKey, Object>>,
    ) -> HashMap<PathKey, ContentHash> {
        let there: HashSet<PathKey> = remote.entries().iter().map(|e| e.path.key()).collect();
        let known: HashSet<PathKey> = bases.iter().map(|b| b.path.key()).collect();
        let sizes: HashSet<u64> =
            bases.iter().filter(|b| b.id.is_none() && !there.contains(&b.path.key())).map(|b| b.size).collect();
        let mut out = HashMap::new();
        for entry in remote.entries().iter().filter(|e| !known.contains(&e.path.key())) {
            if let Some(hash) = entry.hash {
                out.insert(entry.path.key(), hash);
            } else if entry.size > 0
                && sizes.contains(&entry.size)
                && let Ok(object) = self.remote.read(&entry.path).await
            {
                out.insert(entry.path.key(), ContentHash::of(&object.bytes));
                fetched.lock().unwrap_or_else(PoisonError::into_inner).insert(entry.path.key(), object);
            }
        }
        out
    }

    /// 一下子少了太多，或者整个空了：先不删，等人确认。
    fn hold_back(
        &self,
        binding: Binding,
        items: &[Item],
        local: &Listing,
        remote: &Listing,
        writable: bool,
    ) -> Result<Vec<Held>> {
        let total = items.iter().filter(|i| i.base.is_some()).count();
        let mut out = Vec::new();
        for side in [Side::Local, Side::Remote] {
            if side == Side::Local && !writable {
                continue;
            }
            let approved = self.state.approved(binding, side)?;
            let missing: Vec<RelPath> = items
                .iter()
                .filter(|i| match side {
                    Side::Local => i.local == Seen::Gone && i.remote.entry().is_some(),
                    Side::Remote => i.remote == Seen::Gone && i.local.entry().is_some(),
                })
                .filter_map(|i| i.base.as_ref().map(|b| b.path.clone()))
                .filter(|path| !approved.contains(path.key().as_str()))
                .collect();
            let emptied = match side {
                Side::Local => local.entries().is_empty(),
                Side::Remote => remote.entries().is_empty(),
            };
            if !missing.is_empty() && (emptied || looks_accidental(missing.len(), total)) {
                out.push(Held { missing_on: side, paths: missing, total });
            }
        }
        Ok(out)
    }

    /// 副本已经被处理掉的冲突，不再提醒。
    fn close_settled_conflicts(&self, binding: Binding, local: &Listing, listed_ms: i64) -> Result<()> {
        for conflict in self.state.conflicts(binding)? {
            // 列完目录以后才存的副本，列表里当然没有。
            let older = conflict.at_ms < listed_ms;
            if older && local.complete().is_some_and(|all| all.confirms_absent(&conflict.copy)) {
                self.state.settle_conflict(conflict.id)?;
            }
        }
        Ok(())
    }
}

impl Pass<'_> {
    fn halted(&self) -> bool {
        self.cancel.is_cancelled() || self.halt.lock().unwrap_or_else(PoisonError::into_inner).is_some()
    }

    fn take_halt(&self) -> Option<Error> {
        if self.cancel.is_cancelled() {
            return Some(stopped());
        }
        self.halt.lock().unwrap_or_else(PoisonError::into_inner).take()
    }

    fn reachable(&self) {
        self.offline.store(0, Ordering::Relaxed);
    }

    /// 登录失效、限流、连着几次连不上，继续下去只会更糟，剩下的留到下次。
    fn note_failure(&self, error: &Error) {
        let stop = match error.code() {
            Code::Unauthorized | Code::RateLimited => true,
            Code::Offline => self.offline.fetch_add(1, Ordering::Relaxed) + 1 >= 3,
            _ => false,
        };
        if stop {
            self.halt.lock().unwrap_or_else(PoisonError::into_inner).get_or_insert_with(|| error.clone());
        }
    }

    pub(crate) fn hash_of(&self, entry: &Entry) -> Option<ContentHash> {
        entry.hash.or_else(|| self.local_hash.get(&entry.path.key()).copied())
    }
}

/// 本地新写的、改过的，可是对方那个位置没看清楚，传不过去。要说出来，不然会以为早就同步好了。
fn out_of_sight(pass: &Pass<'_>, item: &Item, remote: &Listing) -> Option<Blocked> {
    let (Seen::Here(l), Seen::Unknown) = (&item.local, &item.remote) else { return None };
    let changed = item.base.as_ref().is_none_or(|base| pass.hash_of(l) != Some(base.hash));
    let reason = remote.why_unsure(&l.path).filter(|_| changed)?;
    Some(Blocked { path: l.path.clone(), reason })
}

/// 先传附件，再传引用它们的文档，最后才删。
fn in_order(items: Vec<Item>) -> [Vec<Item>; 3] {
    let mut out = [Vec::new(), Vec::new(), Vec::new()];
    for item in items {
        let deleting = item.base.is_some() && (item.local.entry().is_none() || item.remote.entry().is_none());
        let group = match item.path() {
            _ if deleting => 2,
            Some(path) if path.is_markdown() => 1,
            _ => 0,
        };
        out[group].push(item);
    }
    out
}
