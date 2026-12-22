//! 一篇公开或撤下以后，别的文章里指向它的链接跟着变成能点或不能点。
//!
//! 不用再点头：用的是点头时存下的那一版原文，变的只有链接和它显示的题目。

use bytes::Bytes;
use markio_base::{DocId, RelPath, Result};

use super::around::Around;
use super::files::{Files, Place};
use super::page::{Goes, Map, typeset};
use super::store::Approved;
use crate::articles::page_body;
use crate::link::Page;

/// 重新排过、和原来不一样的一篇。
pub(super) struct Renewed {
    pub doc: DocId,
    pub page: Page,
    /// 直接写在正文里的图片。
    pub bodies: Vec<Bytes>,
}

/// `around` 是变过以后的样子。哪一篇排不出来就先不动它，不能因此拦着别的撤下。
pub(super) fn again(library: &str, approved: Vec<Approved>, files: &Files, around: &Around) -> Vec<Renewed> {
    let mut renewed = vec![];
    for one in approved {
        match renew(library, &one, files, around) {
            Ok(Some(page)) => renewed.push(page),
            Ok(None) => {}
            Err(e) => tracing::warn!("{} 里的链接没有跟着变：{e}", one.doc),
        }
    }
    renewed
}

fn renew(library: &str, one: &Approved, files: &Files, around: &Around) -> Result<Option<Renewed>> {
    let Some(public) = around.of(library, one.doc) else { return Ok(None) };
    if one.goes.values().all(|goes| matches!(goes, Goes::File(_))) {
        return Ok(None);
    }
    let mut goes = Map::new();
    for (target, was) in &one.goes {
        goes.insert(target.clone(), follow(library, target, was, &one.path, files, around)?);
    }
    let locale = &public.card.locale;
    let set = typeset(&one.text, locale, &goes, &|doc| around.address(library, doc, locale));
    let (_, hash) = page_body(&set.page)?;
    let bodies = set.inline.into_iter().map(|one| one.body).collect();
    Ok((hash != public.card.page).then_some(Renewed { doc: one.doc, page: set.page, bodies }))
}

/// 点头时认准的那篇公开着就还是它，改过名也不变。不然按写的重新找一遍：可能那时还没写，
/// 或者换成了另一篇。图片一律用点头时的。
fn follow(library: &str, target: &str, was: &Goes, from: &RelPath, files: &Files, around: &Around) -> Result<Goes> {
    match was {
        Goes::File(_) => return Ok(was.clone()),
        Goes::Doc(doc) if around.of(library, *doc).is_some() => return Ok(was.clone()),
        _ => {}
    }
    Ok(match files.find(target, from)? {
        Place::Found(found) if found.path.is_markdown() => Goes::Doc(found.doc),
        _ => was.clone(),
    })
}
