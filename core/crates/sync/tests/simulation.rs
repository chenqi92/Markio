//! 多设备随机模拟。
//!
//! 三台设备各写各的，同步途中随机断网、丢回应、列一半、谎报空目录，还会在任意
//! 一步崩溃。每次写进去的字都带一个独一无二的记号；没有被人亲手删掉的记号，最后
//! 必须还在，而且所有设备要完全一致。
//!
//! 种子固定，失败能原样重放。跑更多种子：`MARKIO_SIM_SEEDS=2000 cargo test -p markio-sync --release --test simulation`

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::collections::{BTreeMap, BTreeSet};
use std::future::{Future, poll_fn};
use std::pin::pin;
use std::sync::Arc;
use std::task::Poll;

use bytes::Bytes;
use markio_base::{Clock, ManualClock};
use markio_sources::testing::{Fault, MemorySource, WriteMode};
use markio_sync::{Cancel, Engine, Options, SyncState};
use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};

const NAMES: &[&str] =
    &["茶.md", "读书/水经注.md", "网络/旁路由.md", "日记/12-22.md", "图/草图.bin", "清单.md", "读书/摘抄.md"];

struct Device {
    name: &'static str,
    local: MemorySource,
    state: Arc<SyncState>,
}

struct World {
    rng: StdRng,
    clock: ManualClock,
    remote: MemorySource,
    /// 上传断了会留下前半截。
    cuts: bool,
    devices: Vec<Device>,
    alive: BTreeSet<String>,
    next: usize,
    log: Vec<String>,
}

#[derive(Clone, Copy)]
struct Kind {
    mode: WriteMode,
    torn_writes: bool,
    ids: bool,
    rename: bool,
}

impl World {
    fn new(seed: u64, kind: Kind) -> Self {
        let clock = ManualClock::at(1_000_000);
        let mut remote = MemorySource::new("对方").write_mode(kind.mode).telling_time(Arc::new(clock.clone()));
        if kind.torn_writes {
            remote = remote.tearing();
        }
        if !kind.ids {
            remote = remote.without_ids();
        }
        if !kind.rename {
            remote = remote.without_rename();
        }
        let devices = ["手机", "电脑", "平板"].map(|name| Device {
            name,
            local: MemorySource::new(name).write_mode(WriteMode::Atomic).without_ids(),
            state: Arc::new(SyncState::in_memory().unwrap()),
        });
        Self {
            rng: StdRng::seed_from_u64(seed),
            clock,
            cuts: kind.torn_writes,
            remote,
            devices: devices.into(),
            alive: BTreeSet::new(),
            next: 0,
            log: vec![],
        }
    }

    fn engine(&self, i: usize) -> Engine {
        let d = &self.devices[i];
        let options = Options { parallel: 3, ..Options::new(d.name) };
        Engine::with_clock(
            Arc::new(d.local.clone()),
            Arc::new(self.remote.clone()),
            Arc::clone(&d.state),
            options,
            Arc::new(self.clock.clone()),
        )
    }

    fn token(&mut self) -> String {
        self.next += 1;
        let token = format!("<{}>", self.next);
        self.alive.insert(token.clone());
        // 各写各的两句话不会只差一个编号。
        let words = (0..self.rng.random_range(6..20)).map(|_| self.rng.random_range('一'..='龥'));
        words.collect::<String>() + &token
    }

    fn kill_missing(&mut self, before: &[u8], after: &[u8]) {
        let kept = tokens(after);
        for token in tokens(before).difference(&kept) {
            self.alive.remove(token);
        }
    }

