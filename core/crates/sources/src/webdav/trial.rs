//! 实测时的几条规矩，WebDAV 和 S3 都照这个来。
//!
//! 一是对方说“我出错了”时多问两次：可能只是碰巧，也可能是它碰到不认识的条件就这
//! 样，只看一次分不清。二是结论都有期限，免得碰巧得出的错结论一直错下去。三是光看它拦
//! 不拦错的条件还不够，还要让两次写入撞在一起，看它是不是在落盘的那一刻才核对。

use std::time::Duration;

use markio_base::{Error, Result};
use serde::{Deserialize, Serialize};
use tokio::time::{sleep, timeout};

use super::http::Answer;
use super::pulse::Gate;
const PATIENCE: [Duration; 2] = [Duration::from_millis(200), Duration::from_millis(800)];

const TEN_MINUTES: i64 = 10 * 60;
const ONE_DAY: i64 = 24 * 60 * 60;
const ONE_MONTH: i64 = 30 * ONE_DAY;

/// 问一次，对方出错就再问。先出错、后来又好了的，在 `shaky` 里记下：出错的那次到底
/// 做没做成说不准，后面的回答也就不能全信。
pub(crate) async fn insist<F, R>(shaky: &mut bool, mut ask: impl FnMut() -> F) -> Result<R>
where
    F: Future<Output = Result<R>>,
    R: AsRef<Answer>,
{
    let mut reply = ask().await?;
    for wait in PATIENCE {
        if !reply.as_ref().is_hiccup() {
            break;
        }
        sleep(wait).await;
        reply = ask().await?;
        *shaky |= !reply.as_ref().is_hiccup();
    }
    Ok(reply)
}

/// 停在半路的时候，最多让插队的等这么久。有的服务器会锁住文件，等前一个写完才理后一个。
const QUEUE: Duration = Duration::from_secs(3);

/// 停多久才够让对方看见已经发出去的东西。照它平时答得多快来定。
pub(crate) fn settle_time(took: Duration) -> Duration {
    (took * 4).clamp(Duration::from_millis(100), Duration::from_secs(1))
}

/// 上传到一半停住，趁这时候做另一件事，做完再照 `then` 说的放行或者掐断。返回两头各得到
/// 什么。
///
/// 还没停住就有了回音的，插不进去，后一项是 `None`。
pub(crate) async fn cut_in<A, B>(
    gate: &Gate,
    pause: Duration,
    then: fn(&Gate),
    slow: impl Future<Output = A>,
    meanwhile: impl Future<Output = B>,
) -> (A, Option<B>) {
    let mut slow = std::pin::pin!(slow);
    tokio::select! {
        biased;
        done = slow.as_mut() => return (done, None),
        () = gate.reached() => {}
    }
    let meanwhile = async {
        sleep(pause).await;
        let mut work = std::pin::pin!(meanwhile);
        let done = timeout(QUEUE, work.as_mut()).await;
        then(gate);
        match done {
            Ok(done) => done,
            Err(_) => work.await,
        }
    };
    let (slow, done) = tokio::join!(slow, meanwhile);
    (slow, Some(done))
}

/// 撞在一起的两次写入各写什么：慢的那次在前。正好赶上登录口令过期、服务器打嗝时要再试，
/// 每次都得换内容：标记由内容算出来的，写回一样的东西，标记就没变，看着像没拦住。
pub(crate) const RACES: [[&[u8]; 2]; 3] = [
    [b"markio probe 5", b"markio probe 6"],
    [b"markio probe 7", b"markio probe 8"],
    [b"markio probe 9", b"markio probe a"],
];

/// 没测成。
#[derive(Debug)]
pub(crate) struct Stuck {
    pub why: Error,
    /// 有临时文件没删掉。接着反复地测，会越积越多。
    pub littered: bool,
}

impl From<Error> for Stuck {
    fn from(why: Error) -> Self {
        Self { why, littered: false }
    }
}

/// 收拾临时文件的结果。
pub(crate) struct Left {
    /// 对方让不让删。
    pub allowed: bool,
    /// 还有没删掉的。
    pub any: bool,
}

/// 不让删的，再试也是这样，还是只是眼下不行。
pub(crate) fn is_final(status: u16) -> bool {
    (400..500).contains(&status) && !matches!(status, 401 | 408 | 423 | 425 | 429) || matches!(status, 501 | 505)
}

/// 结论管到什么时候，Unix 秒。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub(crate) struct Expiry(i64);

impl Expiry {
    /// `shaky` 是测的时候出过说不清的事，`removes` 是写的临时文件删得掉。
    pub fn after(now: i64, shaky: bool, removes: bool) -> Self {
        let lasts = match (shaky, removes) {
            // 先用着，不然每写一个文件都要重测一遍。
            (true, true) => TEN_MINUTES,
            // 每测一次都会留下几个删不掉的文件，能少测就少测。
            (true, false) => ONE_DAY,
            (false, false) => ONE_MONTH,
            // 做不到的，可能明天就改了权限或者升了级。做得到的也会变：服务器换了版本，前面
            // 多了一层代理。变了以后光看回应看不出来，所以也只管一天。
            (false, true) => ONE_DAY,
        };
        Self(now.saturating_add(lasts))
    }

    /// 钟往回拨过的话，期限会显得特别远，那也不算数。
    pub fn holds(self, now: i64) -> bool {
        (1..=ONE_MONTH).contains(&self.0.saturating_sub(now))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 结论越靠不住管得越短() {
        let lasts = |shaky, removes| {
            let expiry = Expiry::after(1_000, shaky, removes);
            let holds = |later| expiry.holds(1_000 + later);
            assert!(!expiry.holds(1_000 - ONE_MONTH - 1), "钟往回拨过");
            [ONE_MONTH, ONE_DAY, TEN_MINUTES].into_iter().find(|t| holds(t - 1) && !holds(*t))
        };
        assert_eq!(lasts(false, true), Some(ONE_DAY));
        assert_eq!(lasts(true, true), Some(TEN_MINUTES));
        assert_eq!(lasts(true, false), Some(ONE_DAY));
        assert_eq!(lasts(false, false), Some(ONE_MONTH), "删不掉临时文件的，少测几次");
        assert!(!Expiry::default().holds(1_703_232_000));
    }
}
