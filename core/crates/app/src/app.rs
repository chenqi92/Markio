use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, Weak};

use bytes::Bytes;
use markio_base::{Clock, Code, ContentHash, DocId, Error, RelPath, Result, SystemClock};
use markio_doc::codec;
use markio_doc::links::{Catalog as Files, Rename, Resolution, places, relative, resolve, retarget};
use markio_doc::{Analysis, BlockKind, analyze, edit};
use markio_index::{Document, Visibility};
use markio_ink::Drawing;
use markio_sources::local::LocalFolder;
use markio_sources::server::{Credentials, LibraryCard, Server};
use markio_sources::{Expect, Source as _};
use markio_sync::{Action, KEEP_HISTORY_MS, Kept, SyncState, Why, original_of};
use tokio::sync::{Notify, broadcast};

use crate::catalog::{Card, Catalog, Changes};
use crate::far::{Far, Traits};
use crate::finder::Finder;
use crate::home::Home;
use crate::live::{Live, Status, traits_file, turn_file};
use crate::place::{Folder, Origin, Place};
use crate::secrets::Secrets;
use crate::session::Session;
use crate::sketch::Sketch;

const PLACES: &str = "places.json";

/// 列表里显示开头这么多字。
const EXCERPT: usize = 120;

/// 一次读这么多篇。放进索引的时候别处查不了，不能太多。
const BATCH: usize = 64;

/// 发生了什么，界面据此更新。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Event {
    /// 这个来源里的文档多了、少了、改了。
    Docs { place: String },
    /// 来源的状态变了：在同步、断了、有事等人处理。
    Status { place: String },
    /// 刚同步完一轮，两边之间搬了这些。
    Synced { place: String, actions: Vec<Action> },
    /// 正开着的这一篇在别处被改过，要 [`Session::take_in`]。
    Incoming { doc: DocId },
    /// 正开着的这一块手写在别处被改过，要 [`Sketch::take_in`]。
    InkIncoming { place: String, path: RelPath },
}

/// 整个应用的数据。界面只和它打交道。
#[derive(Clone)]
pub struct App(pub(crate) Arc<Inner>);

pub(crate) struct Inner {
    pub home: Home,
    pub device: String,
    pub secrets: Arc<dyn Secrets>,
    pub clock: Arc<dyn Clock>,
    pub memory: Arc<SyncState>,
    pub catalog: Arc<Catalog>,
    pub finder: Finder,
    pub lives: Mutex<Vec<Arc<Live>>>,
    pub open: Arc<Open>,
    pub events: broadcast::Sender<Event>,
    /// 来源多了或者少了。
    pub places_changed: Notify,
}

/// 正开着的文档和手写。
#[derive(Default)]
pub(crate) struct Open {
    docs: Mutex<HashMap<DocId, (String, Weak<Session>)>>,
    sketches: Mutex<HashMap<(String, RelPath), Weak<Sketch>>>,
}

impl Open {
    fn docs(&self) -> MutexGuard<'_, HashMap<DocId, (String, Weak<Session>)>> {
        self.docs.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn sketches(&self) -> MutexGuard<'_, HashMap<(String, RelPath), Weak<Sketch>>> {
        self.sketches.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn docs_in(&self, place: &str) -> Vec<Arc<Session>> {
        self.docs().values().filter(|(at, _)| at == place).filter_map(|(_, doc)| doc.upgrade()).collect()
    }

    fn sketches_in(&self, place: &str) -> Vec<Arc<Sketch>> {
        self.sketches().iter().filter(|((at, _), _)| at == place).filter_map(|(_, sketch)| sketch.upgrade()).collect()
    }

    /// 有没存盘的修改，同步先绕开它。
    pub fn is_busy(&self, place: &str, path: &RelPath) -> bool {
        self.docs_in(place).iter().any(|doc| doc.is_dirty() && doc.path() == *path)
            || self.sketches_in(place).iter().any(|sketch| sketch.is_dirty() && sketch.path() == path)
    }
}

/// 两边改了同一处，合不上的一篇。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Clash {
    /// 另存在旁边的那一份。
    pub copy: Card,
    /// 原来的那一篇。已经被删掉时没有。
    pub original: Option<Card>,
}

