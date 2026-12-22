//! 应用数据目录。用户的文件夹里只有文档和附件，别的全在这里。

use std::fs;
use std::io::{ErrorKind, Write};
use std::path::{Path, PathBuf};

use markio_base::{Error, Result};
use serde::{Deserialize, Serialize};

pub(crate) struct Home(PathBuf);

impl Home {
    pub fn open(folder: &Path) -> Result<Self> {
        fs::create_dir_all(folder)?;
        Ok(Self(folder.to_path_buf()))
    }

    pub fn file(&self, name: &str) -> PathBuf {
        self.0.join(name)
    }

    pub fn trash(&self) -> PathBuf {
        self.0.join("trash")
    }

    /// 应用自己管的那一份文档。
    pub fn mirror(&self, place: &str) -> PathBuf {
        self.0.join("mirrors").join(place)
    }

    pub fn read<T: Default + for<'a> Deserialize<'a>>(&self, name: &str) -> Result<T> {
        match fs::read(self.file(name)) {
            Ok(bytes) => serde_json::from_slice(&bytes).map_err(|_| Error::corrupt(format!("{name} 看不懂"))),
            Err(e) if e.kind() == ErrorKind::NotFound => Ok(T::default()),
            Err(e) => Err(e.into()),
        }
    }

    pub fn forget(&self, name: &str) -> Result<()> {
        match fs::remove_file(self.file(name)) {
            Err(e) if e.kind() != ErrorKind::NotFound => Err(e.into()),
            _ => Ok(()),
        }
    }

    /// 临时文件默认只有自己能读写，写完再换上去，断电也不会剩下半个。
    pub fn write<T: Serialize>(&self, name: &str, value: &T) -> Result<()> {
        let mut temp = tempfile::NamedTempFile::new_in(&self.0)?;
        let bytes = serde_json::to_vec_pretty(value).map_err(|e| Error::internal(e.to_string()))?;
        temp.write_all(&bytes)?;
        temp.as_file().sync_all()?;
        temp.persist(self.file(name)).map(drop).map_err(|e| e.error.into())
    }
}
