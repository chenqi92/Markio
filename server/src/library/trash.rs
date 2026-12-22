//! 覆盖之前，把历史里留不下的旧内容另存一份，图片、PDF 都是这种。
//!
//! 删除已经由 `markio-sources` 放进同一个回收站，这里照它的样子摆：`时间-序号/原来的
//! 路径`，方便手工找回。

use std::fs::{self, File};
use std::io::{self, ErrorKind, Write};
use std::path::{Path, PathBuf};

use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use markio_sources::{Expect, Receipt, Source, Version};

use super::{Library, text_only};

pub(super) struct Trash(PathBuf);

/// 回收站里专门为这一份新建的一格。
pub(super) struct Slot(PathBuf);

impl Trash {
    pub fn new(folder: PathBuf) -> Self {
        Self(folder)
    }

    /// 存一份，确实落到盘上才算成功。
    pub async fn keep(&self, path: &RelPath, bytes: Bytes, now_ms: i64) -> Result<Slot> {
        let (trash, inner) = (self.0.clone(), path.clone());
        let kept = tokio::task::spawn_blocking(move || keep(&trash, &inner, &bytes, now_ms)).await;
        // 不照搬原来的错误码：盘不让写，不等于这个人没有权限。
        kept.unwrap_or_else(|e| Err(io::Error::other(e)))
            .map_err(|e| Error::new(Code::Io, format!("旧的 {path} 放不进回收站，没有覆盖：{e}")))
    }
}

impl Slot {
    /// 用不上了，拿走。拿不走也不要紧，只是多占一点地方。
    pub async fn discard(self) {
        let gone = tokio::task::spawn_blocking(move || fs::remove_dir_all(&self.0)).await;
        if !matches!(gone, Ok(Ok(()))) {
            tracing::warn!("回收站里多出来的一份没能拿走");
        }
    }
}

impl Library {
    /// 用新的换掉旧的。历史里留不下的旧内容先放进回收站，放不进去就不换。
    pub(super) async fn replace(
        &self,
        path: &RelPath,
        version: ContentHash,
        old: Bytes,
        new: Bytes,
    ) -> Result<Receipt> {
        let spare = match text_only(&old) {
            Some(_) => None,
            None => Some(self.trash.keep(path, old, self.clock.now_ms()).await?),
        };
        let done = self.folder.write(path, new, Expect::Version(&Version::Strong(version.to_string()))).await;
        if done.is_err()
            && let Some(spare) = spare
            && self.folder.read(path).await.is_ok_and(|now| ContentHash::of(&now.bytes) == version)
        {
            // 没换成，旧的好好地在原处。客户端会反复重试，每次都多留一份会把盘占满。只要有一点
            // 说不准，就都留着。
            spare.discard().await;
        }
        done
    }
}

fn keep(trash: &Path, path: &RelPath, bytes: &[u8], now_ms: i64) -> io::Result<Slot> {
    fs::create_dir_all(trash)?;
    let slot = new_slot(trash, now_ms)?;
    match fill(trash, &slot.join(path.as_str()), bytes) {
        Ok(()) => Ok(Slot(slot)),
        Err(e) => {
            // 只写了一半的没有用，留着还占地方。
            let _ = fs::remove_dir_all(&slot);
            Err(e)
        }
    }
}

/// 一定是新建的，里面不会有别的东西，拿走的时候不会误伤。
fn new_slot(trash: &Path, now_ms: i64) -> io::Result<PathBuf> {
    for n in 0..1000 {
        let slot = trash.join(format!("{now_ms}-{n}"));
        match fs::create_dir(&slot) {
            Ok(()) => return Ok(slot),
            Err(e) if e.kind() == ErrorKind::AlreadyExists => {}
            Err(e) => return Err(e),
        }
    }
    Err(io::Error::other("同一时刻的文件太多"))
}

fn fill(trash: &Path, place: &Path, bytes: &[u8]) -> io::Result<()> {
    let folder = place.parent().unwrap_or(trash);
    fs::create_dir_all(folder)?;
    let mut copy = File::create_new(place)?;
    copy.write_all(bytes)?;
    copy.sync_all()?;
    // 名字记在文件夹里，也要落盘，不然断电以后内容在、却找不到。有的盘不支持，那就尽力而为。
    #[cfg(unix)]
    for folder in folder.ancestors().take_while(|f| f.starts_with(trash)) {
        let _ = File::open(folder).and_then(|f| f.sync_all());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{Config, Inside};

    #[test]
    fn 同一时刻的两份各占一格_放不下的不留半份() {
        let dir = tempfile::tempdir().unwrap();
        let trash = dir.path().join("trash");
        let path = "图/封面.png".parse().unwrap();
        keep(&trash, &path, b"1", 7).unwrap();
        keep(&trash, &path, b"2", 7).unwrap();
        assert_eq!(fs::read(trash.join("7-0/图/封面.png")).unwrap(), b"1");
        assert_eq!(fs::read(trash.join("7-1/图/封面.png")).unwrap(), b"2");

        // 原来的路径已经长到顶，前面再接上回收站的位置，系统就不认了。
        let long = vec!["a".repeat(255); 16].join("/").parse().unwrap();
        assert!(keep(&trash, &long, b"3", 8).is_err());
        assert_eq!(fs::read_dir(&trash).unwrap().count(), 2);
    }

    #[tokio::test]
    async fn 说不准旧的还在不在_就都留着() {
        let dir = tempfile::tempdir().unwrap();
        let (data, folder) = (dir.path().join("数据"), dir.path().join("资料"));
        let inside = Inside::open(Config::new(&data)).await.unwrap();
        let id = inside.libraries.add("资料", &folder, None).await.unwrap().id;
        let library = &inside.libraries.all()[0];
        let picture = |n: u8| Bytes::from(vec![0xff, n]);

        // 存好旧的、还没换上新的，别的程序正好往那里写了另一份。
        fs::write(folder.join("封面.png"), picture(2)).unwrap();
        let path = "封面.png".parse().unwrap();
        let done = library.replace(&path, ContentHash::of(&picture(1)), picture(1), picture(3)).await;
        assert_eq!(done.unwrap_err().code(), Code::Conflict);
        assert_eq!(fs::read(folder.join("封面.png")).unwrap(), picture(2), "不能盖掉别人刚写的");
        let slot = fs::read_dir(data.join("trash").join(id)).unwrap().next().unwrap().unwrap().path();
        assert_eq!(fs::read(slot.join("封面.png")).unwrap(), picture(1), "旧的只剩这一份了");
    }
}
