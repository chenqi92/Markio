//! 给人看的样子：清单里的一行，和点头之前的预览。

use std::collections::HashSet;

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use markio_base::{ContentHash, DocId, RelPath};
use serde::Serialize;

use super::around::{Around, Public};
use super::page::Inline;
use super::pictures::Attached;
use super::proof::{Proof, Reach};
use super::store::{Ratings, Wanted};
use crate::link::FileKind;

pub(super) const NOT_WANTED: &str = "属性里没有写 publish: true，这一篇还不想公开";

/// 清单里的一篇。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub(crate) struct Entry {
    pub library: String,
    pub doc: DocId,
    pub path: RelPath,
    pub title: String,
    pub slug: String,
    pub locale: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub group: Option<String>,
    pub state: Stage,
    /// 现在这一版为什么不能公开。“有改动”的也可能有：旧的还公开着，新的公开不了。
    pub reasons: Vec<String>,
    /// 对外那一版是什么时候、谁点的头。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub updated_ms: Option<i64>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub by: Option<String>,
    pub solved: i64,
    pub unsolved: i64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub(crate) enum Stage {
    /// 想公开，等人看过点头。
    Waiting,
    Public,
    /// 公开着，原文或者图片后来又改了。
    Changed,
    /// 想公开，但是现在不能。
    Blocked,
}

pub(super) fn entries(
    wanted: Vec<Wanted>,
    around: &Around,
    ratings: &Ratings,
    libraries: &HashSet<String>,
) -> Vec<Entry> {
    let known: HashSet<DocId> = wanted.iter().map(|one| one.doc).collect();
    let mut all: Vec<Entry> = wanted.into_iter().map(|one| entry(one, around)).collect();
    // 属性刚去掉、后台还没撤的，对外还看得到，就要列出来。
    let rest = around.public.iter().filter(|public| !known.contains(&public.doc));
    all.extend(rest.filter_map(|public| still_public(public, Stage::Public)));
    all.retain(|entry| libraries.contains(&entry.library));
    for entry in all.iter_mut().filter(|entry| entry.updated_ms.is_some()) {
        let counts = ratings.get(&(entry.slug.clone(), entry.locale.clone()));
        (entry.solved, entry.unsolved) = counts.copied().unwrap_or_default();
    }
    all.sort_by(|a, b| (&a.library, &a.path).cmp(&(&b.library, &b.path)));
    all
}

fn entry(one: Wanted, around: &Around) -> Entry {
    let locale = one.locale.unwrap_or_else(|| around.locale.clone());
    let slug = around.slug(&one.library, one.doc, &locale, None, &one.slug);
    let mut reasons = one.troubles;
    reasons.extend(slug.trouble.map(|e| e.message().to_owned()));
    let public = around.of(&one.library, one.doc);
    let is_same = |(_, attachments): &(RelPath, ContentHash)| *attachments == one.attachments;
    let same = public.is_some_and(|p| p.source == one.hash && p.origin.as_ref().is_some_and(is_same));
    let shown = public.and_then(|public| still_public(public, if same { Stage::Public } else { Stage::Changed }));
    match shown {
        Some(shown) if same => Entry { path: one.path, ..shown },
        Some(shown) => Entry { path: one.path, reasons, ..shown },
        None => Entry {
            library: one.library,
            doc: one.doc,
            path: one.path,
            title: one.title,
            slug: slug.text,
            locale,
            group: one.group,
            state: if reasons.is_empty() { Stage::Waiting } else { Stage::Blocked },
            reasons,
            updated_ms: None,
            by: None,
            solved: 0,
            unsolved: 0,
        },
    }
}

/// 题目、网址这些按访客看到的来。
fn still_public(public: &Public, state: Stage) -> Option<Entry> {
    let (path, _) = public.origin.clone()?;
    let card = public.card.clone();
    Some(Entry {
        library: public.library.clone(),
        doc: public.doc,
        path,
        title: card.title,
        slug: card.slug,
        locale: card.locale,
        group: card.group,
        state,
        reasons: vec![],
        updated_ms: Some(card.updated_ms),
        by: public.by.clone(),
        solved: 0,
        unsolved: 0,
    })
}