/// 合不上时留哪一份。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Keep {
    Original,
    Copy,
}

/// 登录好的一台服务端，等着选库。
pub struct SignedIn {
    pub libraries: Vec<LibraryCard>,
    pub(crate) address: String,
    pub(crate) token: String,
}

impl App {
    /// `folder` 是应用数据目录，`device` 会写进冲突副本的名字里。
    pub fn open(folder: &Path, device: &str, secrets: Arc<dyn Secrets>) -> Result<Self> {
        Self::open_with_clock(folder, device, secrets, Arc::new(SystemClock))
    }

    pub fn open_with_clock(
        folder: &Path,
        device: &str,
        secrets: Arc<dyn Secrets>,
        clock: Arc<dyn Clock>,
    ) -> Result<Self> {
        let home = Home::open(folder)?;
        let places: Vec<Place> = home.read(PLACES)?;
        let memory = Arc::new(SyncState::open(&home.file("sync.db"))?);
        memory.sweep(clock.now_ms() - KEEP_HISTORY_MS)?;
        let catalog = Arc::new(Catalog::open(&home.file("docs.db"))?);
        let finder = Finder::open(&home.file("index.db"))?;
        let lives: Vec<_> = places.into_iter().map(|place| Arc::new(Live::new(place, &home))).collect();
        lives.iter().for_each(|live| live.recall(&memory));
        Ok(Self(Arc::new(Inner {
            home,
            device: device.to_owned(),
            secrets,
            clock,
            memory,
            catalog,
            finder,
            lives: Mutex::new(lives),
            open: Arc::default(),
            events: broadcast::channel(256).0,
            places_changed: Notify::new(),
        })))
    }

    pub fn events(&self) -> broadcast::Receiver<Event> {
        self.0.events.subscribe()
    }

    pub(crate) fn tell(&self, event: Event) {
        // 没有人在听也没关系。
        let _ = self.0.events.send(event);
    }

    pub(crate) fn lives(&self) -> Vec<Arc<Live>> {
        self.0.lives.lock().unwrap_or_else(PoisonError::into_inner).clone()
    }

    pub(crate) fn live(&self, place: &str) -> Result<Arc<Live>> {
        let found = self.lives().into_iter().find(|live| live.place.id == place);
        found.ok_or_else(|| Error::not_found("没有这个来源"))
    }

    // ---- 来源 ----

    pub fn places(&self) -> Vec<(Place, Status)> {
        self.lives().iter().map(|live| (live.place.clone(), live.status())).collect()
    }

    /// 打开一个本机文件夹。
    pub async fn add_folder(&self, folder: &Path, name: &str) -> Result<Place> {
        self.add(name, Folder::Chosen(folder.canonicalize()?), Origin::Here, None).await
    }

    /// 只放在这台设备上，文件由应用自己管。
    pub async fn add_own(&self, name: &str) -> Result<Place> {
        self.add(name, Folder::Ours, Origin::Here, None).await
    }

    pub async fn sign_in(&self, address: &str, name: &str, password: &str, code: Option<&str>) -> Result<SignedIn> {
        let who = Credentials { code, name, password, device: &self.0.device };
        let (server, token) = Server::sign_in(address, who).await?;
        Ok(SignedIn { libraries: server.libraries().await?, address: address.trim().to_owned(), token })
    }

    /// 连上服务端的一个库。不给文件夹就由应用自己管。
    pub async fn add_library(&self, from: &SignedIn, library: &str, folder: Option<&Path>) -> Result<Place> {
        let card = from.libraries.iter().find(|card| card.id == library);
        let card = card.ok_or_else(|| Error::not_found("服务端上没有这个库"))?;
        let origin = Origin::Server { address: from.address.clone(), library: card.id.clone() };
        self.add(&card.name, chosen(folder)?, origin, Some(&from.token)).await
    }

    /// 连上别处的一个文件夹。当场试一次：地址不对、密码不对、没有这个文件夹，现在就说，
    /// 不留下一个用不了的来源。不给本机文件夹就由应用自己管。
    pub async fn add_remote(&self, name: &str, origin: Origin, secret: &str, folder: Option<&Path>) -> Result<Place> {
        let far = Far::open(&origin, secret, Traits::Unknown, false).await?;
        far.source().capabilities().await?;
        let place = self.add(name, chosen(folder)?, origin, Some(secret)).await?;
        self.0.home.write(&traits_file(&place.id), &far.traits())?;
        Ok(place)
    }

