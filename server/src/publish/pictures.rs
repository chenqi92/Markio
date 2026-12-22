//! 用到的图片和附件：读出来，去掉不该公开的，看过的记着。

use std::collections::HashMap;
use std::sync::{Arc, Mutex, PoisonError};

use bytes::Bytes;
use markio_base::{Code, ContentHash, RelPath, Result};

use super::clean::clean;
use super::in_background;
use crate::library::{Change, Library};
use crate::link::{File, FileKind};

/// 单个文件最多这么大。访客多半在手机上看，再大就打不开了。
const LARGEST: usize = 20 * 1024 * 1024;
/// 一篇里的图片和附件加起来最多这么大，按库里的原件算。
pub(super) const ALL: u64 = 60 * 1024 * 1024;
/// 记着的太多就全忘掉，从头再来。平常远远到不了。
const REMEMBERED: usize = 10_000;

/// 正文里用到的一个文件。
#[derive(Debug, Clone)]
pub(super) struct Attached {
    pub path: RelPath,
    /// 库里的是哪一版。
    pub original: ContentHash,
    pub size: u64,
    pub kind: FileKind,
    /// 公开出去的是哪个，或者为什么不能公开。
    pub outcome: Outcome,
    /// 公开出去的内容。只看能不能公开的时候不带。
    pub body: Option<Bytes>,
}

type Outcome = Result<Cleaned, String>;

#[derive(Debug, Clone, PartialEq, Eq)]
pub(super) struct Cleaned {
    pub file: File,
    pub size: u64,
}

impl Attached {
    /// 不知道里面是什么，就不能公开。编号先用记录里的，读得出来以后才好比较换了没有。
    pub fn unread(known: &Change, kind: FileKind) -> Self {
        let original = known.hash.unwrap_or_else(|| ContentHash::of(b""));
        let outcome = Err("现在读不出来，过一会儿再看".to_owned());
        Self { path: known.path.clone(), original, size: known.size, kind, outcome, body: None }
    }
}

/// 清单里几百篇文章的图片，每次都重新读一遍太慢，所以记着哪份内容能不能公开。
#[derive(Clone, Default)]
pub(super) struct Pictures(Arc<Mutex<HashMap<(ContentHash, FileKind), Outcome>>>);

impl Pictures {
    /// 记录里的这个文件能不能公开。刚刚被删掉的是 `None`。
    ///
    /// `whole` 是连内容一起要，那就一定重新去磁盘上读，不信记录。
    pub async fn look(
        &self,
        library: &Library,
        known: &Change,
        kind: FileKind,
        whole: bool,
    ) -> Result<Option<Attached>> {
        let attached =
            |original, size, outcome, body| Attached { path: known.path.clone(), original, size, kind, outcome, body };
        if let Some(original) = known.hash.filter(|_| !whole)
            && let Some(outcome) = self.recall(original, kind)
        {
            return Ok(Some(attached(original, known.size, outcome, None)));
        }
        if let Some(original) = known.hash
            && usize::try_from(known.size).map_or(true, |size| size > LARGEST)
        {
            return Ok(Some(attached(original, known.size, Err(too_big()), None)));
        }
        let (change, bytes) = match library.read(&known.path).await {
            Ok(read) => read,
            Err(e) if e.is(Code::NotFound) => return Ok(None),
            Err(e) => return Err(e),
        };
        let original = change.hash.unwrap_or_else(|| ContentHash::of(&bytes));
        let (outcome, body) = in_background(move || Ok(judge(kind, bytes))).await?;
        self.remember(original, kind, outcome.clone());
        Ok(Some(attached(original, change.size, outcome, body.filter(|_| whole))))
    }

    fn recall(&self, original: ContentHash, kind: FileKind) -> Option<Outcome> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner).get(&(original, kind)).cloned()
    }

    fn remember(&self, original: ContentHash, kind: FileKind, outcome: Outcome) {
        let mut known = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        if known.len() >= REMEMBERED {
            known.clear();
        }
        known.insert((original, kind), outcome);
    }
}

fn judge(kind: FileKind, bytes: Bytes) -> (Outcome, Option<Bytes>) {
    if bytes.len() > LARGEST {
        return (Err(too_big()), None);
    }
    match clean(kind, &bytes) {
        Ok(cleaned) => {
            let body = match cleaned {
                std::borrow::Cow::Borrowed(_) => bytes.clone(),
                std::borrow::Cow::Owned(cleaned) => cleaned.into(),
            };
            let file = File { hash: ContentHash::of(&body), kind };
            (Ok(Cleaned { file, size: u64::try_from(body.len()).unwrap_or(u64::MAX) }), Some(body))
        }
        Err(e) => (Err(e.message().to_owned()), None),
    }
}

fn too_big() -> String {
    format!("超过 {} MB，太大了", LARGEST / 1024 / 1024)
}
