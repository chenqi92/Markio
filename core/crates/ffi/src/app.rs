//! 来源、文档和后台同步。
//!
//! 耗时的都是异步的，在核心自己的线程上做，界面那一侧只管等。编辑、撤销是同步的：它们
//! 只碰内存，而且要和界面里的文字一步不差。

use std::path::Path;
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use markio_app::{App, Bucket, Clash, Event, Folder, Keep, Origin, Saved, Secrets, Session, SignedIn, Status};
use markio_base::{DocId, Error, RelPath};
use markio_ink::Drawing;
use tokio::runtime::{Handle, Runtime};
use tokio::sync::broadcast;
use tokio::task::AbortHandle;

use crate::Trouble;
use crate::ink::{InkPaper, InkSize};
use crate::look::{DraftBrush, DraftKey};

/// 系统钥匙串，由界面那一侧接上。
#[uniffi::export(with_foreign)]
pub trait Vault: Send + Sync {
    fn get(&self, name: String) -> Result<Option<String>, Trouble>;
    fn set(&self, name: String, value: String) -> Result<(), Trouble>;
    fn remove(&self, name: String) -> Result<(), Trouble>;
}

struct Keychain(Arc<dyn Vault>);

impl Secrets for Keychain {
    fn get(&self, name: &str) -> markio_base::Result<Option<String>> {
        Ok(self.0.get(name.to_owned())?)
    }

    fn set(&self, name: &str, value: &str) -> markio_base::Result<()> {
        Ok(self.0.set(name.to_owned(), value.to_owned())?)
    }

    fn remove(&self, name: &str) -> markio_base::Result<()> {
        Ok(self.0.remove(name.to_owned())?)
    }
}

/// 应用和它的线程。
#[derive(Clone)]
pub(crate) struct Core {
    pub app: App,
    handle: Handle,
}

impl Core {
    /// 在核心的线程上做完。界面那一侧不等了，也照样做完，不会存到一半停下。
    pub async fn on<T, F>(&self, work: impl FnOnce(App) -> F) -> Result<T, Trouble>
    where
        T: Send + 'static,
        F: Future<Output = markio_base::Result<T>> + Send + 'static,
    {
        match self.handle.spawn(work(self.app.clone())).await {
            Ok(result) => Ok(result?),
            Err(e) => Err(Error::internal(e.to_string()).into()),
        }
    }
}

#[derive(uniffi::Object)]
pub struct Markio {
    core: Core,
    runtime: Option<Runtime>,
    background: Mutex<Option<AbortHandle>>,
}

