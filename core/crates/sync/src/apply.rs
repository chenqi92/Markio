//! 处理单独一篇文档。

use std::sync::PoisonError;

use bytes::Bytes;
use markio_base::{Code, ContentHash, DocId, Error, RelPath, Result};
use markio_sources::{Entry, Expect, Object, Receipt, Version, WriteSafety};

use crate::engine::{Engine, Outcome, Pass};
use crate::merge::{
    MAX_TEXT, Woven, distance, is_another, landed, looks_cut, merge_bytes, merge_twins, merge_unfinished, overwrote,
    restore_mine,
};
use crate::pair::{Blocked, Item, Seen};
use crate::report::Action;
use crate::state::{Base, Conflict, Unsure, Why};

/// 只差时间和大小的版本标记，两秒内写过的不敢信。
const UNSETTLED_MS: i64 = 2_000;

/// 超过这个大小的二进制文件不留旧内容，靠回收站。
const KEEP_LIMIT: usize = 32 * 1024 * 1024;

/// 写过去以后隔这么久再看，还是我那一版才算数。
pub(crate) const SECOND_LOOK_MS: i64 = 10_000;

/// 紧跟在我后面这么久以内写下的，才可能是没看见我那一版。
const CROSSING_MS: i64 = 60_000;

/// 像是只传了一半的，最多等这么久。
const HALF_SENT_MS: i64 = 10 * 60 * 1000;

/// 合并时照着哪一版来。
#[derive(Debug, Clone, Copy)]
enum Start {
    /// 两边上次说好的那一版。或者是我写过去没等到回音，其实写成了的那一版。
    Agreed(ContentHash),
    /// 也是说好的那一版，可我后来又传过一次，没传完。
    Unfinished(ContentHash),
    /// 我写过去的被盖掉了，对方是从这一版改起的。
    Overrun(ContentHash),
    /// 两边各自新建的，没有共同的起点。
    Nowhere,
}

/// 三方合并的一种做法：起点、本地、对方。
type Weave = fn(&[u8], &[u8], &[u8]) -> Option<Woven>;

impl Engine {
    pub(crate) async fn reconcile(&self, pass: &Pass<'_>, item: Item) -> Result<Outcome> {
        match (item.base, item.local, item.remote) {
            (None, Seen::Here(l), Seen::Gone) => self.offer(pass, (self.options.ids)(&l.path), &l).await,
            (None, Seen::Gone, Seen::Here(r)) => self.fetch_new(pass, &r).await,
            (None, Seen::Here(l), Seen::Here(r)) => self.meet_twin(pass, l, &r).await,
            (Some(b), Seen::Here(l), Seen::Here(r)) => self.follow(pass, b, l, r).await,
            (Some(b), Seen::Here(l), Seen::Gone) => self.gone_there(pass, b, l).await,
            (Some(b), Seen::Gone, Seen::Here(r)) => self.gone_here(pass, b, r).await,
            (Some(b), Seen::Gone, Seen::Gone) => {
                self.state.forget(pass.binding, &b.path.key())?;
                Ok(Outcome::default())
            }
            // 有一边没看清楚，什么都不做。
            _ => Ok(Outcome::default()),
        }
    }

    /// 两边都在：先并入对方的新内容，再对齐名字，最后写回。
    async fn follow(&self, pass: &Pass<'_>, mut base: Base, mut l: Entry, mut r: Entry) -> Result<Outcome> {
        let mut done = Outcome::default();
        if r.version != base.version || !base.settled {
            self.take_in(pass, &mut base, &mut l, &mut r, &mut done).await?;
            if done.blocked.is_some() {
                return Ok(done);
            }
        } else {
            self.look_twice(pass, &base)?;
        }
        self.align_names(pass, &mut base, &mut l, &mut r, &mut done).await?;

        if pass.hash_of(&l) == Some(base.hash) {
            return Ok(done);
        }
        if !pass.writable {
            done.waiting = Some(l.path);
            return Ok(done);
        }
        done.actions.extend(self.write_back(pass, &base, &l.path, &r.path).await?);
        Ok(done)
    }