    /// 那边还没有这个文件夹，用户点头以后替他建好。
    pub async fn make_remote(&self, origin: &Origin, secret: &str) -> Result<()> {
        Far::open(origin, secret, Traits::Unknown, false).await?.make_root().await
    }

    async fn add(&self, name: &str, folder: Folder, origin: Origin, secret: Option<&str>) -> Result<Place> {
        let place =
            Place { id: DocId::generate().to_string(), name: name.trim().to_owned(), folder, origin, look_only: false };
        if place.name.is_empty() {
            return Err(Error::invalid("来源要有个名字"));
        }
        if let Folder::Chosen(folder) = &place.folder {
            self.refuse_overlap(folder)?;
        }
        if place.folder == Folder::Ours {
            std::fs::create_dir_all(self.0.home.mirror(&place.id))?;
        }
        if let Some(secret) = secret {
            self.0.secrets.set(&place.secret(), secret)?;
        }
        let live = Arc::new(Live::new(place.clone(), &self.0.home));
        self.change_places(|lives| lives.push(live))?;
        Ok(place)
    }

    /// 两个来源套在一起，同一篇会出现两遍，还会互相同步来同步去。
    fn refuse_overlap(&self, folder: &Path) -> Result<()> {
        let home = self.0.home.file("");
        if folder.starts_with(&home) || home.starts_with(folder) {
            return Err(Error::invalid("这个文件夹里放着应用自己的数据，换一个"));
        }
        for live in self.lives() {
            let Folder::Chosen(other) = &live.place.folder else { continue };
            if folder.starts_with(other) || other.starts_with(folder) {
                return Err(Error::invalid(format!("和已有的来源“{}”重叠", live.place.name)));
            }
        }
        Ok(())
    }

    pub fn name_place(&self, id: &str, name: &str) -> Result<()> {
        let name = name.trim();
        if name.is_empty() {
            return Err(Error::invalid("来源要有个名字"));
        }
        self.change_place(id, |place| place.name = name.to_owned())
    }

    /// 只看，这里的修改不写回去。
    pub fn look_only(&self, id: &str, look_only: bool) -> Result<()> {
        self.change_place(id, |place| place.look_only = look_only)
    }

    fn change_place(&self, id: &str, change: impl FnOnce(&mut Place)) -> Result<()> {
        let old = self.live(id)?;
        let mut place = old.place.clone();
        change(&mut place);
        let live = Arc::new(Live::new(place, &self.0.home));
        live.recall(&self.0.memory);
        self.change_places(|lives| {
            lives.iter_mut().filter(|live| live.place.id == id).for_each(|at| *at = live.clone())
        })
    }

    /// 移除来源。用户自己选的文件夹不碰；应用自己管的那一份进回收站。
    pub fn remove_place(&self, id: &str) -> Result<()> {
        let live = self.live(id)?;
        self.change_places(|lives| lives.retain(|live| live.place.id != id))?;
        self.0.secrets.remove(&live.place.secret())?;
        self.0.catalog.forget_place(id)?;
        self.0.finder.forget(id);
        self.0.home.forget(&traits_file(id))?;
        self.0.home.forget(&turn_file(id))?;
        let mirror = self.0.home.mirror(id);
        if live.place.folder == Folder::Ours && mirror.exists() {
            let trash = self.0.home.trash();
            std::fs::create_dir_all(&trash)?;
            std::fs::rename(mirror, trash.join(format!("{}-{id}", self.0.clock.now_ms())))?;
        }
        Ok(())
    }

    fn change_places(&self, change: impl FnOnce(&mut Vec<Arc<Live>>)) -> Result<()> {
        let mut lives = self.0.lives.lock().unwrap_or_else(PoisonError::into_inner);
        let mut next = lives.clone();
        change(&mut next);
        self.0.home.write(PLACES, &next.iter().map(|live| &live.place).collect::<Vec<_>>())?;
        *lives = next;
        drop(lives);
        self.0.places_changed.notify_one();
        Ok(())
    }

    // ---- 文档 ----

