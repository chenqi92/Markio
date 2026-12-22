//! 校样：公开出去会是什么样，现在能不能公开。
//!
//! 预览、清单、真的公开，看的都是同一份。

use std::collections::HashSet;

use bytes::Bytes;
use markio_base::{DocId, RelPath};
use markio_desk::{Private, redact};
use serde::Serialize;

use super::address::{guess, locale, translation};
use super::around::{Around, Slug, link};
use super::draft::{Draft, Leads, Target};
use super::page::{Goes, Typeset, typeset};
use super::pictures::ALL;
use super::store::Wanted;
use crate::link::{File, FileKind};

/// 排好的网页最多这么大。外面收不下更大的，会连整个站点一起卡住。
const PAGE: usize = 10 * 1024 * 1024;
const TITLE: usize = 200;
const GROUP: usize = 60;

pub(super) struct Proof {
    pub draft: Draft,
    pub title: String,
    pub slug: Slug,
    /// 属性里写的或者推出来的网址，不一定用得上。
    pub written: String,
    pub locale: String,
    pub group: Option<String>,
    pub set: Typeset,
    /// 不能公开的原因。网址的问题跟着别的文章变，单独放在 `slug` 里。
    pub troubles: Vec<String>,
    /// 能公开，但是要他知道的。
    pub notes: Vec<String>,
}

/// 点头时顺手定的，没给的按属性来。
#[derive(Debug, Clone, Default)]
pub(super) struct Choice {
    pub slug: Option<String>,
    pub group: Option<String>,
}

/// 一处站内链接公开以后会怎样。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub(crate) struct Reach {
    /// 正文里写的目标，和 `#` 后面的部分。
    pub target: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub anchor: Option<String>,
    pub state: State,
    /// 指到的是库里的哪个文件。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub path: Option<RelPath>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub why: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub(crate) enum State {
    /// 那一篇也公开着，能点。
    Public,
    /// 库里有，访客不该看到，变成纯文字。
    Internal,
    /// 本来就断了，也变成纯文字。
    Broken,
}

pub(super) fn prove(draft: Draft, library: &str, around: &Around, choice: Choice) -> Proof {
    let Draft { wish, change, .. } = &draft;
    let mut troubles = vec![];
    let locale = written_locale(&draft, around, &mut troubles);
    let goes = draft.goes();
    let text = if draft.too_long { "" } else { draft.text.as_str() };
    let mut set = typeset(text, &locale, &goes, &|doc| around.address(library, doc, &locale));
    let title = wish.title.clone().or(set.reading.title.take()).unwrap_or_else(|| change.path.stem().to_owned());
    let guessed = || guess(&title, &change.path, change.doc);
    let written = wish.slug.clone().unwrap_or_else(guessed);
    let slug = around.slug(library, change.doc, &locale, choice.slug.as_deref(), &written);
    if goes.values().any(|goes| *goes == Goes::Doc(change.doc)) {
        // 有链接指着自己，要等题目和网址定了才知道写什么。
        let me = |doc: DocId| (doc == change.doc).then(|| link(&slug.text, &title));
        set = typeset(text, &locale, &goes, &|doc| me(doc).or_else(|| around.address(library, doc, &locale)));
    }
    // 没有给就先看属性，再看现在公开的那一版归在哪。给了空的是不要分组。
    let now = || around.of(library, change.doc).and_then(|public| public.card.group.clone());
    let group = choice.group.or_else(|| wish.group.clone()).or_else(now).filter(|group| !group.is_empty());

    if title.chars().count() > TITLE {
        troubles.push(format!("题目太长，最多 {TITLE} 个字"));
    }
    if group.as_ref().is_some_and(|group| group.chars().count() > GROUP) {
        troubles.push(format!("分组的名字太长，最多 {GROUP} 个字"));
    }
    troubles.extend(content_troubles(&draft, &set));
    let notes = notes(&draft, &set, &slug, &locale);
    Proof { draft, title, slug, written, locale, group, set, troubles, notes }
}

/// 属性里写的语言，写得不对的说明原因，先按站点的算。
fn written_locale(draft: &Draft, around: &Around, troubles: &mut Vec<String>) -> String {
    let Some(written) = &draft.wish.locale else { return around.locale.clone() };
    match locale(written) {
        // 站点自己怎么写就怎么写，不然会被当成两种语言。
        Some(known) if locale(&around.locale).as_ref() == Some(&known) => around.locale.clone(),
        Some(known) => known,
        None => {
            troubles.push(format!("语言写得不对：{written}。要写成 zh-Hans、en 这样"));
            around.locale.clone()
        }
    }
}