    /// 本地改过的写过去。名字已经对齐，只是两边的拼法可能不一样。
    pub(crate) async fn write_back(
        &self,
        pass: &Pass<'_>,
        base: &Base,
        here: &RelPath,
        there: &RelPath,
    ) -> Result<Option<Action>> {
        let mine = self.local.read(here).await?;
        if !pass.writable || ContentHash::of(&mine.bytes) == base.hash {
            return Ok(None);
        }
        self.remember(base, Why::Overwritten)?;
        self.intend(pass, &base.path, &mine.bytes)?;
        let receipt = self.remote.write(there, mine.bytes.clone(), Expect::Version(&base.version)).await?;
        let written_ms = receipt.modified_ms;
        self.agree(pass, Some(base), base.doc, here, &mine.bytes, receipt)?;
        self.doubt(pass, here, Some(base.hash), written_ms)?;
        Ok(Some(Action::Pushed(here.clone())))
    }

    /// 写过去够久了，单独问一眼还是不是我那一版。大文件不为这个下载一遍，等下次列目录。
    pub(crate) async fn is_still_mine(&self, pass: &Pass<'_>, key: &str, times: &[Unsure]) -> Result<bool> {
        let key = RelPath::parse(key)?.key();
        let Some(base) = self.state.base(pass.binding, &key)? else { return Ok(false) };
        let written_ms = times.last().map_or(0, |last| last.at_ms);
        if self.clock.now_ms() - written_ms < SECOND_LOOK_MS || base.size > MAX_TEXT as u64 {
            return Ok(true);
        }
        match self.remote.read(&base.path).await {
            Ok(there) if there.version == base.version => self.state.trust(pass.binding, &key).map(|()| true),
            Ok(_) => Ok(false),
            Err(e) if e.is(Code::NotFound) => Ok(false),
            Err(e) => Err(e),
        }
    }

    /// 写之前先记下打算写什么。大文件不另存一份，要用时拿本地的比。
    fn intend(&self, pass: &Pass<'_>, path: &RelPath, bytes: &Bytes) -> Result<()> {
        let content = (bytes.len() <= MAX_TEXT).then_some(&bytes[..]);
        self.state.intend(pass.binding, &path.key(), ContentHash::of(bytes), content)
    }

    /// 刚写过去的，对方又不能在同一步核对版本，就记着回头再看一眼。
    fn doubt(
        &self,
        pass: &Pass<'_>,
        path: &RelPath,
        before: Option<ContentHash>,
        modified_ms: Option<i64>,
    ) -> Result<()> {
        if pass.caps.write == WriteSafety::Atomic {
            return Ok(());
        }
        let at_ms = self.clock.now_ms();
        let unsure = Unsure { before, at_ms, modified_ms, crossed: false };
        self.state.doubt(pass.binding, &path.key(), &unsure, at_ms - CROSSING_MS)
    }

    /// 过了一会儿还是我写的那一版，没有被谁盖掉。
    fn look_twice(&self, pass: &Pass<'_>, base: &Base) -> Result<()> {
        let key = base.path.key();
        match pass.unsure.get(key.as_str()).and_then(|times| times.last()) {
            Some(last) if self.clock.now_ms() - last.at_ms >= SECOND_LOOK_MS => self.state.trust(pass.binding, &key),
            _ => Ok(()),
        }
    }

    /// 那边的内容是不是我写过去的。没收到回应时不知道成没成，有的服务器断在半路还会留下
    /// 前半截。
    ///
    /// 不会留半截的服务器上，少了结尾就是有人删的。别人从结尾往前删，剩下的也正好是前半截，
    /// 这时候再补回去就把人家删的又放回来了。
    async fn is_mine(&self, pass: &Pass<'_>, path: &RelPath, here: &RelPath, theirs: &Bytes) -> Result<bool> {
        let (intents, their_hash) = (self.state.intents(pass.binding, &path.key())?, ContentHash::of(theirs));
        if intents.contains(&their_hash) {
            return Ok(true);
        }
        if !pass.caps.torn_writes {
            return Ok(false);
        }
        let front_half = |whole: &Bytes| whole.len() > theirs.len() && whole.starts_with(theirs);
        let mut whole = false;
        for hash in intents {
            match self.state.blob(hash)? {
                Some(bytes) if front_half(&bytes) => return Ok(true),
                Some(_) => {}
                None => whole = true,
            }
        }
        // 没存原文的大文件。
        Ok(whole && self.local.read(here).await.is_ok_and(|mine| front_half(&mine.bytes)))
    }

