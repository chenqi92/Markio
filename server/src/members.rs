//! 成员、邀请、登录、设备。

mod sessions;

use std::collections::HashMap;
use std::net::IpAddr;
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use argon2::password_hash::PasswordHasher;
use argon2::{Argon2, PasswordHash, PasswordVerifier};
use markio_base::{Clock, Code, Error, Result};
use rand::RngExt;
use rusqlite::{Connection, OptionalExtension, Row, params};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use tokio::sync::{Semaphore, watch};

use crate::db::{Db, sql};

pub use sessions::Session;

const INVITE_MS: i64 = 7 * DAY_MS;
const DAY_MS: i64 = 24 * 60 * 60 * 1000;
const SHORTEST_PASSWORD: usize = 10;

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Role {
    /// 只能看。
    Reader,
    /// 能写、能发布、能回复访客。
    Editor,
    /// 还能管成员和库。
    Admin,
}

impl Role {
    fn as_str(self) -> &'static str {
        match self {
            Role::Reader => "reader",
            Role::Editor => "editor",
            Role::Admin => "admin",
        }
    }

    fn read(text: &str) -> Result<Self> {
        match text {
            "reader" => Ok(Role::Reader),
            "editor" => Ok(Role::Editor),
            "admin" => Ok(Role::Admin),
            _ => Err(Error::corrupt("不认识的角色")),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Member {
    pub id: i64,
    pub name: String,
    pub role: Role,
}

#[derive(Clone)]
pub struct Members {
    db: Db,
    clock: Arc<dyn Clock>,
    limiter: Arc<Limiter>,
    /// 算一次密码哈希要 19 MB 内存，小机器上不能让人同时算几十个。
    hashing: Arc<Semaphore>,
    /// 有登录作废、有人换了角色，就加一。
    changed: watch::Sender<u64>,
}

impl Members {
    pub fn new(db: Db, clock: Arc<dyn Clock>) -> Self {
        let hashing = Arc::new(Semaphore::new(2));
        Self { db, clock, limiter: Arc::default(), hashing, changed: watch::channel(0).0 }
    }

    /// 还没有任何成员时，给出第一个管理员的邀请码。每次启动换新的。
    pub async fn first_invite(&self) -> Result<Option<String>> {
        let empty = self
            .db
            .call(|c| c.query_row("SELECT NOT EXISTS(SELECT 1 FROM member)", [], |r| r.get::<_, bool>(0)).map_err(sql))
            .await?;
        if !empty {
            return Ok(None);
        }
        self.db.call(|c| c.execute("DELETE FROM invite", []).map(drop).map_err(sql)).await?;
        self.invite(Role::Admin).await.map(Some)
    }

    pub async fn invite(&self, role: Role) -> Result<String> {
        let code = invite_code();
        let (hash, until) = (digest(&code), self.clock.now_ms() + INVITE_MS);
        self.db
            .call(move |c| {
                c.execute(
                    "INSERT INTO invite(code, role, until_ms) VALUES (?1, ?2, ?3)",
                    params![hash, role.as_str(), until],
                )
                .map(drop)
                .map_err(sql)
            })
            .await?;
        Ok(code)
    }

    /// 用邀请码加入，名字和密码自己定。
    pub async fn join(
        &self,
        code: &str,
        name: &str,
        password: &str,
        device: &str,
        from: IpAddr,
    ) -> Result<(String, Member)> {
        let gate = [format!("join {from}")];
        self.limiter.check(&gate, self.clock.now_ms())?;
        let name = clean_name(name)?;
        if password.chars().count() < SHORTEST_PASSWORD {
            return Err(Error::invalid(format!("密码至少 {SHORTEST_PASSWORD} 个字符")));
        }
        let password = self.hash_password(password).await?;
        let (code, now) = (digest(&code.trim().to_uppercase()), self.clock.now_ms());
        let (who, taken) = (name.clone(), name.clone());
        let joined = self
            .db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let role: Option<String> = tx
                    .query_row(
                        "DELETE FROM invite WHERE code = ?1 AND until_ms > ?2 RETURNING role",
                        params![code, now],
                        |r| r.get(0),
                    )
                    .optional()
                    .map_err(sql)?;
                let Some(role) = role else {
                    return Ok(None);
                };
                tx.execute(
                    "INSERT INTO member(name, role, password, created_ms) VALUES (?1, ?2, ?3, ?4)",
                    params![who, role, password, now],
                )
                .map_err(|e| match sql(e) {
                    e if e.is(Code::Conflict) => Error::conflict(format!("已经有人叫 {taken}")),
                    e => e,
                })?;
                let id = tx.last_insert_rowid();
                tx.commit().map_err(sql)?;
                Ok(Some(Member { id, name: who, role: Role::read(&role)? }))
            })
            .await?;
        let Some(member) = joined else {
            self.limiter.failed(&gate, self.clock.now_ms());
            return Err(Error::new(Code::Forbidden, "邀请码不对，或者已经用过、过期了"));
        };
        Ok((self.start_session(member.id, device).await?, member))
    }

    pub async fn login(&self, name: &str, password: &str, device: &str, from: IpAddr) -> Result<(String, Member)> {
        let key = name.trim().to_lowercase();
        // 按“谁从哪里来”限，免得别人故意输错几次就把你锁在外面。
        let gates = [format!("login {key} {from}"), format!("from {from}")];
        self.limiter.check(&gates, self.clock.now_ms())?;
        let found = self
            .db
            .call(move |c| {
                c.query_row(
                    "SELECT id, name, role, password FROM member WHERE name = ?1 AND disabled_ms IS NULL",
                    [key],
                    |r| Ok((read_member(r)?, r.get::<_, String>(3)?)),
                )
                .optional()
                .map_err(sql)
            })
            .await?;
        let (member, stored) = match found {
            Some((member, stored)) => (Some(member?), stored),
            // 没有这个人也照样算一遍，不让人从快慢看出名字存不存在。
            None => (None, DECOY.to_owned()),
        };
        let ok = self.verify_password(password, stored).await?;
        match member {
            Some(member) if ok => {
                self.limiter.passed(&gates[..1]);
                Ok((self.start_session(member.id, device).await?, member))
            }
            _ => {
                self.limiter.failed(&gates, self.clock.now_ms());
                Err(Error::new(Code::Unauthorized, "名字或密码不对"))
            }
        }
    }

    pub async fn all(&self) -> Result<Vec<Member>> {
        self.db
            .call(|c| {
                let mut query = c
                    .prepare_cached("SELECT id, name, role FROM member WHERE disabled_ms IS NULL ORDER BY id")
                    .map_err(sql)?;
                let rows = query.query_map([], read_member).map_err(sql)?;
                rows.map(|r| r.map_err(sql)?).collect()
            })
            .await
    }

    pub async fn set_role(&self, id: i64, role: Role) -> Result<()> {
        self.change(id, move |c| {
            c.execute("UPDATE member SET role = ?2 WHERE id = ?1 AND disabled_ms IS NULL", params![id, role.as_str()])
        })
        .await
    }

    /// 停用以后所有设备立刻退出，写过的东西和历史记录留着。
    pub async fn disable(&self, id: i64) -> Result<()> {
        let now = self.clock.now_ms();
        self.change(id, move |c| {
            c.execute("DELETE FROM session WHERE member = ?1", [id])?;
            c.execute("UPDATE member SET disabled_ms = ?2 WHERE id = ?1 AND disabled_ms IS NULL", params![id, now])
        })
        .await
    }

    /// 改动成员，但总要留下至少一位管理员，否则谁也管不了这台服务端。
    async fn change(
        &self,
        id: i64,
        work: impl FnOnce(&Connection) -> rusqlite::Result<usize> + Send + 'static,
    ) -> Result<()> {
        let changed = self.changed.clone();
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                if work(&tx).map_err(sql)? == 0 {
                    return Err(Error::not_found(format!("没有编号为 {id} 的成员")));
                }
                let admins: i64 = tx
                    .query_row("SELECT count(*) FROM member WHERE role = 'admin' AND disabled_ms IS NULL", [], |r| {
                        r.get(0)
                    })
                    .map_err(sql)?;
                if admins == 0 {
                    return Err(Error::conflict("至少要留一位管理员"));
                }
                tx.commit().map_err(sql)?;
                changed.send_modify(|n| *n += 1);
                Ok(())
            })
            .await
    }

    /// 忘了密码时在服务器上直接改，顺便让所有设备重新登录。
    pub async fn reset_password(&self, name: &str, password: &str) -> Result<()> {
        if password.chars().count() < SHORTEST_PASSWORD {
            return Err(Error::invalid(format!("密码至少 {SHORTEST_PASSWORD} 个字符")));
        }
        let (name, password) = (name.trim().to_owned(), self.hash_password(password).await?);
        let changed = self.changed.clone();
        self.db
            .call(move |c| {
                let tx = c.transaction().map_err(sql)?;
                let id: i64 = tx
                    .query_row(
                        "UPDATE member SET password = ?2 WHERE name = ?1 AND disabled_ms IS NULL RETURNING id",
                        params![name, password],
                        |r| r.get(0),
                    )
                    .optional()
                    .map_err(sql)?
                    .ok_or_else(|| Error::not_found(format!("没有叫 {name} 的成员")))?;
                tx.execute("DELETE FROM session WHERE member = ?1", [id]).map_err(sql)?;
                tx.commit().map_err(sql)?;
                changed.send_modify(|n| *n += 1);
                Ok(())
            })
            .await
    }

    async fn hash_password(&self, password: &str) -> Result<String> {
        let password = password.to_owned();
        self.crunch(move || {
            let hash = Argon2::default().hash_password(password.as_bytes());
            hash.map(|h| h.to_string()).map_err(|e| Error::internal(format!("密码处理失败：{e}")))
        })
        .await
    }

    async fn verify_password(&self, password: &str, stored: String) -> Result<bool> {
        let password = password.to_owned();
        self.crunch(move || {
            let hash = PasswordHash::new(&stored).map_err(|_| Error::corrupt("存着的密码哈希看不懂"))?;
            Ok(Argon2::default().verify_password(password.as_bytes(), &hash).is_ok())
        })
        .await
    }

    async fn crunch<T: Send + 'static>(&self, work: impl FnOnce() -> Result<T> + Send + 'static) -> Result<T> {
        let _slot = self.hashing.acquire().await.map_err(|e| Error::internal(e.to_string()))?;
        tokio::task::spawn_blocking(work).await.map_err(|e| Error::internal(format!("后台任务中断：{e}")))?
    }
}