impl Drop for Markio {
    fn drop(&mut self) {
        // 直接丢掉会等所有线程收尾，界面会卡住。
        if let Some(runtime) = self.runtime.take() {
            runtime.shutdown_background();
        }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct PlaceInfo {
    pub id: String,
    pub name: String,
    /// 用户自己选的文件夹。应用自己管的没有。
    pub folder: Option<String>,
    pub origin: PlaceOrigin,
    /// 只看，这里的修改不写回去。
    pub look_only: bool,
    pub syncing: bool,
    pub last_ok_ms: Option<i64>,
    /// 现在为什么没法用、没法同步。
    pub trouble: Option<Trouble>,
    pub stuck: Vec<StuckDoc>,
    /// 一下子少了太多，等人确认是不是真删了。
    pub held: Vec<HeldDocs>,
}

/// 原件在哪里。
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum PlaceOrigin {
    /// 只在这台设备上。
    Here,
    Server {
        address: String,
    },
    Remote {
        at: RemoteFolder,
    },
}

/// 别人家的存储里的一个文件夹。`insecure` 要用户点过头：地址是 `http://` 时密码和文档
/// 都是明文传的。
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum RemoteFolder {
    /// 账号空着就是不用登录。
    Webdav { address: String, user: String, insecure: bool },
    S3 {
        /// 例如 `https://s3.us-east-1.amazonaws.com`，不含桶名。
        endpoint: String,
        region: String,
        bucket: String,
        /// 只同步桶里的这个文件夹，空的就是整个桶。
        folder: String,
        /// 桶名放在域名里，大的云厂商多半这样。
        virtual_host: bool,
        access_key: String,
        insecure: bool,
    },
}

impl From<RemoteFolder> for Origin {
    fn from(at: RemoteFolder) -> Self {
        match at {
            RemoteFolder::Webdav { address, user, insecure } => Self::Webdav { address, user, insecure },
            RemoteFolder::S3 { endpoint, region, bucket, folder, virtual_host, access_key, insecure } => {
                Self::S3(Bucket { endpoint, region, bucket, folder, virtual_host, access_key, insecure })
            }
        }
    }
}

impl From<&Origin> for PlaceOrigin {
    fn from(origin: &Origin) -> Self {
        match origin.clone() {
            Origin::Here => Self::Here,
            Origin::Server { address, .. } => Self::Server { address },
            Origin::Webdav { address, user, insecure } => {
                Self::Remote { at: RemoteFolder::Webdav { address, user, insecure } }
            }
            Origin::S3(Bucket { endpoint, region, bucket, folder, virtual_host, access_key, insecure }) => {
                let at = RemoteFolder::S3 { endpoint, region, bucket, folder, virtual_host, access_key, insecure };
                Self::Remote { at }
            }
        }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct StuckDoc {
    pub path: String,
    pub reason: String,
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct HeldDocs {
    /// 是这台设备上少了，还是对方少了。
    pub missing_here: bool,
    pub paths: Vec<String>,
    pub total: u32,
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct DocCard {
    pub id: String,
    pub place: String,
    pub path: String,
    pub name: String,
    pub excerpt: String,
    pub modified_ms: i64,
    pub opened_ms: Option<i64>,
    /// 合不上时另存的那一份。
    pub is_copy: bool,
}

/// 合不上的一篇：另存的那份，和原来那篇。
#[derive(Debug, Clone, uniffi::Record)]
pub struct ClashPair {
    pub copy: DocCard,
    pub original: Option<DocCard>,
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct LibraryCard {
    pub id: String,
    pub name: String,
    pub private: bool,
    pub can_write: bool,
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct OldVersion {
    pub at_ms: i64,
    pub path: String,
    pub text: String,
}

/// 发生了什么。只说哪里变了，内容自己再来取。
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum AppEvent {
    Docs {
        place: String,
    },
    Status {
        place: String,
    },
    /// 刚同步完一轮，搬了这么多篇。
    Synced {
        place: String,
        count: u32,
    },
    /// 正开着的这一篇在别处被改过，要 `take_in`。
    Incoming {
        doc: String,
    },
    InkIncoming {
        place: String,
        path: String,
    },
    /// 漏掉了一些，全部重新取一遍。
    Everything,
}

#[derive(uniffi::Object)]
pub struct SignIn(SignedIn);

#[uniffi::export]
impl SignIn {
    pub fn libraries(&self) -> Vec<LibraryCard> {
        let card = |c: &markio_app::LibraryCard| LibraryCard {
            id: c.id.clone(),
            name: c.name.clone(),
            private: c.private,
            can_write: c.can_write,
        };
        self.0.libraries.iter().map(card).collect()
    }
}

/// 一件件往外给的动静。
#[derive(uniffi::Object)]
pub struct Feed(tokio::sync::Mutex<broadcast::Receiver<Event>>);

#[uniffi::export]
impl Feed {
    /// 等下一件。应用关掉以后是空的。
    pub async fn next(&self) -> Option<AppEvent> {
        match self.0.lock().await.recv().await {
            Ok(event) => Some(event.into()),
            Err(broadcast::error::RecvError::Lagged(_)) => Some(AppEvent::Everything),
            Err(broadcast::error::RecvError::Closed) => None,
        }
    }
}

#[uniffi::export]
impl Markio {
    /// `folder` 是应用数据目录，`device` 是这台设备的名字，合不上时写在另存的那份上。
    #[uniffi::constructor]
    pub fn open(folder: String, device: String, vault: Arc<dyn Vault>) -> Result<Arc<Self>, Trouble> {
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .worker_threads(2)
            .enable_all()
            .build()
            .map_err(markio_base::Error::from)?;
        let app = App::open(Path::new(&folder), &device, Arc::new(Keychain(vault)))?;
        let core = Core { app, handle: runtime.handle().clone() };
        Ok(Arc::new(Self { core, runtime: Some(runtime), background: Mutex::default() }))
    }

    pub fn feed(&self) -> Arc<Feed> {
        Arc::new(Feed(tokio::sync::Mutex::new(self.core.app.events())))
    }

    /// 开始在后台同步。应用回到前台时也调用它，已经在跑就马上看一遍。
    pub fn start(&self) {
        let mut background = self.background.lock().unwrap_or_else(PoisonError::into_inner);
        if background.as_ref().is_some_and(|task| !task.is_finished()) {
            return self.core.app.wake();
        }
        let app = self.core.app.clone();
        *background = Some(self.core.handle.spawn(async move { app.run().await }).abort_handle());
    }

    /// 应用要退到后台了。写完手上这一篇就停，最多等几秒。
    pub async fn rest(&self) -> Result<(), Trouble> {
        self.core
            .on(|app| async move {
                app.stop();
                for _ in 0..60 {
                    if !app.places().iter().any(|(_, status)| status.syncing) {
                        break;
                    }
                    tokio::time::sleep(Duration::from_millis(50)).await;
                }
                Ok(())
            })
            .await?;
        if let Some(task) = self.background.lock().unwrap_or_else(PoisonError::into_inner).take() {
            task.abort();
        }
        Ok(())
    }

    // ---- 来源 ----

    pub fn places(&self) -> Vec<PlaceInfo> {
        self.core.app.places().into_iter().map(|(place, status)| place_info(&place, status)).collect()
    }

    pub async fn add_folder(&self, folder: String, name: String) -> Result<PlaceInfo, Trouble> {
        self.core
            .on(|app| async move {
                let place = app.add_folder(Path::new(&folder), &name).await?;
                app.refresh(&place.id).await?;
                Ok(place_info(&place, Status::default()))
            })
            .await
    }

    /// 只放在这台设备上的一个来源，文件由应用自己管。
    pub async fn add_own(&self, name: String) -> Result<PlaceInfo, Trouble> {
        self.core.on(|app| async move { Ok(place_info(&app.add_own(&name).await?, Status::default())) }).await
    }

    /// `code` 是第一次加入时的邀请码。
    pub async fn sign_in(
        &self,
        address: String,
        name: String,
        password: String,
        code: Option<String>,
    ) -> Result<Arc<SignIn>, Trouble> {
        self.core
            .on(|app| async move { app.sign_in(&address, &name, &password, code.as_deref()).await })
            .await
            .map(|login| Arc::new(SignIn(login)))
    }

    /// 不给文件夹就由应用自己管。
    pub async fn add_library(
        &self,
        login: Arc<SignIn>,
        library: String,
        folder: Option<String>,
    ) -> Result<PlaceInfo, Trouble> {
        self.core
            .on(|app| async move {
                let place = app.add_library(&login.0, &library, folder.as_deref().map(Path::new)).await?;
                Ok(place_info(&place, Status::default()))
            })
            .await
    }

    /// 连上 WebDAV 或者对象存储里的一个文件夹。当场试一次，连不上、没有这个文件夹都现在就说。
    pub async fn add_remote(
        &self,
        name: String,
        at: RemoteFolder,
        secret: String,
        folder: Option<String>,
    ) -> Result<PlaceInfo, Trouble> {
        self.core
            .on(|app| async move {
                let place = app.add_remote(&name, at.into(), &secret, folder.as_deref().map(Path::new)).await?;
                Ok(place_info(&place, Status::default()))
            })
            .await
    }

    /// 那边还没有这个文件夹，用户点头以后建一个。
    pub async fn make_remote(&self, at: RemoteFolder, secret: String) -> Result<(), Trouble> {
        self.core.on(|app| async move { app.make_remote(&at.into(), &secret).await }).await
    }

    /// 换了密码。先拿新的试一次，能用才换上。
    pub async fn change_secret(&self, place: String, secret: String) -> Result<(), Trouble> {
        self.core.on(|app| async move { app.change_secret(&place, &secret).await }).await
    }

    pub fn name_place(&self, id: String, name: String) -> Result<(), Trouble> {
        Ok(self.core.app.name_place(&id, &name)?)
    }

    /// 只看，这里的修改不写回去。
    pub fn look_only(&self, id: String, look_only: bool) -> Result<(), Trouble> {
        Ok(self.core.app.look_only(&id, look_only)?)
    }

    /// 登录过期以后换上新的。
    pub async fn renew(&self, place: String, login: Arc<SignIn>) -> Result<(), Trouble> {
        self.core.on(|app| async move { app.renew(&place, &login.0).await }).await
    }

    pub fn remove_place(&self, id: String) -> Result<(), Trouble> {
        Ok(self.core.app.remove_place(&id)?)
    }

    /// 马上同步一次。
    pub async fn sync(&self, place: String) -> Result<(), Trouble> {
        self.core.on(|app| async move { app.sync(&place).await.map(drop) }).await
    }

    /// 少了的那一大批：真删了，还是放回去。
    pub async fn answer_held(&self, place: String, really_gone: bool) -> Result<(), Trouble> {
        self.core
            .on(|app| async move {
                if really_gone { app.approve(&place).await } else { app.put_back(&place).await }.map(drop)
            })
            .await
    }

    // ---- 文档 ----

    /// 不说是哪个来源就是全部。最近改的在前。
    pub async fn docs(&self, place: Option<String>) -> Result<Vec<DocCard>, Trouble> {
        self.core
            .on(|app| async move { Ok(app.docs(place.as_deref())?.into_iter().map(DocCard::from).collect()) })
            .await
    }

    pub async fn open_doc(&self, id: String) -> Result<Arc<DocDraft>, Trouble> {
        let doc = doc_id(&id)?;
        let session = self.core.on(|app| async move { app.open_doc(doc).await }).await?;
        Ok(Arc::new(DocDraft { core: self.core.clone(), session }))
    }

    pub async fn create(
        &self,
        place: String,
        folder: Option<String>,
        name: String,
        text: String,
    ) -> Result<String, Trouble> {
        let folder = folder_path(folder)?;
        self.core
            .on(|app| async move { Ok(app.create(&place, folder.as_ref(), &name, &text).await?.to_string()) })
            .await
    }

    /// 存一个附件，返回它在来源里的位置。
    pub async fn attach(
        &self,
        place: String,
        folder: Option<String>,
        name: String,
        bytes: Vec<u8>,
    ) -> Result<String, Trouble> {
        let folder = folder_path(folder)?;
        self.core
            .on(|app| async move { Ok(app.attach(&place, folder.as_ref(), &name, bytes).await?.to_string()) })
            .await
    }

    /// 在 `from` 里引同一个来源的一张图、一张手写，该写成什么，例如 `![](手写/a.svg)`。
    pub fn embed(&self, from: String, path: String) -> Result<String, Trouble> {
        Ok(self.core.app.embed(doc_id(&from)?, &rel_path(&path)?)?)
    }

    pub async fn read(&self, place: String, path: String) -> Result<Vec<u8>, Trouble> {
        let path = rel_path(&path)?;
        self.core.on(|app| async move { Ok(app.read(&place, &path).await?.to_vec()) }).await
    }

    /// `from` 里引的图和附件在它那个来源的哪里。找不到就是空的。
    pub async fn locate(&self, from: String, target: String) -> Result<Option<String>, Trouble> {
        let from = doc_id(&from)?;
        self.core.on(|app| async move { Ok(app.locate(from, &target).await?.map(|path| path.to_string())) }).await
    }

    /// 改名或移动，指向它的链接一起改。返回改了几篇。
    pub async fn rename(&self, id: String, to: String) -> Result<u32, Trouble> {
        let (id, to) = (doc_id(&id)?, rel_path(&to)?);
        let count = self.core.on(|app| async move { app.rename(id, &to).await }).await?;
        Ok(u32::try_from(count).unwrap_or(u32::MAX))
    }

    pub async fn trash(&self, id: String) -> Result<(), Trouble> {
        let id = doc_id(&id)?;
        self.core.on(|app| async move { app.trash(id).await }).await
    }

    /// 点了一个链接该去哪里。几个都合适就都给，一个都没有就是断了。
    pub async fn follow(&self, from: String, target: String) -> Result<Vec<DocCard>, Trouble> {
        let from = doc_id(&from)?;
        self.core.on(|app| async move { Ok(app.follow(from, &target)?.into_iter().map(DocCard::from).collect()) }).await
    }

    pub async fn clashes(&self) -> Result<Vec<ClashPair>, Trouble> {
        let pair = |Clash { copy, original }| ClashPair { copy: copy.into(), original: original.map(DocCard::from) };
        self.core.on(|app| async move { Ok(app.clashes(None)?.into_iter().map(pair).collect()) }).await
    }

    /// 合不上的，留另存的那份还是留原来的。
    pub async fn settle(&self, copy: String, keep_copy: bool) -> Result<(), Trouble> {
        let copy = doc_id(&copy)?;
        let keep = if keep_copy { Keep::Copy } else { Keep::Original };
        self.core.on(|app| async move { app.settle(copy, keep).await }).await
    }

    /// 留下的旧版本，新的在前。
    pub async fn history(&self, id: String) -> Result<Vec<OldVersion>, Trouble> {
        let id = doc_id(&id)?;
        self.core
            .on(|app| async move {
                let kept = app.history(id)?;
                let old = kept.iter().map(|kept| {
                    Ok(OldVersion { at_ms: kept.at_ms, path: kept.path.to_string(), text: app.old_text(kept)? })
                });
                old.collect()
            })
            .await
    }

    // ---- 手写 ----

    pub async fn open_ink(&self, place: String, path: String) -> Result<Arc<InkPaper>, Trouble> {
        let path = rel_path(&path)?;
        let at = place.clone();
        let sketch = self.core.on(|app| async move { app.open_sketch(&at, &path).await }).await?;
        Ok(Arc::new(InkPaper::new(self.core.clone(), place, sketch)))
    }

    /// 被别的软件改得看不全的一张：能读出的笔画抄到一张新纸上接着写，原来那张不动。
    pub async fn copy_ink(&self, place: String, path: String) -> Result<Arc<InkPaper>, Trouble> {
        let path = rel_path(&path)?;
        let at = place.clone();
        let sketch = self.core.on(|app| async move { app.copy_sketch(&at, &path).await }).await?;
        Ok(Arc::new(InkPaper::new(self.core.clone(), place, sketch)))
    }

    /// 一张新纸。写下第一笔、存盘时才有文件。
    pub fn new_ink(&self, place: String, folder: Option<String>, size: InkSize) -> Result<Arc<InkPaper>, Trouble> {
        let folder = folder_path(folder)?;
        let drawing = Drawing::new(size.width, size.height, size.per_inch);
        let sketch = self.core.app.new_sketch(&place, folder.as_ref(), drawing)?;
        Ok(Arc::new(InkPaper::new(self.core.clone(), place, sketch)))
    }
}

/// 正开着的一篇。同一篇在几个窗口里打开，用的是同一份。
#[derive(uniffi::Object)]
pub struct DocDraft {
    core: Core,
    session: Arc<Session>,
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct DraftText {
    pub revision: u64,
    pub text: String,
}

/// 界面要照着改的几处，从后往前排。位置按 UTF-16 算。
#[derive(Debug, Clone, uniffi::Record)]
pub struct DraftChange {
    pub revision: u64,
    pub edits: Vec<TextEdit>,
    /// 改完以后选中哪里，两头一样就是光标。空的就留在原来的字旁边。
    pub select: Option<TextSpan>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct TextSpan {
    pub start: u32,
    pub end: u32,
}

impl From<(u32, u32)> for TextSpan {
    fn from((start, end): (u32, u32)) -> Self {
        Self { start, end }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct TextEdit {
    pub start: u32,
    pub end: u32,
    pub text: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum SaveResult {
    Clean,
    Written,
    /// 磁盘上有别处来的新内容，先 `take_in` 再存。
    TakeInFirst,
}

#[uniffi::export]
impl DocDraft {
    pub fn id(&self) -> String {
        self.session.id().to_string()
    }

    pub fn path(&self) -> String {
        self.session.path().to_string()
    }

    pub fn text(&self) -> DraftText {
        let (revision, text) = self.session.text();
        DraftText { revision, text }
    }

    /// 界面里改了一处，返回新的版本号。对不上时要整篇重取。
    pub fn edit(&self, revision: u64, start: u32, end: u32, text: String) -> Result<u64, Trouble> {
        Ok(self.session.edit(revision, start, end, &text)?)
    }

    /// 按了回车、点了加粗这一类。空的就是没有特别要做的，照系统平常的来。
    pub fn press(&self, revision: u64, key: DraftKey, select: TextSpan) -> Result<Option<DraftChange>, Trouble> {
        let change = self.session.press(revision, &key.into(), (select.start, select.end))?;
        Ok(change.map(DraftChange::from))
    }

    /// 一个编辑视图要一支，照着它给的几行涂。
    pub fn brush(&self) -> Arc<DraftBrush> {
        Arc::new(DraftBrush::new(Arc::clone(&self.session)))
    }

    pub fn can_undo(&self) -> bool {
        self.session.can_undo()
    }

    pub fn can_redo(&self) -> bool {
        self.session.can_redo()
    }

    pub fn undo(&self) -> Option<DraftChange> {
        self.session.undo().map(DraftChange::from)
    }

    pub fn redo(&self) -> Option<DraftChange> {
        self.session.redo().map(DraftChange::from)
    }

    /// 整篇换掉，例如放回旧版本。算一步，能撤销。
    pub fn replace(&self, text: String) -> Option<DraftChange> {
        self.session.replace(&text).map(DraftChange::from)
    }

    /// 把别处的修改并进来。没有新的就是空的。
    pub fn take_in(&self) -> Option<DraftChange> {
        self.session.take_in().map(DraftChange::from)
    }

    pub fn is_dirty(&self) -> bool {
        self.session.is_dirty()
    }

    /// 存好的这一版，原件那边有没有了。
    pub fn is_written_back(&self) -> Result<bool, Trouble> {
        Ok(self.core.app.is_written_back(self.session.id())?)
    }

    pub async fn save(&self) -> Result<SaveResult, Trouble> {
        let session = Arc::clone(&self.session);
        self.core.on(|app| async move { app.save(&session).await }).await.map(SaveResult::from)
    }
}

impl From<Saved> for SaveResult {
    fn from(saved: Saved) -> Self {
        match saved {
            Saved::Clean => Self::Clean,
            Saved::Written => Self::Written,
            Saved::TakeInFirst => Self::TakeInFirst,
        }
    }
}

impl From<markio_app::Change> for DraftChange {
    fn from(change: markio_app::Change) -> Self {
        let edit = |e: markio_app::Replace| TextEdit { start: e.start, end: e.end, text: e.text };
        let edits = change.edits.into_iter().map(edit).collect();
        Self { revision: change.revision, edits, select: change.select.map(TextSpan::from) }
    }
}

impl From<markio_app::Card> for DocCard {
    fn from(card: markio_app::Card) -> Self {
        Self {
            id: card.id.to_string(),
            name: card.name().to_owned(),
            is_copy: card.is_copy(),
            path: card.path.to_string(),
            place: card.place,
            excerpt: card.excerpt,
            modified_ms: card.modified_ms,
            opened_ms: card.opened_ms,
        }
    }
}

impl From<Event> for AppEvent {
    fn from(event: Event) -> Self {
        match event {
            Event::Docs { place } => Self::Docs { place },
            Event::Status { place } => Self::Status { place },
            Event::Synced { place, actions } => {
                Self::Synced { place, count: u32::try_from(actions.len()).unwrap_or(u32::MAX) }
            }
            Event::Incoming { doc } => Self::Incoming { doc: doc.to_string() },
            Event::InkIncoming { place, path } => Self::InkIncoming { place, path: path.to_string() },
        }
    }
}

fn place_info(place: &markio_app::Place, status: Status) -> PlaceInfo {
    PlaceInfo {
        id: place.id.clone(),
        name: place.name.clone(),
        folder: match &place.folder {
            Folder::Ours => None,
            Folder::Chosen(folder) => Some(folder.to_string_lossy().into_owned()),
        },
        origin: PlaceOrigin::from(&place.origin),
        look_only: place.look_only,
        syncing: status.syncing,
        last_ok_ms: status.last_ok_ms,
        trouble: status.trouble.map(Trouble::from),
        stuck: status.stuck.into_iter().map(|(path, reason)| StuckDoc { path: path.to_string(), reason }).collect(),
        held: status
            .held
            .iter()
            .map(|held| HeldDocs {
                missing_here: held.missing_on == markio_app::Side::Local,
                paths: held.paths.iter().map(ToString::to_string).collect(),
                total: u32::try_from(held.total).unwrap_or(u32::MAX),
            })
            .collect(),
    }
}

fn doc_id(id: &str) -> Result<DocId, Trouble> {
    Ok(id.parse()?)
}

fn rel_path(path: &str) -> Result<RelPath, Trouble> {
    Ok(path.parse()?)
}

/// 空的就是最外层。
fn folder_path(folder: Option<String>) -> Result<Option<RelPath>, Trouble> {
    folder.filter(|folder| !folder.is_empty()).map(|folder| rel_path(&folder)).transpose()
}
