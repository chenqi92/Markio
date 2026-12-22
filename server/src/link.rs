//! 里外两半之间说的话。
//!
//! 永远是里面主动连外面：把要公开的整份内容推过去，把访客说的话取回来，把回复送
//! 过去。外面不知道里面在哪，也没有办法反过来问它要东西。

use markio_base::ContentHash;
use serde::{Deserialize, Serialize};

/// 对外的整个站点。一次整份换掉，访客不会看到发布到一半的样子。
#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct Site {
    pub name: String,
    /// 主题编号，和客户端是同一套。
    pub theme: String,
    /// 没有对应语言时给哪种，例如 `zh-Hans`。
    pub locale: String,
    pub articles: Vec<Card>,
    /// 允许嵌入挂件的网站，例如 `https://example.com`。
    pub widget_on: Vec<String>,
}

/// 一篇公开的文章。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Card {
    /// 网址里的那一段，发布以后不变。
    pub slug: String,
    pub locale: String,
    pub title: String,
    /// 首页上归在哪一组。
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub group: Option<String>,
    pub updated_ms: i64,
    /// 正文是哪一份 [`Page`]。
    pub page: ContentHash,
}

/// 一篇文章的内容，按内容哈希存放。这里只有排好的网页和可以引用的段落，没有 Markdown
/// 原文：原文里可能有注释、属性和指向内部文档的链接。
#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct Page {
    pub html: String,
    pub passages: Vec<Passage>,
    /// 正文里用到的图片和附件。
    pub files: Vec<File>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Passage {
    /// 所在小节的标题和锚点，文章开头的没有。
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub section: Option<Section>,
    pub text: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Section {
    pub title: String,
    pub anchor: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub struct File {
    pub hash: ContentHash,
    /// 决定按什么类型发给浏览器，只认名单里的几种。
    pub kind: FileKind,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum FileKind {
    Png,
    Jpeg,
    Gif,
    Webp,
    Avif,
    Svg,
    Pdf,
}

impl FileKind {
    pub const ALL: [FileKind; 7] = [Self::Png, Self::Jpeg, Self::Gif, Self::Webp, Self::Avif, Self::Svg, Self::Pdf];

    pub fn extension(self) -> &'static str {
        match self {
            FileKind::Png => "png",
            FileKind::Jpeg => "jpg",
            FileKind::Gif => "gif",
            FileKind::Webp => "webp",
            FileKind::Avif => "avif",
            FileKind::Svg => "svg",
            FileKind::Pdf => "pdf",
        }
    }

    pub fn mime(self) -> &'static str {
        match self {
            FileKind::Png => "image/png",
            FileKind::Jpeg => "image/jpeg",
            FileKind::Gif => "image/gif",
            FileKind::Webp => "image/webp",
            FileKind::Avif => "image/avif",
            FileKind::Svg => "image/svg+xml",
            FileKind::Pdf => "application/pdf",
        }
    }

    pub fn of_extension(extension: &str) -> Option<Self> {
        let known = Self::ALL.into_iter().find(|k| k.extension() == extension);
        known.or((extension == "jpeg").then_some(FileKind::Jpeg))
    }
}

impl File {
    /// 网页里引用它的地址。
    pub fn address(&self) -> String {
        format!("/files/{}.{}", self.hash, self.kind.extension())
    }
}

/// 推送站点的结果：还差哪些内容没传。都齐了才真的换上去。
#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct Pushed {
    pub missing: Vec<ContentHash>,
}

/// 访客那边发生的事，按先后编号。里面取走并且记下以后，外面才删。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Event {
    pub seq: i64,
    pub at_ms: i64,
    #[serde(flatten)]
    pub what: What,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case", tag = "what")]
pub enum What {
    /// 开始一段会话。
    Opened { talk: String, locale: String, about: Option<String>, contact: Option<String> },
    /// 访客说了一句。
    Said { talk: String, n: i64, text: String },
    /// 问了，公开的文章里一个字都对不上。
    Missed { question: String, locale: String },
    /// 看了这篇以后，访客说解决了没有。
    Rated { slug: String, locale: String, solved: bool },
    /// 访客自己说问题解决了。
    Solved { talk: String },
    /// 访客要求删掉这段会话，里面也要删。
    Forgotten { talk: String },
}

/// 送给访客的一条回复。`id` 由里面定，重发多少遍访客都只看到一条。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Reply {
    pub id: String,
    pub talk: String,
    pub text: String,
    /// 访客看到的名字。
    pub by: String,
    #[serde(default)]
    pub cites: Vec<Cite>,
}

/// 回复里引用的公开文章。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Cite {
    pub slug: String,
    pub locale: String,
    pub title: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub anchor: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case", tag = "outcome")]
pub enum Delivered {
    Done,
    /// 访客已经把会话删了，或者过期了。
    Gone,
}