    /// 上次写过去没等到回音，别处又接着改过：是在我那一版上改的，还是我那一版根本没写成。
    ///
    /// 认错了起点，同一句话会合出两遍来。
    fn unheard(&self, pass: &Pass<'_>, path: &RelPath, base: Option<&Base>, theirs: &[u8]) -> Result<Option<Start>> {
        let intents = self.state.intents(pass.binding, &path.key())?;
        if intents.is_empty() {
            return Ok(None);
        }
        let before = match base {
            Some(base) => self.state.blob(base.hash)?,
            None => Some(Bytes::new()),
        };
        let could_be_cut = pass.caps.torn_writes;
        let mut nearest: Option<(usize, ContentHash)> = None;
        for hash in intents {
            let both = before.as_ref().zip(self.state.blob(hash)?);
            let far = both.and_then(|(before, wrote)| landed(before, &wrote, theirs, could_be_cut));
            if let Some(far) = far.filter(|far| nearest.is_none_or(|(best, _)| *far < best)) {
                nearest = Some((far, hash));
            }
        }
        if let Some((_, hash)) = nearest {
            return Ok(Some(Start::Agreed(hash)));
        }
        Ok(base.filter(|_| could_be_cut).map(|base| Start::Unfinished(base.hash)))
    }

    /// 我刚写过去，对方紧接着就换了一版，写的人多半还没看见我那一版。
    ///
    /// 看见了就先记下。这会儿也许读不出来，或者只传了一半，等能读的时候早过了一分钟，就看不出
    /// 是谁盖了谁了。
    fn crossed(&self, pass: &Pass<'_>, base: &Base, modified_ms: Option<i64>) -> Result<bool> {
        let key = base.path.key();
        let Some(times) = pass.unsure.get(key.as_str()) else { return Ok(false) };
        let Some(last) = times.last() else { return Ok(false) };
        let late_by = match (modified_ms, last.modified_ms) {
            (Some(then), Some(mine)) => then - mine,
            _ => self.clock.now_ms() - last.at_ms,
        };
        if times.iter().any(|time| time.crossed) {
            return Ok(true);
        }
        if late_by <= CROSSING_MS {
            self.state.crossed(pass.binding, &key)?;
        }
        Ok(late_by <= CROSSING_MS)
    }

    /// 对方那一版里没有我刚写的，是盖在上面的。返回写的人是从哪一版改起的，照它合并就都还在。
    ///
    /// `crossed` 是说这两次写挨得很近。隔得远的，写的人多半看过了，少掉的就是有意删的。可要是
    /// 整篇换成了不相干的，就是我写好还没来得及再看一眼，别人把另一篇挪到了这个名字上。
    fn overrun(&self, pass: &Pass<'_>, base: &Base, theirs: &Object, crossed: bool) -> Result<Option<Start>> {
        let Some(times) = pass.unsure.get(base.path.key().as_str()) else { return Ok(None) };
        let Some(first) = times.first() else { return Ok(None) };
        if self.state.blob(base.hash)?.is_some_and(|mine| is_another(&mine, &theirs.bytes)) {
            return Ok(Some(Start::Nowhere));
        }
        if !crossed {
            return Ok(None);
        }
        let earliest = match first.before {
            Some(hash) => self.state.blob(hash)?,
            None => Some(Bytes::new()),
        };
        let both = earliest.zip(self.state.blob(base.hash)?);
        let gone = both.and_then(|(earliest, mine)| overwrote(&earliest, &mine, &theirs.bytes));
        // 图片这些没法逐字比，宁可多留一份。
        if gone == Some(false) {
            return Ok(None);
        }
        let mut nearest: Option<(usize, ContentHash)> = None;
        for hash in times.iter().filter_map(|time| time.before) {
            let far = self.state.blob(hash)?.and_then(|from| distance(&from, &theirs.bytes));
            if let Some(far) = far.filter(|far| nearest.is_none_or(|(best, _)| *far < best)) {
                nearest = Some((far, hash));
            }
        }
        Ok(Some(nearest.map_or(Start::Nowhere, |(_, hash)| Start::Overrun(hash))))
    }

