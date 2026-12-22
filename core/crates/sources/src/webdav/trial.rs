//! 实测时的两条规矩，WebDAV 和 S3 都照这个来。
//!
//! 一是对方说“我出错了”时多问两次：可能只是碰巧，也可能是它碰到不认识的条件就这
//! 样，只看一次分不清。二是结论都有期限，免得碰巧得出的错结论一直错下去。

use std::time::Duration;

use markio_base::Result;
use serde::{Deserialize, Serialize};
use tokio::time::sleep;

use super::http::Answer;
use crate::WriteSafety;

const PATIENCE: [Duration; 2] = [Duration::from_millis(200), Duration::from_millis(800)];

const TEN_MINUTES: i64 = 10 * 60;
const ONE_DAY: i64 = 24 * 60 * 60;
const ONE_MONTH: i64 = 30 * ONE_DAY;

/// 问一次，对方出错就再问。先出错、后来又好了的，在 `shaky` 里记下：出错的那次到底
/// 做没做成说不准，后面的回答也就不能全信。
pub(crate) async fn insist<F>(shaky: &mut bool, mut ask: impl FnMut() -> F) -> Result<Answer>
where
    F: Future<Output = Result<Answer>>,
{
    let mut answer = ask().await?;
    for wait in PATIENCE {
        if !answer.is_hiccup() {
            break;
        }
        sleep(wait).await;
        answer = ask().await?;
        *shaky |= !answer.is_hiccup();
    }
    Ok(answer)
}

/// 结论管到什么时候，Unix 秒。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub(crate) struct Expiry(i64);

impl Expiry {
    /// `shaky` 是测的时候出过说不清的事，`removes` 是写的临时文件删得掉。
    pub fn after(now: i64, safety: WriteSafety, shaky: bool, removes: bool) -> Self {
        let lasts = match (shaky, removes) {
            // 先用着，不然每写一个文件都要重测一遍。
            (true, true) => TEN_MINUTES,
            // 每测一次都会留下几个删不掉的文件，能少测就少测。
            (true, false) => ONE_DAY,
            (false, false) => ONE_MONTH,
            // 做得到的也会变：服务器换了版本，前面多了一层代理。
            (false, true) if safety == WriteSafety::Atomic => ONE_MONTH,
            // 做不到的，可能明天就改了权限或者升了级。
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
        let lasts = |safety, shaky, removes| {
            let expiry = Expiry::after(1_000, safety, shaky, removes);
            let holds = |later| expiry.holds(1_000 + later);
            assert!(!expiry.holds(1_000 - ONE_MONTH - 1), "钟往回拨过");
            [ONE_MONTH, ONE_DAY, TEN_MINUTES].into_iter().find(|t| holds(t - 1) && !holds(*t))
        };
        use WriteSafety::{Atomic, CompareThenWrite, ReadOnly};
        assert_eq!(lasts(Atomic, false, true), Some(ONE_MONTH));
        assert_eq!(lasts(CompareThenWrite, false, true), Some(ONE_DAY));
        assert_eq!(lasts(ReadOnly, false, true), Some(ONE_DAY));
        for safety in [Atomic, CompareThenWrite, ReadOnly] {
            assert_eq!(lasts(safety, true, true), Some(TEN_MINUTES));
            assert_eq!(lasts(safety, false, false), Some(ONE_MONTH), "删不掉临时文件的，少测几次");
        }
        assert!(!Expiry::default().holds(1_703_232_000));
    }
}
