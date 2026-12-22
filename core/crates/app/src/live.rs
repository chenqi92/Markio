//! 一个来源在运行时的样子，和让它一直跟得上的后台。

use std::collections::{BTreeSet, HashMap};
use std::fs::File;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};
use std::time::Duration;

use markio_base::{Code, DocId, Error, RelPath, Result};
use markio_sources::Source;
use markio_sources::local::{LocalFolder, LocalOptions};
use markio_sync::{Cancel, Engine, Held, Options, Quick, Report, SyncState};
use tokio::sync::Notify;
use tokio::task::{AbortHandle, JoinSet};
use tokio::time::{Instant, sleep, sleep_until, timeout};

use crate::app::{App, Event, SignedIn, blocking, folder_of};
use crate::far::{Far, Traits};
use crate::home::Home;
use crate::place::{Folder, Origin, Place};

/// 用户自己选的文件夹，隔这么久看一眼有没有被别的程序改过。只看时间和大小，很快。
const LOOK: Duration = Duration::from_secs(5);

/// 连着存盘时等一下再写回去，免得一句话传十遍。
const SETTLE: Duration = Duration::from_millis(400);

/// 别人家的服务器多等一会儿，不然边写边存会一直在传。
const SETTLE_FAR: Duration = Duration::from_secs(2);

/// 不会自己说有变化的，隔一阵从头看一遍。目录列得越久隔得越久，不让人家的机器一直忙着
/// 应付我们。
const EVERY: std::ops::RangeInclusive<u64> = 30_000..=15 * 60_000;
const LISTING_SHARE: u64 = 20;

const FIRST_PAUSE: Duration = Duration::from_secs(3);
const LONGEST_PAUSE: Duration = Duration::from_secs(5 * 60);

/// 来源现在怎么样，界面照着它画。
#[derive(Debug, Clone, Default)]
pub struct Status {
    pub syncing: bool,
    /// 上一次两边完全一致是什么时候。
    pub last_ok_ms: Option<i64>,
    /// 现在为什么没法用、没法同步。
    pub trouble: Option<Error>,
    /// 没能同步的几篇，和各自的原因。
    pub stuck: Vec<(RelPath, String)>,
    /// 一下子少了太多，等人确认是不是真删了。
    pub held: Vec<Held>,
}

pub(crate) struct Live {
    pub place: Place,
    options: LocalOptions,
    folder: std::path::PathBuf,
    local: Mutex<Option<LocalFolder>>,
    remote: tokio::sync::Mutex<Option<Arc<Remote>>>,
    nudge: Notify,
    touched: Mutex<Touched>,
    cancel: Mutex<Cancel>,
    status: Mutex<Status>,
    /// 几个进程用同一份数据时，靠锁住这个文件轮流同步。
    turn: std::path::PathBuf,
    /// 同一时刻只有一个在看文件夹。
    pub looking: tokio::sync::Mutex<()>,
}

/// 这边动过、还没写回去的。
#[derive(Default)]
struct Touched {
    paths: BTreeSet<RelPath>,
    /// 说不清是哪几篇，或者有改名和删除。
    any: bool,
}

/// 等来了什么动静。
enum News {
    /// 只有这几篇改过内容。空的就是给刚写过去的再看一眼。
    These(Vec<RelPath>),
    /// 从头看一遍。
    Any,
}

/// 没有别的动静时，什么时候自己去看。
#[derive(Default)]
struct Plan {
    whole: Option<Instant>,
    second_look: Option<Instant>,
}

struct Remote {
    engine: Engine,
    far: Far,
    /// 已经存下来的那一份。
    traits: Mutex<Traits>,
}

impl Live {
    pub fn new(place: Place, home: &Home) -> Self {
        let options = LocalOptions {
            trash: Some(home.trash()),
            // 应用自己管的那一份，换了路径也还是它。
            identity: (place.folder == Folder::Ours).then(|| format!("place/{}", place.id)),
            ..LocalOptions::default()
        };
        Self {
            folder: folder_of(&place, home),
            turn: home.file(&turn_file(&place.id)),
            place,
            options,
            local: Mutex::default(),
            remote: tokio::sync::Mutex::default(),
            nudge: Notify::new(),
            touched: Mutex::default(),
            cancel: Mutex::default(),
            status: Mutex::default(),
            looking: tokio::sync::Mutex::default(),
        }
    }

    /// 本机的那一份。外接盘没插上时每次都再试一次。
    pub fn local(&self) -> Result<LocalFolder> {
        let mut local = self.local.lock().unwrap_or_else(PoisonError::into_inner);
        if let Some(local) = &*local {
            return Ok(local.clone());
        }
        let opened = LocalFolder::open(&self.folder, self.options.clone())?;
        *local = Some(opened.clone());
        Ok(opened)
    }

