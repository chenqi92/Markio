//! 配对：把基线、本地、对方三份名单里说的同一篇文档放到一起。
//!
//! 先按路径配，再按来源的稳定编号，最后按内容认出改名。拿不准就当成“少了一个、
//! 多了一个”处理，最多多传一次，不会弄丢。

use std::collections::{BTreeMap, HashMap, HashSet};

use markio_base::{ContentHash, PathKey, RelPath};
use markio_sources::{Entry, Listing};

use crate::state::Base;

/// 在某一侧看到的情况。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Seen {
    Here(Entry),
    /// 列全了，确实没有。
    Gone,
    /// 没看到，但列表不全或者被跳过，不能下结论。
    Unknown,
}

impl Seen {
    pub fn entry(&self) -> Option<&Entry> {
        match self {
            Seen::Here(e) => Some(e),
            _ => None,
        }
    }
}

#[derive(Debug, Clone)]
pub struct Item {
    pub base: Option<Base>,
    pub local: Seen,
    pub remote: Seen,
}

impl Item {
    /// 显示给人看的路径。
    pub fn path(&self) -> Option<&RelPath> {
        self.local.entry().or(self.remote.entry()).map(|e| &e.path).or(self.base.as_ref().map(|b| &b.path))
    }
}

/// 名字撞在一起、没法同步的文件。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Blocked {
    pub path: RelPath,
    pub reason: String,
}

pub struct Paired {
    pub items: Vec<Item>,
    pub blocked: Vec<Blocked>,
}

pub struct Inputs<'a> {
    pub bases: Vec<Base>,
    pub local: &'a Listing,
    pub remote: &'a Listing,
    /// 两边有任意一边不分大小写，只差大小写的名字就不能都留。
    pub folds_case: bool,
    /// 两边都归它管的路径才处理。
    pub in_scope: &'a dyn Fn(&RelPath) -> bool,
    /// 本地条目的内容哈希。
    pub local_hash: &'a HashMap<PathKey, ContentHash>,
    /// 对方新文件的内容哈希，来源直接给的或者提前读出来的。
    pub remote_hash: &'a HashMap<PathKey, ContentHash>,
}

pub fn pair(input: Inputs<'_>) -> Paired {
    let mut blocked = Vec::new();
    let known: HashSet<PathKey> = input.bases.iter().map(|b| b.path.key()).collect();
    let mut locals = index(input.local, &input, &known, &mut blocked);
    let mut remotes = index(input.remote, &input, &known, &mut blocked);

    let mut items = Vec::new();
    for base in input.bases.iter().filter(|b| (input.in_scope)(&b.path)) {
        let key = base.path.key();
        items.push(Item {
            local: look(&mut locals, &key, input.local, &base.path),
            remote: look(&mut remotes, &key, input.remote, &base.path),
            base: Some(base.clone()),
        });
    }

    follow_ids(&mut items, &locals, &mut remotes);
    follow_local_renames(&mut items, &mut locals, &remotes, input.local_hash);
    follow_remote_renames(&mut items, &locals, &mut remotes, input.remote_hash);

    // 剩下的没有基线：只在一边的是新文件，两边都有的是各自新建的同名文件。
    let keys: Vec<PathKey> =
        locals.keys().chain(remotes.keys()).cloned().collect::<std::collections::BTreeSet<_>>().into_iter().collect();
    for key in keys {
        let (local, remote) = (locals.remove(&key), remotes.remove(&key));
        let Some(path) = local.as_ref().or(remote.as_ref()).map(|e| e.path.clone()) else { continue };
        items.push(Item {
            base: None,
            local: local.map_or_else(|| vacant(input.local, &path), Seen::Here),
            remote: remote.map_or_else(|| vacant(input.remote, &path), Seen::Here),
        });
    }
    Paired { items, blocked }
}

fn index(
    listing: &Listing,
    input: &Inputs<'_>,
    known: &HashSet<PathKey>,
    blocked: &mut Vec<Blocked>,
) -> BTreeMap<PathKey, Entry> {
    let mut out: BTreeMap<PathKey, Entry> = BTreeMap::new();
    let mut taken: HashMap<PathKey, PathKey> = HashMap::new();
    // 同步过的优先占住名字，其余按列表顺序。
    let (old, new): (Vec<&Entry>, Vec<&Entry>) =
        listing.entries().iter().filter(|e| (input.in_scope)(&e.path)).partition(|e| known.contains(&e.path.key()));
    for entry in old.into_iter().chain(new) {
        let key = entry.path.key();
        let slot = if input.folds_case { entry.path.folded_key() } else { key.clone() };
        if let Some(other) = taken.get(&slot) {
            let reason = format!("和 {} 的名字撞在一起，只能留一个", other.as_str());
            blocked.push(Blocked { path: entry.path.clone(), reason });
            continue;
        }
        taken.insert(slot, key.clone());
        out.insert(key, entry.clone());
    }
    out
}

