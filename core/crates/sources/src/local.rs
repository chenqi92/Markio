//! 本机文件夹。
//!
//! 版本就是内容哈希：先读出来核对，再写临时文件、落盘、替换。删除只进回收站，
//! 没给回收站就不能删。

use std::collections::HashMap;
use std::fs::{self, File, Metadata};
use std::io::{ErrorKind, Read, Write};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock, PoisonError, RwLock};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use async_trait::async_trait;
use bytes::Bytes;
use ignore::gitignore::{Gitignore, GitignoreBuilder};
use markio_base::{Clock, Code, ContentHash, Error, RelPath, Result, SystemClock};

use crate::{Capabilities, Entry, Expect, Listing, ListingBuilder, Object, Receipt, Source, Version, WriteSafety};

/// 用户写排除规则的文件，语法同 `.gitignore`。沿用 1.x 的名字。
pub const IGNORE_FILE: &str = ".markioignore";

const TEMP_PREFIX: &str = ".markio-";
const TEMP_SUFFIX: &str = ".tmp";

/// 刚改过的文件不信任缓存：同一时刻内连改两次，时间和大小可能都不变。
const UNSETTLED: Duration = Duration::from_secs(2);

#[derive(Debug, Clone)]
pub struct LocalOptions {
    /// 回收站放在哪里，通常是应用数据目录。不给就不允许删除。
    pub trash: Option<PathBuf>,
    /// 单个文件的上限，超过的跳过并说明，不会当成已删除。
    pub max_file: u64,
    /// 认出“是不是同一个文件夹”靠它。不给就用路径。
    ///
    /// 应用自己管的文件夹要给：手机上应用更新以后，数据目录的路径会变。
    pub identity: Option<String>,
}

impl Default for LocalOptions {
    fn default() -> Self {
        Self { trash: None, max_file: 512 * 1024 * 1024, identity: None }
    }
}

#[derive(Clone)]
pub struct LocalFolder(Arc<Inner>);

struct Inner {
    root: PathBuf,
    options: LocalOptions,
    rules: RwLock<Gitignore>,
    seen: Mutex<HashMap<RelPath, Seen>>,
    folds_case: OnceLock<bool>,
    clock: Box<dyn Clock>,
}

/// 上次算哈希时文件的样子。都没变就不用重读。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct Stamp {
    size: u64,
    modified: Option<SystemTime>,
    changed: (i64, i64),
    file: u64,
}

#[derive(Debug, Clone, Copy)]
struct Seen {
    stamp: Stamp,
    hash: ContentHash,
    settled: bool,
}

impl Stamp {
    fn of(meta: &Metadata) -> Self {
        #[cfg(unix)]
        let (changed, file) = {
            use std::os::unix::fs::MetadataExt;
            ((meta.ctime(), meta.ctime_nsec()), meta.ino())
        };
        #[cfg(not(unix))]
        let (changed, file) = ((0, 0), 0);
        Self { size: meta.len(), modified: meta.modified().ok(), changed, file }
    }

    fn modified_ms(&self) -> Option<i64> {
        let since = self.modified?.duration_since(UNIX_EPOCH).ok()?;
        i64::try_from(since.as_millis()).ok()
    }
}

impl LocalFolder {
    pub fn open(root: impl Into<PathBuf>, options: LocalOptions) -> Result<Self> {
        Self::open_with_clock(root, options, Box::new(SystemClock))
    }

    pub fn open_with_clock(root: impl Into<PathBuf>, options: LocalOptions, clock: Box<dyn Clock>) -> Result<Self> {
        let root = root.into();
        let folder = Self(Arc::new(Inner {
            root,
            options,
            rules: RwLock::new(Gitignore::empty()),
            seen: Mutex::default(),
            folds_case: OnceLock::new(),
            clock,
        }));
        folder.0.check_root()?;
        folder.0.reload_rules();
        Ok(folder)
    }

    pub fn root(&self) -> &Path {
        &self.0.root
    }

    async fn blocking<T: Send + 'static>(&self, work: impl FnOnce(&Inner) -> Result<T> + Send + 'static) -> Result<T> {
        let inner = Arc::clone(&self.0);
        match tokio::task::spawn_blocking(move || work(&inner)).await {
            Ok(result) => result,
            Err(e) => Err(Error::internal(format!("后台任务中断：{e}"))),
        }
    }
}

