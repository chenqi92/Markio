//! 正开着的一篇。
//!
//! 界面里的文字和这里的始终一样：界面改一处就告诉这里一处，撤销由这里算好再交给界面去改。
//! 存盘在后台进行，不挡着打字。磁盘上那份被别的程序或者同步改过时，这里不会自己去动正在写
//! 的文字，只记下来，等界面来取（[`Session::take_in`]），两边才不会错开。

use std::collections::VecDeque;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

use bytes::Bytes;
use markio_base::{Clock, Code, ContentHash, DocId, Error, RelPath, Result};
use markio_doc::codec::{self, Format};
use markio_doc::typing::{self, Block, Style, Typed};
use markio_sources::local::LocalFolder;
use markio_sources::{Expect, Source, Version};
use markio_sync::merge::merge_text;
use markio_sync::{SyncState, Why};

use crate::text::{Patch, Step, byte_at, utf16_len};

pub use markio_doc::typing::Replace;

/// 界面要照着改的几处，从后往前排，一处处改过去位置不会错。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Change {
    pub revision: u64,
    pub edits: Vec<Replace>,
    /// 改完以后选中哪里，两头一样就是光标。并入别处的修改时没有，光标留在原来的字旁边。
    pub select: Option<(u32, u32)>,
}

/// 不只是往里加几个字的按键和按钮。怎么改由核心定，四端一样。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Key {
    Enter,
    Backspace,
    Tab,
    BackTab,
    Style(Style),
    Block(Block),
    /// 点了光标那一行的任务方框。
    Check,
    /// 单独放一块：图片、手写、表格。
    Insert(String),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Saved {
    /// 没有要存的。
    Clean,
    Written,
    /// 磁盘上有别处来的新内容，先 [`Session::take_in`] 再存。
    TakeInFirst,
}

/// 连着打字算一步，停下超过这么久就另起一步。
const PAUSE_MS: i64 = 1_000;

/// 一篇连续改了很久时，隔这么久留一份旧的。
const KEEP_EVERY_MS: i64 = 10 * 60 * 1000;

const MOST_STEPS: usize = 2_000;

/// 记着最近这么多次改动各在哪里。
const MOST_TOUCHES: usize = 512;

pub struct Session {
    id: DocId,
    pub(crate) local: LocalFolder,
    pub(crate) memory: Arc<SyncState>,
    clock: Arc<dyn Clock>,
    now: Mutex<Now>,
    /// 同一篇同一时刻只存一次。
    saving: tokio::sync::Mutex<()>,
}

struct Now {
    path: RelPath,
    text: String,
    format: Format,
    revision: u64,
    disk: Disk,
    incoming: Option<Disk>,
    undo: Vec<Step>,
    redo: Vec<Step>,
    /// 最近一步是什么时候打的字，用来判断要不要并进同一步。
    typed_ms: Option<i64>,
    kept_ms: Option<i64>,
    touches: VecDeque<Touch>,
}

/// 改成第 `revision` 版的那一次：`start` 到 `old_end` 换成了 `start` 到 `new_end`。
#[derive(Debug, Clone, Copy)]
struct Touch {
    revision: u64,
    start: u32,
    old_end: u32,
    new_end: u32,
}

/// 磁盘上的那一份。
#[derive(Clone)]
struct Disk {
    text: Arc<str>,
    format: Format,
    version: Version,
    bytes: Bytes,
}

impl Disk {
    async fn read(local: &LocalFolder, path: &RelPath) -> Result<Self> {
        let object = local.read(path).await?;
        let decoded = codec::decode(&object.bytes)?;
        Ok(Self { text: decoded.text.into(), format: decoded.format, version: object.version, bytes: object.bytes })
    }
}

impl Session {
    pub(crate) async fn open(
        id: DocId,
        path: RelPath,
        local: LocalFolder,
        memory: Arc<SyncState>,
        clock: Arc<dyn Clock>,
    ) -> Result<Self> {
        let disk = Disk::read(&local, &path).await?;
        let now = Now {
            path,
            text: disk.text.to_string(),
            format: disk.format,
            revision: 0,
            disk,
            incoming: None,
            undo: vec![],
            redo: vec![],
            typed_ms: None,
            kept_ms: None,
            touches: VecDeque::new(),
        };
        Ok(Self { id, local, memory, clock, now: Mutex::new(now), saving: tokio::sync::Mutex::new(()) })
    }

    fn now(&self) -> MutexGuard<'_, Now> {
        self.now.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn id(&self) -> DocId {
        self.id
    }

    pub fn path(&self) -> RelPath {
        self.now().path.clone()
    }

    pub(crate) fn moved(&self, to: RelPath) {
        self.now().path = to;
    }