    /// 应用刚打开、还没连上对方时，先说得出上次是什么时候同步的。
    pub fn recall(&self, memory: &SyncState) {
        let last = self.local().and_then(|local| memory.last_ok_of(&local.fingerprint()));
        self.state().last_ok_ms = last.unwrap_or_default();
    }

    /// 从头看一遍。
    pub fn nudge(&self) {
        self.touched().any = true;
        self.nudge.notify_one();
    }

    /// 这一篇刚存过，写回去。
    pub fn touch(&self, path: &RelPath) {
        self.touched().paths.insert(path.clone());
        self.nudge.notify_one();
    }

    fn touched(&self) -> MutexGuard<'_, Touched> {
        self.touched.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn news(&self) -> News {
        let Touched { paths, any } = std::mem::take(&mut *self.touched());
        if any || paths.is_empty() { News::Any } else { News::These(paths.into_iter().collect()) }
    }

    /// 几个进程、几个窗口都可能同时想同步，排好队。
    async fn my_turn(&self) -> Result<File> {
        let turn = self.turn.clone();
        blocking(move || {
            let file = File::create(turn)?;
            file.lock()?;
            Ok(file)
        })
        .await
    }

    pub fn status(&self) -> Status {
        self.state().clone()
    }

    fn state(&self) -> MutexGuard<'_, Status> {
        self.status.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

impl App {
    /// 同步一次。只在本机的来源就是把文件夹看一遍。
    pub async fn sync(&self, place: &str) -> Result<Option<Report>> {
        let live = self.live(place)?;
        live.state().syncing = true;
        self.tell(Event::Status { place: place.to_owned() });
        let result = self.sync_quietly(&live).await;
        {
            let mut status = live.state();
            status.syncing = false;
            status.trouble = match &result {
                Ok(Some(report)) => report.stopped.clone(),
                Ok(None) => None,
                Err(e) => Some(e.clone()),
            };
        }
        self.tell(Event::Status { place: place.to_owned() });
        result
    }

    async fn sync_quietly(&self, live: &Arc<Live>) -> Result<Option<Report>> {
        let place = &live.place.id;
        if live.place.origin == Origin::Here {
            self.refresh(place).await?;
            live.state().last_ok_ms = Some(self.0.clock.now_ms());
            return Ok(None);
        }
        let remote = self.reach(live).await?;
        let _my_turn = live.my_turn().await?;
        let cancel = Cancel::default();
        *live.cancel.lock().unwrap_or_else(PoisonError::into_inner) = cancel.clone();
        let report = self.watch_login(live, remote.engine.run(&cancel).await).await?;
        self.remember_traits(live, &remote)?;
        self.refresh(place).await?;
        let last_ok_ms = self.0.memory.last_ok_ms(remote.engine.binding()?)?;
        {
            let mut status = live.state();
            status.stuck = stuck(&report);
            status.held = report.held.clone();
            status.last_ok_ms = last_ok_ms;
        }
        if !report.actions.is_empty() {
            self.tell(Event::Synced { place: place.clone(), actions: report.actions.clone() });
        }
        Ok(Some(report))
    }

    /// 只把这几篇写过去，不列目录。
    async fn touch_up(&self, live: &Arc<Live>, paths: &[RelPath]) -> Result<Quick> {
        let place = &live.place.id;
        let remote = self.reach(live).await?;
        let _my_turn = live.my_turn().await?;
        live.state().syncing = !paths.is_empty();
        self.tell(Event::Status { place: place.clone() });
        let result = self.watch_login(live, remote.engine.touch_up(paths).await).await;
        live.state().syncing = false;
        self.tell(Event::Status { place: place.clone() });
        let quick = result?;
        if !quick.actions.is_empty() {
            self.tell(Event::Synced { place: place.clone(), actions: quick.actions.clone() });
        }
        Ok(quick)
    }

    /// 登录失效的，下次重新连。
    async fn watch_login<T>(&self, live: &Live, result: Result<T>) -> Result<T> {
        if result.as_ref().is_err_and(|e| e.is(Code::Unauthorized)) {
            *live.remote.lock().await = None;
        }
        result
    }

    fn remember_traits(&self, live: &Live, remote: &Remote) -> Result<()> {
        let now = remote.far.traits();
        let mut known = remote.traits.lock().unwrap_or_else(PoisonError::into_inner);
        if *known != now {
            self.0.home.write(&traits_file(&live.place.id), &now)?;
            *known = now;
        }
        Ok(())
    }

    /// 应用要退到后台或者退出了：正在同步的写完手上这一篇就停。
    pub fn stop(&self) {
        for live in self.lives() {
            live.cancel.lock().unwrap_or_else(PoisonError::into_inner).cancel();
        }
    }