fn fail_in(out: &mut ListingBuilder, folder: Option<&RelPath>, error: Error) {
    match folder {
        Some(folder) => out.fail_at(folder.clone(), error),
        None => out.fail("/", error),
    }
}

#[async_trait]
impl Source for LocalFolder {
    fn fingerprint(&self) -> String {
        match &self.0.options.identity {
            Some(id) => format!("local:{id}"),
            None => format!("local:{}", self.0.root.display()),
        }
    }

    fn in_scope(&self, path: &RelPath) -> bool {
        self.0.in_scope(path, false)
    }

    async fn capabilities(&self) -> Result<Capabilities> {
        let folds_case = self.blocking(Inner::folds_case).await?;
        Ok(Capabilities {
            write: WriteSafety::CompareThenWrite,
            torn_writes: false,
            rename: true,
            trash: self.0.options.trash.is_some(),
            max_file: Some(self.0.options.max_file),
            folds_case,
        })
    }

    async fn list(&self) -> Result<Listing> {
        self.blocking(Inner::scan).await
    }

    async fn read(&self, path: &RelPath) -> Result<Object> {
        let path = path.clone();
        self.blocking(move |inner| inner.read(&path)).await
    }

    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        let path = path.clone();
        let expect = match expect {
            Expect::Absent => None,
            Expect::Version(v) => Some(v.clone()),
        };
        self.blocking(move |inner| inner.write(&path, &bytes, expect.as_ref())).await
    }

    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        let (path, expect) = (path.clone(), expect.clone());
        self.blocking(move |inner| inner.remove(&path, &expect)).await
    }

    async fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        let (from, to, expect) = (from.clone(), to.clone(), expect.clone());
        self.blocking(move |inner| inner.rename(&from, &to, &expect)).await
    }
}

impl Inner {
    /// 根目录不见了，多半是外接盘没插、网络盘没挂上。绝不能当成“一篇都没有”。
    fn check_root(&self) -> Result<()> {
        match fs::metadata(&self.root) {
            Ok(meta) if meta.is_dir() => Ok(()),
            Ok(_) => Err(Error::invalid("这个位置不是文件夹")),
            Err(e) if e.kind() == ErrorKind::NotFound => Err(Error::offline("文件夹现在打不开，可能是磁盘没有接上")),
            Err(e) => Err(e.into()),
        }
    }

    /// 这块盘分不分大小写，只有试过才知道：同一台机器的不同盘可以不一样。
    fn folds_case(&self) -> Result<bool> {
        if let Some(known) = self.folds_case.get() {
            return Ok(*known);
        }
        self.check_root()?;
        let probe = tempfile::Builder::new().prefix(".markio-Case-").tempfile_in(&self.root)?;
        let name = probe.path().file_name().and_then(|n| n.to_str()).unwrap_or_default().to_lowercase();
        let folds = fs::symlink_metadata(self.root.join(name)).is_ok();
        Ok(*self.folds_case.get_or_init(|| folds))
    }

    fn reload_rules(&self) {
        let file = self.root.join(IGNORE_FILE);
        let mut builder = GitignoreBuilder::new(&self.root);
        if file.is_file()
            && let Some(e) = builder.add(&file)
        {
            tracing::warn!("排除规则有一行看不懂，已忽略：{e}");
        }
        if let Ok(rules) = builder.build() {
            *self.rules.write().unwrap_or_else(PoisonError::into_inner) = rules;
        }
    }

    /// 以点开头的一律不管，只留 `.markioignore`，好让几台设备用同一份规则。
    fn in_scope(&self, path: &RelPath, is_dir: bool) -> bool {
        if path.as_str() == IGNORE_FILE {
            return true;
        }
        if path.segments().any(is_noise) {
            return false;
        }
        let rules = self.rules.read().unwrap_or_else(PoisonError::into_inner);
        !rules.matched_path_or_any_parents(path.as_str(), is_dir).is_ignore()
    }