    /// 现在的文字和它是第几版。
    pub fn text(&self) -> (u64, String) {
        let now = self.now();
        (now.revision, now.text.clone())
    }

    /// 有没有还没存的修改。
    pub fn is_dirty(&self) -> bool {
        let now = self.now();
        *now.text != *now.disk.text
    }

    /// 界面里改了一处。`revision` 是改之前的那一版，对不上说明界面落下了什么，要整篇重取。
    pub fn edit(&self, revision: u64, start: u32, end: u32, text: &str) -> Result<u64> {
        let mut now = self.now();
        if revision != now.revision {
            return Err(Error::conflict("界面里的文字不是最新的"));
        }
        let place = byte_at(&now.text, start).zip(byte_at(&now.text, end)).filter(|(from, to)| from <= to);
        let (from, to) = place.ok_or_else(|| Error::invalid("改动的位置不对"))?;
        let step = Step(vec![Patch { at: from, old: now.text[from..to].to_owned(), new: text.to_owned() }]);
        now.push(step, self.clock.now_ms());
        now.touch(start, end, start + utf16_len(text));
        Ok(now.revision)
    }

    /// 按了回车、点了加粗这一类。没有特别要做的就是 `None`，界面照平常的来。
    pub fn press(&self, revision: u64, key: &Key, select: (u32, u32)) -> Result<Option<Change>> {
        let mut now = self.now();
        if revision != now.revision {
            return Err(Error::conflict("界面里的文字不是最新的"));
        }
        let typed = match key {
            Key::Enter => typing::enter(&now.text, select),
            Key::Backspace => typing::backspace(&now.text, select),
            Key::Tab => typing::tab(&now.text, select, true),
            Key::BackTab => typing::tab(&now.text, select, false),
            Key::Style(style) => typing::toggle(&now.text, select, *style),
            Key::Block(block) => typing::set_block(&now.text, select, *block),
            Key::Check => typing::check(&now.text, select.0),
            Key::Insert(block) => typing::insert(&now.text, select, block),
        };
        let Some(Typed { edits, select }) = typed else { return Ok(None) };
        if edits.is_empty() {
            return Ok(Some(Change { revision, edits: vec![], select: Some(select) }));
        }
        let place = |at: u32| byte_at(&now.text, at).ok_or_else(|| Error::internal("按键改到了字的中间"));
        let patch = |edit: typing::Replace| -> Result<Patch> {
            let (from, to) = (place(edit.start)?, place(edit.end)?);
            Ok(Patch { at: from, old: now.text[from..to].to_owned(), new: edit.text })
        };
        let step = Step(edits.into_iter().map(patch).collect::<Result<_>>()?);
        let back = step.inverse();
        let change = now.change(&step).map(|change| Change { select: Some(select), ..change });
        now.undo.push(back);
        now.redo.clear();
        Ok(change)
    }

    /// 现在的文字和版本，还有 `before` 那一版以后改过的一段，按现在的位置算。没改过是 `None`。
    pub(crate) fn text_since(&self, before: u64) -> (u64, String, Option<(u32, u32)>) {
        let now = self.now();
        (now.revision, now.text.clone(), now.touched_since(before))
    }

    pub fn can_undo(&self) -> bool {
        !self.now().undo.is_empty()
    }

    pub fn can_redo(&self) -> bool {
        !self.now().redo.is_empty()
    }

    pub fn undo(&self) -> Option<Change> {
        let mut now = self.now();
        let step = now.undo.pop()?;
        let back = step.inverse();
        let change = now.change(&step).map(Change::with_cursor)?;
        now.redo.push(back);
        Some(change)
    }

    pub fn redo(&self) -> Option<Change> {
        let mut now = self.now();
        let step = now.redo.pop()?;
        let back = step.inverse();
        let change = now.change(&step).map(Change::with_cursor)?;
        now.undo.push(back);
        Some(change)
    }

    /// 整篇换成别的内容，例如放回旧版本。算一步，能撤销。
    pub fn replace(&self, text: &str) -> Option<Change> {
        let mut now = self.now();
        let step = Step::between(&now.text, text);
        if step.is_empty() {
            return None;
        }
        let back = step.inverse();
        let change = now.change(&step).map(Change::with_cursor)?;
        now.undo.push(back);
        now.redo.clear();
        now.typed_ms = None;
        Some(change)
    }

    /// 把磁盘上来的新内容并进正在写的文字。没有新内容就是 `None`。
    ///
    /// 两边改了同一处时，这里保留正在写的，磁盘上那一份由下一次存盘另存。
    pub fn take_in(&self) -> Option<Change> {
        let mut now = self.now();
        let theirs = now.incoming.take()?;
        let Some(step) = blend(&now.disk.text, &now.text, &theirs.text) else {
            // 留着它，存盘时看见就知道要先另存一份。
            now.incoming = Some(theirs);
            return None;
        };
        now.format = theirs.format;
        now.disk = theirs;
        if step.is_empty() {
            return None;
        }
        now.rebase(&step);
        now.change(&step)
    }

