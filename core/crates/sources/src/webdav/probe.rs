//! 实测服务器的脾气。
//!
//! 说自己支持条件请求的服务器，有的根本不看条件就覆盖。所以第一次用时在来源的根
//! 目录写一个临时文件，拿错的条件去盖它，看它拦不拦。测完删掉，结果记住。

use std::time::{Duration, SystemTime};

use bytes::Bytes;
use markio_base::{Code, ContentHash, RelPath, Result};
use reqwest::header::{ETAG, HeaderValue, IF_MATCH, IF_NONE_MATCH};
use serde::{Deserialize, Serialize};
use tokio::time::sleep;

use super::Inner;
use super::http::{Answer, Call, unix_seconds};
use super::scope::PROBE_PREFIX;
use super::session::header;
use super::trial::{Expiry, insist};
use super::version::{Look, Tag};
use crate::WriteSafety;

/// Apache 在文件改过一秒之内只给弱标记，等过这一秒。
pub(super) const STRONG_AFTER: Duration = Duration::from_millis(1100);

const NOT_THIS: &str = "\"markio-not-this-one\"";
/// 四份一样长，占位的那份不一样长，看大小就知道盖没盖。
const FIRST: &[u8] = b"markio probe 1";
const SECOND: &[u8] = b"markio probe 2";
const THIRD: &[u8] = b"markio probe 3";
const FOURTH: &[u8] = b"markio probe 4";
const OCCUPANT: &[u8] = b"markio probe, do not replace";

/// 实测的结果。存下来，下次启动交回去，就不用每次都写临时文件试一遍。
///
/// 只对测过的那个地址和账号有效，换了地方会自动作废。每个结论都有期限，过期会自动
/// 重测。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub struct Findings {
    /// 是哪个地方的结果。
    place: ContentHash,
    until: Expiry,
    pub(super) writable: bool,
    /// 认 `If-None-Match: *`，不会盖掉已有的。
    pub(super) guards_create: bool,
    /// 认 `If-Match`，版本不对就拒绝覆盖。
    pub(super) guards_replace: bool,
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

    pub(super) fn is_fresh(&self) -> bool {
        self.until.holds(unix_seconds(SystemTime::now()))
    }

    pub fn safety(&self) -> WriteSafety {
        match self {
            Self { writable: false, .. } => WriteSafety::ReadOnly,
            Self { guards_create: true, guards_replace: true, strong_tags: true, .. } => WriteSafety::Atomic,
            _ => WriteSafety::CompareThenWrite,
        }
    }
}

/// 探测用的三个临时文件。
struct Bench<'a> {
    dav: &'a Inner,
    main: RelPath,
    busy: RelPath,
    moved: RelPath,
    /// 可能写成过任何一个，最后就要收拾。
    wrote: bool,
    /// 中途出过说不清的事，结论不能当真。
    shaky: bool,
}

/// 带什么条件去写。
#[derive(Clone, Copy)]
enum Rule<'a> {
    Free,
    IfNew,
    If(&'a str),
}

/// 某一刻看到的样子，外加原样的标记。
struct Seen {
    look: Look,
    tag: Option<Tag>,
    lag: i64,
}

impl Seen {
    /// 去掉强弱之分的标记。
    fn core(&self) -> Option<&str> {
        match self.tag.as_ref()? {
            Tag::Strong(text) => Some(text),
            Tag::Weak(text) => text.strip_prefix("W/"),
        }
    }
}

impl Inner {
    /// 测一遍。连不上、被限流时报错，不下结论。
    pub(super) async fn measure(&self) -> Result<Findings> {
        // 根目录都看不到的话，写不进去说明不了什么。
        self.learn_alias().await?;
        let (mut out, mut shaky) = self.try_out().await?;
        if shaky {
            // 中途出过错，没准冤枉了它，再测一遍。
            (out, shaky) = self.try_out().await?;
        }
        out.until = Expiry::after(unix_seconds(SystemTime::now()), out.safety(), shaky, out.removes);
        tracing::debug!("探测结果：{out:?}");
        Ok(out)
    }

    /// 第二项是中途有没有出过说不清的事。
    async fn try_out(&self) -> Result<(Findings, bool)> {
        let token = format!("{:016x}", rand::random::<u64>());
        let mut out = Findings::read_only(self.place);
        let (mut shaky, mut removes) = (false, true);
        // 点开头的文件有的服务器不让建，有的建了看不见，换成普通名字再试一次。
        for dot in [".", ""] {
            let name = |suffix: &str| RelPath::parse(&format!("{dot}{PROBE_PREFIX}{token}{suffix}.tmp"));
            let (main, busy, moved) = (name("")?, name("-b")?, name("-c")?);
            let mut bench = Bench { dav: self, main, busy, moved, wrote: false, shaky };
            let found = bench.run().await;
            removes &= bench.clean().await;
            shaky = bench.shaky;
            if let Some(found) = found? {
                out = found;
                break;
            }
        }
        Ok((Findings { removes, ..out }, shaky))
    }
}

