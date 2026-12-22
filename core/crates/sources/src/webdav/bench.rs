//! 拿几个临时文件去试服务器。
//!
//! 一条规矩贯穿始终：它说的不算，回头看到的才算。

use std::time::Duration;

use bytes::Bytes;
use markio_base::{Code, Error, RelPath, Result};
use reqwest::header::{ETAG, HeaderValue, IF_MATCH, IF_NONE_MATCH};
use tokio::time::sleep;

use super::Inner;
use super::http::{Answer, Call};
use super::probe::Findings;
use super::pulse::Gate;
use super::scope::TORN_SIZE;
use super::session::{Reply, header};
use super::trial::{Left, RACES, cut_in, insist, is_final, settle_time};
use super::version::{Look, Tag};

/// Apache 在文件改过一秒之内只给弱标记，等过这一秒。
pub(super) const STRONG_AFTER: Duration = Duration::from_millis(1100);

const NOT_THIS: &str = "\"markio-not-this-one\"";
/// 几份一样长，占位的那份不一样长，看大小就知道盖没盖。
const FIRST: &[u8] = b"markio probe 1";
const SECOND: &[u8] = b"markio probe 2";
const THIRD: &[u8] = b"markio probe 3";
const FOURTH: &[u8] = b"markio probe 4";
const OCCUPANT: &[u8] = b"markio probe, do not replace";

/// 探测用的四个临时文件。
pub(super) struct Bench<'a> {
    dav: &'a Inner,
    main: RelPath,
    busy: RelPath,
    moved: RelPath,
    torn: RelPath,
    /// 可能写成过任何一个，最后就要收拾。
    wrote: bool,
    /// 中途出过说不清的事，结论不能当真。
    pub shaky: bool,
    /// 对方平时答一次要多久。
    took: Duration,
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

impl<'a> Bench<'a> {
    pub fn new(dav: &'a Inner, [main, busy, moved, torn]: [RelPath; 4], shaky: bool) -> Self {
        Self { dav, main, busy, moved, torn, wrote: false, shaky, took: Duration::ZERO }
    }

    /// 不让写、写了看不见，返回 `None`。
    pub async fn run(&mut self) -> Result<Option<Findings>> {
        let mut out = Findings { writable: true, ..Findings::read_only(self.dav.place) };
        out.guards_create = self.put(FIRST, Rule::IfNew).await?.is_some();
        if !out.guards_create && self.overwrite(FIRST).await?.is_none() {
            return Ok(None);
        }
        let Some(mut now) = self.look(&self.main).await? else { return Ok(None) };
        out.lists = self.sees_children().await?;
        if !out.lists && self.main.as_str().starts_with('.') {
            // 也许只是点开头的不给列出来，换个名字再看。
            return Ok(None);
        }
        out.lag = now.lag;
        if matches!(now.tag, Some(Tag::Weak(_))) {
            sleep(STRONG_AFTER).await;
            now = self.look(&self.main).await?.unwrap_or(now);
            out.warms_up = now.look.condition.is_some();
        }
        let has_tag = now.look.condition.is_some();
        out.guards_create &= self.put(SECOND, Rule::IfNew).await?.is_none();
        out.guards_replace = has_tag && self.put(THIRD, Rule::If(NOT_THIS)).await?.is_none();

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
        if out.guards_create && out.guards_replace && out.strong_tags {
            out.one_step = self.wins_no_race(out.warms_up).await?;
        }
        self.check_names(&mut out).await?;
        out.tears = self.leaves_halves().await?;
        Ok(Some(out))
    }

    /// 文件已经写在那里了，列一次根目录看它给不给列。
    async fn sees_children(&self) -> Result<bool> {
        match self.dav.propfind(self.dav.session.address.root().clone(), "1", "探测服务器").await {
            Ok((all, _)) => Ok(all.len() > 1),
            Err(e) if e.is(Code::TooLarge) => Ok(true),
            Err(e) => Err(e),
        }
    }