    /// 看看磁盘上那份是不是被别处改过。返回真就该 [`take_in`](Self::take_in)。
    pub(crate) async fn look(&self) -> Result<bool> {
        let path = self.path();
        match Disk::read(&self.local, &path).await {
            Ok(disk) => {
                let mut now = self.now();
                if disk.version == now.disk.version || path != now.path {
                    return Ok(false);
                }
                now.incoming = Some(disk);
                Ok(true)
            }
            Err(e) if e.is(Code::NotFound) => Ok(false),
            Err(e) => Err(e),
        }
    }

    /// 存盘。写着的时候界面可以继续改，后来改的下次再存。
    pub async fn save(&self) -> Result<Saved> {
        let _one_at_a_time = self.saving.lock().await;
        let (path, text, format, disk, incoming, keep) = {
            let now = self.now();
            let keep = now.kept_ms.is_none_or(|at| self.clock.now_ms() - at >= KEEP_EVERY_MS);
            (now.path.clone(), now.text.clone(), now.format, now.disk.clone(), now.incoming.clone(), keep)
        };
        if let Some(theirs) = incoming {
            return self.save_beside(&path, &text, format, theirs).await;
        }
        if *text == *disk.text {
            return Ok(Saved::Clean);
        }
        let bytes = Bytes::from(codec::encode(&text, &format)?);
        let written = match self.local.write(&path, bytes.clone(), Expect::Version(&disk.version)).await {
            // 写到一半被删了。手里这份更新，留下它。
            Err(e) if e.is(Code::NotFound) => self.local.write(&path, bytes.clone(), Expect::Absent).await,
            other => other,
        };
        match written {
            Ok(receipt) => {
                if keep {
                    self.memory.keep(self.id, &path, &disk.bytes, Why::Edited, self.clock.now_ms())?;
                }
                let mut now = self.now();
                now.disk = Disk { text: text.into(), format, version: receipt.version, bytes };
                if keep {
                    now.kept_ms = Some(self.clock.now_ms());
                }
                Ok(Saved::Written)
            }
            Err(e) if e.is(Code::Conflict) => match self.look().await {
                Ok(true) => Ok(Saved::TakeInFirst),
                Ok(false) => Err(e),
                Err(_) => self.save_aside(&path, bytes).await,
            },
            Err(e) => Err(e),
        }
    }

    /// 那个位置上换成了读不懂的东西，不去盖它，手里的另存在旁边。
    async fn save_aside(&self, path: &RelPath, bytes: Bytes) -> Result<Saved> {
        let copy = markio_sync::conflict_copy(path, "这台设备", ContentHash::of(&bytes))?;
        match self.local.write(&copy, bytes, Expect::Absent).await {
            Err(e) if !e.is(Code::Conflict) => Err(e),
            _ => Err(Error::conflict(format!("{path} 换成了读不懂的内容，你写的存在了 {copy}"))),
        }
    }

    /// 合不上：磁盘上那一份另存在旁边，正在写的留在原处。
    async fn save_beside(&self, path: &RelPath, text: &str, format: Format, theirs: Disk) -> Result<Saved> {
        // 界面还没来得及并。能合上的先让它并进去，不多出副本。
        let base = self.now().disk.text.clone();
        if blend(&base, text, &theirs.text).is_some() {
            return Ok(Saved::TakeInFirst);
        }
        let copy = markio_sync::conflict_copy(path, "另一处", ContentHash::of(&theirs.bytes))?;
        match self.local.write(&copy, theirs.bytes.clone(), Expect::Absent).await {
            Ok(_) => {}
            // 上次存到一半，已经放好了。名字由内容决定，同名就是同一份。
            Err(e) if e.is(Code::Conflict) => {}
            Err(e) => return Err(e),
        }
        let bytes = Bytes::from(codec::encode(text, &format)?);
        let receipt = self.local.write(path, bytes.clone(), Expect::Version(&theirs.version)).await;
        match receipt {
            Ok(receipt) => {
                let mut now = self.now();
                now.disk = Disk { text: text.into(), format, version: receipt.version, bytes };
                now.incoming = None;
                Ok(Saved::Written)
            }
            Err(e) if e.is(Code::Conflict) && self.look().await? => Ok(Saved::TakeInFirst),
            Err(e) => Err(e),
        }
    }
}