/// 随便一个哈希，只为了让“没有这个人”和“密码不对”花一样长的时间。
const DECOY: &str =
    "$argon2id$v=19$m=19456,t=2,p=1$bWFya2lvLWRlY295LXNhbHQ$2Gm2FyUpnBbNQK1LBQYxKDFfXgDlDWCbqXZkEtGq6Ck";

fn read_member(r: &Row<'_>) -> rusqlite::Result<Result<Member>> {
    let (id, name, role): (i64, String, String) = (r.get(0)?, r.get(1)?, r.get(2)?);
    Ok(Role::read(&role).map(|role| Member { id, name, role }))
}

pub(crate) fn digest(secret: &str) -> Vec<u8> {
    Sha256::digest(secret.as_bytes()).to_vec()
}

/// 方便念出来、抄下来的邀请码，去掉了容易看错的字母，约 60 位随机。
fn invite_code() -> String {
    const LETTERS: &[u8] = b"ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    let mut rng = rand::rng();
    let mut code = String::new();
    for i in 0..12 {
        if i > 0 && i % 4 == 0 {
            code.push('-');
        }
        code.push(char::from(LETTERS[rng.random_range(0..LETTERS.len())]));
    }
    code
}

fn clean_name(name: &str) -> Result<String> {
    let name = name.trim();
    let length = name.chars().count();
    if !(1..=40).contains(&length) || name.chars().any(char::is_control) {
        return Err(Error::invalid("名字要在 1 到 40 个字之间"));
    }
    Ok(name.to_owned())
}

