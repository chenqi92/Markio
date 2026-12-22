//! 以什么身份查、在哪些地方查。

use markio_base::{RelPath, Result};
use serde::{Deserialize, Serialize};

use crate::Visibility;
use crate::store::to_text;

/// 查询的范围。每次都要写明，没有默认值：漏写就等于把内部文档交了出去。
///
/// 不在范围里的文档，对这次查询来说就是不存在，标题、标签、链接都不会提到它。
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Scope {
    sees: Visibility,
    /// 没有就是不限。
    places: Option<Vec<Place>>,
}

/// 一个来源，或者来源里的一个文件夹、一篇文档。
#[derive(Debug, Clone, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub struct Place {
    source: String,
    path: Option<RelPath>,
}

impl Scope {
    /// 内部的、公开的，所有来源。只给库的主人用。
    pub fn all() -> Self {
        Self { sees: Visibility::Internal, places: None }
    }

    /// 只有公开的。
    pub fn public() -> Self {
        Self { sees: Visibility::Public, places: None }
    }

    /// 限定在这几处。`sees` 是能看到哪一级：[`Visibility::Internal`] 是都能看。
    ///
    /// 一处都没给，就什么也查不到。
    pub fn within(sees: Visibility, places: impl IntoIterator<Item = Place>) -> Self {
        Self { sees, places: Some(places.into_iter().collect()) }
    }

    pub(crate) fn is_all(&self) -> bool {
        self.sees == Visibility::Internal && self.places.is_none()
    }

    /// 交给查询的第一个参数，配 [`WITH_PLACES`] 用。
    pub(crate) fn places(&self) -> Result<Option<String>> {
        let Some(places) = &self.places else { return Ok(None) };
        let pairs: Vec<_> = places.iter().map(|p| (&p.source, p.path.as_ref().map(RelPath::key))).collect();
        to_text(&pairs).map(Some)
    }

    /// 查询条件：`doc` 这张表里的一篇看不看得见。`doc` 是它在查询里的名字。
    pub(crate) fn sees(&self, doc: &str) -> String {
        let public = match self.sees {
            Visibility::Internal => "1".to_owned(),
            Visibility::Public => format!("{doc}.public"),
        };
        if self.places.is_none() {
            return public;
        }
        format!(
            "{public} AND EXISTS (
                SELECT 1 FROM allowed WHERE allowed.source = {doc}.source AND (allowed.path IS NULL
                    OR allowed.path = {doc}.place OR allowed.below = substr({doc}.place, 1, length(allowed.below))))"
        )
    }
}

impl Place {
    pub fn source(source: impl Into<String>) -> Self {
        Self { source: source.into(), path: None }
    }

    /// `path` 是文件夹时，里面的一切都算。
    pub fn under(source: impl Into<String>, path: RelPath) -> Self {
        Self { source: source.into(), path: Some(path) }
    }
}

/// 放在查询最前面。第一个参数固定是 [`Scope::places`]，别的从第二个开始。
pub(crate) const WITH_PLACES: &str = "WITH allowed (source, path, below) AS MATERIALIZED (
    SELECT value ->> 0, value ->> 1, (value ->> 1) || '/' FROM json_each(?1))";
