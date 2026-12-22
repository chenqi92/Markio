//! 登录着的设备：凭令牌认出是谁，注销、停用以后就不算数了。

use base64::Engine as _;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use markio_base::{Code, Error, Result};
use rand::RngExt;
use rusqlite::{Connection, OptionalExtension, ToSql, params};
use serde::Serialize;
use tokio::sync::watch;

use super::{DAY_MS, Member, Members, digest, read_member};
use crate::db::sql;

/// 半年没用过的设备要重新登录。
pub(super) const IDLE_MS: i64 = 180 * DAY_MS;

/// 一台登录着的设备。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Session {
    pub id: i64,
    pub device: String,
    pub created_ms: i64,
    pub seen_ms: i64,
}

impl Members {
    pub(super) async fn start_session(&self, member: i64, device: &str) -> Result<String> {
        let token = format!("mk_{}", URL_SAFE_NO_PAD.encode(rand::rng().random::<[u8; 32]>()));
        let (hash, now, device) = (digest(&token), self.clock.now_ms(), clean_device(device));
        self.db
            .call(move |c| {
                c.execute(
                    "INSERT INTO session(token, member, device, created_ms, seen_ms) VALUES (?1, ?2, ?3, ?4, ?4)",
                    params![hash, member, device, now],
                )
                .map(drop)
                .map_err(sql)
            })
            .await?;
        Ok(token)
    }

    /// 令牌对应谁、哪台设备。数据库里只有令牌的哈希，库泄露了也登录不了。
    pub async fn who(&self, token: &str) -> Result<(Member, i64)> {
        let (hash, now) = (digest(token), self.clock.now_ms());
        self.db
            .call(move |c| {
                let (member, session, seen) = signed_in(c, "s.token = ?1", hash, now)?;
                // 一分钟内不重复记，免得每个请求都写一次盘。
                if now - seen > 60_000 {
                    c.execute("UPDATE session SET seen_ms = ?2 WHERE id = ?1", params![session, now]).map_err(sql)?;
                }
                Ok((member, session))
            })
            .await
    }

    /// 之前验过的这次登录现在还算不算数，他现在是什么角色。一直连着的请求隔一会儿问一次，
    /// 所以不记“上次见到”，不写盘。
    pub async fn still_in(&self, session: i64) -> Result<Member> {
        let now = self.clock.now_ms();
        self.db.call(move |c| signed_in(c, "s.id = ?1", session, now).map(|(member, ..)| member)).await
    }

    pub async fn sessions(&self, member: i64) -> Result<Vec<Session>> {
        self.db
            .call(move |c| {
                let mut query = c
                    .prepare_cached("SELECT id, device, created_ms, seen_ms FROM session WHERE member = ?1 ORDER BY seen_ms DESC, id DESC")
                    .map_err(sql)?;
                let rows = query
                    .query_map([member], |r| {
                        Ok(Session { id: r.get(0)?, device: r.get(1)?, created_ms: r.get(2)?, seen_ms: r.get(3)? })
                    })
                    .map_err(sql)?;
                rows.map(|r| r.map_err(sql)).collect()
            })
            .await
    }

    pub async fn end_session(&self, member: i64, session: i64) -> Result<()> {
        let changed = self.changed.clone();
        self.db
            .call(move |c| {
                let found = c.execute("DELETE FROM session WHERE id = ?1 AND member = ?2", [session, member]);
                if found.map_err(sql)? == 0 {
                    return Err(Error::not_found("没有这台设备"));
                }
                // 在这里就说，不等回到请求那边：对方可能已经断开，那样连着的就没人去断。
                changed.send_modify(|n| *n += 1);
                Ok(())
            })
            .await
    }

    /// 有登录作废、有人换了角色，这里就动一下。一直连着的请求靠它马上知道，再用
    /// [`Self::still_in`] 看是不是自己。只管这个进程里改的。
    pub fn changes(&self) -> watch::Receiver<u64> {
        self.changed.subscribe()
    }
}

/// 还算数的一次登录：没有注销，没有闲置太久，人也没有停用。返回他是谁、登录的编号、上次见到
/// 的时间。
fn signed_in(c: &Connection, which: &str, key: impl ToSql, now: i64) -> Result<(Member, i64, i64)> {
    let query = format!(
        "SELECT m.id, m.name, m.role, s.id, s.seen_ms FROM session s JOIN member m ON m.id = s.member
         WHERE {which} AND s.seen_ms > ?2 AND m.disabled_ms IS NULL"
    );
    let found =
        c.query_row(&query, params![key, now - IDLE_MS], |r| Ok((read_member(r)?, r.get(3)?, r.get(4)?))).optional();
    let (member, session, seen) = found.map_err(sql)?.ok_or_else(|| Error::new(Code::Unauthorized, "登录已失效"))?;
    Ok((member?, session, seen))
}

fn clean_device(device: &str) -> String {
    let device: String = device.trim().chars().filter(|c| !c.is_control()).take(60).collect();
    if device.is_empty() { "未命名的设备".into() } else { device }
}
