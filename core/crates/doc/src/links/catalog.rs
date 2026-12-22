use std::collections::HashMap;

use markio_base::{RelPath, Result};

use super::{Lookup, key};

/// 放在内存里的文件清单。
#[derive(Debug, Clone, Default)]
pub struct Catalog {
    paths: HashMap<String, Vec<RelPath>>,
    names: HashMap<String, Vec<RelPath>>,
    aliases: HashMap<String, Vec<RelPath>>,
}

impl Catalog {
    pub fn new() -> Self {
        Self::default()
    }

    /// 加一个文档或附件。
    pub fn add(&mut self, path: RelPath) {
        self.names.entry(key(path.name())).or_default().push(path.clone());
        self.paths.entry(key(path.as_str())).or_default().push(path);
    }

    /// 给已经加进来的文档加一个别名。
    pub fn add_alias(&mut self, alias: &str, path: RelPath) {
        self.aliases.entry(key(alias.trim())).or_default().push(path);
    }
}

impl FromIterator<RelPath> for Catalog {
    fn from_iter<I: IntoIterator<Item = RelPath>>(paths: I) -> Self {
        let mut catalog = Self::new();
        paths.into_iter().for_each(|path| catalog.add(path));
        catalog
    }
}

impl Lookup for Catalog {
    fn by_path(&self, path: &str) -> Result<Vec<RelPath>> {
        Ok(self.paths.get(path).cloned().unwrap_or_default())
    }

    fn by_name(&self, name: &str) -> Result<Vec<RelPath>> {
        Ok(self.names.get(name).cloned().unwrap_or_default())
    }

    fn by_alias(&self, alias: &str) -> Result<Vec<RelPath>> {
        Ok(self.aliases.get(alias).cloned().unwrap_or_default())
    }
}
