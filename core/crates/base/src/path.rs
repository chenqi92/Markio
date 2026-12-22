use std::fmt;
use std::sync::Arc;

use serde::{Deserialize, Serialize};
use unicode_normalization::{UnicodeNormalization, is_nfc};

use crate::{Error, Result};

/// 来源里的相对路径，用 `/` 分隔。
///
/// 构造时就挡掉越界的写法，后面拿到它的代码不必再查：没有绝对路径，没有
/// `.`、`..` 和空段，没有反斜杠、空字符和控制字符。符号链接由来源自己负责。
#[derive(Clone, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(try_from = "String", into = "String")]
pub struct RelPath(Arc<str>);

/// 比较两边是不是同一个文件时用的键。
///
/// 同一个名字在 macOS 上可能是拆开的重音（NFD），在别处是合起来的（NFC）。
/// 显示和读写用原名，配对用这个键。
#[derive(Clone, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(transparent)]
pub struct PathKey(String);

impl RelPath {
    pub const MAX_BYTES: usize = 4096;
    pub const MAX_SEGMENT_BYTES: usize = 255;

    pub fn parse(text: &str) -> Result<Self> {
        if text.is_empty() {
            return Err(Error::invalid("路径是空的"));
        }
        if text.len() > Self::MAX_BYTES {
            return Err(Error::invalid("路径太长"));
        }
        for segment in text.split('/') {
            check_segment(segment)?;
        }
        Ok(Self(text.into()))
    }

    /// 在这个路径下再接一段。
    pub fn join(&self, segment: &str) -> Result<Self> {
        check_segment(segment)?;
        Self::parse(&format!("{}/{segment}", self.0))
    }

    pub fn as_str(&self) -> &str {
        &self.0
    }

    pub fn segments(&self) -> impl DoubleEndedIterator<Item = &str> {
        self.0.split('/')
    }

    pub fn name(&self) -> &str {
        self.0.rsplit('/').next().unwrap_or(&self.0)
    }

    /// 去掉扩展名的文件名，用作没有标题时的标题。
    pub fn stem(&self) -> &str {
        let name = self.name();
        match name.rfind('.') {
            Some(dot) if dot > 0 => &name[..dot],
            _ => name,
        }
    }

    /// 小写的扩展名，不带点。
    pub fn extension(&self) -> Option<String> {
        let name = self.name();
        match name.rfind('.') {
            Some(dot) if dot > 0 && dot + 1 < name.len() => Some(name[dot + 1..].to_ascii_lowercase()),
            _ => None,
        }
    }

    pub fn parent(&self) -> Option<RelPath> {
        self.0.rfind('/').map(|cut| Self(self.0[..cut].into()))
    }

    pub fn is_markdown(&self) -> bool {
        matches!(self.extension().as_deref(), Some("md" | "markdown" | "mdown" | "mkd"))
    }

    pub fn key(&self) -> PathKey {
        if is_nfc(&self.0) { PathKey(self.0.to_string()) } else { PathKey(self.0.nfc().collect()) }
    }

    /// 不分大小写的键，给 macOS 和 Windows 默认的文件系统判断重名用。
    pub fn folded_key(&self) -> PathKey {
        PathKey(self.0.nfc().flat_map(char::to_lowercase).collect())
    }

    /// 同一个文件夹里换个名字，保留扩展名：`茶.md` 加 `（冲突）` 得 `茶（冲突）.md`。
    pub fn with_suffix(&self, suffix: &str) -> Result<Self> {
        let name = self.name();
        let stem = self.stem();
        let ext = &name[stem.len()..];
        // 单段最长 255 字节，主名太长时从末尾按字截短，给后缀让位。
        let room = Self::MAX_SEGMENT_BYTES.saturating_sub(suffix.len() + ext.len());
        let mut cut = stem.len().min(room);
        while !stem.is_char_boundary(cut) {
            cut -= 1;
        }
        let renamed = format!("{}{suffix}{ext}", &stem[..cut]);
        match self.parent() {
            Some(parent) => parent.join(&renamed),
            None => Self::parse(&renamed),
        }
    }
}