/// 点头之前看的：公开以后访客看到的就是这些。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub(crate) struct Preview {
    pub library: String,
    pub doc: DocId,
    pub path: RelPath,
    /// 看的是原文和图片的哪一版，点头时原样带回来。
    pub source: ContentHash,
    pub attachments: ContentHash,
    /// 属性里写没写要公开。
    pub wanted: bool,
    pub title: String,
    pub slug: String,
    pub address: String,
    pub locale: String,
    pub group: Option<String>,
    pub html: String,
    pub files: Vec<Attachment>,
    pub links: Vec<Reach>,
    /// 不能公开的原因，空的就是可以。
    pub blocked: Vec<String>,
    /// 可以公开，但是要知道的。
    pub notes: Vec<String>,
    /// 现在公开着的那一版。
    pub public: Option<Shown>,
    /// 和公开着的那一版比，原文或者图片改了没有。
    pub changed: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub(crate) struct Attachment {
    /// 在库里的位置。直接写在正文里的没有。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub path: Option<RelPath>,
    pub kind: FileKind,
    /// 网页里用的地址，外面才有。预览时换成库里的那个文件，或者 `data`。不能公开的没有。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub address: Option<String>,
    pub size: u64,
    /// 公开出去的和原来的不一样：拍摄地点、设备、作者、注释这些去掉了。
    pub cleaned: bool,
    /// 直接写在正文里的图片，去掉信息以后的内容。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub data: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub(crate) struct Shown {
    pub title: String,
    pub slug: String,
    pub locale: String,
    pub group: Option<String>,
    pub source: ContentHash,
    pub updated_ms: i64,
    pub by: Option<String>,
}

impl Preview {
    pub(super) fn of(proof: &Proof, library: &str, around: &Around) -> Self {
        let Proof { draft, set, slug, .. } = proof;
        let (source, attachments) = (draft.source, draft.attachments());
        let mut blocked: Vec<String> = proof.troubles.clone();
        blocked.extend(slug.trouble.as_ref().map(|e| e.message().to_owned()));
        if !draft.wish.public {
            blocked.insert(0, NOT_WANTED.to_owned());
        }
        let now = around.of(library, draft.change.doc);
        let seen = |public: &Public| {
            public.source == source && public.origin.as_ref().is_some_and(|(_, then)| *then == attachments)
        };
        let shown = |Public { card, source, by, .. }: &Public| Shown {
            title: card.title.clone(),
            slug: card.slug.clone(),
            locale: card.locale.clone(),
            group: card.group.clone(),
            source: *source,
            updated_ms: card.updated_ms,
            by: by.clone(),
        };
        Self {
            library: library.to_owned(),
            doc: draft.change.doc,
            path: draft.change.path.clone(),
            source,
            attachments,
            wanted: draft.wish.public,
            title: proof.title.clone(),
            slug: slug.text.clone(),
            address: format!("/a/{}", slug.text),
            locale: proof.locale.clone(),
            group: proof.group.clone(),
            html: set.page.html.clone(),
            files: draft.attached.iter().map(attached).chain(set.inline.iter().map(inline)).collect(),
            links: proof.links(library, around),
            blocked,
            notes: proof.notes.clone(),
            public: now.map(shown),
            changed: now.is_some_and(|public| !seen(public)),
        }
    }
}

fn attached(one: &Attached) -> Attachment {
    let given = one.outcome.as_ref().ok();
    Attachment {
        path: Some(one.path.clone()),
        kind: one.kind,
        address: given.map(|cleaned| cleaned.file.address()),
        size: given.map_or(one.size, |cleaned| cleaned.size),
        cleaned: given.is_some_and(|cleaned| cleaned.file.hash != one.original),
        data: None,
    }
}

fn inline(one: &Inline) -> Attachment {
    Attachment {
        path: None,
        kind: one.file.kind,
        address: Some(one.file.address()),
        size: u64::try_from(one.body.len()).unwrap_or(u64::MAX),
        cleaned: one.cleaned,
        data: Some(format!("data:{};base64,{}", one.file.kind.mime(), STANDARD.encode(&one.body))),
    }
}

#[cfg(test)]
mod tests;
