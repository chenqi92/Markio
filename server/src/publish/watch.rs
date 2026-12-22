//! 后台跟着每个库的变更：想公开的记下来等人点头，不想公开了的马上撤下。
//!
//! 只认库记下来的变更。盘没接上、列得不完整、一下子少了一大批而等着人确认的时候，库不会记成
//! 删除，这里也就不会去撤。

use std::collections::{HashMap, HashSet};
use std::sync::Arc;
use std::time::Duration;

use bytes::Bytes;
use markio_base::{Code, DocId, Error, Result};
use markio_doc::codec::decode;
use markio_doc::links::key;
use markio_sources::local::IGNORE_FILE;
use tokio::sync::broadcast::error::RecvError;
use tokio::task::JoinSet;

use super::around::Around;
use super::files::Files;
use super::proof::{Choice, prove};
use super::store::{Seen, Wanted};
use super::wish::Wish;
use super::{Publisher, in_background};
use crate::library::{Change, Library, Page};

/// 一次取这么多条变更。
const PAGE: usize = 1_000;
/// 一次看这么多篇，看完记下再看下一批。第一次看一个大库时，别的请求插得进来。
const BATCH: usize = 64;
/// 没看成的隔多久再看，越来越久。
const SHORTEST: Duration = Duration::from_secs(1);
const LONGEST: Duration = Duration::from_secs(300);

impl Publisher {
    /// 一直跟着，直到服务端停下。
    pub async fn run(self) {
        let mut news = self.libraries.news();
        let mut known = HashSet::new();
        let mut following = JoinSet::new();
        loop {
            for library in self.libraries.all() {
                if known.insert(library.id().to_owned()) {
                    let follower = Follower { publisher: self.clone(), library, at: None, failed: HashMap::new() };
                    following.spawn(follower.run());
                }
            }
            // 新加的、后来才接上的库，看得到以后都会说一声。落下几句没关系，反正是把所有库过一遍。
            if matches!(news.recv().await, Err(RecvError::Closed)) {
                return;
            }
        }
    }

    /// 记下看过的这一批，不想公开了的先撤下。
    async fn note(&self, library: &str, seen: Vec<Seen>) -> Result<()> {
        if seen.is_empty() {
            return Ok(());
        }
        let _turn = self.turn.lock().await;
        let latest = self.store.latest(library, seen.iter().map(|one| one.doc).collect()).await?;
        // 看的这会儿又变了的不算，后面还会看到新的。改名也是这样：旧位置上没有了，不等于这篇没有了。
        let is_latest = |one: &Seen| latest.get(&one.doc).is_none_or(|rev| *rev == one.rev);
        let seen: Vec<Seen> = seen.into_iter().filter(is_latest).collect();
        let around = self.store.around().await?;
        let shown = |doc| around.of(library, doc).is_some_and(|public| public.origin.is_some());
        let hide: Vec<DocId> = seen.iter().filter(|one| one.wanted.is_none()).map(|one| one.doc).collect();
        let hide: Vec<DocId> = hide.into_iter().filter(|doc| shown(*doc)).collect();
        self.take_down(library, hide, around).await?;
        self.store.note(library, seen).await
    }
}

/// 跟着一个库。
struct Follower {
    publisher: Publisher,
    library: Arc<Library>,
    /// 看到哪了。
    at: Option<String>,
    /// 没看成的，多半是图片所在的盘一时读不出来。
    failed: HashMap<DocId, Change>,
}

/// 想公开的一篇，读到了文字。
struct Read {
    change: Change,
    text: String,
    aliases: Vec<String>,
}

