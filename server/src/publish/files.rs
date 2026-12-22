//! 一个库里现在有哪些文件，链接指到其中的哪一个。

use std::collections::HashMap;

use markio_base::{RelPath, Result};
use markio_doc::links::{Catalog, Resolution, resolve};

use crate::library::Change;

#[derive(Default)]
pub(super) struct Files {
    names: Catalog,
    known: HashMap<RelPath, Change>,
}

/// 一个目标指到哪里。
pub(super) enum Place<'a> {
    Found(&'a Change),
    /// 有几个都合适，说不准是哪个。
    Unsure(Vec<RelPath>),
    Missing,
}

impl Files {
    /// `aliases` 是别名和它属于哪一篇。
    pub fn new(files: Vec<Change>, aliases: Vec<(String, RelPath)>) -> Self {
        let mut names: Catalog = files.iter().map(|file| file.path.clone()).collect();
        for (alias, path) in aliases {
            names.add_alias(&alias, path);
        }
        Self { names, known: files.into_iter().map(|file| (file.path.clone(), file)).collect() }
    }

    /// `from` 是链接写在哪一篇里。
    pub fn find(&self, target: &str, from: &RelPath) -> Result<Place<'_>> {
        Ok(match resolve(target, from, &self.names)? {
            Resolution::Found(path) => self.known.get(&path).map_or(Place::Missing, Place::Found),
            Resolution::Ambiguous(paths) => Place::Unsure(paths),
            Resolution::Missing => Place::Missing,
        })
    }

    pub fn all(&self) -> impl Iterator<Item = &Change> {
        self.known.values()
    }
}