    async fn reach(&self, live: &Arc<Live>) -> Result<Arc<Remote>> {
        let mut remote = live.remote.lock().await;
        if let Some(remote) = &*remote {
            return Ok(Arc::clone(remote));
        }
        let secret = self.0.secrets.get(&live.place.secret())?;
        let secret = secret.ok_or_else(|| Error::new(Code::Unauthorized, "没有存着的登录，请重新登录"))?;
        // 看不懂的就当没测过，再测一次。
        let traits: Traits = self.0.home.read(&traits_file(&live.place.id)).unwrap_or_default();
        let far = Far::open(&live.place.origin, &secret, traits, live.place.look_only).await?;
        let made = Arc::new(Remote { engine: self.engine(live, far.source())?, far, traits: Mutex::new(traits) });
        *remote = Some(Arc::clone(&made));
        Ok(made)
    }

    fn engine(&self, live: &Arc<Live>, remote: Arc<dyn Source>) -> Result<Engine> {
        let (open, catalog, place) = (Arc::clone(&self.0.open), Arc::clone(&self.0.catalog), live.place.id.clone());
        let busy_place = place.clone();
        let options = Options {
            write_back: !live.place.look_only,
            busy: Arc::new(move |path| open.is_busy(&busy_place, path)),
            ids: Arc::new(move |path| catalog.id(&place, path).unwrap_or_else(|_| DocId::generate())),
            ..Options::new(&self.0.device)
        };
        let clock = Arc::clone(&self.0.clock);
        Ok(Engine::with_clock(Arc::new(live.local()?), remote, Arc::clone(&self.0.memory), options, clock))
    }

    /// 令牌过期以后换上新登录的。之前同步到哪里都还记得。
    pub async fn renew(&self, place: &str, signed: &SignedIn) -> Result<()> {
        let live = self.live(place)?;
        if !matches!(&live.place.origin, Origin::Server { address, .. } if *address == signed.address) {
            return Err(Error::invalid("登录的不是这个来源那台服务端"));
        }
        self.swap_secret(&live, &signed.token).await
    }

    /// 换了密码。先拿新的试一次，能用才换上。
    pub async fn change_secret(&self, place: &str, secret: &str) -> Result<()> {
        let live = self.live(place)?;
        let far = Far::open(&live.place.origin, secret, Traits::Unknown, live.place.look_only).await?;
        far.source().capabilities().await?;
        self.swap_secret(&live, secret).await
    }

    async fn swap_secret(&self, live: &Live, secret: &str) -> Result<()> {
        self.0.secrets.set(&live.place.secret(), secret)?;
        *live.remote.lock().await = None;
        live.nudge();
        Ok(())
    }

    /// 那一大批确实是删掉的，照删。
    pub async fn approve(&self, place: &str) -> Result<Option<Report>> {
        self.answer(place, Engine::approve).await
    }

    /// 不是有意删的，从还有的那一边补回来。
    pub async fn put_back(&self, place: &str) -> Result<Option<Report>> {
        self.answer(place, Engine::put_back).await
    }

    async fn answer(&self, place: &str, decide: impl Fn(&Engine, &Held) -> Result<()>) -> Result<Option<Report>> {
        let live = self.live(place)?;
        let remote = self.reach(&live).await?;
        let held = live.status().held;
        held.iter().try_for_each(|held| decide(&remote.engine, held))?;
        self.sync(place).await
    }

    /// 应用回到前台、网络恢复时，全部马上看一遍。
    pub fn wake(&self) {
        self.lives().iter().for_each(|live| live.nudge());
    }

    /// 后台一直跑着：本地一改就写回，对方一变就取回，断网时慢慢加长间隔。
    ///
    /// 由界面那一侧启动一次。停掉它，正在进行的也一起停。
    pub async fn run(&self) {
        let mut tasks = JoinSet::new();
        let mut tending: HashMap<String, (Arc<Live>, AbortHandle)> = HashMap::new();
        loop {
            let lives = self.lives();
            tending.retain(|_, (live, task)| {
                // 改过名字、换过设置的是新的一份。
                let still_here = lives.iter().any(|now| Arc::ptr_eq(now, live));
                if !still_here {
                    task.abort();
                }
                still_here
            });
            for live in lives {
                let app = self.clone();
                tending.entry(live.place.id.clone()).or_insert_with(|| {
                    let task = tasks.spawn({
                        let live = Arc::clone(&live);
                        async move { tokio::join!(app.look_after(Arc::clone(&live)), app.keep_index(&live)).0 }
                    });
                    (live, task)
                });
            }
            self.0.places_changed.notified().await;
        }
    }

