//! 一篇能不能公开、里面的链接能不能点，还要看别处：现在公开着哪些，谁用着哪个网址。

use std::collections::HashMap;

use markio_base::{ContentHash, DocId, Error, RelPath};
use markio_doc::render::Address;

use super::address;
use crate::link::Card;

/// 公开着的一篇。
#[derive(Debug, Clone)]
pub(super) struct Public {
    pub library: String,
    pub doc: DocId,
    pub card: Card,
    /// 公开的是原文的哪一版。
    pub source: ContentHash,
    /// 点头时它在哪、用的是哪几张图片。不是从库里公开的没有。
    pub origin: Option<(RelPath, ContentHash)>,
    /// 谁点的头。
    pub by: Option<String>,
}

#[derive(Debug, Default)]
pub(super) struct Around {
    pub public: Vec<Public>,
    /// 每一篇公开时用过的网址，撤下以后还记着。
    pub kept: HashMap<(String, DocId), String>,
    /// 没有写语言的，按这种算。
    pub locale: String,
}

/// 用哪个网址，以及为什么不能用。
pub(super) struct Slug {
    pub text: String,
    pub trouble: Option<Error>,
}

impl Around {
    pub fn of(&self, library: &str, doc: DocId) -> Option<&Public> {
        self.public.iter().find(|public| public.doc == doc && public.library == library)
    }

    /// 换上新的一版。
    pub fn put(&mut self, new: Public) {
        self.drop(&new.library, &[new.doc]);
        self.public.push(new);
    }

    pub fn drop(&mut self, library: &str, docs: &[DocId]) {
        self.public.retain(|public| public.library != library || !docs.contains(&public.doc));
    }

    /// 从一篇 `locale` 语言的文章里指过来，链到哪个地址、叫什么题目。没公开的是 `None`。
    ///
    /// 几种语言共用一个网址时，题目用同语言的那一篇的。
    pub fn address(&self, library: &str, doc: DocId, locale: &str) -> Option<Address> {
        let card = &self.of(library, doc)?.card;
        let mut others = self.public.iter().filter(|other| other.library == library).map(|other| &other.card);
        let same = match card.locale == locale {
            true => None,
            false => others.find(|other| other.slug == card.slug && other.locale == locale),
        };
        Some(link(&card.slug, &same.unwrap_or(card).title))
    }

    /// 公开着的不能换；公开过的还用原来的；都没有才看点头时给的和属性里写的。
    pub fn slug(&self, library: &str, doc: DocId, locale: &str, given: Option<&str>, written: &str) -> Slug {
        let is_taken = |slug: &str| {
            let same = |other: &&Public| other.card.slug == slug && other.card.locale == locale;
            self.public.iter().filter(same).any(|other| other.doc != doc || other.library != library)
        };
        let kept = || self.kept.get(&(library.to_owned(), doc)).map(String::as_str).filter(|slug| !is_taken(slug));
        let now = self.of(library, doc).map(|public| public.card.slug.as_str());
        let text = now.or(given).or_else(kept).unwrap_or(written);
        let trouble = address::trouble(text).map(Error::invalid);
        // 不说是哪一篇：它可能在他看不到的库里。
        let taken = || is_taken(text).then(|| Error::conflict(format!("网址已经被另一篇用了：{text}")));
        Slug { text: text.to_owned(), trouble: trouble.or_else(taken) }
    }
}

/// 网页里指向一篇文章的链接。
pub(super) fn link(slug: &str, title: &str) -> Address {
    Address::Found { url: format!("/a/{slug}"), title: Some(title.to_owned()) }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn public(library: &str, doc: DocId, slug: &str, locale: &str, title: &str) -> Public {
        let page = ContentHash::of(b"");
        let card =
            Card { slug: slug.into(), locale: locale.into(), title: title.into(), group: None, updated_ms: 0, page };
        Public { library: library.into(), doc, card, source: page, origin: None, by: None }
    }

    #[test]
    fn 网址先到先得公开过的不变() {
        let (a, b) = (DocId::generate(), DocId::generate());
        let mut around = Around::default();
        let slug = |around: &Around, doc, locale: &str, given, written: &str| {
            let slug = around.slug("库", doc, locale, given, written);
            (slug.text, slug.trouble.map(|e| e.code().as_str()))
        };
        assert_eq!(slug(&around, a, "zh-Hans", None, "sync"), ("sync".into(), None));
        assert_eq!(slug(&around, a, "zh-Hans", Some("mine"), "sync"), ("mine".into(), None), "点头时给的更准");
        assert_eq!(slug(&around, a, "zh-Hans", Some("API"), "sync").1, Some("invalid"));

        around.put(public("库", a, "sync", "zh-Hans", "甲"));
        around.kept.insert(("库".into(), a), "sync".into());
        assert_eq!(slug(&around, a, "zh-Hans", None, "other"), ("sync".into(), None), "公开着的不变");
        assert_eq!(slug(&around, b, "zh-Hans", None, "sync").1, Some("conflict"));
        assert_eq!(slug(&around, b, "en", None, "sync"), ("sync".into(), None), "另一种语言可以共用");
        assert!(!around.slug("库", b, "zh-Hans", None, "sync").trouble.unwrap().message().contains('甲'));

        around.drop("库", &[a]);
        assert_eq!(slug(&around, a, "zh-Hans", None, "other"), ("sync".into(), None), "撤下再公开还是它");
        around.put(public("别的库", b, "sync", "zh-Hans", "乙"));
        assert_eq!(slug(&around, a, "zh-Hans", None, "other"), ("other".into(), None), "被别人用了就按写的来");
    }

    #[test]
    fn 链接的题目用同一种语言的() {
        let (a, b) = (DocId::generate(), DocId::generate());
        let mut around = Around::default();
        around.put(public("库", a, "sync", "zh-Hans", "同步"));
        around.put(public("库", b, "sync", "en", "Syncing"));
        assert_eq!(around.address("库", a, "en"), Some(link("sync", "Syncing")));
        assert_eq!(around.address("库", b, "zh-Hans"), Some(link("sync", "同步")));
        assert_eq!(around.address("库", b, "fr"), Some(link("sync", "Syncing")));
        assert_eq!(around.address("别的库", a, "en"), None);
        assert_eq!(around.address("库", DocId::generate(), "en"), None);
    }
}