    /// 某台设备上的人随手改点什么。
    fn edit(&mut self, i: usize) {
        self.clock.advance(self.rng.random_range(1..5_000));
        let files = self.devices[i].local.dump();
        let name = NAMES[self.rng.random_range(0..NAMES.len())].to_owned();
        let roll = self.rng.random_range(0..100);
        let Some(old) = files.get(&name).cloned() else {
            // 手上没有这个文件：新建一个，或者把别的文件改成这个名字。
            let from = files.keys().nth(self.rng.random_range(0..files.len().max(1))).cloned();
            if let (true, Some(from)) = (roll < 30, from) {
                let bytes = files[&from].clone();
                self.devices[i].local.remove_directly(&from);
                self.devices[i].local.put_directly(&name, bytes);
                self.note(i, format!("改名 {from} → {name}"));
            } else {
                let lines = self.rng.random_range(1..6);
                let mut text = String::from("# 标题\n");
                for _ in 0..lines {
                    text += &format!("\n第 {} 段\n", self.token());
                }
                if name.ends_with(".bin") {
                    text.push('\0');
                }
                self.devices[i].local.put_directly(&name, text);
                self.note(i, format!("新建 {name}"));
            }
            return;
        };
        if roll < 8 {
            self.devices[i].local.remove_directly(&name);
            self.kill_missing(&old, b"");
            self.note(i, format!("删除 {name}"));
            return;
        }
        let text = String::from_utf8_lossy(&old).into_owned();
        let mut lines: Vec<String> = text.split_inclusive('\n').map(str::to_owned).collect();
        let at = self.rng.random_range(0..=lines.len());
        match roll {
            8..60 => {
                let line = format!("新行 {}\n", self.token());
                lines.insert(at, line);
            }
            60..85 if at < lines.len() => lines[at] = format!("改行 {}\n", self.token()),
            _ if at < lines.len() => drop(lines.remove(at)),
            _ => lines.push(format!("末尾 {}", self.token())),
        }
        let new: Bytes = lines.concat().into();
        self.kill_missing(&old, &new);
        self.devices[i].local.put_directly(&name, new);
        self.note(i, format!("编辑 {name} 第 {at} 行"));
    }

    fn note(&mut self, i: usize, what: String) {
        self.log.push(format!("{}：{what}", self.devices[i].name));
    }

    fn turn_on_faults(&mut self, percent: u32) {
        let mut rng = StdRng::seed_from_u64(self.rng.random());
        let cuts = self.cuts;
        self.remote.set_faults(move |op, _| {
            if !rng.random_ratio(percent, 100) {
                return None;
            }
            Some(match (op, rng.random_range(0..3)) {
                ("list", 0) => Fault::PartialList,
                ("list", 1) => Fault::EmptyList,
                ("write", 1) if cuts => Fault::Cut,
                (_, 0) => Fault::Lost,
                _ => Fault::ReplyLost,
            })
        });
    }

    /// 几台设备同时同步，其中一些会在半路崩溃。
    async fn sync_some(&mut self) {
        let mut jobs = vec![];
        for i in 0..self.devices.len() {
            if self.rng.random_ratio(2, 3) {
                let polls = if self.rng.random_ratio(1, 3) { self.rng.random_range(1..60) } else { usize::MAX };
                self.log.push(format!(
                    "{}：同步{}",
                    self.devices[i].name,
                    if polls < usize::MAX { "，会崩" } else { "" }
                ));
                let engine = self.engine(i);
                jobs.push(
                    async move { crash_after(polls, async { engine.run(&Cancel::default()).await }).await.map(drop) },
                );
            }
        }
        futures_util::future::join_all(jobs).await;
    }

    /// 网络好了，也没人再改，大家轮流同步到没事可做。
    async fn settle(&mut self) {
        self.remote.clear_faults();
        for round in 0..40 {
            self.clock.advance(60_000);
            let mut quiet = true;
            for i in 0..self.devices.len() {
                let engine = self.engine(i);
                let report = engine.run(&Cancel::default()).await.unwrap();
                for held in &report.held {
                    engine.approve(held).unwrap();
                }
                assert!(report.errors.is_empty() && report.stopped.is_none(), "网络正常时不该出错：{report:?}");
                assert!(report.blocked.is_empty() || round < 20, "不该有写不进去的文件：{:?}", report.blocked);
                quiet &= report.actions.is_empty() && report.held.is_empty() && report.blocked.is_empty();
            }
            if quiet {
                return;
            }
        }
        panic!("同步停不下来");
    }