fn content_troubles(draft: &Draft, set: &Typeset) -> Vec<String> {
    let mut troubles = vec![];
    if draft.has_password() {
        troubles.push("里面有账号密码块，整篇都不能公开".to_owned());
    }
    if draft.too_long {
        troubles.push("正文超过 2 MB，太长了，拆成几篇再公开".to_owned());
    }
    let refused = draft.attached.iter().filter_map(|a| a.outcome.as_ref().err().map(|why| (&a.path, why)));
    troubles.extend(refused.map(|(path, why)| format!("{path}：{why}")));
    troubles.extend(set.troubles.iter().cloned());
    let used = draft.attached.iter().filter(|a| a.outcome.is_ok()).map(|a| a.size);
    let inside = set.inline.iter().map(|one| u64::try_from(one.body.len()).unwrap_or(u64::MAX));
    if used.chain(inside).fold(0, u64::saturating_add) > ALL {
        troubles.push(format!("图片和附件加起来超过 {} MB，太大了", ALL / 1024 / 1024));
    }
    if set.page.html.len() > PAGE {
        troubles.push("排好的网页太大，拆成几篇再公开".to_owned());
    }
    troubles
}

fn notes(draft: &Draft, set: &Typeset, slug: &Slug, locale: &str) -> Vec<String> {
    let mut notes = vec![];
    if let Some(written) = draft.wish.slug.as_ref().filter(|written| **written != slug.text) {
        notes.push(format!("属性里的网址是 {written}，用的是 {}：公开过的网址不再变", slug.text));
    }
    if draft.wish.locale.is_none()
        && let Some(named) = translation(&draft.change.path).filter(|named| named != locale)
    {
        notes.push(format!("文件名像是 {named} 的译文，属性里没有写语言，会当成 {locale} 公开"));
    }
    for paper in draft.attached.iter().filter(|a| a.kind == FileKind::Pdf && a.outcome.is_ok()) {
        notes.push(format!("{}：PDF 里可能带着作者、公司、修改时间，这里去不掉，公开之前自己看一眼", paper.path));
    }
    if set.remote > 0 {
        notes.push(format!("有 {} 张图片在别的网站上，不会直接显示。想显示就把图片存进库里", set.remote));
    }
    if set.page.passages.iter().any(|passage| redact(&passage.text).1.contains(&Private::Secret)) {
        notes.push("里面像是有密钥，确认能给所有人看再公开".to_owned());
    }
    notes
}

impl Proof {
    /// 每一处站内链接公开以后会怎样。图片和附件单独列，这里只有断了的。
    pub fn links(&self, library: &str, around: &Around) -> Vec<Reach> {
        let me = self.draft.change.doc;
        self.draft
            .targets
            .iter()
            .filter_map(|target| self.reach(target, |doc| doc == me || around.of(library, doc).is_some()))
            .collect()
    }

    fn reach(&self, target: &Target, is_public: impl Fn(DocId) -> bool) -> Option<Reach> {
        let (state, path, why) = match &target.leads {
            Leads::File(_) => return None,
            Leads::Here if self.has_place(target.anchor.as_deref()) => return None,
            Leads::Here => (State::Broken, None, Some("这一篇里没有这个标题".to_owned())),
            Leads::Doc(doc, path) if is_public(*doc) => (State::Public, Some(path), None),
            Leads::Doc(_, path) => (State::Internal, Some(path), Some("那一篇没有公开".to_owned())),
            Leads::Unfit(path) => (State::Internal, Some(path), Some("这种文件不能公开".to_owned())),
            Leads::Unsure(paths) => {
                let names: Vec<&str> = paths.iter().map(RelPath::as_str).collect();
                (State::Broken, None, Some(format!("有几个都像，说不准是哪个：{}", names.join("、"))))
            }
            Leads::Missing => (State::Broken, None, Some("库里没有".to_owned())),
        };
        let (target, anchor) = (target.written.clone(), target.anchor.clone());
        Some(Reach { target, anchor, state, path: path.cloned(), why })
    }

    fn has_place(&self, anchor: Option<&str>) -> bool {
        let Some(anchor) = anchor.filter(|anchor| !anchor.trim().is_empty()) else { return true };
        markio_doc::anchor::find(&self.draft.analysis.headings, anchor).is_some()
            || self.set.reading.ids.contains(anchor)
    }

    /// 网页上用到的文件的内容，和 `Page::files` 对得上。没有连内容一起读的缺着。
    pub fn bodies(&self) -> Vec<Bytes> {
        let used: HashSet<&File> = self.set.page.files.iter().collect();
        let attached = self.draft.attached.iter().filter(|a| a.outcome.as_ref().is_ok_and(|c| used.contains(&c.file)));
        attached.filter_map(|a| a.body.clone()).chain(self.set.inline.iter().map(|one| one.body.clone())).collect()
    }

    /// 记进清单的样子。点头时顺手定的不算，文件里没有写。
    pub fn wanted(&self, library: &str) -> Wanted {
        let Draft { change, source, wish, .. } = &self.draft;
        Wanted {
            library: library.to_owned(),
            doc: change.doc,
            path: change.path.clone(),
            hash: *source,
            title: self.title.clone(),
            slug: self.written.clone(),
            // 没写的和写错的都跟着站点走。
            locale: wish.locale.as_deref().and_then(locale).map(|_| self.locale.clone()),
            group: wish.group.clone(),
            attachments: self.draft.attachments(),
            uses: self.draft.uses(),
            troubles: self.troubles.clone(),
        }
    }
}

#[cfg(test)]
mod tests;
