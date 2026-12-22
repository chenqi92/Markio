//! 限制同一个地方来的请求有多快。访客不登录，只能按地址算。

use std::collections::HashMap;
use std::net::IpAddr;
use std::sync::{Mutex, PoisonError};
use std::time::Duration;

use markio_base::{Code, Error, Result};

/// 记到这么多个地址就清一次已经恢复满的，内存不会被刷爆。
const MOST: usize = 20_000;

/// 一桶令牌：最多攒 `burst` 次，之后每 `every_ms` 恢复一次。
#[derive(Debug, Clone, Copy)]
pub struct Rate {
    pub burst: u32,
    pub every_ms: i64,
}

#[derive(Default)]
pub struct Limits(Mutex<HashMap<(&'static str, Place), Bucket>>);

struct Bucket {
    /// 攒了多少毫秒的份额。
    saved: i64,
    at: i64,
}

/// IPv6 一户人家就有一整段地址，按前 64 位算同一个地方。
#[derive(PartialEq, Eq, Hash, Clone, Copy)]
enum Place {
    V4([u8; 4]),
    V6([u16; 4]),
    Everyone,
}

impl From<IpAddr> for Place {
    fn from(ip: IpAddr) -> Self {
        match ip.to_canonical() {
            IpAddr::V4(ip) => Self::V4(ip.octets()),
            IpAddr::V6(ip) => {
                let [a, b, c, d, ..] = ip.segments();
                Self::V6([a, b, c, d])
            }
        }
    }
}

impl Limits {
    pub fn check(&self, what: &'static str, from: IpAddr, rate: Rate, now_ms: i64) -> Result<()> {
        self.take(what, from.into(), rate, now_ms)
    }

    /// 不分地址，全站一共这么多。挡得住换着地址来的人。
    pub fn check_all(&self, what: &'static str, rate: Rate, now_ms: i64) -> Result<()> {
        self.take(what, Place::Everyone, rate, now_ms)
    }

    fn take(&self, what: &'static str, place: Place, rate: Rate, now_ms: i64) -> Result<()> {
        let full = i64::from(rate.burst) * rate.every_ms;
        let mut all = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        if all.len() >= MOST {
            all.retain(|_, b| now_ms - b.at < 3_600_000);
        }
        let bucket = all.entry((what, place)).or_insert(Bucket { saved: full, at: now_ms });
        bucket.saved = (bucket.saved + (now_ms - bucket.at).max(0)).min(full);
        bucket.at = now_ms;
        if bucket.saved < rate.every_ms {
            let wait = Duration::from_millis((rate.every_ms - bucket.saved).unsigned_abs());
            return Err(Error::new(Code::RateLimited, "太快了，歇一会儿再试").with_retry_after(wait));
        }
        bucket.saved -= rate.every_ms;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 攒满的份额用完就要等() {
        let (limits, rate) = (Limits::default(), Rate { burst: 3, every_ms: 1000 });
        let ask = |ip: &str, now| limits.check("ask", ip.parse().unwrap(), rate, now);
        for _ in 0..3 {
            ask("10.0.0.1", 0).unwrap();
        }
        assert_eq!(ask("10.0.0.1", 0).unwrap_err().code(), Code::RateLimited);
        ask("10.0.0.2", 0).unwrap();
        ask("10.0.0.1", 1000).unwrap();
        assert!(ask("10.0.0.1", 1500).is_err());
        assert!(ask("::ffff:10.0.0.1", 1500).is_err(), "换个写法还是同一个地址");
        for i in 0..3 {
            ask(&format!("2001:db8:1:2::{i}"), 0).unwrap();
        }
        assert!(ask("2001:db8:1:2:ffff::9", 0).is_err(), "同一户的 IPv6 算一个地方");
        assert!(limits.check("talk", "10.0.0.1".parse().unwrap(), rate, 1500).is_ok(), "不同的事分开算");
    }
}