    fn all_text(files: &BTreeMap<String, Bytes>) -> BTreeSet<String> {
        files.values().flat_map(|b| tokens(b)).collect()
    }

    fn check(&self) {
        let remote = self.remote.dump();
        for d in &self.devices {
            assert_eq!(names_and_bytes(&d.local.dump()), names_and_bytes(&remote), "{} 和对方不一致", d.name);
        }
        let found = Self::all_text(&remote);
        let lost: Vec<_> = self.alive.difference(&found).collect();
        assert!(lost.is_empty(), "丢了 {lost:?}");
    }
}

fn tokens(bytes: &[u8]) -> BTreeSet<String> {
    let text = String::from_utf8_lossy(bytes);
    text.split('<').skip(1).filter_map(|s| s.split_once('>').map(|(n, _)| format!("<{n}>"))).collect()
}

fn names_and_bytes(files: &BTreeMap<String, Bytes>) -> Vec<(String, String)> {
    files.iter().map(|(name, b)| (name.clone(), String::from_utf8_lossy(b).into_owned())).collect()
}

/// 推进若干步以后把它扔掉，相当于应用在那一刻被系统杀掉。
async fn crash_after<F: Future>(polls: usize, work: F) -> Option<F::Output> {
    let mut work = pin!(work);
    let mut left = polls;
    poll_fn(|cx| {
        if left == 0 {
            return Poll::Ready(None);
        }
        left -= 1;
        work.as_mut().poll(cx).map(Some)
    })
    .await
}

async fn play(seed: u64, kind: Kind) {
    let mut world = World::new(seed, kind);
    for _ in 0..40 {
        for _ in 0..world.rng.random_range(0..4) {
            let who = world.rng.random_range(0..world.devices.len());
            world.edit(who);
        }
        if world.rng.random_ratio(1, 2) {
            world.turn_on_faults(25);
        } else {
            world.remote.clear_faults();
        }
        world.sync_some().await;
    }
    world.settle().await;
    world.check();
}

fn run_seeds(kind: Kind) {
    let seeds: u64 = std::env::var("MARKIO_SIM_SEEDS").ok().and_then(|s| s.parse().ok()).unwrap_or(40);
    let from: u64 = std::env::var("MARKIO_SIM_FROM").ok().and_then(|s| s.parse().ok()).unwrap_or(0);
    for seed in from..from + seeds {
        let runtime = tokio::runtime::Builder::new_current_thread().build().unwrap();
        let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| runtime.block_on(play(seed, kind))));
        if let Err(cause) = result {
            eprintln!("种子 {seed} 失败，用 MARKIO_SIM_FROM={seed} MARKIO_SIM_SEEDS=1 重放");
            std::panic::resume_unwind(cause);
        }
    }
}

#[test]
fn 功能齐全的来源() {
    run_seeds(Kind { mode: WriteMode::Atomic, torn_writes: false, ids: true, rename: true });
}

#[test]
fn 没有编号也不能直接改名的来源() {
    run_seeds(Kind { mode: WriteMode::Atomic, torn_writes: false, ids: false, rename: false });
}

/// 先看再写的来源挡不住“正好同时写”，上传断了还会留下前半截。被盖掉的、断掉的都要能自己
/// 补回来，不用人去翻历史。
#[test]
fn 只能先看再写的来源() {
    run_seeds(Kind { mode: WriteMode::CompareThenWrite, torn_writes: true, ids: false, rename: false });
}

/// 认版本条件，可是直接往原来的文件里写，断了也会留下前半截。
#[test]
fn 认版本但会留半截的来源() {
    run_seeds(Kind { mode: WriteMode::Atomic, torn_writes: true, ids: false, rename: true });
}

#[test]
fn 时钟在模拟里确实会走() {
    let clock = ManualClock::at(0);
    clock.advance(5);
    assert_eq!(clock.now_ms(), 5);
}
