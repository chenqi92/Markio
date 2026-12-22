//! 输出 HTML，给发布页、导出、邮件和离屏预览用。
//!
//! 每个标签都由这里写出：用户直接写的 HTML 先拆开，按白名单重新拼，最后整个再过一遍
//! 净化。脚本、事件属性、`style`、`iframe`、`javascript:` 都出不来。
//!
//! 样式表和脚本可以依赖这些写法：
//!
//! | 内容 | 输出 |
//! | --- | --- |
//! | 标题 | `<h2 id="锚点">` |
//! | 站内链接 | `<a class="mk-link" href>`，嵌入的文档再加 `mk-embed` |
//! | 站外链接 | `<a href rel="noopener noreferrer">` |
//! | 找不到、没权限看 | `<span class="mk-missing" data-target>`、`mk-hidden`；公开时一律 `mk-unavailable`，不带目标 |
//! | 不许点的地址 | `<span class="mk-blocked">` |
//! | 没有加载的站外图片 | `<span class="mk-remote-image" data-src>` |
//! | 公式 | `<span class="mk-math" data-tex>`，单独一行的加 `mk-math-display`，成块的是 `<div>` |
//! | 图表 | `<div class="mk-diagram" data-diagram="mermaid" data-source>` |
//! | 代码 | `<pre data-title data-lines><code class="language-rust">` |
//! | 提示块 | `<div class="mk-callout" data-callout="tip">`，能折叠的是 `<details>`；里面是 `mk-callout-title` 和 `mk-callout-body` |
//! | 任务 | `<li class="mk-task"><input type="checkbox" disabled data-task="0">`，编号是 `Analysis::tasks` 的下标 |
//! | 脚注 | `<sup class="mk-footnote-ref">`，内容集中在末尾的 `<section class="mk-footnotes">` |
//! | 账号块 | `<div class="mk-credential">`，里面是空的；公开时什么都没有 |
//!
//! 公式和图表的元素里还放着原文，脚本没跑起来时也看得懂。文档开头的属性不输出，由界面自己画。

mod gate;
mod links;
mod plain;
mod raw;
mod secret;
mod walk;
mod writer;

use crate::{LinkKind, syntax};

/// 渲染给谁看、链接指到哪里。用 [`RenderOptions::private`] 或 [`RenderOptions::public`]
/// 建，再改需要改的几项。
#[derive(Clone, Copy)]
pub struct RenderOptions<'a> {
    /// 站内的链接、图片、嵌入放到页面上是什么地址，由调用方回答。站外的不会来问。
    pub resolve: &'a dyn Fn(&LinkRequest<'_>) -> Address,
    /// 给外面的人看。账号块、HTML 注释、站内链接的目标都不出现，找不到和不可见的看起来
    /// 一样，免得让人猜出有哪些内部文档。
    ///
    /// 标题里提到内部文档的，`id` 也按公开时显示的字算，和 `Analysis::headings` 里的不同。
    /// 页面要放目录时从输出的标题里取。
    pub public: bool,
    /// 标题带不带 `id`。
    pub anchors: bool,
    /// 加在这一篇的每个 `id` 和指向它们的 `#…` 前面。同一页放几篇，或者嵌进别人的网页时，
    /// 用它避免重名。
    pub id_prefix: &'a str,
    /// 要不要直接加载站外图片。关掉以后只留说明和地址，由界面决定什么时候加载。
    pub remote_images: bool,
    /// 自动补上的几个字用什么语言。
    pub language: Language,
}

impl<'a> RenderOptions<'a> {
    /// 给自己人看，找不到的链接会写明目标。
    pub fn private(resolve: &'a dyn Fn(&LinkRequest<'_>) -> Address) -> Self {
        Self { resolve, public: false, anchors: true, id_prefix: "", remote_images: true, language: Language::Chinese }
    }

    /// 公开发布。
    pub fn public(resolve: &'a dyn Fn(&LinkRequest<'_>) -> Address) -> Self {
        Self { public: true, ..Self::private(resolve) }
    }
}

/// 问一个站内目标的地址。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct LinkRequest<'a> {
    pub kind: LinkKind,
    /// 解码后的目标，可以直接交给 `links::resolve`。不会是空的。
    pub target: &'a str,
    pub anchor: Option<&'a str>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Address {
    /// 可以用的地址，原样写进 `href` 或 `src`，要编码的由调用方编好。`title` 是那篇文档的
    /// 题目，链接没写显示文字时用它。
    ///
    /// 地址里没有 `#` 时，会按原来写的标题补上锚点。
    Found { url: String, title: Option<String> },
    /// 找不到，或者说不准是哪一个。
    Missing,
    /// 有这个文件，但看的人不该看到。
    Hidden,
}

impl Address {
    pub fn found(url: impl Into<String>) -> Self {
        Self::Found { url: url.into(), title: None }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Language {
    #[default]
    Chinese,
    English,
}

/// 把一篇文档变成一段 HTML，可以直接放进页面。
pub fn render(text: &str, options: &RenderOptions<'_>) -> String {
    let doc = syntax::parse(text);
    let (html, schemes) = walk::Walker::new(&doc, options).run();
    gate::clean(&html, &schemes)
}

#[cfg(test)]
mod tests;
