//! 正在写的一块手写。每一笔都马上能存，两台设备同时写也合得到一起。

use std::sync::{Mutex, MutexGuard, PoisonError};

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use markio_ink::{Drawing, Paper, Step};
use markio_sources::local::LocalFolder;
use markio_sources::{Expect, Source, Version};

use crate::session::Saved;

pub struct Sketch {
    local: LocalFolder,
    path: RelPath,
    now: Mutex<Now>,
    saving: tokio::sync::Mutex<()>,
}

struct Now {
    paper: Paper,
    /// 磁盘上的那一份。还没存过就是空的。
    disk: Option<Disk>,
    incoming: Option<Disk>,
}

#[derive(Clone)]
struct Disk {
    version: Version,
    drawing: Drawing,
}

impl Sketch {
    /// 一张新纸。第一次存盘时才有文件。
    pub(crate) fn blank(local: LocalFolder, path: RelPath, drawing: Drawing) -> Self {
        let now = Now { paper: Paper::new(drawing), disk: None, incoming: None };
        Self { local, path, now: Mutex::new(now), saving: tokio::sync::Mutex::new(()) }
    }

    pub(crate) async fn open(local: LocalFolder, path: RelPath) -> Result<Self> {
        let object = local.read(&path).await?;
        let drawing = Drawing::from_svg(&object.bytes)?;
        let mut sketch = Self::blank(local, path, drawing.clone());
        let now = sketch.now.get_mut().unwrap_or_else(PoisonError::into_inner);
        now.disk = Some(Disk { version: object.version, drawing });
        Ok(sketch)
    }

    fn now(&self) -> MutexGuard<'_, Now> {
        self.now.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn path(&self) -> &RelPath {
        &self.path
    }

    /// 在纸上写、擦、撤销。
    pub fn with<T>(&self, work: impl FnOnce(&mut Paper) -> T) -> T {
        work(&mut self.now().paper)
    }

    pub fn is_dirty(&self) -> bool {
        let now = self.now();
        now.disk.as_ref().map_or(!now.paper.drawing().strokes.is_empty(), |disk| disk.drawing != *now.paper.drawing())
    }

    /// 把别处刚写的几笔并进来。没有新的就是 `None`。
    pub fn take_in(&self) -> Option<Step> {
        let mut now = self.now();
        let theirs = now.incoming.take()?;
        let base = now.disk.as_ref().map_or_else(|| theirs.drawing.untouched(), |disk| disk.drawing.clone());
        let step = now.paper.absorb(&base, &theirs.drawing)?;
        now.disk = Some(theirs);
        Some(step).filter(|step| !step.is_empty())
    }

    /// 看看磁盘上那份是不是被别处改过。换成了另一张纸、被别的软件改得看不懂了，都算出错：
    /// 照着它合并，手里的笔画会跟着少掉。
    pub(crate) async fn look(&self) -> Result<bool> {
        let object = match self.local.read(&self.path).await {
            Ok(object) => object,
            Err(e) if e.is(Code::NotFound) => return Ok(false),
            Err(e) => return Err(e),
        };
        if self.now().disk.as_ref().is_some_and(|disk| disk.version == object.version) {
            return Ok(false);
        }
        let drawing = Drawing::from_svg(&object.bytes)?;
        let mut now = self.now();
        if drawing.sheet != now.paper.drawing().sheet {
            return Err(Error::conflict("那个位置上换成了另一张纸"));
        }
        now.incoming = Some(Disk { version: object.version, drawing });
        Ok(true)
    }

    pub async fn save(&self) -> Result<Saved> {
        let _one_at_a_time = self.saving.lock().await;
        if self.now().incoming.is_some() {
            return Ok(Saved::TakeInFirst);
        }
        if !self.is_dirty() {
            return Ok(Saved::Clean);
        }
        let (drawing, version) = {
            let now = self.now();
            (now.paper.drawing().clone(), now.disk.as_ref().map(|disk| disk.version.clone()))
        };
        let bytes = Bytes::from(drawing.to_svg()?);
        let expect = version.as_ref().map_or(Expect::Absent, Expect::Version);
        let written = match self.local.write(&self.path, bytes.clone(), expect).await {
            // 写到一半被删了，留下手里这份。
            Err(e) if e.is(Code::NotFound) => self.local.write(&self.path, bytes, Expect::Absent).await,
            other => other,
        };
        match written {
            Ok(receipt) => {
                self.now().disk = Some(Disk { version: receipt.version, drawing });
                Ok(Saved::Written)
            }
            Err(e) if e.is(Code::Conflict) => match self.look().await {
                Ok(true) => Ok(Saved::TakeInFirst),
                // 那个位置上是别的东西，不去盖它，自己另存一份。
                _ => self.save_aside(drawing).await,
            },
            Err(e) => Err(e),
        }
    }

    async fn save_aside(&self, drawing: Drawing) -> Result<Saved> {
        let bytes = Bytes::from(drawing.to_svg()?);
        let copy = markio_sync::conflict_copy(&self.path, "这台设备", ContentHash::of(&bytes))?;
        match self.local.write(&copy, bytes, Expect::Absent).await {
            Ok(_) => Err(Error::conflict(format!("{} 是别的程序写的，你写的存在了 {copy}", self.path))),
            Err(e) if e.is(Code::Conflict) => Err(Error::conflict(format!("{} 是别的程序写的", self.path))),
            Err(e) => Err(e),
        }
    }
}
