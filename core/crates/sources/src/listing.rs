use markio_base::{Error, RelPath};

use crate::Entry;

/// 看到了但是没法同步的东西，以及原因。它们从来没进过基线，所以不会被当成“删了”。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Skipped {
    /// 原始名字，可能不是合法路径。
    pub name: String,
    pub reason: String,
}

/// 完整的列表：每个文件夹都列成功了。
///
/// 字段是私有的，只有 [`ListingBuilder::finish`] 能造出来。
#[derive(Debug, Clone, Default)]
pub struct Complete {
    entries: Vec<Entry>,
    skipped: Vec<Skipped>,
}

/// 不完整的列表。可以用来发现新增和修改，不能用来判断删除。
#[derive(Debug, Clone)]
pub struct Partial {
    entries: Vec<Entry>,
    skipped: Vec<Skipped>,
    failures: Vec<(String, Error)>,
    /// 没列成的是哪几个文件夹。说不清是哪里的就是 `None`。
    unlisted: Option<Vec<RelPath>>,
}

#[derive(Debug, Clone)]
pub enum Listing {
    Complete(Complete),
    Partial(Partial),
}

impl Complete {
    pub fn entries(&self) -> &[Entry] {
        &self.entries
    }

    /// 能不能确定这个文件真的不在了。
    ///
    /// 光是没出现在 `entries` 里还不够：被跳过的文件（太大、是符号链接、名字
    /// 不合法），以及它所在的文件夹被跳过时，都只能说“没看”，不能说“没有”。
    pub fn confirms_absent(&self, path: &RelPath) -> bool {
        nothing_at(path, &self.entries, &self.skipped)
    }
}

fn nothing_at(path: &RelPath, entries: &[Entry], skipped: &[Skipped]) -> bool {
    let listed = entries.binary_search_by(|e| e.path.cmp(path)).is_ok();
    !listed && !skipped.iter().any(|s| is_within(path, &s.name))
}

/// 就是它，或者在它下面。
fn is_within(path: &RelPath, folder: &str) -> bool {
    path.as_str().strip_prefix(folder).is_some_and(|rest| rest.is_empty() || rest.starts_with('/'))
}

impl Partial {
    pub fn failures(&self) -> &[(String, Error)] {
        &self.failures
    }
}

impl Listing {
    pub fn entries(&self) -> &[Entry] {
        match self {
            Listing::Complete(l) => &l.entries,
            Listing::Partial(l) => &l.entries,
        }
    }

    pub fn skipped(&self) -> &[Skipped] {
        match self {
            Listing::Complete(l) => &l.skipped,
            Listing::Partial(l) => &l.skipped,
        }
    }

    /// 这个位置像是空着，可以试着放一个新文件。
    ///
    /// 比断定“删掉了”松：只要没列成的是别的文件夹就行。写的时候还带着“那里必须没有”的条件，
    /// 看走了眼也盖不掉什么。不能拿它来判断删除。
    pub fn seems_free(&self, path: &RelPath) -> bool {
        match self {
            Listing::Complete(all) => all.confirms_absent(path),
            Listing::Partial(some) => {
                let elsewhere = |folders: &Vec<RelPath>| !folders.iter().any(|f| is_within(path, f.as_str()));
                some.unlisted.as_ref().is_some_and(elsewhere) && nothing_at(path, &some.entries, &some.skipped)
            }
        }
    }

    /// 说不准这个位置有没有东西时，是因为什么。
    pub fn why_unsure(&self, path: &RelPath) -> Option<String> {
        if let Some(skipped) = self.skipped().iter().find(|s| is_within(path, &s.name)) {
            return Some(format!("{}：{}", skipped.name, skipped.reason));
        }
        let Listing::Partial(some) = self else { return None };
        let here = some.failures.iter().find(|(place, _)| is_within(path, place));
        let (place, error) = here.or_else(|| some.failures.first())?;
        Some(format!("{place} 没列出来：{}", error.message()))
    }

    /// 只有列全了才拿得到，删除计划从这里取。
    pub fn complete(&self) -> Option<&Complete> {
        match self {
            Listing::Complete(l) => Some(l),
            Listing::Partial(_) => None,
        }
    }
}

/// 边走边记。任何一处失败都要调 [`fail`](Self::fail)，最后得到的就是不完整的列表。
#[derive(Debug, Default)]
pub struct ListingBuilder {
    entries: Vec<Entry>,
    skipped: Vec<Skipped>,
    failures: Vec<(String, Error)>,
    unlisted: Vec<RelPath>,
    /// 有一处失败说不清影响到哪里。
    lost_track: bool,
}

impl ListingBuilder {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn push(&mut self, entry: Entry) {
        self.entries.push(entry);
    }