impl Follower {
    async fn run(mut self) {
        let mut pause = SHORTEST;
        loop {
            let done = self.catch_up().await;
            if let Err(e) = &done {
                tracing::warn!("看不了库 {} 里想公开的文档：{e}", self.library.id());
            }
            let is_well = done.is_ok() && self.failed.is_empty();
            pause = if is_well { SHORTEST } else { (pause * 2).min(LONGEST) };
            match &self.at {
                Some(at) if done.is_ok() => {
                    self.library.wait(at, if is_well { Duration::MAX } else { pause }).await;
                }
                _ => tokio::time::sleep(pause).await,
            }
        }
    }

    async fn catch_up(&mut self) -> Result<()> {
        if self.at.is_none() {
            self.at = self.publisher.store.cursor(self.library.id()).await?;
        }
        let failed: Vec<Change> = self.failed.values().cloned().collect();
        self.look_at(&failed).await?;
        loop {
            let (page, is_whole) = self.next().await?;
            self.look_at(&page.changes).await?;
            if !is_whole {
                self.mind_rules(&page.changes).await;
            }
            // 有没看成的就先不往下记，这时重启了会从上次记的地方再看一遍。
            if self.failed.is_empty() && self.at.as_ref() != Some(&page.cursor) {
                self.publisher.store.set_cursor(self.library.id(), &page.cursor).await?;
            }
            self.at = Some(page.cursor);
            if !page.more {
                return Ok(());
            }
        }
    }

    /// 排除规则变了：哪些文档不算数了，要按新的规则重新看过磁盘才知道。不等下一次定时看。
    async fn mind_rules(&self, changes: &[Change]) {
        if changes.iter().any(|change| change.path.as_str() == IGNORE_FILE)
            && let Err(e) = self.library.scan().await
        {
            tracing::warn!("没能按新的排除规则看一遍：{e}");
        }
    }

    /// 接下来的一页变更。接不上时，例如数据库从备份恢复过，就给全部文件，从头看一遍。
    async fn next(&self) -> Result<(Page, bool)> {
        let since = match &self.at {
            Some(at) => self.library.since(at, PAGE).await?,
            None => None,
        };
        match since {
            Some(page) => Ok((page, false)),
            None => Ok((self.start_over().await?, true)),
        }
    }

    /// 记着、但是现在的全部文件里已经没有了的，先当作删掉的处理。
    async fn start_over(&self) -> Result<Page> {
        let (id, store) = (self.library.id(), &self.publisher.store);
        // 各是第几次变更要先记下来：取全部文件的这会儿又变了的，后面还会看到，不能算进去。
        let tracked = store.tracked(id).await?;
        let latest = store.latest(id, tracked.iter().copied().collect()).await?;
        let page = self.library.everything().await?;
        let there: HashSet<DocId> = page.changes.iter().map(|change| change.doc).collect();
        let gone = tracked.iter().filter(|doc| !there.contains(doc));
        let seen = gone.map(|doc| Seen::unwanted(*doc, latest.get(doc).copied().unwrap_or_default(), vec![]));
        self.publisher.note(id, seen.collect()).await?;
        Ok(page)
    }

    async fn look_at(&mut self, changes: &[Change]) -> Result<()> {
        for batch in changes.chunks(BATCH) {
            let failed = self.look_at_batch(batch).await?;
            for change in batch {
                self.failed.remove(&change.doc);
            }
            self.failed.extend(failed.into_iter().map(|change| (change.doc, change)));
        }
        Ok(())
    }

    /// 返回没看成的。
    async fn look_at_batch(&self, batch: &[Change]) -> Result<Vec<Change>> {
        let id = self.library.id();
        let mut docs = self.users(batch).await?;
        let mut seen = vec![];
        for change in batch {
            if change.hash.is_some() && change.path.is_markdown() {
                docs.push(change.clone());
            } else {
                // 删掉了，或者改名成了别的，不再是文档。
                seen.push(Seen::unwanted(change.doc, change.rev, vec![]));
            }
        }
        let (mut wanted, mut failed) = (vec![], vec![]);
        for change in docs {
            match self.read(&change).await {
                Ok((text, wish)) if wish.public => wanted.push(Read { change, text, aliases: wish.aliases }),
                Ok((_, wish)) => seen.push(Seen::unwanted(change.doc, change.rev, wish.aliases)),
                // 刚刚被删掉了，后面会看到。
                Err(e) if e.is(Code::NotFound) => {}
                Err(e) => failed.push(self.later(change, &e)),
            }
        }
        // 先撤下，再去看想公开的：读图片可能很慢。
        self.publisher.note(id, seen).await?;
        let (seen, unread) = self.judge(wanted).await?;
        self.publisher.note(id, seen).await?;
        failed.extend(unread);
        Ok(failed)
    }