    /// 一个来源里的全部文档，或者所有来源的。最近改的在前。附件不在里面。
    pub fn docs(&self, place: Option<&str>) -> Result<Vec<Card>> {
        let mut all = self.0.catalog.all(place)?;
        all.retain(|card| card.path.is_markdown());
        Ok(all)
    }

    pub fn card(&self, id: DocId) -> Result<Card> {
        self.0.catalog.card(id)
    }

    /// 打开一篇。已经开着的，几个窗口用的是同一份。
    pub async fn open_doc(&self, id: DocId) -> Result<Arc<Session>> {
        let already = |open: &Open| open.docs().get(&id).and_then(|(_, doc)| doc.upgrade());
        if let Some(session) = already(&self.0.open) {
            return Ok(session);
        }
        let card = self.0.catalog.card(id)?;
        let local = self.live(&card.place)?.local()?;
        let (memory, clock) = (Arc::clone(&self.0.memory), Arc::clone(&self.0.clock));
        let session = Arc::new(Session::open(id, card.path, local, memory, clock).await?);
        self.0.catalog.opened(id, self.0.clock.now_ms())?;
        // 读文件的这段时间里另一个窗口可能先打开了。
        if let Some(first) = already(&self.0.open) {
            return Ok(first);
        }
        let mut docs = self.0.open.docs();
        docs.retain(|_, (_, doc)| doc.strong_count() > 0);
        docs.insert(id, (card.place, Arc::downgrade(&session)));
        Ok(session)
    }

    /// 存一篇正开着的，存完让后台写回去。
    pub async fn save(&self, session: &Session) -> Result<crate::Saved> {
        let saved = session.save().await?;
        if saved == crate::Saved::Written {
            let place = self.0.open.docs().get(&session.id()).map(|(place, _)| place.clone());
            if let Some(place) = place {
                self.note(&place, &session.path()).await?;
            }
        }
        Ok(saved)
    }

    /// 这一篇存好的样子，原件那边有没有了。只在本机的，存好就是。
    pub fn is_written_back(&self, id: DocId) -> Result<bool> {
        let card = self.0.catalog.card(id)?;
        let live = self.live(&card.place)?;
        if live.place.origin == Origin::Here {
            return Ok(true);
        }
        let there = self.0.memory.agreed_hash(&live.local()?.fingerprint(), &card.path.key())?;
        Ok(there.is_some() && there == card.hash)
    }

    /// 点了 `from` 里的一个链接，该去哪里。有几个同样合适就都列出来让人选，一个都没有就是
    /// 链接断了。`target` 是解析出来的 [`Link::target`](markio_doc::Link)，网址不归这里管。
    pub fn follow(&self, from: DocId, target: &str) -> Result<Vec<Card>> {
        let card = self.0.catalog.card(from)?;
        let paths = match resolve(target, &card.path, &self.files(&card.place)?)? {
            Resolution::Found(path) => vec![path],
            Resolution::Ambiguous(paths) => paths,
            Resolution::Missing => vec![],
        };
        paths.iter().filter_map(|path| self.0.catalog.at(&card.place, path).transpose()).collect()
    }

    /// `from` 里引的图和附件在哪里。多半就照写的路径放着；挪过位置的，按名字把整个来源翻一遍。
    pub async fn locate(&self, from: DocId, target: &str) -> Result<Option<RelPath>> {
        let card = self.0.catalog.card(from)?;
        let live = self.live(&card.place)?;
        let local = live.local()?;
        for path in places(target, &card.path) {
            if local.exists(&path).await? {
                return Ok(Some(path));
            }
        }
        let files: Files = local.list().await?.entries().iter().map(|entry| entry.path.clone()).collect();
        Ok(match resolve(target, &card.path, &files)? {
            Resolution::Found(path) => Some(path),
            Resolution::Ambiguous(paths) => paths.into_iter().next(),
            Resolution::Missing => None,
        })
    }

    /// 新建一篇。同名的已经有了就在后面加数字。
    pub async fn create(&self, place: &str, folder: Option<&RelPath>, name: &str, text: &str) -> Result<DocId> {
        let live = self.live(place)?;
        let path =
            self.put_beside(&live, folder, &format!("{}.md", clean_name(name)), text.as_bytes().to_vec()).await?;
        self.note(place, &path).await?;
        self.0.catalog.id(place, &path)
    }