    fn seen(&self) -> MutexGuard<'_, HashMap<RelPath, Seen>> {
        self.seen.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn scan(&self) -> Result<Listing> {
        self.check_root()?;
        self.reload_rules();
        let mut out = ListingBuilder::new();
        let mut fresh = HashMap::new();
        let mut folders: Vec<Option<RelPath>> = vec![None];
        while let Some(folder) = folders.pop() {
            let dir = folder.as_ref().map_or_else(|| self.root.clone(), |f| self.root.join(f.as_str()));
            let reader = match fs::read_dir(&dir) {
                Ok(reader) => reader,
                Err(e) => {
                    fail_in(&mut out, folder.as_ref(), e.into());
                    continue;
                }
            };
            for item in reader {
                match item {
                    Ok(item) => self.scan_item(folder.as_ref(), &item, &mut out, &mut fresh, &mut folders),
                    Err(e) => fail_in(&mut out, folder.as_ref(), e.into()),
                }
            }
        }
        *self.seen() = fresh;
        // 扫到一半磁盘被拔掉时，前面读到的也不能算数。
        self.check_root()?;
        Ok(out.finish())
    }

    fn scan_item(
        &self,
        folder: Option<&RelPath>,
        item: &fs::DirEntry,
        out: &mut ListingBuilder,
        fresh: &mut HashMap<RelPath, Seen>,
        folders: &mut Vec<Option<RelPath>>,
    ) {
        let raw = item.file_name();
        let prefix = folder.map(|f| format!("{f}/")).unwrap_or_default();
        let Some(name) = raw.to_str() else {
            out.skip(format!("{prefix}{}", raw.to_string_lossy()), "文件名不是合法的文字");
            return;
        };
        if is_noise(name) && !(folder.is_none() && name == IGNORE_FILE) {
            return;
        }
        let full = format!("{prefix}{name}");
        let path = match RelPath::parse(&full) {
            Ok(path) => path,
            Err(e) => return out.skip(full, e.message()),
        };
        let kind = match item.file_type() {
            Ok(kind) => kind,
            Err(e) => return out.fail_at(path, e.into()),
        };
        if !self.in_scope(&path, kind.is_dir()) {
            return;
        }
        if kind.is_symlink() {
            return out.skip(full, "是指向别处的链接");
        }
        if kind.is_dir() {
            return folders.push(Some(path));
        }
        if !kind.is_file() {
            return out.skip(full, "不是普通文件");
        }
        match self.fingerprint_file(&path) {
            Ok(Some(seen)) => {
                fresh.insert(path.clone(), seen);
                out.push(Entry {
                    path,
                    size: seen.stamp.size,
                    modified_ms: seen.stamp.modified_ms(),
                    version: Version::Strong(seen.hash.to_string()),
                    id: None,
                    hash: Some(seen.hash),
                });
            }
            Ok(None) => out.skip(full, "文件太大"),
            Err(e) => out.fail_at(path, e),
        }
    }

    /// 取文件的哈希，没变过就用上次的。太大的返回 `None`。
    fn fingerprint_file(&self, path: &RelPath) -> Result<Option<Seen>> {
        let full = self.root.join(path.as_str());
        let stamp = Stamp::of(&fs::symlink_metadata(&full)?);
        if stamp.size > self.options.max_file {
            return Ok(None);
        }
        if let Some(seen) = self.seen().get(path)
            && seen.settled
            && seen.stamp == stamp
        {
            return Ok(Some(*seen));
        }
        let (_, seen) = self.load(&full, false)?;
        Ok(Some(seen))
    }

    /// 读文件并算哈希。读的过程中文件变了就重来，免得读到半新半旧的内容。
    fn load(&self, full: &Path, keep: bool) -> Result<(Vec<u8>, Seen)> {
        for _ in 0..5 {
            let mut file = File::open(full)?;
            let before = Stamp::of(&file.metadata()?);
            let mut hasher = blake3::Hasher::new();
            let mut bytes = Vec::with_capacity(if keep { usize::try_from(before.size).unwrap_or(0) } else { 0 });
            let mut chunk = vec![0; 64 * 1024];
            loop {
                let n = file.read(&mut chunk)?;
                if n == 0 {
                    break;
                }
                hasher.update(&chunk[..n]);
                if keep {
                    bytes.extend_from_slice(&chunk[..n]);
                }
            }
            let after = Stamp::of(&fs::metadata(full)?);
            if before == after {
                let hash = hasher.finalize().to_hex().parse()?;
                return Ok((bytes, Seen { stamp: after, hash, settled: self.is_settled(&after) }));
            }
        }
        Err(Error::new(Code::Io, "文件正在被别的程序写，稍后再试"))
    }