    /// 别的设备正传到一半，或者断在了半路。取了就会以为后半篇被删掉了。
    ///
    /// 放得够久的不等。服务器的钟可能快，那样永远显得刚写不久，所以也从第一次看见时算起。
    fn half_sent(&self, pass: &Pass<'_>, path: &RelPath, base: Option<&Base>, theirs: &Object) -> Result<bool> {
        let now = self.clock.now_ms();
        if !pass.caps.torn_writes || theirs.modified_ms.is_some_and(|at| now - at >= HALF_SENT_MS) {
            return Ok(false);
        }
        let before = match base {
            Some(base) => self.state.blob(base.hash)?,
            None => Some(Bytes::new()),
        };
        let emptied = theirs.bytes.is_empty() && base.is_some_and(|base| base.size > 0);
        if !before.map_or(emptied, |before| looks_cut(&before, &theirs.bytes)) {
            return Ok(false);
        }
        let mut suspects = self.suspects.lock().unwrap_or_else(PoisonError::into_inner);
        suspects.retain(|_, seen| now - *seen < 2 * HALF_SENT_MS);
        let first = *suspects.entry((path.key(), theirs.version.clone())).or_insert(now);
        Ok(now - first < HALF_SENT_MS)
    }

    /// 把对方的新版本并进本地，然后推进基线。
    async fn take_in(
        &self,
        pass: &Pass<'_>,
        base: &mut Base,
        l: &mut Entry,
        r: &mut Entry,
        done: &mut Outcome,
    ) -> Result<()> {
        let crossed = self.crossed(pass, base, r.modified_ms)?;
        let theirs = self.fetch(pass, r).await?;
        let their_hash = ContentHash::of(&theirs.bytes);
        let my_hash = pass.hash_of(l);
        // 先在本地落好，再推进基线。反过来的话，中断一次就会以为已经并过了。
        let news = their_hash != base.hash && Some(their_hash) != my_hash;
        if news && !self.is_mine(pass, &base.path, &l.path, &theirs.bytes).await? {
            if self.half_sent(pass, &r.path, Some(base), &theirs)? {
                done.blocked = Some(half_sent(&l.path));
                return Ok(());
            }
            let start = match self.overrun(pass, base, &theirs, crossed)? {
                None => self.unheard(pass, &base.path, Some(base), &theirs.bytes)?,
                start => start,
            };
            if let Some(start) = start {
                self.merge(pass, base.doc, start, l, &theirs.bytes, done).await?;
            } else if my_hash == Some(base.hash) {
                self.replace_local(base.doc, l, &theirs.bytes, Why::Replaced).await?;
                done.actions.push(Action::Pulled(l.path.clone()));
            } else {
                self.merge(pass, base.doc, Start::Agreed(base.hash), l, &theirs.bytes, done).await?;
            }
        }
        let agreed =
            Receipt { version: theirs.version.clone(), modified_ms: theirs.modified_ms, id: theirs.id.clone() };
        let path = base.path.clone();
        *base = self.agree(pass, Some(base), base.doc, &path, &theirs.bytes, agreed)?;
        self.state.trust(pass.binding, &path.key())?;
        (r.version, r.size) = (theirs.version, theirs.bytes.len() as u64);
        Ok(())
    }

    /// 两边都改过。能合就合；合不上的，本地那份原样另存，再放进合好的结果。
    async fn merge(
        &self,
        pass: &Pass<'_>,
        doc: DocId,
        start: Start,
        l: &mut Entry,
        theirs: &Bytes,
        done: &mut Outcome,
    ) -> Result<()> {
        let mine = self.local.read(&l.path).await?;
        l.version = mine.version.clone();
        let from = |hash, merge: Weave| -> Result<_> {
            Ok((Some(hash), self.state.blob(hash)?.and_then(|before| merge(&before, &mine.bytes, theirs))))
        };
        let (base, merged) = match start {
            Start::Agreed(hash) => from(hash, merge_bytes)?,
            Start::Unfinished(hash) => from(hash, merge_unfinished)?,
            Start::Overrun(hash) => from(hash, restore_mine)?,
            Start::Nowhere => (None, merge_twins(&mine.bytes, theirs).map(|both| (both, vec![]))),
        };
        match merged {
            Some((text, clashes)) if clashes.is_empty() => {
                let nothing_of_mine = text == *theirs;
                self.replace_local(doc, l, &text.into(), Why::Merged).await?;
                let path = l.path.clone();
                done.actions.push(if nothing_of_mine { Action::Pulled(path) } else { Action::Merged(path) });
            }
            other => {
                let result = other.map_or_else(|| theirs.clone(), |(text, _)| text.into());
                self.set_aside(pass, base, l, &mine.bytes, theirs, done).await?;
                self.replace_local(doc, l, &result, Why::Merged).await?;
            }
        }
        Ok(())
    }

