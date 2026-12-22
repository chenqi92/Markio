//! 逐层列目录。
//!
//! 每个文件夹单独问一次 `Depth: 1`。哪一层失败就在结果里登记哪一层，最后得到的是
//! “不完整”的列表，引擎据此一个文件都不会删。

use std::collections::HashSet;

use futures_util::StreamExt;
use futures_util::stream::FuturesUnordered;
use markio_base::{Code, Error, RelPath, Result};
use reqwest::header::{CONTENT_TYPE, HeaderValue};
use url::Url;

use super::Inner;
use super::address::{Spot, tail};
use super::http::Answer;
use super::multistatus::{ASK, ASK_WITH_ID, Kind, Record, next_page, records};
use super::scope::{in_scope, is_litter};
use super::session::verb;
use super::version::{Look, Moment};
use crate::{Entry, Listing, ListingBuilder};

/// 正常人不会把文件夹套这么深，多半是链接绕了圈。
const DEEPEST: usize = 64;
/// 一个文件夹分这么多页还没完，就是对方在兜圈子。
const MOST_PAGES: usize = 10_000;

/// 一个文件夹里的东西。
#[derive(Default)]
struct Found {
    files: Vec<(RelPath, Look)>,
    folders: Vec<RelPath>,
    skipped: Vec<(String, String)>,
    failures: Vec<(String, Error)>,
    /// 以前探测时没来得及收拾的临时文件。
    litter: Vec<RelPath>,
}

impl Inner {
    pub(super) async fn scan(&self) -> Result<Listing> {
        self.finish_loose_ends().await;
        let mut out = ListingBuilder::new();
        // 同一个文件出现两次也照样记下，由列表去判断不可靠。
        let mut files = Vec::new();
        let mut folders = HashSet::new();
        let mut litter = Vec::new();
        let mut waiting: Vec<Option<RelPath>> = vec![None];
        let mut running = FuturesUnordered::new();
        let mut halted: Option<Error> = None;
        loop {
            while halted.is_none()
                && running.len() < self.session.wire.limits().concurrency.max(1)
                && let Some(folder) = waiting.pop()
            {
                running.push(async move {
                    let found = self.look_into(folder.as_ref()).await;
                    (folder, found)
                });
            }
            let Some((folder, found)) = running.next().await else { break };
            match (folder, found) {
                (None, Err(e)) => return Err(e),
                (Some(folder), Err(e)) => {
                    // 这几种再问下去只会更糟，剩下的文件夹都算没列成。
                    if matches!(e.code(), Code::Unauthorized | Code::RateLimited | Code::Offline) {
                        halted.get_or_insert_with(|| e.clone());
                    }
                    out.fail_at(folder, e);
                }
                (_, Ok(found)) => {
                    waiting.extend(found.folders.iter().cloned().map(Some));
                    folders.extend(found.folders);
                    found.skipped.into_iter().for_each(|(name, reason)| out.skip(name, reason));
                    found.failures.into_iter().for_each(|(place, e)| out.fail(place, e));
                    files.extend(found.files);
                    litter.extend(found.litter);
                }
            }
        }
        if let Some(e) = halted {
            waiting.into_iter().flatten().for_each(|folder| out.fail_at(folder, e.clone()));
        }
        for (path, look) in files {
            self.enlist(&mut out, path, look);
        }
        *self.folders() = folders;
        let listing = out.finish();
        if listing.complete().is_some() {
            let there: HashSet<&RelPath> = listing.entries().iter().map(|e| &e.path).collect();
            self.memory().retain(|path, _| there.contains(path));
        }
        self.sweep(litter).await;
        Ok(listing)
    }

    /// 顺手收掉以前探测留下的临时文件。收不掉不要紧，下次还会看到。
    async fn sweep(&self, litter: Vec<RelPath>) {
        if self.read_only || !self.known_traits().is_some_and(|t| t.writable && t.removes) {
            return;
        }
        for path in litter {
            let Ok(call) = self.delete_call(&path, None) else { return };
            if !self.session.send(call).await.is_ok_and(|reply| reply.answer.is_done()) {
                return;
            }
        }
    }