    fn is_settled(&self, stamp: &Stamp) -> bool {
        let now = UNIX_EPOCH + Duration::from_millis(u64::try_from(self.clock.now_ms()).unwrap_or(0));
        stamp.modified.is_some_and(|at| now.duration_since(at).is_ok_and(|age| age > UNSETTLED))
    }

    /// 拼出磁盘上的位置，并确认中间没有借道链接跑到外面去。
    fn resolve(&self, path: &RelPath) -> Result<PathBuf> {
        self.check_root()?;
        let mut at = self.root.clone();
        let mut segments = path.segments().peekable();
        while let Some(segment) = segments.next() {
            at.push(segment);
            if segments.peek().is_some() {
                match fs::symlink_metadata(&at) {
                    Ok(meta) if meta.is_dir() => {}
                    Ok(_) => return Err(Error::conflict(format!("{path} 的上级不是文件夹"))),
                    Err(e) if e.kind() == ErrorKind::NotFound => {}
                    Err(e) => return Err(e.into()),
                }
            }
        }
        Ok(at)
    }

    /// 现在那里有什么。链接和文件夹不算文件，报冲突。
    fn current(&self, full: &Path) -> Result<Option<(Vec<u8>, Seen)>> {
        match fs::symlink_metadata(full) {
            Ok(meta) if meta.is_file() => self.load(full, true).map(Some),
            Ok(_) => Err(Error::conflict("那个位置已经有别的东西")),
            Err(e) if e.kind() == ErrorKind::NotFound => Ok(None),
            Err(e) => Err(e.into()),
        }
    }

    fn expect_current(&self, full: &Path, path: &RelPath, expect: &Version) -> Result<(Vec<u8>, Seen)> {
        let Some((bytes, seen)) = self.current(full)? else {
            return Err(Error::not_found(format!("{path} 不在了")));
        };
        if seen.hash.to_string() != expect.token() {
            return Err(Error::conflict(format!("{path} 在这期间被改过")));
        }
        Ok((bytes, seen))
    }

    fn read(&self, path: &RelPath) -> Result<Object> {
        let full = self.resolve(path)?;
        let (bytes, seen) = self.current(&full)?.ok_or_else(|| Error::not_found(format!("{path} 不在了")))?;
        Ok(Object {
            bytes: bytes.into(),
            version: Version::Strong(seen.hash.to_string()),
            modified_ms: seen.stamp.modified_ms(),
            id: None,
        })
    }

    fn write(&self, path: &RelPath, bytes: &[u8], expect: Option<&Version>) -> Result<Receipt> {
        let full = self.resolve(path)?;
        let before = match expect {
            Some(version) => Some(self.expect_current(&full, path, version)?.1),
            None if fs::symlink_metadata(&full).is_ok() => {
                return Err(Error::conflict(format!("{path} 已经存在")));
            }
            None => None,
        };
        let folder = full.parent().unwrap_or(&self.root);
        fs::create_dir_all(folder)?;
        let mut temp = tempfile::Builder::new().prefix(TEMP_PREFIX).suffix(TEMP_SUFFIX).tempfile_in(folder)?;
        temp.write_all(bytes)?;
        let mode = match before {
            Some(_) => fs::metadata(&full)?.permissions(),
            None => default_permissions(temp.as_file())?,
        };
        temp.as_file().set_permissions(mode)?;
        temp.as_file().sync_all()?;
        if let Some(seen) = before {
            // 写临时文件的这段时间里别的程序可能又存了一次。
            if Stamp::of(&fs::symlink_metadata(&full)?) != seen.stamp {
                return Err(Error::conflict(format!("{path} 在这期间被改过")));
            }
            temp.persist(&full).map_err(|e| Error::from(e.error))?;
        } else {
            temp.persist_noclobber(&full).map_err(|e| Error::from(e.error).context(path))?;
        }
        sync_folder(folder);
        self.receipt(&full, path, ContentHash::of(bytes))
    }

    fn receipt(&self, full: &Path, path: &RelPath, hash: ContentHash) -> Result<Receipt> {
        let stamp = Stamp::of(&fs::symlink_metadata(full)?);
        self.seen().insert(path.clone(), Seen { stamp, hash, settled: false });
        Ok(Receipt { version: Version::Strong(hash.to_string()), modified_ms: stamp.modified_ms(), id: None })
    }

    fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        let Some(trash) = &self.options.trash else {
            return Err(Error::unsupported("没有设置回收站，不能删除"));
        };
        let full = self.resolve(path)?;
        let (bytes, seen) = self.expect_current(&full, path, expect)?;
        let slot = self.trash_slot(trash, path)?;
        // 回收站和文档可能不在同一块盘上，所以总是写一份新的，核对无误再删原件。
        let folder = slot.parent().unwrap_or(trash);
        fs::create_dir_all(folder)?;
        let mut copy = File::create_new(&slot)?;
        copy.write_all(&bytes)?;
        copy.sync_all()?;
        if Stamp::of(&fs::symlink_metadata(&full)?) != seen.stamp {
            return Err(Error::conflict(format!("{path} 在这期间被改过")));
        }
        fs::remove_file(&full)?;
        self.seen().remove(path);
        self.prune_empty(&full);
        Ok(())
    }

    /// 回收站里按时间分格，原来的文件夹结构保留，方便手工找回。
    fn trash_slot(&self, trash: &Path, path: &RelPath) -> Result<PathBuf> {
        let at = self.clock.now_ms();
        for n in 0..1000 {
            let slot = trash.join(format!("{at}-{n}")).join(path.as_str());
            if fs::symlink_metadata(&slot).is_err() {
                return Ok(slot);
            }
        }
        Err(Error::internal("回收站里同一时刻的文件太多"))
    }

    fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        let (old, new) = (self.resolve(from)?, self.resolve(to)?);
        let (_, seen) = self.expect_current(&old, from, expect)?;
        // 只改大小写或重音写法时，新名字在不区分大小写的盘上“已经存在”，其实就是它自己。
        let same_file = from.folded_key() == to.folded_key()
            && fs::symlink_metadata(&new).is_ok_and(|meta| Stamp::of(&meta) == seen.stamp);
        if !same_file && fs::symlink_metadata(&new).is_ok() {
            return Err(Error::conflict(format!("{to} 已经存在")));
        }
        let folder = new.parent().unwrap_or(&self.root);
        fs::create_dir_all(folder)?;
        if same_file {
            fs::rename(&old, &new)?;
        } else {
            move_without_replacing(&old, &new).map_err(|e| e.context(to))?;
        }
        sync_folder(folder);
        self.seen().remove(from);
        self.prune_empty(&old);
        self.receipt(&new, to, seen.hash)
    }

    /// 文件搬走以后，把因此变空的上级文件夹收掉，到根为止。
    fn prune_empty(&self, gone: &Path) {
        let mut at = gone.parent();
        while let Some(folder) = at {
            if folder == self.root || !folder.starts_with(&self.root) || fs::remove_dir(folder).is_err() {
                break;
            }
            at = folder.parent();
        }
    }
}

/// 系统和别的软件留下的零碎，既不同步也不提示。
fn is_noise(name: &str) -> bool {
    name.starts_with('.')
        || name.starts_with("~$")
        || matches!(name.to_ascii_lowercase().as_str(), "thumbs.db" | "desktop.ini" | "@eadir" | "#recycle")
}

/// 普通的改名会悄悄盖掉目标。先建硬链接再删旧名，目标已存在时会失败。
/// 不支持硬链接的盘（多见于 U 盘）退回到先看一眼再改名。
fn move_without_replacing(old: &Path, new: &Path) -> Result<()> {
    match fs::hard_link(old, new) {
        Ok(()) => Ok(fs::remove_file(old)?),
        Err(e) if e.kind() == ErrorKind::AlreadyExists => Err(e.into()),
        Err(_) if fs::symlink_metadata(new).is_ok() => Err(Error::conflict("已经存在")),
        Err(_) => Ok(fs::rename(old, new)?),
    }
}

/// 临时文件默认只有自己能读。新文件要和用户平时新建的一样，否则别的程序打不开。
#[cfg(unix)]
fn default_permissions(_: &File) -> Result<fs::Permissions> {
    use std::os::unix::fs::PermissionsExt;
    Ok(fs::Permissions::from_mode(0o644))
}

#[cfg(not(unix))]
fn default_permissions(file: &File) -> Result<fs::Permissions> {
    Ok(file.metadata()?.permissions())
}

/// 替换以后把文件夹也落盘，否则断电后可能回到旧文件。有的文件系统不支持，不算错。
fn sync_folder(folder: &Path) {
    #[cfg(unix)]
    if let Ok(dir) = File::open(folder) {
        let _ = dir.sync_all();
    }
    #[cfg(not(unix))]
    let _ = folder;
}