    /// 存一个附件，返回它的位置。同名的已经有了就在后面加数字。
    pub async fn attach(&self, place: &str, folder: Option<&RelPath>, name: &str, bytes: Vec<u8>) -> Result<RelPath> {
        let live = self.live(place)?;
        let path = self.put_beside(&live, folder, name, bytes).await?;
        self.note(place, &path).await?;
        Ok(path)
    }

    /// 在 `from` 里引同一个来源的一张图、一张手写，该写成什么。照相对路径写，换别的软件打开
    /// 也看得到。
    pub fn embed(&self, from: DocId, path: &RelPath) -> Result<String> {
        let at = self.0.catalog.card(from)?.path;
        let blank = "![](x)";
        let links = analyze(blank).links;
        let link = links.first().ok_or_else(|| Error::internal("空的图片没有解析出来"))?;
        edit::apply(blank, &edit::set_link_target(blank, link, &relative(&at, path))?)
    }

    pub async fn read(&self, place: &str, path: &RelPath) -> Result<Bytes> {
        Ok(self.live(place)?.local()?.read(path).await?.bytes)
    }

    async fn put_beside(&self, live: &Live, folder: Option<&RelPath>, name: &str, bytes: Vec<u8>) -> Result<RelPath> {
        let local = live.local()?;
        let bytes = Bytes::from(bytes);
        let first = match folder {
            Some(folder) => folder.join(name)?,
            None => RelPath::parse(name)?,
        };
        for n in 1..1_000 {
            let path = if n == 1 { first.clone() } else { first.with_suffix(&format!(" {n}"))? };
            match local.write(&path, bytes.clone(), Expect::Absent).await {
                Ok(_) => return Ok(path),
                Err(e) if e.is(Code::Conflict) => {}
                Err(e) => return Err(e),
            }
        }
        Err(Error::conflict("同名的太多了，换个名字"))
    }

    /// 改名或者移到别的文件夹，指向它的链接一起改。返回改了几篇。
    pub async fn rename(&self, id: DocId, to: &RelPath) -> Result<usize> {
        let card = self.0.catalog.card(id)?;
        let live = self.live(&card.place)?;
        let local = live.local()?;
        // 正开着的先存好，下面要改的是文件。
        for session in self.0.open.docs_in(&card.place) {
            self.save(&session).await?;
        }
        let all = self.0.catalog.all(Some(&card.place))?;
        let files = self.files(&card.place)?;
        let rename = Rename::new(card.path.clone(), to.clone());
        let mut jobs = Vec::new();
        for card in all.iter().filter(|card| card.path.is_markdown()) {
            let object = local.read(&card.path).await?;
            let Ok(old) = codec::decode(&object.bytes) else { continue };
            let edits = retarget(&old.text, &analyze(&old.text).links, &card.path, &rename, &files)?;
            if !edits.is_empty() {
                let bytes = codec::encode(&edit::apply(&old.text, &edits)?, &old.format)?;
                jobs.push((rename.apply(&card.path)?, bytes, object.version));
            }
        }
        let version = local.read(&card.path).await?.version;
        local.rename(&card.path, to, &version).await?;
        self.0.catalog.renamed(id, to)?;
        if let Some((_, open)) = self.0.open.docs().get(&id)
            && let Some(session) = open.upgrade()
        {
            session.moved(to.clone());
        }
        self.note(&card.place, to).await?;
        let count = jobs.len();
        for (path, bytes, version) in jobs {
            // 这一刻又被别处改了就跳过：断掉的链接能再改，盖掉的字找不回来。
            match local.write(&path, bytes.into(), Expect::Version(&version)).await {
                Err(e) if !e.is(Code::Conflict) => return Err(e),
                _ => {}
            }
        }
        self.refresh(&card.place).await?;
        live.nudge();
        Ok(count)
    }

    /// 移进回收站。
    pub async fn trash(&self, id: DocId) -> Result<()> {
        let card = self.0.catalog.card(id)?;
        let live = self.live(&card.place)?;
        let local = live.local()?;
        let object = local.read(&card.path).await?;
        self.0.memory.keep(id, &card.path, &object.bytes, Why::Trashed, self.0.clock.now_ms())?;
        local.remove(&card.path, &object.version).await?;
        self.refresh(&card.place).await?;
        live.nudge();
        Ok(())
    }

