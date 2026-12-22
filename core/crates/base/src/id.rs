use std::fmt;
use std::str::FromStr;

use serde::{Deserialize, Serialize};
use ulid::Ulid;

use crate::{Error, Result};

/// 文档编号。改名、换文件夹、换来源都不变；只存在索引里，不写进用户的文件。
#[derive(Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(transparent)]
pub struct DocId(Ulid);

impl DocId {
    pub fn generate() -> Self {
        Self(Ulid::generate())
    }
}

impl fmt::Display for DocId {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        self.0.fmt(f)
    }
}

impl fmt::Debug for DocId {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        self.0.fmt(f)
    }
}

impl FromStr for DocId {
    type Err = Error;
    fn from_str(text: &str) -> Result<Self> {
        Ulid::from_string(text).map(Self).map_err(|_| Error::invalid("不是合法的文档编号"))
    }
}