    /// 哪一篇看不成，都不能拦着后面的。
    fn later(&self, change: Change, why: &Error) -> Change {
        tracing::warn!("{} 现在看不了，过一会儿再看：{why}", change.doc);
        change
    }

    /// 图片换了，用到它的几篇也要重新看。
    async fn users(&self, batch: &[Change]) -> Result<Vec<Change>> {
        let store = &self.publisher.store;
        let changed = batch.iter().filter(|change| !change.path.is_markdown());
        let names: HashSet<String> = changed.map(|change| key(change.path.name())).collect();
        if names.is_empty() {
            return Ok(vec![]);
        }
        let users = store.users(self.library.id(), names).await?;
        if users.is_empty() {
            return Ok(vec![]);
        }
        let files = store.files(self.library.id()).await?;
        Ok(files.all().filter(|file| users.contains(&file.doc)).cloned().collect())
    }

    async fn read(&self, change: &Change) -> Result<(String, Wish)> {
        let bytes = self.bytes(change).await?;
        in_background(move || {
            // 认不出文字的，也就没有写着要公开。
            let text = decode(&bytes).map(|decoded| decoded.text).unwrap_or_default();
            let wish = Wish::of(&text);
            Ok((text, wish))
        })
        .await
    }

    /// 先从历史里拿：不用碰磁盘，拿到的也正好是这一版。历史里没有留的才去读文件。
    async fn bytes(&self, change: &Change) -> Result<Bytes> {
        match self.library.revision(change.rev).await {
            Err(e) if e.is(Code::NotFound) => self.library.read(&change.path).await.map(|(_, bytes)| bytes),
            kept => kept.map(|(_, bytes)| bytes),
        }
    }

    /// 想公开的，看看现在能不能公开。
    async fn judge(&self, wanted: Vec<Read>) -> Result<(Vec<Seen>, Vec<Change>)> {
        let (mut seen, mut failed) = (vec![], vec![]);
        if wanted.is_empty() {
            return Ok((seen, failed));
        }
        let (store, id) = (&self.publisher.store, self.library.id());
        let (files, around) = (Arc::new(store.files(id).await?), Arc::new(store.around().await?));
        for Read { change, text, aliases } in wanted {
            match self.judge_one(change.clone(), text, &files, &around).await {
                Ok((wanted, is_whole)) => {
                    seen.push(Seen { doc: change.doc, rev: change.rev, aliases, wanted: Some(wanted) });
                    if !is_whole {
                        failed.push(change);
                    }
                }
                Err(e) => failed.push(self.later(change, &e)),
            }
        }
        Ok((seen, failed))
    }

    /// 返回要记下的样子，和里面的图片是不是都读到了。
    async fn judge_one(
        &self,
        change: Change,
        text: String,
        files: &Arc<Files>,
        around: &Arc<Around>,
    ) -> Result<(Wanted, bool)> {
        let draft = self.publisher.draft_with(&self.library, Arc::clone(files), change, text, false).await?;
        let (id, around, is_whole) = (self.library.id().to_owned(), Arc::clone(around), !draft.unread);
        in_background(move || Ok((prove(draft, &id, &around, Choice::default()).wanted(&id), is_whole))).await
    }
}

#[cfg(test)]
mod tests;