    /// 合不上、等人来选的。
    pub fn clashes(&self, place: Option<&str>) -> Result<Vec<Clash>> {
        let all = self.0.catalog.all(place)?;
        let copies = all.into_iter().filter_map(|card| Some((original_of(&card.path)?, card)));
        copies.map(|(path, copy)| Ok(Clash { original: self.0.catalog.at(&copy.place, &path)?, copy })).collect()
    }

    /// 选好了留哪一份。另一份进回收站，原来那篇的旧内容也能在历史里找到。
    pub async fn settle(&self, copy: DocId, keep: Keep) -> Result<()> {
        let card = self.0.catalog.card(copy)?;
        let path = original_of(&card.path).ok_or_else(|| Error::invalid("这一篇不是冲突留下的"))?;
        if keep == Keep::Copy {
            let live = self.live(&card.place)?;
            let local = live.local()?;
            let bytes = local.read(&card.path).await?.bytes;
            match self.0.catalog.at(&card.place, &path)? {
                Some(original) => {
                    let old = local.read(&path).await?;
                    self.0.memory.keep(original.id, &path, &old.bytes, Why::Replaced, self.0.clock.now_ms())?;
                    local.write(&path, bytes, Expect::Version(&old.version)).await?;
                }
                None => drop(local.write(&path, bytes, Expect::Absent).await?),
            }
        }
        self.trash(copy).await
    }

    /// 这一篇留下的旧版本，新的在前。
    pub fn history(&self, id: DocId) -> Result<Vec<Kept>> {
        self.0.memory.kept(Some(id))
    }

    pub fn old_text(&self, kept: &Kept) -> Result<String> {
        let bytes = self.0.memory.blob(kept.hash)?.ok_or_else(|| Error::not_found("这个旧版本已经清掉了"))?;
        Ok(codec::decode(&bytes)?.text)
    }

    // ---- 手写 ----

    pub async fn open_sketch(&self, place: &str, path: &RelPath) -> Result<Arc<Sketch>> {
        let key = (place.to_owned(), path.clone());
        if let Some(open) = self.0.open.sketches().get(&key).and_then(Weak::upgrade) {
            return Ok(open);
        }
        let sketch = Arc::new(Sketch::open(self.live(place)?.local()?, path.clone()).await?);
        Ok(self.hold(key, sketch))
    }

    /// 一张新纸，写下第一笔存盘时才有文件。
    pub fn new_sketch(&self, place: &str, folder: Option<&RelPath>, drawing: Drawing) -> Result<Arc<Sketch>> {
        let folder = match folder {
            Some(folder) => folder.join("手写")?,
            None => RelPath::parse("手写")?,
        };
        self.blank_sketch(place, &folder, drawing)
    }

    /// 被别的软件改得看不全的一张：能读出的笔画抄到一张新纸上接着写，原来那张不动。
    pub async fn copy_sketch(&self, place: &str, path: &RelPath) -> Result<Arc<Sketch>> {
        let object = self.live(place)?.local()?.read(path).await?;
        let folder = path.parent().unwrap_or(RelPath::parse("手写")?);
        self.blank_sketch(place, &folder, Drawing::salvage(&object.bytes)?)
    }

    fn blank_sketch(&self, place: &str, folder: &RelPath, drawing: Drawing) -> Result<Arc<Sketch>> {
        let path = folder.join(&format!("{}.svg", DocId::generate().to_string().to_lowercase()))?;
        let sketch = Arc::new(Sketch::blank(self.live(place)?.local()?, path.clone(), drawing));
        Ok(self.hold((place.to_owned(), path), sketch))
    }

    fn hold(&self, key: (String, RelPath), sketch: Arc<Sketch>) -> Arc<Sketch> {
        let mut open = self.0.open.sketches();
        open.retain(|_, sketch| sketch.strong_count() > 0);
        if let Some(first) = open.get(&key).and_then(Weak::upgrade) {
            return first;
        }
        open.insert(key, Arc::downgrade(&sketch));
        sketch
    }

