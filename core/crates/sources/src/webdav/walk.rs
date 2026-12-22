//! 逐层列目录。
//!
//! 每个文件夹单独问一次 `Depth: 1`。哪一层失败就在结果里登记哪一层，最后得到的是
//! “不完整”的列表，引擎据此一个文件都不会删。

use std::collections::HashSet;
use std::sync::Arc;

use futures_util::StreamExt;
use futures_util::stream::FuturesUnordered;
use markio_base::{Code, Error, RelPath, Result};
use reqwest::header::{CONTENT_TYPE, HeaderValue};
use url::Url;

use super::Inner;
use super::address::{Address, Spot, tail};
use super::http::Answer;
use super::multistatus::{ASK, ASK_WITH_ID, Kind, Record, next_page, records};
use super::pages::{MOST_ENTRIES, Progress};
use super::rings::{Face, Ring, Sketch, Trail};
use super::scope::{in_scope, is_litter};
use super::session::{Reply, verb};
use super::version::{Look, Moment};
use crate::{Entry, Listing, ListingBuilder};

/// 正常人不会把文件夹套这么深，多半是链接绕了圈。
const DEEPEST: usize = 64;

/// 一次最多看这么多个文件夹。正常人的文档库到不了这个数的零头。
const MOST_FOLDERS: usize = 100_000;

/// 一个文件夹里的东西。
#[derive(Default)]
struct Found {
    files: Vec<(RelPath, Look)>,
    folders: Vec<RelPath>,
    skipped: Vec<(String, String)>,
    /// 这几处没看清，别处都是好的。
    unclear: Vec<(RelPath, Error)>,
    /// 说不清少了哪些。
    lost: Vec<(String, Error)>,
    /// 以前探测时没来得及收拾的临时文件。
    litter: Vec<RelPath>,
    face: Face,
    /// 除了文件夹自己，什么都没列出来。
    bare: bool,
}

/// 走完一遍看到的，还没下结论。
#[derive(Default)]
pub(super) struct Survey {
    out: ListingBuilder,
    files: Vec<(RelPath, Look)>,
    folders: HashSet<RelPath>,
    litter: Vec<RelPath>,
    /// 根目录里什么都没有。真的空，还是对方没列出来，光看回应分不清。
    pub bare: bool,
}

impl Survey {
    fn take(&mut self, found: Found) {
        found.skipped.into_iter().for_each(|(name, reason)| self.out.skip(name, reason));
        found.unclear.into_iter().for_each(|(path, e)| self.out.fail_at(path, e));
        found.lost.into_iter().for_each(|(place, e)| self.out.fail(place, e));
        self.folders.extend(found.folders);
        // 同一个文件出现两次也照样记下，由列表去判断不可靠。
        self.files.extend(found.files);
        self.litter.extend(found.litter);
    }

    fn is_endless(&self) -> bool {
        self.folders.len() > MOST_FOLDERS || self.files.len() > MOST_ENTRIES
    }
}

type Stop = (Option<RelPath>, Option<Arc<Trail>>);

impl Inner {
    pub(super) async fn scan(&self) -> Result<Survey> {
        self.finish_loose_ends().await;
        let mut survey = Survey::default();
        let mut waiting: Vec<Stop> = vec![(None, None)];
        let mut running = FuturesUnordered::new();
        let mut halted: Option<Error> = None;
        loop {
            while halted.is_none()
                && running.len() < self.session.wire.limits().concurrency.max(1)
                && let Some((folder, above)) = waiting.pop()
            {
                running.push(async move {
                    let found = self.look_into(folder.as_ref()).await;
                    (folder, above, found)
                });
            }
            let Some((folder, above, found)) = running.next().await else { break };
            let found = match (&folder, found) {
                (None, Err(e)) => return Err(e),
                (Some(folder), Err(e)) => {
                    // 这几种再问下去只会更糟，剩下的文件夹都算没列成。
                    if matches!(e.code(), Code::Unauthorized | Code::RateLimited | Code::Offline) {
                        halted.get_or_insert_with(|| e.clone());
                    }
                    survey.out.fail_at(folder.clone(), e);
                    continue;
                }
                (_, Ok(found)) => found,
            };
            survey.bare |= folder.is_none() && found.bare;
            let (trail, ring) = Trail::extend(above, found.face);
            match (folder, ring) {
                (Some(folder), Ring::Sure) => survey.out.skip(folder.as_str(), "是个指回上级文件夹的链接"),
                (Some(folder), Ring::Likely) => {
                    survey.out.fail_at(folder, Error::corrupt("里面和上级文件夹一模一样，可能是链接绕了圈"));
                }
                _ => {
                    let next = found.folders.iter().cloned();
                    waiting.extend(next.map(|path| (Some(path), Some(Arc::clone(&trail)))));
                    survey.take(found);
                }
            }
            if survey.is_endless() {
                survey.out.fail("/", Error::corrupt("文件多得没有尽头，没有再列下去"));
                waiting.clear();
                break;
            }
        }
        if let Some(e) = halted {
            let left = waiting.into_iter().filter_map(|(folder, _)| folder);
            left.for_each(|folder| survey.out.fail_at(folder, e.clone()));
        }
        Ok(survey)
    }

