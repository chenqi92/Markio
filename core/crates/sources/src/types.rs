use async_trait::async_trait;
use bytes::Bytes;
use markio_base::{Code, ContentHash, Error, RelPath, Result};
use serde::{Deserialize, Serialize};

use crate::Listing;

/// 某个文件在来源那边的版本标记，对引擎来说是不透明的。
///
/// `Weak` 只能用来发现变化，不能保证内容相同，例如弱 ETag，或者修改时间加大小。
#[derive(Debug, Clone, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Version {
    Strong(String),
    Weak(String),
}

impl Version {
    pub fn token(&self) -> &str {
        match self {
            Version::Strong(t) | Version::Weak(t) => t,
        }
    }

    pub fn is_strong(&self) -> bool {
        matches!(self, Version::Strong(_))
    }
}

/// 列目录时看到的一个文件。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Entry {
    pub path: RelPath,
    pub size: u64,
    pub modified_ms: Option<i64>,
    pub version: Version,
    /// 来源自带的稳定编号，改名后不变。没有就是 `None`。
    pub id: Option<String>,
    /// 来源能直接给出内容哈希时填上，可以省掉一次下载。
    pub hash: Option<ContentHash>,
}

/// 读到的内容，以及它对应的那一版。
#[derive(Debug, Clone)]
pub struct Object {
    pub bytes: Bytes,
    pub version: Version,
    pub modified_ms: Option<i64>,
    pub id: Option<String>,
}

/// 写成功以后的回执。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Receipt {
    pub version: Version,
    pub modified_ms: Option<i64>,
    pub id: Option<String>,
}

/// 写的前提。对不上时来源必须报 `Conflict`，并且什么都不改。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Expect<'a> {
    /// 那里还没有东西。
    Absent,
    /// 那里正是这一版。
    Version(&'a Version),
}

/// 写回有多可靠。界面照这个告诉用户，引擎照这个决定要不要默认写回。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum WriteSafety {
    /// 不能写。
    ReadOnly,
    /// 只能先看一眼再写，中间有很短的空档可能被别人插进来。
    CompareThenWrite,
    /// 由对方在同一步里核对版本并写入。
    Atomic,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Capabilities {
    pub write: WriteSafety,
    /// 上传断在半路时，那里会留下前半截。先写到一旁、收全了再换上去的不会。
    ///
    /// 说“会”的来源，少了后半篇的先当成没传完，不当成有人删掉。说“不会”就照实当成删掉的。
    pub torn_writes: bool,
    /// 能直接改名，而不是复制再删。
    pub rename: bool,
    /// 删掉的东西对方会先放进回收站。
    pub trash: bool,
    /// 单个文件的大小上限。
    pub max_file: Option<u64>,
    /// 只差大小写的两个名字在这里算同一个，不能同时存在。
    pub folds_case: bool,
}

#[async_trait]
pub trait Source: Send + Sync {
    /// 认出“是不是同一个地方”的指纹：地址、账号、根目录。
    ///
    /// 同步基线和它绑在一起。指纹变了就是换了地方，从零比对，不会拿旧地方的
    /// 记录去删新地方的文件。不含密码。
    fn fingerprint(&self) -> String;

    /// 这个路径归不归它管。被忽略规则排除的文件不归它管：不上传、不下载，也
    /// 绝不因为“这边没有”去删另一边。
    fn in_scope(&self, path: &RelPath) -> bool {
        let _ = path;
        true
    }

    /// 这个来源做得到什么。远端来源会在第一次调用时实际探测。
    async fn capabilities(&self) -> Result<Capabilities>;

    /// 列出全部文件。根目录不存在、登录失败、连不上都要报错，不能返回空列表。
    async fn list(&self) -> Result<Listing>;

    async fn read(&self, path: &RelPath) -> Result<Object>;

    /// 单独问一句这个文件在不在，不看列表的缓存。
    ///
    /// 删除另一边之前要用它再确认一次：有些服务的列表会滞后，刚写进去的文件过
    /// 一会儿才出现。
    async fn exists(&self, path: &RelPath) -> Result<bool> {
        match self.read(path).await {
            Ok(_) => Ok(true),
            Err(e) if e.is(Code::NotFound) => Ok(false),
            Err(e) => Err(e),
        }
    }

    /// 写一个文件，需要时建好上级文件夹。
    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt>;

    /// 删一个文件。已经不在了报 `NotFound`，版本对不上报 `Conflict`。
    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()>;

    /// 改名或移动。目标已存在报 `Conflict`。
    async fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        let _ = (from, to, expect);
        Err(Error::unsupported("这个来源不能直接改名"))
    }
}