    pub async fn save_sketch(&self, place: &str, sketch: &Sketch) -> Result<crate::Saved> {
        let saved = sketch.save().await?;
        if saved == crate::Saved::Written {
            self.note(place, sketch.path()).await?;
        }
        Ok(saved)
    }

    // ---- 核对磁盘 ----

    /// 自己刚写过的一个文件，不用把整个文件夹再看一遍。
    async fn note(&self, place: &str, path: &RelPath) -> Result<()> {
        let live = self.live(place)?;
        let object = live.local()?.read(path).await?;
        let card = self.0.catalog.record(place, path, &object)?;
        self.describe(vec![(card, object.bytes)]).await?;
        self.tell(Event::Docs { place: place.to_owned() });
        live.touch(path);
        Ok(())
    }

    /// 把文件夹看一遍，更新列表。返回有没有变化。
    pub async fn refresh(&self, place: &str) -> Result<bool> {
        let live = self.live(place)?;
        Ok(!self.look(&live).await?.is_empty())
    }

    pub(crate) async fn look(&self, live: &Live) -> Result<Changes> {
        let place = live.place.id.as_str();
        let local = live.local()?;
        let _one_at_a_time = live.looking.lock().await;
        let listing = local.list().await?;
        let changes = {
            let (catalog, now, place) = (Arc::clone(&self.0.catalog), self.0.clock.now_ms(), place.to_owned());
            blocking(move || catalog.compare(&place, &listing, now)).await?
        };
        self.tell_open(place, &changes).await?;
        let touched = changes.fresh.iter().chain(changes.moved.iter().map(|(_, card)| card));
        self.read_all(&local, touched.cloned().collect()).await?;
        self.drop_from_index(changes.gone.iter().map(|card| card.id).collect()).await?;
        if !changes.is_empty() {
            self.tell(Event::Docs { place: place.to_owned() });
        }
        Ok(changes)
    }

    /// 读一遍，记下列表上要显示的，放进索引。
    async fn read_all(&self, local: &LocalFolder, cards: Vec<Card>) -> Result<()> {
        let (docs, files): (Vec<_>, Vec<_>) = cards.into_iter().partition(|card| card.path.is_markdown());
        if !files.is_empty() {
            let app = self.clone();
            blocking(move || Ok(app.0.finder.attach(&files))).await?;
        }
        for some in docs.chunks(BATCH) {
            let mut batch = Vec::with_capacity(some.len());
            for card in some {
                // 看的这一会儿又被删掉的，下次再说。
                if let Ok(object) = local.read(&card.path).await {
                    batch.push((card.clone(), object.bytes));
                }
            }
            self.describe(batch).await?;
        }
        Ok(())
    }

    async fn drop_from_index(&self, ids: Vec<DocId>) -> Result<()> {
        if ids.is_empty() {
            return Ok(());
        }
        let app = self.clone();
        blocking(move || Ok(app.0.finder.remove(&ids))).await
    }

    /// 索引还缺的补上：头一回用、上次没来得及写完、坏了重来，都走这里。文档多时要一会儿，不耽误
    /// 别的事。
    pub async fn index(&self, place: &str) -> Result<()> {
        let live = self.live(place)?;
        let local = live.local()?;
        // 读的这一会儿又变了的，再来一遍。总有几个读不了的，不能一直等。
        for _ in 0..3 {
            if self.0.finder.is_ready(place) {
                return Ok(());
            }
            let (app, id) = (self.clone(), place.to_owned());
            let behind = blocking(move || Ok(app.0.finder.behind(&id, app.0.catalog.all(Some(&id))?))).await?;
            let Some(behind) = behind else { continue };
            self.drop_from_index(behind.gone).await?;
            if behind.missing.is_empty() {
                break;
            }
            self.read_all(&local, behind.missing).await?;
        }
        self.0.finder.settle(place);
        self.tell(Event::Docs { place: place.to_owned() });
        Ok(())
    }

    /// 这个来源里有哪些文件，找链接用。
    fn files(&self, place: &str) -> Result<Files> {
        if let Some(files) = self.0.finder.files(place) {
            return Ok(files);
        }
        Ok(self.0.catalog.all(Some(place))?.into_iter().map(|card| card.path).collect())
    }