    fn enlist(&self, out: &mut ListingBuilder, path: RelPath, look: Look) {
        let max = self.session.wire.limits().max_file;
        if look.size > max {
            return out.skip(path.as_str(), "文件太大");
        }
        let hash = self.recall(&path).filter(|m| m.look.same(&look)).and_then(|m| m.hash);
        let Some(version) = look.version(hash) else {
            return out.skip(path.as_str(), "服务器既不给版本标记也不给修改时间，没法判断有没有变化");
        };
        let (size, modified_ms, id) = (look.size, look.modified_ms(), look.id.clone());
        self.remember(&path, look, hash);
        out.push(Entry { path, size, modified_ms, version, id, hash: None });
    }

    async fn look_into(&self, folder: Option<&RelPath>) -> Result<Found> {
        if folder.is_some_and(|f| f.segments().count() > DEEPEST) {
            return Err(Error::corrupt("文件夹套得太深，可能是链接绕了圈"));
        }
        let (records, at) = self.propfind(self.session.address.folder(folder)?, "1", "列目录").await?;
        if let Some(found) = self.sort_out(folder, &records, at)? {
            return Ok(found);
        }
        // 没认出哪条是文件夹自己。先单独问一次根目录，看对方是不是用了另一套路径。
        if folder.is_none() && !self.session.address.has_alias() {
            self.learn_alias().await?;
            if let Some(found) = self.sort_out(folder, &records, at)? {
                return Ok(found);
            }
        }
        Err(Error::corrupt("列目录：回应里没有文件夹自己这一条，可能不完整"))
    }

    pub(super) async fn learn_alias(&self) -> Result<()> {
        let (records, _) = self.propfind(self.session.address.root().clone(), "0", "查看根目录").await?;
        if let [only] = records.as_slice() {
            self.session.address.learn_alias(&only.href);
        }
        Ok(())
    }

    /// 发一次 PROPFIND，把分页翻完。`depth` 是 `0` 或 `1`。
    pub(super) async fn propfind(
        &self,
        mut url: Url,
        depth: &'static str,
        doing: &str,
    ) -> Result<(Vec<Record>, Moment)> {
        let ask = if self.session.address.root().path().contains("/remote.php/") { ASK_WITH_ID } else { ASK };
        let mut seen = HashSet::new();
        let mut all = Vec::new();
        let mut first: Option<Moment> = None;
        while seen.insert(url.clone()) && seen.len() <= MOST_PAGES {
            let mut call = self.session.call(verb("PROPFIND")?, url.clone());
            call.headers.insert("Depth", HeaderValue::from_static(depth));
            call.headers.insert(CONTENT_TYPE, HeaderValue::from_static("application/xml; charset=utf-8"));
            call.body = Some(ask.into());
            let answer = self.session.send(call).await.map_err(|e| e.context(doing))?.answer;
            all.extend(records(&answer, doing)?);
            // 用最早那一页的时间，宁可多算几个“刚改过”。
            let at = *first.get_or_insert_with(|| self.moment(&answer));
            match next_page(&answer, &url)? {
                None => return Ok((all, at)),
                Some(next) if self.session.address.owns(&next) => url = next,
                Some(_) => return Err(Error::corrupt(format!("{doing}：下一页在别的主机上，没有跟过去"))),
            }
        }
        Err(Error::corrupt(format!("{doing}：翻页没有尽头")))
    }

    pub(super) fn moment(&self, answer: &Answer) -> Moment {
        Moment::of(answer, self.known_traits().map_or(0, |t| t.lag))
    }

    pub(super) fn look_of(&self, record: &Record, size: u64, at: Moment) -> Look {
        let trust = self.known_traits().is_none_or(|t| t.trust_tags);
        let look = Look::new(record.tag.clone(), record.modified, size, at, trust);
        Look { id: record.id.clone(), ..look }
    }

