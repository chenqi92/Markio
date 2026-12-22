//! 把一篇原文排成可以公开的网页。
//!
//! 预览、公开、以后重新排版，用的都是这里：看到的是什么，公开出去的就是什么。

use std::collections::HashMap;

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use bytes::Bytes;
use markio_base::{ContentHash, DocId};
use markio_doc::LinkKind;
use markio_doc::render::{Address, Language, LinkRequest, RenderOptions, render};
use serde::{Deserialize, Serialize};

use super::clean::{clean, sniff};
use super::html::{Piece, pieces};
use super::passages::{self, Reading};
use crate::link::{File, FileKind, Page};

/// 一个目标指到哪里。点头时定下来，存着，以后重新排版还按它。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub(super) enum Goes {
    Doc(DocId),
    File(File),
    /// 断了的，或者不能公开的。
    Nowhere,
}

pub(super) type Map = HashMap<String, Goes>;

pub(super) struct Typeset {
    pub page: Page,
    /// 直接写在正文里的图片。
    pub inline: Vec<Inline>,
    pub reading: Reading,
    /// 几张图片在别的网站上。
    pub remote: usize,
    /// 正文里的图片有什么不能公开的原因。
    pub troubles: Vec<String>,
}

/// 数据直接写在正文里的一张图片，已经拿出来存成单独的文件。
pub(super) struct Inline {
    pub file: File,
    pub body: Bytes,
    /// 去掉了拍摄地点这类信息。
    pub cleaned: bool,
}

/// `goes` 是原文里每个目标指到哪里；`shown` 回答一篇文档公开在哪个地址，没公开的是 `None`。
pub(super) fn typeset(text: &str, locale: &str, goes: &Map, shown: &dyn Fn(DocId) -> Option<Address>) -> Typeset {
    let resolve = |request: &LinkRequest<'_>| match goes.get(request.target) {
        Some(Goes::File(file)) => Address::found(within(file, request.anchor)),
        // 文章当不了图片，`![](甲.md)` 只留下说明。
        Some(Goes::Doc(_)) if request.kind == LinkKind::Image => Address::Hidden,
        Some(Goes::Doc(doc)) => shown(*doc).unwrap_or(Address::Hidden),
        Some(Goes::Nowhere) | None => Address::Missing,
    };
    let options = RenderOptions {
        // 从别的网站加载图片，等于把访客的地址告诉那个网站。
        remote_images: false,
        language: if locale.starts_with("zh") { Language::Chinese } else { Language::English },
        ..RenderOptions::public(&resolve)
    };
    let Lifted { html, inline, troubles } = lift(render(text, &options));
    let known = goes.values().filter_map(|goes| match goes {
        Goes::File(file) => Some(file),
        Goes::Doc(_) | Goes::Nowhere => None,
    });
    let files = used(&html, known.chain(inline.iter().map(|one| &one.file)));
    let mut reading = passages::read(&html);
    let remote = html.matches("class=\"mk-remote-image\"").count();
    let passages = std::mem::take(&mut reading.passages);
    Typeset { page: Page { html, passages, files }, inline, reading, remote, troubles }
}

/// PDF 的 `#page=3` 照原样留着，渲染那边会当成标题改掉。
fn within(file: &File, anchor: Option<&str>) -> String {
    let fits = |b: u8| b.is_ascii_alphanumeric() || matches!(b, b'=' | b'&' | b',' | b'.' | b'-');
    match anchor.filter(|anchor| file.kind == FileKind::Pdf && anchor.contains('=') && anchor.bytes().all(fits)) {
        Some(anchor) => format!("{}#{anchor}", file.address()),
        None => file.address(),
    }
}

/// 网页上真的用到的，按出现的先后。有的图片在被换掉的文字里，那就不该公开。
fn used<'a>(html: &str, known: impl Iterator<Item = &'a File>) -> Vec<File> {
    let known: HashMap<String, &File> = known.map(|file| (file.address(), file)).collect();
    let mut files: Vec<File> = vec![];
    for piece in pieces(html) {
        let Piece::Open(tag) = piece else { continue };
        let address = tag.raw(if tag.name == "img" { "src" } else { "href" });
        let address = address.and_then(|(_, address)| address.split('#').next());
        if let Some(file) = address.and_then(|address| known.get(address)).filter(|file| !files.contains(file)) {
            files.push((*file).clone());
        }
    }
    files
}

#[derive(Default)]
struct Lifted {
    html: String,
    inline: Vec<Inline>,
    troubles: Vec<String>,
}

/// 图片的数据直接写在正文里的，拿出来存成单独的文件。它们一样带着拍摄信息，要一样处理。
fn lift(html: String) -> Lifted {
    let mut out = Lifted::default();
    let mut from = 0;
    for piece in pieces(&html) {
        let Piece::Open(tag) = piece else { continue };
        let Some((place, source)) = tag.raw("src").filter(|(_, source)| is_data(source)) else { continue };
        match picture(source) {
            Ok(one) => {
                out.html.push_str(&html[from..place.start]);
                out.html.push_str(&one.file.address());
                from = place.end;
                if out.inline.iter().all(|known| known.file != one.file) {
                    out.inline.push(one);
                }
            }
            Err(why) => out.troubles.push(format!("直接写在正文里的图片：{why}")),
        }
    }
    out.html.push_str(&html[from..]);
    out
}

fn is_data(source: &str) -> bool {
    source.get(..5).is_some_and(|start| start.eq_ignore_ascii_case("data:"))
}

fn picture(source: &str) -> Result<Inline, String> {
    let (_, body) = source.split_once(";base64,").ok_or("看不懂的写法，存成文件再用")?;
    let body: String = body.split_ascii_whitespace().collect();
    let bytes = STANDARD.decode(body).map_err(|_| "数据不完整")?;
    let kind = sniff(&bytes).filter(|kind| !matches!(kind, FileKind::Svg | FileKind::Pdf));
    let kind = kind.ok_or("不认识的图片，存成文件再用")?;
    let body = Bytes::from(clean(kind, &bytes).map_err(|e| e.message().to_owned())?.into_owned());
    Ok(Inline { file: File { hash: ContentHash::of(&body), kind }, cleaned: body != bytes, body })
}

#[cfg(test)]
mod tests;