    /// 两边各自新建了同名文件，没有共同的起点。
    async fn meet_twin(&self, pass: &Pass<'_>, mut l: Entry, r: &Entry) -> Result<Outcome> {
        let mut done = Outcome::default();
        let theirs = self.fetch(pass, r).await?;
        let mine = self.local.read(&l.path).await?;
        l.version = mine.version.clone();
        let doc = (self.options.ids)(&l.path);
        if mine.bytes != theirs.bytes {
            if self.is_mine(pass, &r.path, &l.path, &theirs.bytes).await? {
                // 对方那份就是我上次传的，只是没收到回应。本地后来又写了些，下一轮接着传。
            } else if let Some(start) = self.unheard(pass, &r.path, None, &theirs.bytes)? {
                self.merge(pass, doc, start, &mut l, &theirs.bytes, &mut done).await?;
            } else if let Some(both) = merge_twins(&mine.bytes, &theirs.bytes) {
                self.replace_local(doc, &mut l, &both.into(), Why::Merged).await?;
                done.actions.push(Action::Merged(l.path.clone()));
            } else {
                self.set_aside(pass, None, &l, &mine.bytes, &theirs.bytes, &mut done).await?;
                self.replace_local(doc, &mut l, &theirs.bytes, Why::Merged).await?;
            }
            done.again = Some(l.path.clone());
        }
        let agreed = Receipt { version: theirs.version, modified_ms: theirs.modified_ms, id: theirs.id };
        self.agree(pass, None, doc, &r.path, &theirs.bytes, agreed)?;
        Ok(done)
    }

    /// 名字也要三方比对。两边都改了名就跟对方走，免得两台设备来回改。
    async fn align_names(
        &self,
        pass: &Pass<'_>,
        base: &mut Base,
        l: &mut Entry,
        r: &mut Entry,
        done: &mut Outcome,
    ) -> Result<()> {
        let (here, there, agreed) = (l.path.key(), r.path.key(), base.path.key());
        if here == there {
            if there != agreed {
                *base = self.rename_base(pass, base, &r.path, base.version.clone(), base.id.clone())?;
            }
            return Ok(());
        }
        if there != agreed {
            let from = l.path.clone();
            let receipt = self.local.rename(&l.path, &r.path, &l.version).await?;
            (l.path, l.version) = (r.path.clone(), receipt.version);
            *base = self.rename_base(pass, base, &r.path, base.version.clone(), base.id.clone())?;
            done.actions.push(Action::RenamedLocal { from, to: r.path.clone() });
            return Ok(());
        }
        if !pass.writable {
            done.waiting = Some(l.path.clone());
            return Ok(());
        }
        let from = r.path.clone();
        let receipt = if pass.caps.rename {
            self.remote.rename(&r.path, &l.path, &base.version).await?
        } else {
            // 不能直接改名的来源：先在新位置写好，再删旧的。中断了也只是暂时多一份。
            let content = self.fetch(pass, r).await?;
            if content.version != base.version {
                return Err(Error::conflict(format!("{} 在这期间被改过", r.path)));
            }
            let receipt = self.remote.write(&l.path, content.bytes, Expect::Absent).await?;
            self.remove_remote(&r.path, &base.version).await?;
            receipt
        };
        *base = self.rename_base(pass, base, &l.path, receipt.version.clone(), receipt.id)?;
        self.doubt(pass, &l.path, None, receipt.modified_ms)?;
        (r.path, r.version) = (l.path.clone(), receipt.version);
        done.actions.push(Action::RenamedRemote { from, to: l.path.clone() });
        Ok(())
    }

