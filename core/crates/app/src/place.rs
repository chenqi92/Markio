use std::path::PathBuf;

use serde::{Deserialize, Serialize};

/// 一个来源在这台设备上的样子。界面里叫“来源”。
///
/// 不管原件在哪里，本机总有一份完整的文件，读写都在这一份上，断网照样用；原件在别处的，
/// 由后台来回同步。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Place {
    pub id: String,
    pub name: String,
    pub folder: Folder,
    pub origin: Origin,
    /// 只看，这里的修改不写回去。
    #[serde(default)]
    pub look_only: bool,
}

/// 本机那一份在哪里。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Folder {
    /// 应用自己管，放在数据目录里。不记绝对路径：手机上更新应用以后路径会变。
    Ours,
    /// 用户自己选的文件夹。移除来源时不碰它。
    Chosen(PathBuf),
}

/// 原件在哪里。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case", tag = "kind")]
pub enum Origin {
    /// 就是这个文件夹。
    Here,
    /// Markio 服务端上的一个库。
    Server { address: String, library: String },
    /// WebDAV 上的一个文件夹。账号空着就是不用登录。
    Webdav {
        address: String,
        #[serde(default)]
        user: String,
        /// 用户点过头，可以不加密地连。
        #[serde(default)]
        insecure: bool,
    },
    /// 兼容 S3 的对象存储里的一个文件夹。
    S3(Bucket),
}

#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct Bucket {
    /// 例如 `https://s3.us-east-1.amazonaws.com`，不含桶名。
    pub endpoint: String,
    pub region: String,
    pub bucket: String,
    /// 只同步桶里的这个文件夹，空的就是整个桶。
    #[serde(default)]
    pub folder: String,
    /// 桶名放在域名里，大的云厂商多半这样。
    #[serde(default)]
    pub virtual_host: bool,
    pub access_key: String,
    /// 用户点过头，可以不加密地连。
    #[serde(default)]
    pub insecure: bool,
}

impl Place {
    pub(crate) fn secret(&self) -> String {
        format!("place/{}", self.id)
    }
}