    /// 正开着的跟着磁盘上的变化走。
    async fn tell_open(&self, place: &str, changes: &Changes) -> Result<()> {
        for session in self.0.open.docs_in(place) {
            if let Some((_, card)) = changes.moved.iter().find(|(_, card)| card.id == session.id()) {
                session.moved(card.path.clone());
            }
            // 换成了读不懂的东西就先不管，存盘时会发现，手里的另存一份。
            let is_fresh = changes.fresh.iter().any(|card| card.id == session.id());
            if is_fresh && matches!(session.look().await, Ok(true)) {
                self.tell(Event::Incoming { doc: session.id() });
            }
        }
        for sketch in self.0.open.sketches_in(place) {
            let is_fresh = changes.fresh.iter().any(|card| card.path == *sketch.path());
            if is_fresh && matches!(sketch.look().await, Ok(true)) {
                self.tell(Event::InkIncoming { place: place.to_owned(), path: sketch.path().clone() });
            }
        }
        Ok(())
    }

    async fn describe(&self, batch: Vec<(Card, Bytes)>) -> Result<()> {
        if batch.is_empty() {
            return Ok(());
        }
        let app = self.clone();
        blocking(move || {
            let mut documents = Vec::with_capacity(batch.len());
            for (card, bytes) in batch.into_iter().filter(|(card, _)| card.path.is_markdown()) {
                let analysis = codec::decode(&bytes).map(|d| analyze(&d.text)).unwrap_or_default();
                let (title, excerpt) = summary(&analysis);
                app.0.catalog.describe(card.id, title.as_deref(), &excerpt)?;
                documents.push(Document {
                    id: card.id,
                    source: card.place,
                    path: card.path,
                    title: title.unwrap_or_default(),
                    hash: ContentHash::of(&bytes),
                    modified_ms: card.modified_ms,
                    visibility: Visibility::Internal,
                    analysis,
                });
            }
            app.0.finder.put(&documents);
            Ok(())
        })
        .await
    }
}

pub(crate) async fn blocking<T: Send + 'static>(work: impl FnOnce() -> Result<T> + Send + 'static) -> Result<T> {
    match tokio::task::spawn_blocking(work).await {
        Ok(result) => result,
        Err(e) => Err(Error::internal(e.to_string())),
    }
}

/// 列表里显示的题目和开头几句。
fn summary(doc: &Analysis) -> (Option<String>, String) {
    let mut excerpt = String::new();
    let shown =
        |kind| matches!(kind, BlockKind::Paragraph | BlockKind::ListItem | BlockKind::Quote | BlockKind::Callout);
    for block in doc.blocks.iter().filter(|block| shown(block.kind)) {
        for word in block.text.split_whitespace() {
            if !excerpt.is_empty() {
                excerpt.push(' ');
            }
            excerpt.push_str(word);
        }
        if excerpt.chars().count() >= EXCERPT {
            break;
        }
    }
    let cut = excerpt.char_indices().nth(EXCERPT).map_or(excerpt.len(), |(at, _)| at);
    excerpt.truncate(cut);
    (doc.title.clone().filter(|title| !title.trim().is_empty()), excerpt)
}

/// 用户随手起的名字里，不能当文件名的字符换掉。
fn clean_name(name: &str) -> String {
    let swapped: String =
        name.chars().map(|c| if c.is_control() || r#"/\:*?"<>|"#.contains(c) { ' ' } else { c }).collect();
    let words = swapped.split_whitespace().collect::<Vec<_>>().join(" ");
    let mut cut = words.len().min(200);
    while !words.is_char_boundary(cut) {
        cut -= 1;
    }
    match words[..cut].trim_matches(['.', ' ']) {
        "" => "未命名".to_owned(),
        name => name.to_owned(),
    }
}

fn chosen(folder: Option<&Path>) -> Result<Folder> {
    let Some(folder) = folder else { return Ok(Folder::Ours) };
    std::fs::create_dir_all(folder)?;
    Ok(Folder::Chosen(folder.canonicalize()?))
}

/// 本机那一份的位置。
pub(crate) fn folder_of(place: &Place, home: &Home) -> PathBuf {
    match &place.folder {
        Folder::Ours => home.mirror(&place.id),
        Folder::Chosen(folder) => folder.clone(),
    }
}