/// 输错太多次就等一等，等的时间一次比一次长。
#[derive(Default)]
struct Limiter(Mutex<HashMap<String, Strikes>>);

#[derive(Clone, Copy)]
struct Strikes {
    count: u32,
    until_ms: i64,
}

impl Limiter {
    const FREE: u32 = 5;
    const LONGEST: i64 = 15 * 60 * 1000;

    fn check(&self, keys: &[String], now: i64) -> Result<()> {
        let table = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        let wait = keys.iter().filter_map(|k| table.get(k)).map(|s| s.until_ms - now).max().unwrap_or(0);
        if wait <= 0 {
            return Ok(());
        }
        let wait = Duration::from_millis(u64::try_from(wait).unwrap_or(0));
        Err(Error::new(Code::RateLimited, "试的次数太多，过一会儿再来").with_retry_after(wait))
    }

    fn failed(&self, keys: &[String], now: i64) {
        let mut table = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        if table.len() > 10_000 {
            table.retain(|_, s| s.until_ms > now);
        }
        for (i, key) in keys.iter().enumerate() {
            let strikes = table.entry(key.clone()).or_insert(Strikes { count: 0, until_ms: 0 });
            strikes.count += 1;
            // 同一个地址后面可能有一屋子人，给它多几次机会。
            let free = if i == 0 { Self::FREE } else { Self::FREE * 6 };
            if let Some(over) = strikes.count.checked_sub(free) {
                strikes.until_ms = now + Self::LONGEST.min(1000 << over.min(20));
            }
        }
    }