/// 要把 `theirs` 的修改并进 `mine`，该改哪几处。合不上是 `None`。
///
/// 后台同步按行合并，同一行两边都动过就算合不上；这里细到字，因为结果马上就摆在写的人
/// 眼前，不会有拼出来的句子悄悄混进去。
fn blend(base: &str, mine: &str, theirs: &str) -> Option<Step> {
    if let Some(step) = Step::between(base, theirs).after(&Step::between(base, mine), false) {
        return Some(step);
    }
    let merged = merge_text(base, mine, theirs);
    merged.clashes.is_empty().then(|| Step::between(mine, &merged.text))
}

impl Change {
    /// 光标停在最后改的那一处后面。
    fn with_cursor(mut self) -> Self {
        let length = |edit: &Replace| utf16_len(&edit.text);
        if let Some((last, before)) = self.edits.split_first() {
            let grown: u32 = before.iter().map(length).sum();
            let gone: u32 = before.iter().map(|edit| edit.end - edit.start).sum();
            let end = last.start + grown - gone + length(last);
            self.select = Some((end, end));
        }
        self
    }
}

impl Now {
    /// 界面自己已经改好的一步。
    fn push(&mut self, step: Step, now_ms: i64) {
        let back = step.inverse();
        step.apply(&mut self.text);
        self.revision += 1;
        self.redo.clear();
        let soon = self.typed_ms.is_some_and(|at| now_ms - at < PAUSE_MS);
        self.typed_ms = Some(now_ms);
        if soon && self.undo.last_mut().is_some_and(|last| join(last, &back)) {
            return;
        }
        self.undo.push(back);
        if self.undo.len() > MOST_STEPS {
            self.undo.remove(0);
        }
    }

    fn touched_since(&self, before: u64) -> Option<(u32, u32)> {
        if before == self.revision {
            return None;
        }
        // 隔得太久，说不清了，就当整篇都改过。
        if self.touches.front().is_none_or(|touch| touch.revision > before + 1) {
            return Some((0, u32::MAX));
        }
        let mut span: Option<(u32, u32)> = None;
        for touch in self.touches.iter().filter(|touch| touch.revision > before) {
            let (from, to) = span.unwrap_or((touch.start, touch.old_end));
            span = Some((from.min(touch.start), to.max(touch.old_end) - touch.old_end + touch.new_end));
        }
        span
    }

    fn touch(&mut self, start: u32, old_end: u32, new_end: u32) {
        if self.touches.len() == MOST_TOUCHES {
            self.touches.pop_front();
        }
        self.touches.push_back(Touch { revision: self.revision, start, old_end, new_end });
    }

    /// 由这里发起、要界面照着改的一步。
    fn change(&mut self, step: &Step) -> Option<Change> {
        let mut at = 0;
        let mut units = 0;
        let mut edits = Vec::with_capacity(step.0.len());
        for patch in &step.0 {
            units += utf16_len(self.text.get(at..patch.at)?);
            let end = units + utf16_len(&patch.old);
            edits.push(Replace { start: units, end, text: patch.new.clone() });
            at = patch.at + patch.old.len();
            units = end;
        }
        if !step.apply(&mut self.text) {
            return None;
        }
        self.revision += 1;
        self.typed_ms = None;
        if let (Some(first), Some(last)) = (edits.first(), edits.last()) {
            let grown: u32 = edits.iter().map(|edit| utf16_len(&edit.text)).sum();
            let gone: u32 = edits.iter().map(|edit| edit.end - edit.start).sum();
            let (start, old_end) = (first.start, last.end);
            self.touch(start, old_end, old_end + grown - gone);
        }
        edits.reverse();
        Some(Change { revision: self.revision, edits, select: None })
    }

    /// 别处的修改并进来以后，之前每一步该撤到哪里也要跟着挪。挪不了的连同更早的一起丢掉。
    fn rebase(&mut self, theirs: &Step) {
        for steps in [&mut self.undo, &mut self.redo] {
            let mut over = theirs.clone();
            let mut keep = steps.len();
            for step in steps.iter_mut().rev() {
                let (Some(moved), Some(next)) = (step.after(&over, true), over.after(step, false)) else { break };
                (*step, over) = (moved, next);
                keep -= 1;
            }
            steps.drain(..keep);
        }
    }
}

/// 连着打的字、连着按的删除，并进上一步。两步都已经是“撤回去要怎么改”。
fn join(last: &mut Step, next: &Step) -> bool {
    let ([last], [next]) = (&mut last.0[..], &next.0[..]) else { return false };
    let typing = last.new.is_empty() && next.new.is_empty() && last.at + last.old.len() == next.at;
    if typing && !next.old.contains('\n') {
        last.old.push_str(&next.old);
        return true;
    }
    let deleting = last.old.is_empty() && next.old.is_empty() && next.at + next.new.len() == last.at;
    if deleting && !next.new.contains('\n') {
        last.at = next.at;
        last.new.insert_str(0, &next.new);
        return true;
    }
    false
}