fn check_segment(segment: &str) -> Result<()> {
    if segment.is_empty() {
        return Err(Error::invalid("路径里有空的一段"));
    }
    if segment == "." || segment == ".." {
        return Err(Error::invalid("路径里不能有 . 或 .."));
    }
    if segment.len() > RelPath::MAX_SEGMENT_BYTES {
        return Err(Error::invalid("文件名太长"));
    }
    if segment.chars().any(|c| c == '/' || c == '\\' || c.is_control()) {
        return Err(Error::invalid("文件名里有不允许的字符"));
    }
    Ok(())
}

impl PathKey {
    pub fn as_str(&self) -> &str {
        &self.0
    }
}

impl fmt::Display for RelPath {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.0)
    }
}

impl fmt::Debug for RelPath {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{:?}", &*self.0)
    }
}

impl fmt::Debug for PathKey {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{:?}", self.0)
    }
}

impl TryFrom<String> for RelPath {
    type Error = Error;
    fn try_from(text: String) -> Result<Self> {
        Self::parse(&text)
    }
}

impl std::str::FromStr for RelPath {
    type Err = Error;
    fn from_str(text: &str) -> Result<Self> {
        Self::parse(text)
    }
}

impl From<RelPath> for String {
    fn from(path: RelPath) -> Self {
        path.0.to_string()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn p(text: &str) -> RelPath {
        RelPath::parse(text).unwrap()
    }

    #[test]
    fn 挡掉越界和看不见的字符() {
        for bad in ["", "/a", "a/", "a//b", ".", "..", "a/../b", "a/./b", "a\\b", "a\0b", "a\nb", "\u{7f}"] {
            assert!(RelPath::parse(bad).is_err(), "{bad:?} 应当被拒绝");
        }
        assert!(RelPath::parse(&"长".repeat(86)).is_err(), "单段超过 255 字节");
        assert!(RelPath::parse(&"长".repeat(85)).is_ok());
    }

    #[test]
    fn 平常的名字都能用() {
        for ok in ["茶.md", "读书/2026 年 12 月.md", "...md", ".gitignore", "a/b#c%20+'.md", "问：答.md"] {
            assert_eq!(p(ok).as_str(), ok);
        }
    }

    #[test]
    fn 拆名字() {
        assert_eq!((p("读书/茶.经.md").name(), p("读书/茶.经.md").stem()), ("茶.经.md", "茶.经"));
        assert_eq!(p("读书/茶.MD").extension().as_deref(), Some("md"));
        assert_eq!((p(".env").stem(), p(".env").extension()), (".env", None));
        assert_eq!(p("读书/茶.md").parent(), Some(p("读书")));
        assert_eq!(p("茶.md").parent(), None);
        assert!(p("a.Markdown").is_markdown() && !p("a.png").is_markdown());
    }

    #[test]
    fn 重音拆开和合起来算同一个文件() {
        let nfd = p("cafe\u{301}.md");
        let nfc = p("caf\u{e9}.md");
        assert_ne!(nfd, nfc);
        assert_eq!(nfd.key(), nfc.key());
        assert_ne!(p("A.md").key(), p("a.md").key());
        assert_eq!(p("A.md").folded_key(), p("a.md").folded_key());
    }

    #[test]
    fn 加后缀时保留扩展名并且不超长() {
        assert_eq!(p("读书/茶.md").with_suffix("（冲突）").unwrap(), p("读书/茶（冲突）.md"));
        assert_eq!(p(".env").with_suffix("-旧").unwrap(), p(".env-旧"));
        let long = p(&format!("{}.md", "长".repeat(84)));
        let renamed = long.with_suffix("（冲突）").unwrap();
        assert!(renamed.name().len() <= RelPath::MAX_SEGMENT_BYTES && renamed.name().ends_with("（冲突）.md"));
    }

    #[test]
    fn 反序列化也要过检查() {
        assert!(serde_json::from_str::<RelPath>("\"../etc/passwd\"").is_err());
        assert_eq!(serde_json::from_str::<RelPath>("\"茶.md\"").unwrap(), p("茶.md"));
    }
}
