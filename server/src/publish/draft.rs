//! 一篇文档连同它用到的图片，从库里读出来的样子，还没有排版。

use std::collections::HashSet;

use markio_base::{ContentHash, DocId, RelPath, Result};
use markio_doc::links::key;
use markio_doc::{Analysis, BlockKind, analyze};

use super::files::{Files, Place};
use super::page::{Goes, Map};
use super::pictures::{ALL, Attached, Pictures};
use super::wish::{Wish, head};
use crate::library::{Change, Library};
use crate::link::FileKind;

/// 正文最多这么长，相当于好几本书。再长的网页谁都打不开。
const LONGEST: usize = 2 * 1024 * 1024;

pub(super) struct Draft {
    pub change: Change,
    /// 是原文的哪一版。
    pub source: ContentHash,
    pub text: String,
    /// 太长了，只看了开头的属性。
    pub too_long: bool,
    pub wish: Wish,
    pub analysis: Analysis,
    pub targets: Vec<Target>,
    pub attached: Vec<Attached>,
    /// 有的图片一时读不出来，过一会儿要重新看。
    pub unread: bool,
}

/// 正文里指到站内的一处。
pub(super) struct Target {
    pub written: String,
    pub anchor: Option<String>,
    pub leads: Leads,
}

pub(super) enum Leads {
    /// 这一篇自己。
    Here,
    Doc(DocId, RelPath),
    File(RelPath),
    /// 有这个文件，但是这一种不能公开。
    Unfit(RelPath),
    /// 有几个都合适，说不准是哪个。
    Unsure(Vec<RelPath>),
    Missing,
}

impl Draft {
    /// 只解析文字，图片还没有看。
    pub fn read(change: Change, text: String, files: &Files) -> Result<(Self, Vec<(Change, FileKind)>)> {
        let too_long = text.len() > LONGEST;
        let analysis = analyze(if too_long { head(&text) } else { &text });
        let mut wanted = vec![];
        let mut seen = HashSet::new();
        let mut targets = vec![];
        for link in analysis.links.iter().filter(|link| !link.is_external()) {
            if !seen.insert((link.target.as_str(), link.anchor.as_deref())) {
                continue;
            }
            let leads = match files.find(&link.target, &change.path)? {
                _ if link.target.trim().is_empty() => Leads::Here,
                Place::Found(found) => lead(found, &mut wanted),
                Place::Unsure(paths) => Leads::Unsure(paths),
                Place::Missing => Leads::Missing,
            };
            targets.push(Target { written: link.target.clone(), anchor: link.anchor.clone(), leads });
        }
        let wish = Wish::read(analysis.front.as_ref(), &text);
        let source = change.hash.unwrap_or_else(|| ContentHash::of(text.as_bytes()));
        let attached = vec![];
        Ok((Self { change, source, text, too_long, wish, analysis, targets, attached, unread: false }, wanted))
    }

    /// 把用到的图片都看一遍。`whole` 是要真的公开了，重新从磁盘上读，连内容一起带着。
    pub async fn look(
        mut self,
        library: &Library,
        pictures: &Pictures,
        wanted: Vec<(Change, FileKind)>,
        whole: bool,
    ) -> Self {
        // 加起来太大的反正不能公开，不把内容都留在内存里。
        let whole = whole && wanted.iter().map(|(file, _)| file.size).fold(0, u64::saturating_add) <= ALL;
        for (known, kind) in wanted {
            match pictures.look(library, &known, kind, whole).await {
                Ok(Some(attached)) => self.attached.push(attached),
                // 刚刚被删掉了。
                Ok(None) => self.forget(&known.path),
                Err(e) => {
                    tracing::warn!("{} 用到的图片读不出来：{e}", self.change.doc);
                    self.unread = true;
                    self.attached.push(Attached::unread(&known, kind));
                }
            }
        }
        self
    }

    fn forget(&mut self, path: &RelPath) {
        for target in &mut self.targets {
            if matches!(&target.leads, Leads::File(leads) if leads == path) {
                target.leads = Leads::Missing;
            }
        }
    }

    pub fn has_password(&self) -> bool {
        self.analysis.blocks.iter().any(|block| block.kind == BlockKind::Credential)
    }

    fn at(&self, path: &RelPath) -> Option<&Attached> {
        self.attached.iter().find(|attached| attached.path == *path)
    }

    /// 排版时每个目标放什么。
    pub fn goes(&self) -> Map {
        let goes = |target: &Target| match &target.leads {
            Leads::Doc(doc, _) => Goes::Doc(*doc),
            Leads::File(path) => match self.at(path).map(|attached| &attached.outcome) {
                Some(Ok(cleaned)) => Goes::File(cleaned.file.clone()),
                _ => Goes::Nowhere,
            },
            _ => Goes::Nowhere,
        };
        self.targets.iter().map(|target| (target.written.clone(), goes(target))).collect()
    }

    /// 用到的是哪几个文件的哪一版。原文没变、图片换了，也不是他看到的那一版了。
    ///
    /// 只看正文里怎么写的和内容，文件挪了位置不算换。
    pub fn attachments(&self) -> ContentHash {
        let used = |target: &Target| match &target.leads {
            Leads::File(path) => self.at(path).map(|attached| format!("{}\n{}\n", target.written, attached.original)),
            _ => None,
        };
        let mut used: Vec<String> = self.targets.iter().filter_map(used).collect();
        used.sort();
        used.dedup();
        ContentHash::of(used.concat().as_bytes())
    }

    /// 哪些名字的文件变了，这一篇要重新看一遍。断了的也算，图片可能晚一点才传上来。
    pub fn uses(&self) -> Vec<String> {
        let mut names = HashSet::new();
        for target in &self.targets {
            if let Leads::File(path) | Leads::Unfit(path) = &target.leads {
                names.insert(key(path.name()));
            }
            if !matches!(target.leads, Leads::Here | Leads::Doc(..)) {
                names.insert(key(target.written.rsplit(['/', '\\']).next().unwrap_or_default()));
            }
        }
        let mut names: Vec<String> = names.into_iter().collect();
        names.sort();
        names
    }
}

fn lead(found: &Change, wanted: &mut Vec<(Change, FileKind)>) -> Leads {
    if found.path.is_markdown() {
        return Leads::Doc(found.doc, found.path.clone());
    }
    let Some(kind) = found.path.extension().and_then(|extension| FileKind::of_extension(&extension)) else {
        return Leads::Unfit(found.path.clone());
    };
    if !wanted.iter().any(|(known, _)| known.path == found.path) {
        wanted.push((found.clone(), kind));
    }
    Leads::File(found.path.clone())
}

#[cfg(test)]
mod tests;