    /// 等长地改一次内容，看标记跟不跟着变，并顺便确认对的条件确实能通过。根本改不了
    /// 时返回假。
    async fn check_tags(&mut self, out: &mut Findings, mut now: Seen) -> Result<bool> {
        out.strong_tags = now.look.strong.is_some();
        for body in [FOURTH, FIRST, FOURTH] {
            let mut answer = None;
            if let Some(tag) = now.look.condition.as_deref().filter(|_| out.guards_replace) {
                answer = self.put(body, Rule::If(tag)).await?;
                // 连对的条件也拒绝，多半是中间的代理改过标记。条件不能用了。
                out.guards_replace = answer.is_some();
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

    /// 两次写入拿着同一版，慢的那次先开口、后写完。两次都放行的，说明它一开口就核对完了，
    /// 等落盘时先写好的那份已经被盖掉。
    async fn wins_no_race(&mut self, warms_up: bool) -> Result<bool> {
        for [early, late] in RACES {
            if warms_up {
                sleep(STRONG_AFTER).await;
            }
            let tag = self.look(&self.main).await?.and_then(|s| s.look.condition);
            let Some(tag) = tag else { continue };
            let guard = Some((IF_MATCH, header(&tag)?));
            let gate = Gate::new(early.len() / 2);
            let early = self.dav.put_call(&self.main, &Bytes::from_static(early), &guard)?;
            let late = self.dav.put_call(&self.main, &Bytes::from_static(late), &guard)?;
            let session = &self.dav.session;
            let early = session.send(Call { gate: Some(gate.clone()), ..early });
            let (early, late) = cut_in(&gate, settle_time(self.took), Gate::open, early, session.send(late)).await;
            // 停了不止一次的，是口令过期整个重发过，那就没有撞上。
            if let (Some(a), Some(b), 1) = (plainly(early), late.and_then(plainly), gate.stops()) {
                return Ok(!(a && b));
            }
        }
        self.shaky = true;
        Ok(false)
    }

    /// 传到一半断开，看那里会不会留下半截。
    async fn leaves_halves(&mut self) -> Result<bool> {
        let gate = Gate::new(TORN_SIZE / 2);
        let body = Bytes::from(OCCUPANT.iter().copied().cycle().take(TORN_SIZE).collect::<Vec<u8>>());
        let call = Call { gate: Some(gate.clone()), ..self.dav.put_call(&self.torn, &body, &None)? };
        let pause = settle_time(self.took);
        let sent = self.dav.session.send(call);
        let (sent, seen) = cut_in(&gate, pause, Gate::cut, sent, self.look(&self.torn)).await;
        // 正传着的时候别人就看得到，或者没等我们断开就有了回音，说不清是怎么回事。
        if sent.is_ok() || !matches!(seen, Some(Ok(None))) {
            return Ok(true);
        }
        for wait in [pause / 2, pause, pause * 2] {
            sleep(wait).await;
            if self.look(&self.torn).await?.is_some() {
                return Ok(true);
            }
        }
        Ok(false)
    }

    /// 不带条件地改。不让改时返回 `None`；一直出错的、正被锁着的不下结论。
    async fn overwrite(&mut self, body: &'static [u8]) -> Result<Option<Answer>> {
        let reply = self.write(body, Rule::Free).await?;
        if reply.answer.is_hiccup() || reply.answer.status == 423 {
            return Err(reply.answer.refusal("探测服务器"));
        }
        self.settle(reply, body).await
    }

    /// 分不分大小写、能不能改名、改名和删除认不认条件。
    async fn check_names(&mut self, out: &mut Findings) -> Result<()> {
        let (busy, moved) = (self.busy.clone(), self.moved.clone());
        let upper = RelPath::parse(&self.main.as_str().to_uppercase())?;
        out.folds_case = self.look(&upper).await?.is_some();

        let call = self.dav.put_call(&busy, &Bytes::from_static(OCCUPANT), &None)?;
        let told = self.send(call).await?;
        let has_busy = if told.is_doubtful() {
            self.look(&busy).await?.is_some_and(|s| s.look.size == OCCUPANT.len() as u64)
        } else {
            passed(&told.answer)?
        };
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
            let reply = self.delete(&busy, Some(NOT_THIS)).await?;
            let stopped = !reply.is_doubtful() && !passed(&reply.answer)?;
            out.guards_remove = stopped && self.look(&busy).await?.is_some();
        }
        Ok(())
    }

    async fn send(&mut self, call: Call) -> Result<Reply> {
        let session = &self.dav.session;
        let reply = insist(&mut self.shaky, || session.send(call.clone())).await?;
        self.took = reply.answer.took;
        Ok(reply)
    }

    async fn rename(&mut self, to: &RelPath, tag: Option<&str>) -> Result<bool> {
        let call = self.dav.move_call(&self.main, to, tag)?;
        let reply = self.send(call).await?;
        if !reply.is_doubtful() {
            return passed(&reply.answer);
        }
        if self.look(to).await?.is_some() && self.look(&self.main).await?.is_none() {
            return Ok(true);
        }
        Err(self.hollow(&reply))
    }

    async fn delete(&mut self, path: &RelPath, tag: Option<&str>) -> Result<Reply> {
        let call = self.dav.delete_call(path, tag)?;
        self.send(call).await
    }

    /// 写成了返回对方的回应，被拒了返回 `None`。
    async fn put(&mut self, body: &'static [u8], rule: Rule<'_>) -> Result<Option<Answer>> {
        let reply = self.write(body, rule).await?;
        self.settle(reply, body).await
    }

    async fn write(&mut self, body: &'static [u8], rule: Rule<'_>) -> Result<Reply> {
        let guard = match rule {
            Rule::Free => None,
            Rule::IfNew => Some((IF_NONE_MATCH, HeaderValue::from_static("*"))),
            Rule::If(tag) => Some((IF_MATCH, header(tag)?)),
        };
        let call = self.dav.put_call(&self.main, &Bytes::from_static(body), &guard)?;
        let reply = self.send(call).await;
        // 明确被拒的才没有东西要收拾。断线、出错的，对方那边可能已经写好了。
        self.wrote |= reply.as_ref().map_or(true, |r| !r.answer.status.is_client_error());
        reply
    }

    /// 到底写成了没有。嘴上说成了、看着又不像的，读回来看。
    async fn settle(&mut self, reply: Reply, body: &'static [u8]) -> Result<Option<Answer>> {
        if !reply.is_doubtful() {
            return Ok(passed(&reply.answer)?.then_some(reply.answer));
        }
        match self.dav.get(&self.main).await {
            Ok((there, _)) if there == body => Ok(Some(reply.answer)),
            _ => Err(self.hollow(&reply)),
        }
    }

    /// 说成了，其实没有：被登录页截住了。
    fn hollow(&mut self, reply: &Reply) -> Error {
        self.shaky = true;
        reply.answer.refusal("探测服务器")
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

    /// 收拾干净。断了线没删掉的不要紧，以后列目录时会再收一次。
    pub async fn clean(&mut self) -> Left {
        let mut left = Left { allowed: true, any: false };
        if !self.wrote {
            return left;
        }
        for path in [&self.main, &self.busy, &self.moved, &self.torn].map(RelPath::clone) {
            let stuck = match self.delete(&path, None).await {
                Ok(reply) if reply.is_done() || matches!(reply.answer.status.as_u16(), 404 | 410) => continue,
                Ok(reply) if reply.is_doubtful() && matches!(self.look(&path).await, Ok(None)) => continue,
                Ok(reply) => {
                    left.allowed &= !is_final(reply.answer.status.as_u16());
                    reply.answer.refusal("没有删掉")
                }
                Err(e) => e,
            };
            left.any = true;
            tracing::warn!("探测用的临时文件 {path}：{stuck}");
        }
        left
    }
}

/// 做成了还是被拒了，说不清的是 `None`。
fn plainly(reply: Result<Reply>) -> Option<bool> {
    let reply = reply.ok().filter(|r| !r.is_doubtful() && !r.answer.is_hiccup())?;
    passed(&reply.answer).ok()
}

/// 做成了还是被拒了。登录、限流、对方一时忙不过来都不算结论，原样报上去。
///
/// 其余的 4xx 不管多少见都算被拒：各种代理和网关什么数都回得出来，为一个没见过的数就说
/// 整个来源用不了，连看都看不了，太冤枉。一再地 500 和 502 也算：有的服务器碰到不认识的
/// 条件或方法不说“不支持”，而是直接出错；代理处理不了改名的目标地址时也是 502。
fn passed(answer: &Answer) -> Result<bool> {
    match answer.status.as_u16() {
        _ if answer.is_done() => Ok(true),
        401 | 408 | 425 | 429 | 503 | 504 | 507 | 511 => Err(answer.refusal("探测服务器")),
        400..=599 => Ok(false),
        _ => Err(answer.refusal("探测服务器")),
    }
}