    /// 用来源给的原始名字登记一个文件；名字不能用就记进 `skipped`。
    pub fn push_named(&mut self, name: &str, make: impl FnOnce(RelPath) -> Entry) {
        match RelPath::parse(name) {
            Ok(path) => self.entries.push(make(path)),
            Err(e) => self.skip(name, e.message()),
        }
    }

    pub fn skip(&mut self, name: impl Into<String>, reason: impl Into<String>) {
        self.skipped.push(Skipped { name: name.into(), reason: reason.into() });
    }

    /// 有一处没列成功，也说不清少了哪些。`place` 只用来给人看。
    pub fn fail(&mut self, place: impl Into<String>, error: Error) {
        self.failures.push((place.into(), error));
        self.lost_track = true;
    }

    /// 只有这个文件夹没列成功，或者只有这个文件没看清，别处都是好的。
    pub fn fail_at(&mut self, path: RelPath, error: Error) {
        self.failures.push((path.to_string(), error));
        self.unlisted.push(path);
    }

    pub fn finish(mut self) -> Listing {
        // 同一路径出现两次说明分页时远端正好在变，留哪个都不可靠。
        self.entries.sort_by(|a, b| a.path.cmp(&b.path));
        if let Some(pair) = self.entries.windows(2).find(|w| w[0].path == w[1].path) {
            let place = pair[0].path.to_string();
            self.fail(place, Error::corrupt("同一个文件列出了两次"));
            self.entries.dedup_by(|a, b| a.path == b.path);
        }
        if self.failures.is_empty() {
            Listing::Complete(Complete { entries: self.entries, skipped: self.skipped })
        } else {
            let unlisted = (!self.lost_track).then_some(self.unlisted);
            Listing::Partial(Partial {
                entries: self.entries,
                skipped: self.skipped,
                failures: self.failures,
                unlisted,
            })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::Version;

    fn entry(path: &str) -> Entry {
        Entry {
            path: RelPath::parse(path).unwrap(),
            size: 1,
            modified_ms: None,
            version: Version::Strong("1".into()),
            id: None,
            hash: None,
        }
    }

    #[test]
    fn 有一处失败就不算列全() {
        let mut b = ListingBuilder::new();
        b.push(entry("a.md"));
        assert!(b.finish().complete().is_some());

        let mut b = ListingBuilder::new();
        b.push(entry("a.md"));
        b.fail("读书", Error::offline("断了"));
        let listing = b.finish();
        assert!(listing.complete().is_none());
        assert_eq!(listing.entries().len(), 1);
    }

    #[test]
    fn 别的文件夹没列成不耽误往这边放新文件() {
        let p = |path: &str| -> RelPath { path.parse().unwrap() };
        let mut b = ListingBuilder::new();
        b.push(entry("a.md"));
        b.skip("大的", "文件太大");
        b.fail_at(p("读书"), Error::offline("断了"));
        let listing = b.finish();
        let free = ["b.md", "读书笔记/茶.md", "日记/今天.md"];
        assert!(free.iter().all(|path| listing.seems_free(&p(path))));
        let not_sure = ["a.md", "读书", "读书/茶.md", "读书/旧/茶.md", "大的", "大的/茶.md"];
        assert!(not_sure.iter().all(|path| !listing.seems_free(&p(path))));

        let mut b = ListingBuilder::new();
        b.fail_at(p("读书"), Error::offline("断了"));
        b.fail("第 2 页", Error::offline("断了"));
        assert!(!b.finish().seems_free(&p("b.md")), "说不清少了哪些");
        let mut b = ListingBuilder::new();
        b.push(entry("a.md"));
        let whole = b.finish();
        assert!(whole.seems_free(&p("b.md")) && !whole.seems_free(&p("a.md")));
    }

    #[test]
    fn 名字不能用的记下来但不影响完整() {
        let mut b = ListingBuilder::new();
        b.push_named("好.md", |path| Entry { path, ..entry("x") });
        b.push_named("a/../b.md", |path| Entry { path, ..entry("x") });
        let listing = b.finish();
        assert!(listing.complete().is_some());
        assert_eq!((listing.entries().len(), listing.skipped().len()), (1, 1));
    }

    #[test]
    fn 被跳过的不能当成没有() {
        let mut b = ListingBuilder::new();
        b.push(entry("在.md"));
        b.skip("录像.mov", "太大");
        b.skip("外面", "符号链接");
        let listing = b.finish();
        let all = listing.complete().unwrap();
        let absent = |p: &str| all.confirms_absent(&RelPath::parse(p).unwrap());
        assert!(absent("真没有.md") && absent("外面的.md"));
        assert!(!absent("在.md") && !absent("录像.mov") && !absent("外面/里面.md"));
    }

    #[test]
    fn 重复出现的文件说明列表不可靠() {
        let mut b = ListingBuilder::new();
        b.push(entry("a.md"));
        b.push(entry("a.md"));
        let listing = b.finish();
        assert!(listing.complete().is_none());
        assert_eq!(listing.entries().len(), 1);
    }
}
