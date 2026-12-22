//! 实测服务器的脾气。
//!
//! 说自己支持条件请求的服务器，有的根本不看条件就覆盖。所以第一次用时在来源的根
//! 目录写几个临时文件，拿错的条件去盖它，看它拦不拦。测完删掉，结果记住。具体怎么测见
//! `bench`。

use markio_base::{ContentHash, RelPath};
use serde::{Deserialize, Serialize};

use super::Inner;
use super::bench::Bench;
use super::scope::PROBE_PREFIX;
use super::trial::{Expiry, Stuck};
use crate::WriteSafety;

/// 实测的结果。存下来，下次启动交回去，就不用每次都写临时文件试一遍。
///
/// 只对测过的那个地址和账号有效，换了地方会自动作废。每个结论都有期限，过期会自动
/// 重测。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct Findings {
    /// 是哪个地方的结果。
    pub(super) place: ContentHash,
    pub(super) until: Expiry,
    pub(super) writable: bool,
    /// 认 `If-None-Match: *`，不会盖掉已有的。
    pub(super) guards_create: bool,
    /// 认 `If-Match`，版本不对就拒绝覆盖。
    pub(super) guards_replace: bool,
    /// 核对版本和换上新内容是同一步。有的一收到请求头就核对，正文慢慢收完才落盘，这中间
    /// 别人写好的会被盖掉，还两边都说成了。
    pub(super) one_step: bool,
    /// 上传断在半路，会把收到的半截留在那里。没测出来的当作会。
    pub(super) tears: bool,
    /// 亲眼见过它把文件夹里的东西列出来。中间的代理弄丢了 `Depth` 的，每个文件夹看上去
    /// 都是空的。
    pub(super) lists: bool,
    /// 删除时也认 `If-Match`。不认的只能先看一眼再删，中间有很短的空档。
    pub(super) guards_remove: bool,
    /// 删得掉自己写的东西。有的账号只许写不许删。
    pub(super) removes: bool,
    pub(super) guards_move: bool,
    /// 改名时不会盖掉目标。
    pub(super) spares_target: bool,
    pub(super) moves: bool,
    /// 有强标记，而且内容一变它就变。
    pub(super) strong_tags: bool,
    /// 强标记可以信。没有强标记时也是真，免得误伤。
    pub(super) trust_tags: bool,
    /// 刚写完只给弱标记，过一会儿才转强。
    pub(super) warms_up: bool,
    /// GET 带回的标记和时间与列目录时一致。
    pub(super) get_agrees: bool,
    /// PUT 的回应里就有新的标记。
    pub(super) put_reports: bool,
    pub(super) folds_case: bool,
    /// 文件时间比回应里的 Date 慢多少秒。
    pub(super) lag: i64,
}

impl Findings {
    pub(super) fn read_only(place: ContentHash) -> Self {
        Self {
            place,
            until: Expiry::default(),
            writable: false,
            guards_create: false,
            guards_replace: false,
            one_step: false,
            tears: true,
            lists: false,
            guards_remove: false,
            removes: false,
            guards_move: false,
            spares_target: false,
            moves: false,
            strong_tags: false,
            trust_tags: true,
            warms_up: false,
            get_agrees: false,
            put_reports: false,
            folds_case: false,
            lag: 0,
        }
    }

    pub(super) fn is_for(&self, place: ContentHash) -> bool {
        self.place == place
    }

    /// `now` 是 Unix 秒。
    pub(super) fn is_fresh(&self, now: i64) -> bool {
        self.until.holds(now)
    }

    /// 没测出名堂，但是这一天里也不要再测了。
    pub(super) fn give_up_for_today(self, now: i64) -> Self {
        Self { until: Expiry::after(now, true, false), ..self }
    }

    pub fn safety(&self) -> WriteSafety {
        match self {
            Self { writable: false, .. } => WriteSafety::ReadOnly,
            Self { guards_create: true, guards_replace: true, strong_tags: true, one_step: true, .. } => {
                WriteSafety::Atomic
            }
            _ => WriteSafety::CompareThenWrite,
        }
    }
}

impl Inner {
    /// 测一遍。连不上、被限流时报错，不下结论。
    pub(super) async fn measure(&self) -> Result<Findings, Stuck> {
        // 根目录都看不到的话，写不进去说明不了什么。
        self.learn_alias().await?;
        let (mut out, mut shaky) = self.try_out().await?;
        if shaky {
            // 中途出过错，没准冤枉了它，再测一遍。
            (out, shaky) = self.try_out().await?;
        }
        out.until = Expiry::after(self.now(), shaky, out.removes);
        tracing::debug!("探测结果：{out:?}");
        Ok(out)
    }

    /// 第二项是中途有没有出过说不清的事。
    async fn try_out(&self) -> Result<(Findings, bool), Stuck> {
        let token = format!("{:016x}", rand::random::<u64>());
        let mut out = Findings::read_only(self.place);
        let (mut shaky, mut removes, mut littered) = (false, true, false);
        // 点开头的文件有的服务器不让建，有的建了看不见，换成普通名字再试一次。
        for dot in [".", ""] {
            let name = |suffix: &str| RelPath::parse(&format!("{dot}{PROBE_PREFIX}{token}{suffix}.tmp"));
            let mut bench = Bench::new(self, [name("")?, name("-b")?, name("-c")?, name("-d")?], shaky);
            let found = bench.run().await;
            let left = bench.clean().await;
            shaky = bench.shaky;
            removes &= left.allowed;
            littered |= left.any;
            if let Some(found) = found.map_err(|why| Stuck { why, littered })? {
                out = found;
                break;
            }
        }
        Ok((Findings { removes, ..out }, shaky))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 样样都齐才算原子写入() {
        let place = ContentHash::of(b"here");
        let whole = Findings {
            writable: true,
            guards_create: true,
            guards_replace: true,
            strong_tags: true,
            one_step: true,
            tears: false,
            ..Findings::read_only(place)
        };
        assert_eq!(whole.safety(), WriteSafety::Atomic);
        for lacking in [
            Findings { guards_create: false, ..whole },
            Findings { guards_replace: false, ..whole },
            Findings { strong_tags: false, ..whole },
            Findings { one_step: false, ..whole },
        ] {
            assert_eq!(lacking.safety(), WriteSafety::CompareThenWrite);
        }
        assert_eq!(Findings::read_only(place).safety(), WriteSafety::ReadOnly);
    }
}
