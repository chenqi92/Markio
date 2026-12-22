use std::collections::BTreeMap;
use std::path::Path;
use std::sync::{Mutex, PoisonError};

use markio_base::Result;

use crate::home::Home;

/// 放令牌和密码的地方。手机和电脑上由界面那一侧接到系统钥匙串。
pub trait Secrets: Send + Sync {
    fn get(&self, name: &str) -> Result<Option<String>>;
    fn set(&self, name: &str, value: &str) -> Result<()>;
    fn remove(&self, name: &str) -> Result<()>;
}

/// 没有钥匙串的机器用：一个只有自己能读的文件。
pub struct SecretFile {
    home: Home,
    writing: Mutex<()>,
}

const FILE: &str = "secrets.json";

impl SecretFile {
    pub fn open(folder: &Path) -> Result<Self> {
        Ok(Self { home: Home::open(folder)?, writing: Mutex::new(()) })
    }

    fn change(&self, change: impl FnOnce(&mut BTreeMap<String, String>)) -> Result<()> {
        let _one_at_a_time = self.writing.lock().unwrap_or_else(PoisonError::into_inner);
        let mut all = self.home.read(FILE)?;
        change(&mut all);
        self.home.write(FILE, &all)
    }
}

impl Secrets for SecretFile {
    fn get(&self, name: &str) -> Result<Option<String>> {
        Ok(self.home.read::<BTreeMap<String, String>>(FILE)?.remove(name))
    }

    fn set(&self, name: &str, value: &str) -> Result<()> {
        self.change(|all| drop(all.insert(name.to_owned(), value.to_owned())))
    }

    fn remove(&self, name: &str) -> Result<()> {
        self.change(|all| drop(all.remove(name)))
    }
}