    /// 对方删了。本地没动过就跟着删，动过就留下来重新传上去。
    async fn gone_there(&self, pass: &Pass<'_>, base: Base, l: Entry) -> Result<Outcome> {
        // 刚写过去就不见了：多半是删的人没看见我写的。
        let now = self.clock.now_ms();
        let just_wrote = pass.unsure.get(base.path.key().as_str()).and_then(|times| times.last());
        let just_wrote = just_wrote.is_some_and(|last| now - last.at_ms <= CROSSING_MS);
        let untouched = !just_wrote && pass.hash_of(&l) == Some(base.hash) && l.path.key() == base.path.key();
        if !untouched {
            self.state.forget(pass.binding, &base.path.key())?;
            let mut done = self.offer(pass, base.doc, &l).await?;
            done.actions.push(Action::Restored(l.path));
            return Ok(done);
        }
        if pass.held.contains(&base.path.key()) {
            return Ok(Outcome::default());
        }
        if self.remote.exists(&base.path).await? {
            return Err(Error::conflict(format!("{} 没出现在列表里，但其实还在", base.path)));
        }
        let mine = self.local.read(&l.path).await?;
        if ContentHash::of(&mine.bytes) != base.hash {
            return Err(Error::conflict(format!("{} 刚刚被改过", l.path)));
        }
        self.keep(base.doc, &l.path, &mine.bytes, Why::Trashed)?;
        self.local.remove(&l.path, &mine.version).await?;
        self.state.forget(pass.binding, &base.path.key())?;
        Ok(Outcome { actions: vec![Action::TrashedLocal(l.path)], ..Outcome::default() })
    }

    /// 本地删了。对方没动过就跟着删，动过就把新版本拿回来。
    async fn gone_here(&self, pass: &Pass<'_>, base: Base, r: Entry) -> Result<Outcome> {
        let moved = r.path.key() != base.path.key();
        let mut version = r.version.clone();
        if version != base.version || !base.settled || moved {
            let theirs = self.fetch(pass, &r).await?;
            let hash = ContentHash::of(&theirs.bytes);
            version = theirs.version.clone();
            let mine = hash == base.hash || self.is_mine(pass, &base.path, &base.path, &theirs.bytes).await?;
            if moved || !mine {
                self.local.write(&r.path, theirs.bytes.clone(), Expect::Absent).await?;
                let agreed = Receipt { version: theirs.version, modified_ms: theirs.modified_ms, id: theirs.id };
                self.agree(pass, Some(&base), base.doc, &r.path, &theirs.bytes, agreed)?;
                return Ok(Outcome { actions: vec![Action::Restored(r.path)], ..Outcome::default() });
            }
        }
        if !pass.writable {
            return Ok(Outcome { waiting: Some(base.path), ..Outcome::default() });
        }
        if pass.held.contains(&base.path.key()) {
            return Ok(Outcome::default());
        }
        if self.local.exists(&base.path).await? {
            return Err(Error::conflict(format!("{} 刚刚又出现了", base.path)));
        }
        if self.state.blob(base.hash)?.is_some() {
            self.remember(&base, Why::RemovedRemotely)?;
        } else if !pass.caps.trash && base.size <= KEEP_LIMIT as u64 {
            let theirs = self.fetch(pass, &r).await?;
            self.keep(base.doc, &base.path, &theirs.bytes, Why::RemovedRemotely)?;
        }
        self.remove_remote(&r.path, &version).await?;
        self.state.forget(pass.binding, &base.path.key())?;
        Ok(Outcome { actions: vec![Action::RemovedRemote(base.path)], ..Outcome::default() })
    }

    /// 本地的新文件传给对方。
    async fn offer(&self, pass: &Pass<'_>, doc: DocId, l: &Entry) -> Result<Outcome> {
        if !pass.writable {
            return Ok(Outcome { waiting: Some(l.path.clone()), ..Outcome::default() });
        }
        let mine = self.local.read(&l.path).await?;
        self.intend(pass, &l.path, &mine.bytes)?;
        let receipt = self.remote.write(&l.path, mine.bytes.clone(), Expect::Absent).await?;
        let written_ms = receipt.modified_ms;
        self.agree(pass, None, doc, &l.path, &mine.bytes, receipt)?;
        self.doubt(pass, &l.path, None, written_ms)?;
        Ok(Outcome { actions: vec![Action::Pushed(l.path.clone())], ..Outcome::default() })
    }