    /// `doubt` 是对这份列表还有什么信不过的。
    pub(super) async fn conclude(&self, survey: Survey, doubt: Option<Error>) -> Listing {
        let Survey { mut out, files, folders, litter, .. } = survey;
        if let Some(e) = doubt {
            out.fail("/", e);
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
        listing
    }

    /// 列出来是空的，以前见过的文件还在不在。
    pub(super) async fn still_has_files(&self) -> Result<bool> {
        let known: Vec<RelPath> = self.memory().keys().take(3).cloned().collect();
        for path in known {
            if !self.peek(&path).await?.is_nothing() {
                return Ok(true);
            }
        }
        Ok(false)
    }

    /// 顺手收掉以前探测留下的临时文件。收不掉不要紧，下次还会看到。
    async fn sweep(&self, litter: Vec<RelPath>) {
        if self.read_only || !self.known_traits().is_some_and(|t| t.writable && t.removes) {
            return;
        }
        for path in litter {
            let Ok(call) = self.delete_call(&path, None) else { return };
            if !self.session.send(call).await.is_ok_and(|reply| reply.is_done()) {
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
        let (size, modified_ms, id) = (look.size, self.modified_ms(&look), look.id.clone());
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
        // 没认出哪条是文件夹自己。先单独问一次根目录，看对方是不是用了另一套路径。以前问过的也
        // 要再问：代理的设置改了，那一套就作废了。
        if folder.is_none() {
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
        let mut progress = Progress::default();
        let mut visited = HashSet::new();
        let mut all: Vec<Record> = Vec::new();
        let mut first: Option<Moment> = None;
        loop {
            let mut call = self.session.call(verb("PROPFIND")?, url.clone());
            call.headers.insert("Depth", HeaderValue::from_static(depth));
            call.headers.insert(CONTENT_TYPE, HeaderValue::from_static("application/xml; charset=utf-8"));
            call.body = Some(ask.into());
            let reply = self.session.send(call).await.map_err(|e| e.context(doing))?;
            self.check_place(&url, &reply).map_err(|e| e.context(doing))?;
            let answer = reply.answer;
            let page = records(&answer, doing)?;
            // 用最早那一页的时间，宁可多算几个“刚改过”。
            let at = *first.get_or_insert_with(|| self.moment(&answer));
            let Some(next) = next_page(&answer, &url)? else {
                all.extend(page);
                return Ok((all, at));
            };
            if !self.session.address.owns(&next) {
                return Err(Error::corrupt(format!("{doing}：下一页在别的主机上，没有跟过去")));
            }
            // 每一页开头都可能是文件夹自己，不算翻出了东西。
            let itself = all.first().or(page.first()).map(|r| r.href.clone()).unwrap_or_default();
            let names = page.iter().map(|r| r.href.as_str()).filter(|href| *href != itself);
            progress.turn(names).map_err(|e| e.context(doing))?;
            all.extend(page);
            visited.insert(url);
            if visited.contains(&next) {
                return Err(Error::corrupt(format!("{doing}：下一页又回到了前面")));
            }
            url = next;
        }
    }

    /// 跳转以后答的还是不是我们问的那个地方。
    ///
    /// 登录过期时，有的会把人引到首页，那里也能列目录，只是列的不是这一份。照着看，会以为
    /// 原来的文件全都没了。
    fn check_place(&self, asked: &Url, reply: &Reply) -> Result<()> {
        if reply.direct || !reply.answer.status.is_success() || Address::is_same_place(asked, &reply.at) {
            return Ok(());
        }
        let to = reply.at[..url::Position::AfterPath].to_owned();
        if Address::is_same_place(asked, self.session.address.root()) {
            return Err(Error::invalid(format!("服务器把这个地址转到了 {to}。要用那里的话，请把地址改成它")));
        }
        Err(Error::corrupt(format!("服务器转去了别的地方（{to}），答的不是要问的那个")))
    }

    pub(super) fn moment(&self, answer: &Answer) -> Moment {
        let ours = self.now().saturating_sub(i64::try_from(answer.lasted.as_secs()).unwrap_or(i64::MAX));
        if let Some(date) = answer.date() {
            self.skew.note(ours.saturating_sub(date));
        }
        Moment::of(answer, ours, self.lag())
    }

    fn lag(&self) -> i64 {
        self.known_traits().map_or(0, |t| t.lag)
    }

    /// 服务器这会儿写一个文件，会给它盖上什么时间，Unix 秒。
    pub(super) fn file_time(&self) -> i64 {
        self.now().saturating_sub(self.skew.latest()).saturating_sub(self.lag())
    }

    /// 最后一次修改是本机的什么时候，毫秒。
    pub(super) fn modified_ms(&self, look: &Look) -> Option<i64> {
        let ours = look.modified?.saturating_add(self.lag()).saturating_add(self.skew.steady());
        Some(ours.saturating_mul(1000))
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
        let mut sketch = Sketch::default();
        let (mut itself, mut stray) = (false, false);
        let (mut direct, mut deeper) = (HashSet::new(), HashSet::new());
        for record in records {
            let (spot, readable) = match self.session.address.locate(&record.href, folder) {
                Spot::Inside(all) => (tail(&asked, &all).map(<[String]>::to_vec), true),
                Spot::Unreadable(all) => (tail(&asked, &all).map(<[String]>::to_vec), false),
                Spot::Outside => (None, true),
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
                    sketch.itself(record);
                    itself = true;
                }
                Some([name]) => {
                    direct.insert(name.clone());
                    sketch.child(name, record);
                    if readable {
                        self.sort_child(folder, name, record, at, &mut found);
                    } else {
                        // 说不出它原来叫什么，也就说不清本机哪个文件对应它，所以不能说列全了。
                        let odd = Error::corrupt("文件名不是 UTF-8 编码，认不出来。请在服务器上改个名字");
                        found.puzzle(folder, name, odd);
                    }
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
                found.puzzle(folder, top, Error::corrupt("回应里有它下面的内容，却没有它自己"));
            }
        }
        found.face = sketch.finish();
        found.bare = direct.is_empty() && deeper.is_empty();
        Ok(Some(found))
    }

    fn sort_child(&self, folder: Option<&RelPath>, name: &str, record: &Record, at: Moment, found: &mut Found) {
        let path = match join(folder, name) {
            Ok(path) => path,
            Err(e) => return found.skipped.push((shown(folder, name), e.message().to_owned())),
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
                found.unclear.push((path, Error::corrupt(format!("服务器说这一条没查成（{status}）"))));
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

impl Found {
    /// 有这么一条，可是没看清。
    fn puzzle(&mut self, folder: Option<&RelPath>, name: &str, why: Error) {
        match join(folder, name) {
            Ok(path) => self.unclear.push((path, why)),
            Err(_) => self.lost.push((shown(folder, name), why)),
        }
    }
}

/// 名字拼不成路径时，给人看的样子。
fn shown(folder: Option<&RelPath>, name: &str) -> String {
    folder.map_or_else(|| name.to_owned(), |f| format!("{f}/{name}"))
}

fn join(folder: Option<&RelPath>, name: &str) -> Result<RelPath> {
    match folder {
        Some(folder) => folder.join(name),
        // 名字里解码出来的斜杠不能当成下一级。
        None if name.contains('/') => Err(Error::invalid("文件名里有不允许的字符")),
        None => RelPath::parse(name),
    }
}