fn look(side: &mut BTreeMap<PathKey, Entry>, key: &PathKey, listing: &Listing, path: &RelPath) -> Seen {
    side.remove(key).map_or_else(|| absent(listing, path), Seen::Here)
}

fn absent(listing: &Listing, path: &RelPath) -> Seen {
    match listing.complete() {
        Some(all) if all.confirms_absent(path) => Seen::Gone,
        _ => Seen::Unknown,
    }
}

/// 新文件要放过去的位置。别处有个文件夹没列成，不耽误它。
fn vacant(listing: &Listing, path: &RelPath) -> Seen {
    if listing.seems_free(path) { Seen::Gone } else { Seen::Unknown }
}

/// 来源给的编号没变，路径变了：对方改了名。
fn follow_ids(items: &mut [Item], locals: &BTreeMap<PathKey, Entry>, remotes: &mut BTreeMap<PathKey, Entry>) {
    let by_id: HashMap<String, PathKey> =
        remotes.iter().filter_map(|(key, e)| e.id.clone().map(|id| (id, key.clone()))).collect();
    for item in items.iter_mut().filter(|i| i.remote.entry().is_none()) {
        let Some(id) = item.base.as_ref().and_then(|b| b.id.as_ref()) else { continue };
        // 新位置在本地已经有别的文件时不认，留给“各自新建”去处理。
        if let Some(key) = by_id.get(id)
            && !locals.contains_key(key)
            && let Some(entry) = remotes.remove(key)
        {
            item.remote = Seen::Here(entry);
        }
    }
}

/// 本地少了一个、多了一个，内容一样，而且都只有一个候选：就是改名。
fn follow_local_renames(
    items: &mut [Item],
    locals: &mut BTreeMap<PathKey, Entry>,
    remotes: &BTreeMap<PathKey, Entry>,
    hashes: &HashMap<PathKey, ContentHash>,
) {
    let mut lost: HashMap<ContentHash, Vec<usize>> = HashMap::new();
    for (i, item) in items.iter().enumerate() {
        // 对方也删了的不算：改过名的那份要当成新文件留下来。
        if let (Some(base), Seen::Gone, Seen::Here(_)) = (&item.base, &item.local, &item.remote) {
            lost.entry(base.hash).or_default().push(i);
        }
    }
    for (hash, key) in sole_candidates(locals, |key, _| hashes.get(key).copied()) {
        let Some([i]) = lost.get(&hash).map(Vec::as_slice) else { continue };
        let arrived = items[*i].remote.entry().is_some_and(|e| e.path.key() == key);
        if (arrived || !remotes.contains_key(&key))
            && let Some(entry) = locals.remove(&key)
        {
            items[*i].local = Seen::Here(entry);
        }
    }
}

/// 对方没有稳定编号时，同样按内容认。
fn follow_remote_renames(
    items: &mut [Item],
    locals: &BTreeMap<PathKey, Entry>,
    remotes: &mut BTreeMap<PathKey, Entry>,
    hashes: &HashMap<PathKey, ContentHash>,
) {
    let mut lost: HashMap<ContentHash, Vec<usize>> = HashMap::new();
    for (i, item) in items.iter().enumerate() {
        if let (Some(base), Seen::Here(_), Seen::Gone) = (&item.base, &item.local, &item.remote) {
            lost.entry(base.hash).or_default().push(i);
        }
    }
    for (hash, key) in sole_candidates(remotes, |key, _| hashes.get(key).copied()) {
        let Some([i]) = lost.get(&hash).map(Vec::as_slice) else { continue };
        let arrived = items[*i].local.entry().is_some_and(|e| e.path.key() == key);
        if (arrived || !locals.contains_key(&key))
            && let Some(entry) = remotes.remove(&key)
        {
            items[*i].remote = Seen::Here(entry);
        }
    }
}

/// 内容只出现一次、而且不是空文件的新条目。空文件都长一样，认不出谁是谁。
fn sole_candidates(
    side: &BTreeMap<PathKey, Entry>,
    hash: impl Fn(&PathKey, &Entry) -> Option<ContentHash>,
) -> Vec<(ContentHash, PathKey)> {
    let mut seen: HashMap<ContentHash, Vec<PathKey>> = HashMap::new();
    for (key, entry) in side.iter().filter(|(_, e)| e.size > 0) {
        if let Some(h) = hash(key, entry) {
            seen.entry(h).or_default().push(key.clone());
        }
    }
    let mut out: Vec<_> = seen
        .into_iter()
        .filter_map(|(h, mut keys)| if keys.len() == 1 { keys.pop().map(|k| (h, k)) } else { None })
        .collect();
    out.sort();
    out
}