    async fn fetch_new(&self, pass: &Pass<'_>, r: &Entry) -> Result<Outcome> {
        let theirs = self.fetch(pass, r).await?;
        // 是我传上去的，没收到回应，之后本地又删了或改了名。记下基线，下一轮按删除或改名处理。
        let was_mine = self.is_mine(pass, &r.path, &r.path, &theirs.bytes).await?;
        if !was_mine {
            if self.half_sent(pass, &r.path, None, &theirs)? {
                return Ok(Outcome { blocked: Some(half_sent(&r.path)), ..Outcome::default() });
            }
            self.local.write(&r.path, theirs.bytes.clone(), Expect::Absent).await?;
        }
        let agreed = Receipt { version: theirs.version, modified_ms: theirs.modified_ms, id: theirs.id };
        self.agree(pass, None, (self.options.ids)(&r.path), &r.path, &theirs.bytes, agreed)?;
        if was_mine {
            return Ok(Outcome { again: Some(r.path.clone()), ..Outcome::default() });
        }
        Ok(Outcome { actions: vec![Action::Pulled(r.path.clone())], ..Outcome::default() })
    }

    async fn fetch(&self, pass: &Pass<'_>, r: &Entry) -> Result<Object> {
        let early = pass.fetched.lock().unwrap_or_else(PoisonError::into_inner).remove(&r.path.key());
        let object = match early {
            Some(object) => object,
            None => self.remote.read(&r.path).await?,
        };
        // 服务器断在半路，中间的代理会替它把话说完，收的这一头看不出少了后半篇。
        if object.version == r.version && object.bytes.len() as u64 != r.size {
            let (got, whole) = (object.bytes.len(), r.size);
            return Err(Error::corrupt(format!("{} 只收到 {got} 字节，应该有 {whole} 字节", r.path)));
        }
        Ok(object)
    }

    /// 已经不在了也算删成功。
    async fn remove_remote(&self, path: &RelPath, version: &Version) -> Result<()> {
        match self.remote.remove(path, version).await {
            Err(e) if e.is(Code::NotFound) => Ok(()),
            other => other,
        }
    }

    /// 替换本地内容，先把旧的留一份。`l` 换成新内容对应的样子。
    async fn replace_local(&self, doc: DocId, l: &mut Entry, bytes: &Bytes, why: Why) -> Result<()> {
        let old = self.local.read(&l.path).await?;
        if old.version != l.version {
            return Err(Error::conflict(format!("{} 刚刚被改过", l.path)));
        }
        if old.bytes != *bytes {
            self.keep(doc, &l.path, &old.bytes, why)?;
            l.version = self.local.write(&l.path, bytes.clone(), Expect::Version(&old.version)).await?.version;
        }
        l.hash = Some(ContentHash::of(bytes));
        l.size = bytes.len() as u64;
        Ok(())
    }

    /// 把本地这一份原样另存在旁边。名字由内容决定，中断后重来也不会存两份。
    async fn set_aside(
        &self,
        pass: &Pass<'_>,
        base: Option<ContentHash>,
        l: &Entry,
        mine: &Bytes,
        theirs: &Bytes,
        done: &mut Outcome,
    ) -> Result<()> {
        let hash = ContentHash::of(mine);
        let mut copy = conflict_copy(&l.path, &self.options.device, hash)?;
        // 这一篇自己就是副本，算出来还是它自己的名字，存过去等于没存。
        if copy.key() == l.path.key() {
            copy = conflict_copy(&l.path, &self.options.device, ContentHash::of(copy.as_str().as_bytes()))?;
        }
        match self.local.write(&copy, mine.clone(), Expect::Absent).await {
            Ok(_) => {}
            Err(e) if e.is(Code::Conflict) && self.local.read(&copy).await?.bytes == *mine => {}
            Err(e) => return Err(e),
        }
        let conflict = Conflict {
            id: 0,
            path: l.path.clone(),
            copy: copy.clone(),
            base,
            local: hash,
            remote: ContentHash::of(theirs),
            at_ms: self.clock.now_ms(),
        };
        self.state.record_conflict(pass.binding, &conflict, mine, theirs)?;
        done.actions.push(Action::Clashed { path: l.path.clone(), copy });
        // 副本是个新文件，马上再来一轮把它也传出去。
        done.again = Some(l.path.clone());
        Ok(())
    }