    fn passed(&self, keys: &[String]) {
        let mut table = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        for key in keys {
            table.remove(key);
        }
    }
}

pub(crate) const SCHEMA: &str = "
CREATE TABLE member(
    id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE, role TEXT NOT NULL,
    password TEXT NOT NULL, created_ms INTEGER NOT NULL, disabled_ms INTEGER);
CREATE TABLE invite(code BLOB PRIMARY KEY, role TEXT NOT NULL, until_ms INTEGER NOT NULL) WITHOUT ROWID;
CREATE TABLE session(
    -- 编号用过就不再用：一直连着的请求凭它认人，换给别人就成了别人的身份。
    id INTEGER PRIMARY KEY AUTOINCREMENT, token BLOB NOT NULL UNIQUE, member INTEGER NOT NULL REFERENCES member(id) ON DELETE CASCADE,
    device TEXT NOT NULL, created_ms INTEGER NOT NULL, seen_ms INTEGER NOT NULL);
";

#[cfg(test)]
mod tests {
    use super::sessions::IDLE_MS;
    use super::*;
    use markio_base::ManualClock;

    fn home() -> IpAddr {
        IpAddr::from([192, 168, 1, 8])
    }

    fn members() -> (tempfile::TempDir, ManualClock, Members) {
        let dir = tempfile::tempdir().unwrap();
        let clock = ManualClock::at(1_000_000);
        let db = Db::open(&dir.path().join("a.db"), &[SCHEMA]).unwrap();
        (dir, clock.clone(), Members::new(db, Arc::new(clock)))
    }

    #[tokio::test]
    async fn 第一位管理员用启动时的邀请码加入() {
        let (_dir, _, members) = members();
        let stale = members.first_invite().await.unwrap().unwrap();
        let code = members.first_invite().await.unwrap().unwrap();
        assert!(members.join(&stale, "陈", "一二三四五六七八九十", "电脑", home()).await.is_err(), "重启后旧码作废");
        let (token, me) =
            members.join(&code.to_lowercase(), " 陈 ", "一二三四五六七八九十", "电脑", home()).await.unwrap();
        assert_eq!((me.name.as_str(), me.role), ("陈", Role::Admin));
        assert_eq!(members.who(&token).await.unwrap().0, me);
        assert!(members.first_invite().await.unwrap().is_none(), "有人了就不再给");
        let again = members.join(&code, "别人", "一二三四五六七八九十", "电脑", home()).await;
        assert_eq!(again.unwrap_err().code(), Code::Forbidden, "一个码只能用一次");
    }

