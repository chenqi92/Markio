//! 去磁盘上看一遍，把绕过服务端的修改补记下来。
//!
//! 一下子少了太多，先不算删除：可能是盘没挂好。等说了算的人确认。

use std::collections::{HashMap, HashSet};

use markio_base::{Code, ContentHash, DocId, RelPath, Result, looks_accidental};
use markio_sources::{Listing, Skipped, Source};

use super::steps::{New, Step};
use super::{Change, Health, Library, Who, text_only};

impl Library {
    pub async fn scan(&self) -> Result<()> {
        let _turn = self.turn.lock().await;
        self.look_around().await
    }

    pub(super) async fn look_around(&self) -> Result<()> {
        let listing = match self.folder.list().await {
            Ok(listing) => listing,
            Err(e) => {
                // 盘没挂上。保留上次的记录，但要让客户端知道现在说不准。
                let mut health = self.lock_health();
                health.complete = false;
                health.trouble = Some(e.message().to_owned());
                return Err(e);
            }
        };
        let Found { plans, missing, twins } = compare(&listing, self.known().await?);
        // 第一次看一个大库会有几万篇，分批记，免得全堆在内存里。
        for batch in plans.chunks(200) {
            let mut steps = vec![];
            for plan in batch {
                steps.extend(self.carry_out(plan).await?);
            }
            if !steps.is_empty() {
                self.record(steps, Who::default()).await?;
            }
        }
        let skipped = listing.skipped().iter().map(|Skipped { name, reason }| (name.clone(), reason.clone()));
        let twins = twins.into_iter().map(|p| (p.to_string(), "和旁边一个文件的名字看起来一模一样".to_owned()));
        *self.lock_health() = Health {
            complete: listing.complete().is_some() && missing.is_empty(),
            checked_ms: Some(self.clock.now_ms()),
            skipped: skipped.chain(twins).collect(),
            missing,
            trouble: listing.complete().is_none().then(|| "有的文件夹没能打开".to_owned()),
        };
        Ok(())
    }

    /// 说了算的人确认：那一大批确实是删掉的。返回记成删除的有几个。
    pub async fn accept_missing(&self, who: Who) -> Result<usize> {
        let _turn = self.turn.lock().await;
        let missing = self.lock_health().missing.clone();
        if missing.is_empty() {
            return Ok(0);
        }
        let mut steps = vec![];
        for path in missing {
            // 等着确认的这段时间里又回来了的，不算。
            if !self.folder.exists(&path).await? {
                steps.push(Step::Gone(path));
            }
        }
        let count = steps.len();
        if count > 0 {
            self.record(steps, who).await?;
        }
        // 到这里才清掉。中途出了错，还是等着确认的样子。
        let mut health = self.lock_health();
        health.missing.clear();
        health.complete = health.trouble.is_none();
        Ok(count)
    }

    async fn carry_out(&self, plan: &Plan) -> Result<Vec<Step>> {
        let (path, doc, old) = match plan {
            Plan::Gone(path) => return Ok(vec![Step::Gone(path.clone())]),
            Plan::Read { path, doc } => (path, *doc, None),
            Plan::Moved { from, to, doc } => (to, *doc, Some(from)),
        };
        let mut steps: Vec<Step> = old.map(|from| Step::Gone(from.clone())).into_iter().collect();
        steps.extend(self.put_from_disk(path, doc).await?);
        Ok(steps)
    }

    async fn put_from_disk(&self, path: &RelPath, doc: DocId) -> Result<Option<Step>> {
        let object = match self.folder.read(path).await {
            Ok(object) => object,
            // 列完以后又没了，下次再说。
            Err(e) if e.is(Code::NotFound) => return Ok(None),
            Err(e) => return Err(e),
        };
        Ok(Some(Step::Put(New {
            path: path.clone(),
            doc,
            hash: ContentHash::of(&object.bytes),
            size: object.bytes.len(),
            bytes: text_only(&object.bytes),
            modified_ms: object.modified_ms,
        })))
    }
}

/// 磁盘和记录对不上时要补记的事。
enum Plan {
    Read { path: RelPath, doc: DocId },
    Gone(RelPath),
    Moved { from: RelPath, to: RelPath, doc: DocId },
}

struct Found {
    plans: Vec<Plan>,
    /// 一下子少了太多，先不算删除。
    missing: Vec<RelPath>,
    /// 名字只差重音写法的第二个文件，记录里放不下。
    twins: Vec<RelPath>,
}

fn compare(listing: &Listing, known: Vec<Change>) -> Found {
    let total = known.len();
    let mut before: HashMap<_, _> = known.into_iter().map(|c| (c.path.key(), c)).collect();
    let mut found = Found { plans: vec![], missing: vec![], twins: vec![] };
    let (mut keys, mut fresh) = (HashSet::new(), vec![]);
    for entry in listing.entries() {
        if !keys.insert(entry.path.key()) {
            found.twins.push(entry.path.clone());
            continue;
        }
        match before.remove(&entry.path.key()) {
            Some(old) if old.hash.is_some() && old.hash == entry.hash => {}
            Some(old) => found.plans.push(Plan::Read { path: entry.path.clone(), doc: old.doc }),
            None => fresh.push(entry),
        }
    }
    let mut gone: Vec<Change> = match listing.complete() {
        Some(all) => before.into_values().filter(|c| all.confirms_absent(&c.path)).collect(),
        None => vec![],
    };
    gone.sort_by(|a, b| a.path.cmp(&b.path));

    // 少了一个、多了一个、内容一样而且都只有一份，就是改名，编号和历史接着用。
    let mut copies: HashMap<ContentHash, usize> = HashMap::new();
    for entry in &fresh {
        *copies.entry(entry.hash.unwrap_or_else(|| ContentHash::of(b""))).or_default() += 1;
    }
    let mut origins: HashMap<ContentHash, Vec<usize>> = HashMap::new();
    for (i, change) in gone.iter().enumerate() {
        if let Some(hash) = change.hash.filter(|_| change.size > 0) {
            origins.entry(hash).or_default().push(i);
        }
    }
    let mut moved = HashSet::new();
    for entry in fresh {
        let origin = entry.hash.filter(|h| copies.get(h) == Some(&1)).and_then(|h| origins.get(&h));
        if let Some([only]) = origin.map(Vec::as_slice) {
            moved.insert(*only);
            let old = &gone[*only];
            found.plans.push(Plan::Moved { from: old.path.clone(), to: entry.path.clone(), doc: old.doc });
        } else {
            found.plans.push(Plan::Read { path: entry.path.clone(), doc: DocId::generate() });
        }
    }
    let gone = gone.into_iter().enumerate().filter(|(i, _)| !moved.contains(i)).map(|(_, c)| c.path);
    let gone: Vec<RelPath> = gone.collect();
    if listing.entries().is_empty() || looks_accidental(gone.len(), total) {
        found.missing = gone;
    } else {
        found.plans.extend(gone.into_iter().map(Plan::Gone));
    }
    found
}