impl Bench<'_> {
    /// 不让写、写了看不见，返回 `None`。
    async fn run(&mut self) -> Result<Option<Findings>> {
        let mut out = Findings { writable: true, ..Findings::read_only(self.dav.place) };
        out.guards_create = passed(&self.put(FIRST, Rule::IfNew).await?)?;
        if !out.guards_create && self.overwrite(FIRST).await?.is_none() {
            return Ok(None);
        }
        let Some(mut now) = self.look(&self.main).await? else { return Ok(None) };
        out.lag = now.lag;
        if matches!(now.tag, Some(Tag::Weak(_))) {
            sleep(STRONG_AFTER).await;
            now = self.look(&self.main).await?.unwrap_or(now);
            out.warms_up = now.look.condition.is_some();
        }
        let has_tag = now.look.condition.is_some();
        out.guards_create &= !passed(&self.put(SECOND, Rule::IfNew).await?)?;
        out.guards_replace = has_tag && !passed(&self.put(THIRD, Rule::If(NOT_THIS)).await?)?;

        // 光听它说拒绝还不够，读回来看内容是不是真的没动。
        let (bytes, claimed) = self.dav.get(&self.main).await?;
        match &bytes[..] {
            FIRST => {}
            SECOND => out.guards_create = false,
            THIRD => out.guards_replace = false,
            _ => {
                // 可能它会改动内容，也可能只是这一次被登录页截住了。
                tracing::warn!("写进去的和读出来的不一样，只能当只读用");
                self.shaky = true;
                return Ok(Some(Findings::read_only(self.dav.place)));
            }
        }
        if bytes != FIRST {
            let Some(after) = self.look(&self.main).await? else { return Ok(None) };
            now = after;
        }
        out.get_agrees = claimed.is_some_and(|c| c.same(&now.look));
        let rewritable =
            if has_tag { self.check_tags(&mut out, now).await? } else { self.overwrite(FOURTH).await?.is_some() };
        if !rewritable {
            tracing::warn!("新建的临时文件改不了，只能当只读用");
            return Ok(Some(Findings::read_only(self.dav.place)));
        }
        self.check_names(&mut out).await?;
        Ok(Some(out))
    }

    /// 等长地改一次内容，看标记跟不跟着变，并顺便确认对的条件确实能通过。根本改不了
    /// 时返回假。
    async fn check_tags(&mut self, out: &mut Findings, mut now: Seen) -> Result<bool> {
        out.strong_tags = now.look.strong.is_some();
        for body in [FOURTH, FIRST, FOURTH] {
            let mut answer = None;
            if let Some(tag) = now.look.condition.as_deref().filter(|_| out.guards_replace) {
                let told = self.put(body, Rule::If(tag)).await?;
                // 连对的条件也拒绝，多半是中间的代理改过标记。条件不能用了。
                out.guards_replace = passed(&told)?;
                answer = out.guards_replace.then_some(told);
            }
            if answer.is_none() {
                answer = self.overwrite(body).await?;
            }
            let Some(answer) = answer else { return Ok(false) };
            let Some(next) = self.look(&self.main).await? else {
                self.shaky = true;
                return Ok(false);
            };
            let reported = answer.header(&ETAG).and_then(Tag::parse);
            out.put_reports = next.look.strong.is_some() && reported == next.tag;
            if next.core() == now.core() {
                (out.trust_tags, out.strong_tags, out.put_reports) = (false, false, false);
                break;
            }
            // 跨过了一秒的话，标记本来就该变，说明不了什么，再来一次。
            let same_second = next.look.modified == now.look.modified;
            now = next;
            if same_second || out.warms_up {
                break;
            }
        }
        Ok(true)
    }

    /// 不带条件地改。不让改时返回 `None`；一直出错的不下结论。
    async fn overwrite(&mut self, body: &'static [u8]) -> Result<Option<Answer>> {
        let answer = self.put(body, Rule::Free).await?;
        if answer.is_hiccup() {
            return Err(answer.refusal("探测服务器"));
        }
        Ok(passed(&answer)?.then_some(answer))
    }

    /// 分不分大小写、能不能改名、改名和删除认不认条件。
    async fn check_names(&mut self, out: &mut Findings) -> Result<()> {
        let (busy, moved) = (self.busy.clone(), self.moved.clone());
        let upper = RelPath::parse(&self.main.as_str().to_uppercase())?;
        out.folds_case = self.look(&upper).await?.is_some();

        let call = self.dav.put_call(&busy, &Bytes::from_static(OCCUPANT), &None)?;
        let has_busy = passed(&self.send(call).await?)?;
        if has_busy {
            let replaced = self.rename(&busy, None).await?;
            let kept = self.look(&busy).await?.is_some_and(|s| s.look.size == OCCUPANT.len() as u64);
            out.spares_target = !replaced && kept;
            out.moves = replaced && !kept;
        }
        if !out.moves {
            let stopped = !self.rename(&moved, Some(NOT_THIS)).await?;
            let went = !stopped || self.rename(&moved, None).await?;
            let arrived = self.look(&moved).await?.is_some_and(|s| s.look.size == FIRST.len() as u64);
            out.moves = went && arrived;
            // 覆盖时连对的条件也不放行的，这里拦下来说明不了它认条件。
            out.guards_move = stopped && out.moves && out.guards_replace;
        }
        if has_busy && out.guards_replace {
            let stopped = !passed(&self.delete(&busy, Some(NOT_THIS)).await?)?;
            out.guards_remove = stopped && self.look(&busy).await?.is_some();
        }
        Ok(())
    }

    async fn send(&mut self, call: Call) -> Result<Answer> {
        let session = &self.dav.session;
        insist(&mut self.shaky, || async { Ok(session.send(call.clone()).await?.answer) }).await
    }

    async fn rename(&mut self, to: &RelPath, tag: Option<&str>) -> Result<bool> {
        let call = self.dav.move_call(&self.main, to, tag)?;
        passed(&self.send(call).await?)
    }

    async fn delete(&mut self, path: &RelPath, tag: Option<&str>) -> Result<Answer> {
        let call = self.dav.delete_call(path, tag)?;
        self.send(call).await
    }

    async fn put(&mut self, body: &'static [u8], rule: Rule<'_>) -> Result<Answer> {
        let guard = match rule {
            Rule::Free => None,
            Rule::IfNew => Some((IF_NONE_MATCH, HeaderValue::from_static("*"))),
            Rule::If(tag) => Some((IF_MATCH, header(tag)?)),
        };
        let call = self.dav.put_call(&self.main, &Bytes::from_static(body), &guard)?;
        let answer = self.send(call).await;
        // 明确被拒的才没有东西要收拾。断线、出错的，对方那边可能已经写好了。
        self.wrote |= answer.as_ref().map_or(true, |a| !a.status.is_client_error());
        answer
    }

    /// 那里没有东西时返回 `None`。
    async fn look(&self, path: &RelPath) -> Result<Option<Seen>> {
        let (all, at) = match self.dav.propfind(self.dav.session.address.file(path)?, "0", "探测服务器").await {
            Err(e) if matches!(e.code(), Code::NotFound | Code::Forbidden) => return Ok(None),
            other => other?,
        };
        let Some(record) = all.first().filter(|r| r.failed.is_none()) else { return Ok(None) };
        let look = Look::new(record.tag.clone(), record.modified, record.size.unwrap_or(0), at, true);
        let lag = record.modified.map_or(0, |modified| at.lag_behind(modified));
        Ok(Some(Seen { look, tag: record.tag.clone(), lag }))
    }

    /// 收拾干净。对方不让删时返回假。断了线倒没关系，以后列目录时会再收一次。
    async fn clean(&mut self) -> bool {
        let mut allowed = true;
        if !self.wrote {
            return allowed;
        }
        for path in [self.main.clone(), self.busy.clone(), self.moved.clone()] {
            match self.delete(&path, None).await.map(|answer| (answer.is_done(), answer.status.as_u16())) {
                Ok((true, _) | (_, 404 | 410)) => {}
                Ok((_, status)) => {
                    tracing::warn!("探测用的临时文件 {path} 没有删掉（{status}）");
                    allowed &= !matches!(status, 403 | 405 | 501);
                }
                Err(e) => tracing::warn!("探测用的临时文件 {path} 没有删掉：{e}"),
            }
        }
        allowed
    }
}

/// 做成了还是被拒了。登录、限流、对方忙不过来都不算结论，原样报上去。
///
/// 一再地 500 和 502 算被拒：有的服务器碰到不认识的条件或方法不说“不支持”，而是直
/// 接出错；代理处理不了改名的目标地址时也是 502。
fn passed(answer: &Answer) -> Result<bool> {
    match answer.status.as_u16() {
        _ if answer.is_done() => Ok(true),
        400 | 403..=407 | 409..=412 | 414..=422 | 500..=502 => Ok(false),
        _ => Err(answer.refusal("探测服务器")),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 三样都齐才算原子写入() {
        let place = ContentHash::of(b"here");
        let whole = Findings {
            writable: true,
            guards_create: true,
            guards_replace: true,
            strong_tags: true,
            ..Findings::read_only(place)
        };
        assert_eq!(whole.safety(), WriteSafety::Atomic);
        for lacking in [
            Findings { guards_create: false, ..whole },
            Findings { guards_replace: false, ..whole },
            Findings { strong_tags: false, ..whole },
        ] {
            assert_eq!(lacking.safety(), WriteSafety::CompareThenWrite);
        }
        assert_eq!(Findings::read_only(place).safety(), WriteSafety::ReadOnly);
    }
}