    /// 只照看一个来源。
    pub async fn tend(&self, place: &str) -> Result<()> {
        self.look_after(self.live(place)?).await;
        Ok(())
    }

    /// 索引和同步各走各的：库大时头一回要整理一会儿，不能让同步等着。
    async fn keep_index(&self, live: &Live) {
        loop {
            if let Err(e) = self.index(&live.place.id).await {
                tracing::warn!("“{}”没能整理索引：{e}", live.place.name);
            }
            self.0.finder.broken.notified().await;
        }
    }

    async fn look_after(&self, live: Arc<Live>) {
        let mut pause = FIRST_PAUSE;
        let (mut news, mut plan) = (News::Any, Plan::default());
        loop {
            let e = match self.catch_up(&live, news, &mut plan).await {
                Ok(()) => {
                    pause = FIRST_PAUSE;
                    news = self.wait_for_news(&live, &plan).await;
                    continue;
                }
                Err(e) => e,
            };
            tracing::info!("“{}”没能同步：{e}", live.place.name);
            let wait = e.retry_after().unwrap_or(pause);
            match e.code() {
                // 再试也没用，等重新登录。
                Code::Unauthorized | Code::Forbidden => live.nudge.notified().await,
                // 人家嫌太快了，这时又存了一篇也得等着。
                Code::RateLimited => sleep(wait).await,
                _ => drop(timeout(wait, live.nudge.notified()).await),
            }
            pause = (pause * 2).min(LONGEST_PAUSE);
            news = News::Any;
        }
    }

    /// 能只写几篇就只写几篇，说不清的再从头来一轮。
    async fn catch_up(&self, live: &Arc<Live>, news: News, plan: &mut Plan) -> Result<()> {
        let soon = |ms: Option<i64>| ms.map(|ms| Instant::now() + Duration::from_millis(ms.unsigned_abs()));
        if let News::These(paths) = news {
            let quick = self.touch_up(live, &paths).await?;
            plan.second_look = soon(quick.look_again_ms);
            if !quick.needs_run {
                return Ok(());
            }
        }
        let Some(report) = self.sync(&live.place.id).await? else { return Ok(()) };
        if let Some(e) = report.stopped {
            return Err(e);
        }
        plan.second_look = soon(report.look_again_ms);
        let every = report.listing_ms.unsigned_abs().saturating_mul(LISTING_SHARE);
        plan.whole = Some(Instant::now() + Duration::from_millis(every.clamp(*EVERY.start(), *EVERY.end())));
        Ok(())
    }

    /// 等到值得再同步一次：这边改了、那边变了，或者该去看一眼了。
    async fn wait_for_news(&self, live: &Arc<Live>, plan: &Plan) -> News {
        let remote = live.remote.lock().await.clone();
        let tells = remote.as_ref().is_none_or(|remote| remote.far.tells());
        let there = async {
            match &remote {
                Some(remote) => remote.far.wait(Duration::from_secs(50)).await,
                None => std::future::pending().await,
            }
        };
        let here = async {
            // 应用自己管的那一份不会有别的程序去改。
            if live.place.folder == Folder::Ours {
                return std::future::pending().await;
            }
            loop {
                sleep(LOOK).await;
                match self.look(live).await {
                    Ok(changes) if changes.is_empty() => {}
                    Ok(changes) if changes.moved.is_empty() && changes.gone.is_empty() => {
                        return News::These(changes.fresh.into_iter().map(|card| card.path).collect());
                    }
                    _ => return News::Any,
                }
            }
        };
        let news = tokio::select! {
            () = live.nudge.notified() => {
                sleep(if tells { SETTLE } else { SETTLE_FAR }).await;
                live.news()
            }
            () = there => News::Any,
            news = here => news,
            () = when(plan.whole.filter(|_| !tells)) => News::Any,
            () = when(plan.second_look) => News::These(vec![]),
        };
        // 会说有变化的，列一遍目录只问变了什么，不必绕路。
        if tells { News::Any } else { news }
    }
}

async fn when(at: Option<Instant>) {
    match at {
        Some(at) => sleep_until(at).await,
        None => std::future::pending().await,
    }
}

pub(crate) fn turn_file(place: &str) -> String {
    format!("{place}.lock")
}

pub(crate) fn traits_file(place: &str) -> String {
    format!("{place}.traits.json")
}

fn stuck(report: &Report) -> Vec<(RelPath, String)> {
    let waiting = report.waiting.iter().map(|path| (path.clone(), "这里只能看，改的没有写回去".to_owned()));
    let blocked = report.blocked.iter().map(|blocked| (blocked.path.clone(), blocked.reason.clone()));
    let errors = report.errors.iter().map(|(path, e)| (path.clone(), e.to_string()));
    waiting.chain(blocked).chain(errors).collect()
}