    /// 记下“两边说好的这一版”。
    fn agree(
        &self,
        pass: &Pass<'_>,
        old: Option<&Base>,
        doc: DocId,
        path: &RelPath,
        bytes: &Bytes,
        receipt: Receipt,
    ) -> Result<Base> {
        let recent = receipt.modified_ms.is_none_or(|at| self.clock.now_ms() - at < UNSETTLED_MS);
        let base = Base {
            doc,
            path: path.clone(),
            hash: ContentHash::of(bytes),
            size: bytes.len() as u64,
            settled: receipt.version.is_strong() || !recent,
            version: receipt.version,
            id: receipt.id,
        };
        let content = (bytes.len() <= MAX_TEXT && std::str::from_utf8(bytes).is_ok()).then_some(&bytes[..]);
        self.state.advance(pass.binding, old.map(|b| b.path.key()).as_ref(), &base, content)?;
        Ok(base)
    }

    fn rename_base(
        &self,
        pass: &Pass<'_>,
        base: &Base,
        path: &RelPath,
        version: Version,
        id: Option<String>,
    ) -> Result<Base> {
        let moved = Base { path: path.clone(), version, id, ..base.clone() };
        self.state.advance(pass.binding, Some(&base.path.key()), &moved, None)?;
        self.state.trust(pass.binding, &base.path.key())?;
        Ok(moved)
    }

    /// 基线的原文还在的话，留作历史。
    fn remember(&self, base: &Base, why: Why) -> Result<()> {
        match self.state.blob(base.hash)? {
            Some(bytes) => self.keep(base.doc, &base.path, &bytes, why),
            None => Ok(()),
        }
    }

    fn keep(&self, doc: DocId, path: &RelPath, bytes: &[u8], why: Why) -> Result<()> {
        if bytes.len() > KEEP_LIMIT {
            return Ok(());
        }
        self.state.keep(doc, path, bytes, why, self.clock.now_ms())
    }
}

fn half_sent(path: &RelPath) -> Blocked {
    Blocked { path: path.clone(), reason: "对方那份像是只传了一半，等传完再取".into() }
}

const COPY_MARK: &str = "（冲突 ";

/// `读书/茶.md` 的副本叫 `读书/茶（冲突 MacBook 3fa9c1d2）.md`。名字由内容决定，同名就是同一份。
pub fn conflict_copy(path: &RelPath, device: &str, hash: ContentHash) -> Result<RelPath> {
    let mut label = String::new();
    for c in device.chars().filter(|c| !c.is_control() && !r#"/\:*?"<>|（）"#.contains(*c)) {
        if label.len() + c.len_utf8() > 48 {
            break;
        }
        label.push(c);
    }
    let label = if label.trim().is_empty() { "另一台设备" } else { label.trim() };
    let suffix = format!("{COPY_MARK}{label} {}）", &hash.to_string()[..8]);
    // 副本自己又冲突时，不要一层套一层。
    original_of(path).as_ref().unwrap_or(path).with_suffix(&suffix)
}

/// 冲突留下的副本是从哪一篇分出来的。不是副本就是 `None`。
///
/// 只看文件名：副本会同步到每台设备上，别的设备也要认得出来，才能把它收在原文下面。
pub fn original_of(copy: &RelPath) -> Option<RelPath> {
    let stem = copy.stem();
    let cut = stem.find(COPY_MARK).filter(|cut| *cut > 0 && stem.ends_with('）'))?;
    let name = format!("{}{}", &stem[..cut], &copy.name()[stem.len()..]);
    match copy.parent() {
        Some(folder) => folder.join(&name),
        None => RelPath::parse(&name),
    }
    .ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 副本名字认得出设备又不会越来越长() {
        let path: RelPath = "读书/茶.md".parse().unwrap();
        let first = conflict_copy(&path, "陈的 MacBook: Pro/14", ContentHash::of(b"1")).unwrap();
        assert!(first.as_str().starts_with("读书/茶（冲突 陈的 MacBook Pro14 ") && first.as_str().ends_with("）.md"));
        assert!(original_of(&first).as_ref() == Some(&path) && original_of(&path).is_none());
        let second = conflict_copy(&first, "手机", ContentHash::of(b"2")).unwrap();
        assert!(second.as_str().starts_with("读书/茶（冲突 手机 "));
        assert!(conflict_copy(&path, "///", ContentHash::of(b"1")).unwrap().as_str().contains("另一台设备"));
    }
}
