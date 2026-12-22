//! 正在对外的那一份站点：查得到、翻得开、搜得着。
//!
//! 外面拿它回答访客，里面拿它给坐席找出处，两边搜到的一样。

use std::collections::{HashMap, HashSet};

use markio_base::ContentHash;
use markio_desk::{Finder, Match};
use serde::Serialize;

use crate::link::{Card, File, Page, Section, Site};

/// 一篇最多给两段，免得一个问题的答案全是同一篇。
const PER_ARTICLE: usize = 2;

#[derive(Default)]
pub struct Shelf {
    pub site: Site,
    /// 正在用的附件。撤下的文章里的图片，知道地址也打不开。
    files: HashSet<File>,
    /// 每种语言一份。
    finders: HashMap<String, (Finder, Vec<Place>)>,
}

struct Place {
    article: usize,
    section: Option<Section>,
    text: String,
}

/// 搜到的一段。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Hit {
    pub slug: String,
    pub locale: String,
    pub title: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub section: Option<Section>,
    pub text: String,
}

impl Shelf {
    /// `pages` 和 `site.articles` 一一对应。
    pub fn build(site: Site, pages: Vec<Page>) -> Self {
        let mut shelf = Self::default();
        let mut texts: HashMap<String, Vec<(usize, Page)>> = HashMap::new();
        for (i, (card, page)) in site.articles.iter().zip(pages).enumerate() {
            shelf.files.extend(page.files.iter().cloned());
            texts.entry(card.locale.clone()).or_default().push((i, page));
        }
        for (locale, pages) in texts {
            let parts = pages.iter().flat_map(|(i, page)| {
                let title = site.articles[*i].title.as_str();
                page.passages
                    .iter()
                    .map(move |p| [title, p.section.as_ref().map_or("", |s| s.title.as_str()), p.text.as_str()])
            });
            let finder = Finder::build(parts);
            let places = pages
                .iter()
                .flat_map(|(article, page)| {
                    page.passages.iter().map(|p| Place {
                        article: *article,
                        section: p.section.clone(),
                        text: p.text.clone(),
                    })
                })
                .collect();
            shelf.finders.insert(locale, (finder, places));
        }
        shelf.site = site;
        shelf
    }

    /// 先要访客的语言，没有就给站点默认的，再没有就给有的那种。
    pub fn article(&self, slug: &str, locale: Option<&str>) -> Option<&Card> {
        let versions = || self.site.articles.iter().filter(|c| c.slug == slug);
        let exact = |want: &str| versions().find(|c| c.locale == want);
        locale.and_then(exact).or_else(|| exact(&self.site.locale)).or_else(|| versions().next())
    }

    pub fn has_file(&self, file: &File) -> bool {
        self.files.contains(file)
    }

    pub fn used(&self) -> Vec<ContentHash> {
        self.site.articles.iter().map(|c| c.page).chain(self.files.iter().map(|f| f.hash)).collect()
    }

    /// 访客会用的语言。`Accept-Language` 或界面传来的，都可能写得比文章的更细。
    pub fn locale(&self, wanted: &str) -> &str {
        let known = || self.finders.keys().map(String::as_str);
        let wanted = wanted.split([',', ';']).next().unwrap_or_default().trim();
        let language = |tag: &str| tag.split('-').next().unwrap_or_default().to_ascii_lowercase();
        known()
            .find(|k| k.eq_ignore_ascii_case(wanted))
            .or_else(|| known().find(|k| language(k) == language(wanted)))
            .unwrap_or(&self.site.locale)
    }

    pub fn find(&self, question: &str, locale: &str, most: usize) -> (Match, Vec<Hit>) {
        let Some((finder, places)) = self.finders.get(locale) else { return (Match::Nothing, vec![]) };
        let found = finder.find(question, most * 8);
        let mut taken: HashMap<usize, usize> = HashMap::new();
        let mut hits = vec![];
        for one in &found {
            let place = &places[one.passage];
            let count = taken.entry(place.article).or_default();
            if *count < PER_ARTICLE && hits.len() < most {
                *count += 1;
                let card = &self.site.articles[place.article];
                hits.push(Hit {
                    slug: card.slug.clone(),
                    locale: card.locale.clone(),
                    title: card.title.clone(),
                    section: place.section.clone(),
                    text: place.text.clone(),
                });
            }
        }
        (Match::of(&found), hits)
    }
}