    #[tokio::test]
    async fn 重名时邀请码不作废() {
        let (_dir, _, members) = members();
        let first = members.invite(Role::Admin).await.unwrap();
        members.join(&first, "Chen", "correct horse battery", "a", home()).await.unwrap();
        let code = members.invite(Role::Editor).await.unwrap();
        assert_eq!(
            members.join(&code, "chen", "correct horse battery", "a", home()).await.unwrap_err().code(),
            Code::Conflict
        );
        assert_eq!(members.join(&code, "林", "correct horse battery", "a", home()).await.unwrap().1.role, Role::Editor);
    }

    #[tokio::test]
    async fn 输错太多次要等而且不会连累别的地方() {
        let (_dir, clock, members) = members();
        let code = members.invite(Role::Admin).await.unwrap();
        members.join(&code, "陈", "correct horse battery", "a", home()).await.unwrap();
        for _ in 0..5 {
            assert_eq!(members.login("陈", "猜一个", "x", home()).await.unwrap_err().code(), Code::Unauthorized);
        }
        let blocked = members.login("陈", "correct horse battery", "x", home()).await.unwrap_err();
        assert!(blocked.is(Code::RateLimited) && blocked.retry_after().is_some());
        let elsewhere = IpAddr::from([10, 0, 0, 2]);
        assert!(members.login("陈", "correct horse battery", "手机", elsewhere).await.is_ok(), "本人在别处照样能登录");
        clock.advance(2_000);
        assert!(members.login("陈", "correct horse battery", "x", home()).await.is_ok());
        assert_eq!(
            members.login("没这个人", "随便猜的密码", "x", home()).await.unwrap_err().message(),
            "名字或密码不对"
        );
    }

    #[tokio::test]
    async fn 停用和闲置的设备都进不来() {
        let (_dir, clock, members) = members();
        let code = members.invite(Role::Admin).await.unwrap();
        let (_, boss) = members.join(&code, "陈", "correct horse battery", "a", home()).await.unwrap();
        let code = members.invite(Role::Reader).await.unwrap();
        let (token, lin) = members.join(&code, "林", "correct horse battery", "手机", home()).await.unwrap();
        assert_eq!(members.disable(boss.id).await.unwrap_err().code(), Code::Conflict, "最后一位管理员不能停用");
        assert_eq!(members.set_role(boss.id, Role::Reader).await.unwrap_err().code(), Code::Conflict);
        members.disable(lin.id).await.unwrap();
        assert_eq!(members.who(&token).await.unwrap_err().code(), Code::Unauthorized);

        let (token, _) = members.login("陈", "correct horse battery", "旧电脑", home()).await.unwrap();
        clock.advance(IDLE_MS + 1);
        assert!(members.who(&token).await.is_err(), "半年没用");
        let (token, _) = members.login("陈", "correct horse battery", "新电脑", home()).await.unwrap();
        let session = members.who(&token).await.unwrap().1;
        members.end_session(boss.id, session).await.unwrap();
        assert!(members.who(&token).await.is_err());
        members.reset_password("陈", "another good one").await.unwrap();
        assert!(members.login("陈", "correct horse battery", "x", home()).await.is_err());
    }

    #[tokio::test]
    async fn 注销的编号不会再给别人() {
        let (_dir, _, members) = members();
        let code = members.invite(Role::Admin).await.unwrap();
        let (token, boss) = members.join(&code, "陈", "correct horse battery", "a", home()).await.unwrap();
        let old = members.who(&token).await.unwrap().1;
        assert_eq!(members.still_in(old).await.unwrap(), boss);

        let mut changes = members.changes();
        members.end_session(boss.id, old).await.unwrap();
        assert!(changes.has_changed().unwrap(), "连着的要马上知道");
        changes.mark_unchanged();
        let code = members.invite(Role::Editor).await.unwrap();
        let (token, _) = members.join(&code, "林", "correct horse battery", "b", home()).await.unwrap();
        let new = members.who(&token).await.unwrap().1;
        assert_ne!(new, old, "不然陈那台还连着的设备就成了林");
        assert_eq!(members.still_in(old).await.unwrap_err().code(), Code::Unauthorized);
        assert!(!changes.has_changed().unwrap(), "有人登录不用惊动大家");
        assert!(members.set_role(boss.id, Role::Reader).await.is_err(), "最后一位管理员");
        assert!(!changes.has_changed().unwrap(), "没改成的也不用");
    }
}
