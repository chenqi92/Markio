//! 这台服务端上的所有库，以及谁能看哪一个。

use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::{Arc, PoisonError, RwLock};
use std::time::Duration;

use markio_base::{Clock, Code, Error, Result};
use markio_sources::local::{LocalFolder, LocalOptions};
use rusqlite::params;
use serde::Serialize;
use tokio::sync::broadcast;

use crate::db::{Db, sql};
use crate::library::Library;
use crate::members::{Member, Role};

/// 历史版本留一年。
const KEEP_HISTORY_MS: i64 = 365 * 24 * 60 * 60 * 1000;

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Card {
    pub id: String,
    pub name: String,
    /// 只有自己看得到的库。
    pub private: bool,
    pub can_write: bool,
}

#[derive(Clone)]
struct Shelf {
    name: String,
    owner: Option<i64>,
    folder: PathBuf,
    /// 磁盘没接上时是空的，接上以后会自己补开。
    library: Option<Arc<Library>>,
}

#[derive(Clone)]
pub struct Libraries {
    db: Db,
    clock: Arc<dyn Clock>,
    data: PathBuf,
    max_file: u64,
    open: Arc<RwLock<HashMap<String, Shelf>>>,
    news: broadcast::Sender<(String, i64)>,
}

impl Libraries {
    pub async fn load(db: Db, clock: Arc<dyn Clock>, data: PathBuf, max_file: u64) -> Result<Self> {
        let (news, _) = broadcast::channel(256);
        let all = Self { db, clock, data, max_file, open: Arc::default(), news };
        let rows = all
            .db
            .call(|c| {
                let mut query =
                    c.prepare("SELECT id, name, folder, owner FROM library ORDER BY created_ms, id").map_err(sql)?;
                let rows = query
                    .query_map([], |r| {
                        Ok((
                            r.get::<_, String>(0)?,
                            r.get::<_, String>(1)?,
                            r.get::<_, String>(2)?,
                            r.get::<_, Option<i64>>(3)?,
                        ))
                    })
                    .map_err(sql)?;
                rows.map(|r| r.map_err(sql)).collect::<Result<Vec<_>>>()
            })
            .await?;
        for (id, name, folder, owner) in rows {
            all.shelve(id, name, folder.into(), owner).await;
        }
        Ok(all)
    }

    /// 把一个文件夹加进来当库。同一个文件夹不能加两次，也不能互相包含。
    pub async fn add(&self, name: &str, folder: &Path, owner: Option<i64>) -> Result<Card> {
        let name = name.trim();
        if name.is_empty() || name.chars().count() > 60 {
            return Err(Error::invalid("库名要在 1 到 60 个字之间"));
        }
        std::fs::create_dir_all(folder)?;
        let folder = folder.canonicalize()?;
        let data = self.data.canonicalize()?;
        let taken: Vec<String> = self
            .db
            .call(|c| {
                let mut query = c.prepare("SELECT folder FROM library").map_err(sql)?;
                let rows = query.query_map([], |r| r.get(0)).map_err(sql)?;
                rows.map(|r| r.map_err(sql)).collect()
            })
            .await?;
        // 默认的库就放在数据目录的 `libraries` 里，其他地方都不行，免得把数据库同步出去。
        if data.starts_with(&folder) || (folder.starts_with(&data) && !folder.starts_with(data.join("libraries"))) {
            return Err(Error::invalid("库不能和服务端自己的数据放在一起"));
        }
        if let Some(other) = taken.iter().find(|t| folder.starts_with(t) || Path::new(t).starts_with(&folder)) {
            return Err(Error::conflict(format!("和已有的库重叠：{other}")));
        }
        let (id, place) = (ulid::Ulid::generate().to_string(), folder.to_string_lossy().into_owned());
        let (key, label, now) = (id.clone(), name.to_owned(), self.clock.now_ms());
        self.db
            .call(move |c| {
                c.execute(
                    "INSERT INTO library(id, name, folder, owner, created_ms) VALUES (?1, ?2, ?3, ?4, ?5)",
                    params![key, label, place, owner, now],
                )
                .map(drop)
                .map_err(sql)
            })
            .await?;
        self.shelve(id.clone(), name.to_owned(), folder, owner).await;
        Ok(Card { id, name: name.to_owned(), private: owner.is_some(), can_write: true })
    }

    /// 没指定文件夹时，放在数据目录里，用编号当文件夹名。
    pub fn default_folder(&self) -> PathBuf {
        self.data.join("libraries").join(ulid::Ulid::generate().to_string())
    }

    /// 某个库的盘没挂上，不该让整台服务端起不来，也不该显示成“没有这个库”。
    async fn shelve(&self, id: String, name: String, folder: PathBuf, owner: Option<i64>) {
        let library = match self.open_folder(&id, &folder, owner.is_some()).await {
            Ok(library) => Some(library),
            Err(e) => {
                tracing::error!("打不开库“{name}”：{e}");
                None
            }
        };
        let shelf = Shelf { name, owner, folder, library: library.clone() };
        self.open.write().unwrap_or_else(PoisonError::into_inner).insert(id, shelf);
        if let Some(library) = library {
            // 第一次查看的时候谁都还看不到它，那时说的没人听见。
            library.announce();
        }
    }