    /// 把一个文件夹的回应分成文件、文件夹、跳过的、失败的。
    ///
    /// 没找到文件夹自己那一条时返回 `None`：规范要求必须有，缺了说明回应不可靠。
    fn sort_out(&self, folder: Option<&RelPath>, records: &[Record], at: Moment) -> Result<Option<Found>> {
        let asked: Vec<String> = folder.into_iter().flat_map(|f| f.segments().map(str::to_owned)).collect();
        let mut found = Found::default();
        let (mut itself, mut stray) = (false, false);
        let (mut direct, mut deeper) = (HashSet::new(), HashSet::new());
        for record in records {
            let spot = match self.session.address.locate(&record.href, folder) {
                Spot::Unreadable(name) => {
                    found.skipped.push((name, "文件名不是 UTF-8 编码".into()));
                    continue;
                }
                Spot::Inside(all) => tail(&asked, &all).map(<[String]>::to_vec),
                Spot::Outside => None,
            };
            match spot.as_deref() {
                None => stray = true,
                Some([]) => {
                    if let Some(status) = record.failed {
                        return Err(Error::corrupt(format!("列目录：服务器说这个文件夹没查成（{status}）")));
                    }
                    if record.kind == Kind::File {
                        return Err(Error::invalid("列目录：这个地址是一个文件，不是文件夹"));
                    }
                    itself = true;
                }
                Some([name]) => {
                    direct.insert(name.clone());
                    self.sort_child(folder, name, record, at, &mut found);
                }
                Some([top, ..]) => {
                    deeper.insert(top.clone());
                }
            }
        }
        if !itself {
            return Ok(None);
        }
        if stray {
            return Err(Error::corrupt("列目录：回应里混进了别处的文件"));
        }
        // 不理会 Depth 的服务器会把更深的也列出来。反正每个文件夹都会再问一遍，只要
        // 上级没漏就行。
        for top in deeper.difference(&direct) {
            if join(folder, top).is_ok_and(|path| in_scope(&path)) {
                found.failures.push((top.clone(), Error::corrupt("回应里有它下面的内容，却没有它自己")));
            }
        }
        Ok(Some(found))
    }

    fn sort_child(&self, folder: Option<&RelPath>, name: &str, record: &Record, at: Moment, found: &mut Found) {
        let path = match join(folder, name) {
            Ok(path) => path,
            Err(e) => {
                let full = folder.map_or_else(|| name.to_owned(), |f| format!("{f}/{name}"));
                return found.skipped.push((full, e.message().to_owned()));
            }
        };
        if !in_scope(&path) {
            let age = record.modified.map(|m| at.age(m));
            let ours = folder.is_none() && record.failed.is_none() && record.kind == Kind::File;
            if ours && is_litter(name, record.size, age) {
                found.litter.push(path);
            }
            return;
        }
        let shown = path.to_string();
        match (record.failed, record.kind, record.size) {
            (Some(status), ..) => {
                found.failures.push((shown, Error::corrupt(format!("服务器说这一条没查成（{status}）"))));
            }
            (_, Kind::Folder, _) => found.folders.push(path),
            (_, Kind::File, Some(size)) => {
                let look = self.look_of(record, size, at);
                found.files.push((path, look));
            }
            (_, Kind::File, None) => found.skipped.push((shown, "服务器没有说明文件大小".into())),
            (_, Kind::Unclear, _) => found.skipped.push((shown, "看不出是文件还是文件夹".into())),
        }
    }
}

fn join(folder: Option<&RelPath>, name: &str) -> Result<RelPath> {
    match folder {
        Some(folder) => folder.join(name),
        // 名字里解码出来的斜杠不能当成下一级。
        None if name.contains('/') => Err(Error::invalid("文件名里有不允许的字符")),
        None => RelPath::parse(name),
    }
}