    async fn open_folder(&self, id: &str, folder: &Path, private: bool) -> Result<Arc<Library>> {
        let trash = self.data.join("trash").join(id);
        let options = LocalOptions { trash: Some(trash.clone()), max_file: self.max_file, ..LocalOptions::default() };
        let folder = LocalFolder::open(folder, options)?;
        let (db, clock, news) = (self.db.clone(), Arc::clone(&self.clock), self.news.clone());
        let library = Library::open(id.to_owned(), folder, trash, private, db, clock, news).await?;
        if let Err(e) = library.scan().await {
            tracing::warn!("第一次查看库 {id} 没有成功：{e}");
        }
        Ok(Arc::new(library))
    }

    pub fn list(&self, member: &Member) -> Vec<Card> {
        let open = self.open.read().unwrap_or_else(PoisonError::into_inner);
        let mut cards: Vec<Card> = open
            .iter()
            .filter(|(_, s)| can_see(s, member))
            .map(|(id, s)| Card {
                id: id.clone(),
                name: s.name.clone(),
                private: s.owner.is_some(),
                can_write: can_write(s, member),
            })
            .collect();
        cards.sort_by(|a, b| a.id.cmp(&b.id));
        cards
    }

    /// 看不到的库和不存在的库回答一样，不让人试出别人有哪些库。
    pub fn for_reading(&self, id: &str, member: &Member) -> Result<Arc<Library>> {
        self.find(id, member).and_then(|shelf| shelf.library.ok_or_else(unplugged))
    }

    pub fn for_writing(&self, id: &str, member: &Member) -> Result<Arc<Library>> {
        let shelf = self.find(id, member)?;
        if !can_write(&shelf, member) {
            return Err(Error::new(Code::Forbidden, "你在这个库里只能看"));
        }
        shelf.library.ok_or_else(unplugged)
    }

    /// 要替大家拿主意的事：一大批文件不见了，是真的删了还是盘没接上。共用的库由管理员定，私人
    /// 的库由主人定。
    pub fn for_deciding(&self, id: &str, member: &Member) -> Result<Arc<Library>> {
        let shelf = self.find(id, member)?;
        // 私人的库只有主人找得到，走到这里的就是他。
        if shelf.owner.is_none() && member.role != Role::Admin {
            return Err(Error::new(Code::Forbidden, "共用的库要由管理员确认"));
        }
        shelf.library.ok_or_else(unplugged)
    }

    fn find(&self, id: &str, member: &Member) -> Result<Shelf> {
        let open = self.open.read().unwrap_or_else(PoisonError::into_inner);
        open.get(id).filter(|s| can_see(s, member)).cloned().ok_or_else(|| Error::not_found("没有这个库"))
    }

    /// 哪个库变了、变到第几次。只当提醒，漏掉也没关系，客户端按游标自己补。
    pub fn news(&self) -> broadcast::Receiver<(String, i64)> {
        self.news.subscribe()
    }

    pub fn all(&self) -> Vec<Arc<Library>> {
        let open = self.open.read().unwrap_or_else(PoisonError::into_inner);
        open.values().filter_map(|s| s.library.clone()).collect()
    }

    /// 之前没接上的盘，现在接上了没有。
    async fn plug_in(&self) {
        let waiting: Vec<(String, Shelf)> = {
            let open = self.open.read().unwrap_or_else(PoisonError::into_inner);
            open.iter().filter(|(_, s)| s.library.is_none()).map(|(id, s)| (id.clone(), s.clone())).collect()
        };
        for (id, shelf) in waiting {
            let Ok(library) = self.open_folder(&id, &shelf.folder, shelf.owner.is_some()).await else {
                continue;
            };
            tracing::info!("库 {id} 接上了");
            if let Some(shelf) = self.open.write().unwrap_or_else(PoisonError::into_inner).get_mut(&id) {
                shelf.library = Some(Arc::clone(&library));
            }
            library.announce();
        }
    }

    /// 定时去磁盘上看一眼，直到服务端停下。
    pub async fn keep_scanning(self, every: Duration) {
        let mut tick = tokio::time::interval(every);
        tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
        tick.tick().await;
        loop {
            tick.tick().await;
            self.plug_in().await;
            for library in self.all() {
                let id = library.id();
                if let Err(e) = library.scan().await {
                    tracing::warn!("查看库 {id} 没有成功：{e}");
                }
                if let Err(e) = library.sweep(self.clock.now_ms() - KEEP_HISTORY_MS).await {
                    tracing::warn!("清理库 {id} 的旧版本没有成功：{e}");
                }
            }
        }
    }
}

fn unplugged() -> Error {
    Error::offline("这个库所在的磁盘没有接上")
}

fn can_see(shelf: &Shelf, member: &Member) -> bool {
    shelf.owner.is_none_or(|owner| owner == member.id)
}

fn can_write(shelf: &Shelf, member: &Member) -> bool {
    match shelf.owner {
        Some(owner) => owner == member.id,
        None => member.role >= Role::Editor,
    }
}
