//! 链接指到哪里。全产品只有这一套规则，跳转、反向链接、发布、改名都用它。
//!
//! 目标按下面的顺序找，前一步找到了就不看后面的：
//!
//! 1. 空的就是本文，例如 `[[#标题]]`。
//! 2. 以 `/` 开头的，只从根算起。
//! 3. 以 `./` 或 `../` 开头的，只按相对路径算，越过根就是找不到。
//! 4. 其余的，包括只写一个名字的：先当相对路径，再当从根算起的路径，再到全库里找
//!    结尾和它一样的路径，最后找别名。
//!
//! 每一步都先按写明的名字找，再试着补 Markdown 的扩展名。名字先要求一字不差，再放宽到
//! 重音的合写与拆写，最后才不分大小写。同一档里有几个就全部列出来，由人来选，不猜。
//!
//! 双链和 `[文字](目标)` 用同一套规则。网址不归这里管，先用 [`Link::is_external`]
//! 分开。
//!
//! [`Link::is_external`]: crate::Link::is_external

mod catalog;
mod retarget;
pub(crate) mod write;

use markio_base::{RelPath, Result};

pub use catalog::Catalog;
pub use retarget::{Rename, relative, retarget};

use crate::chars::fold;
use crate::syntax::target::percent_decode;

/// 省略扩展名时依次补上这些。
const EXTENSIONS: &[&str] = &["md", "markdown", "mdown", "mkd"];

/// 按名字找文件。文件清单存在哪里，就由哪里实现；放在内存里的有现成的 [`Catalog`]。
///
/// 文档和附件都要能找到。参数都是 [`key`] 算出来的，清单里也要存同样算出来的键。
pub trait Lookup {
    /// 完整路径。
    fn by_path(&self, path: &str) -> Result<Vec<RelPath>>;
    /// 最后一段，含扩展名。
    fn by_name(&self, name: &str) -> Result<Vec<RelPath>>;
    /// 属性里写的别名。
    fn by_alias(&self, alias: &str) -> Result<Vec<RelPath>>;
}

/// 名字、路径、别名比较时用的键，不分大小写，也不分重音的合写与拆写。
pub fn key(text: &str) -> String {
    fold(text)
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum Resolution {
    Found(RelPath),
    /// 有几个同样合适，离得近的排在前面。
    Ambiguous(Vec<RelPath>),
    Missing,
}

/// `target` 是解码后的目标，不含 `#` 后面的部分；`from` 是链接所在的文档。
pub fn resolve(target: &str, from: &RelPath, lookup: &dyn Lookup) -> Result<Resolution> {
    let Some(mut hits) = find(target, from, lookup)? else { return Ok(Resolution::Missing) };
    if let Some(only) = hits.only() {
        return Ok(Resolution::Found(only.clone()));
    }
    hits.paths.sort_by_cached_key(|path| (distance(from, path), path.clone()));
    Ok(Resolution::Ambiguous(hits.paths))
}

/// 光看写法就知道要去的几个位置，在前的优先。图片和附件不进清单，先照着这些看一眼，都没有
/// 再把整个来源翻一遍。
pub fn places(target: &str, from: &RelPath) -> Vec<RelPath> {
    let folder = from.as_str().rsplit_once('/').map_or("", |(folder, _)| folder);
    let mut out: Vec<RelPath> = Vec::new();
    for written in [target.trim().to_owned(), percent_decode(target.trim())] {
        let place = written.replace('\\', "/");
        let spots = match place.strip_prefix('/') {
            Some(place) => vec![join("", place)],
            None if is_explicitly_relative(&place) => vec![join(folder, &place)],
            None => vec![join(folder, &place), join("", &place)],
        };
        for path in spots.into_iter().flatten().filter_map(|path| RelPath::parse(&path).ok()) {
            if !out.contains(&path) {
                out.push(path);
            }
        }
    }
    out
}

/// 是在哪一步找到的。排在前面的更可靠，别的软件也更可能认得。
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Route {
    Relative,
    Root,
    Tail,
    Alias,
}

/// 名字差多少。
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Spelling {
    Exact,
    Accents,
    Case,
}

impl Spelling {
    fn matches(self, a: &str, b: &str) -> bool {
        use unicode_normalization::UnicodeNormalization;
        match self {
            Spelling::Exact => a == b,
            Spelling::Accents => a.nfc().eq(b.nfc()),
            Spelling::Case => key(a) == key(b),
        }
    }
}

/// 一步里找到的，至少有一个。
struct Hits {
    paths: Vec<RelPath>,
    route: Route,
    spelling: Spelling,
}

impl Hits {
    /// 从名字相同的文件里挑写法最接近 `written` 的一档。`written` 可以只是路径的结尾。
    fn closest(found: &[RelPath], written: &str, route: Route) -> Option<Self> {
        let count = written.split('/').count();
        [Spelling::Exact, Spelling::Accents, Spelling::Case].into_iter().find_map(|spelling| {
            let same = |path: &&RelPath| tail(path.as_str(), count).is_some_and(|tail| spelling.matches(tail, written));
            let paths: Vec<_> = found.iter().filter(same).cloned().collect();
            (!paths.is_empty()).then_some(Self { paths, route, spelling })
        })
    }

    fn only(&self) -> Option<&RelPath> {
        match self.paths.as_slice() {
            [only] => Some(only),
            _ => None,
        }
    }
}

fn find(target: &str, from: &RelPath, lookup: &dyn Lookup) -> Result<Option<Hits>> {
    let target = target.trim();
    if target.is_empty() {
        return Ok(Some(Hits { paths: vec![from.clone()], route: Route::Relative, spelling: Spelling::Exact }));
    }
    let hits = find_as_written(target, from, lookup)?;
    if hits.is_some() || !target.contains('%') {
        return Ok(hits);
    }
    // 双链不解码，但名字里有 `#`、`|` 时只能这样写。真有文件叫 `100%25` 的，上面已经找到。
    match percent_decode(target) {
        decoded if decoded == target => Ok(None),
        decoded => find_as_written(&decoded, from, lookup),
    }
}

fn find_as_written(target: &str, from: &RelPath, lookup: &dyn Lookup) -> Result<Option<Hits>> {
    // 来源里的路径不会有反斜杠，写成这样的都是 Windows 上的习惯。
    let place = target.replace('\\', "/");
    if let Some(place) = place.strip_prefix('/') {
        return at_path("", place, Route::Root, lookup);
    }
    let folder = from.as_str().rsplit_once('/').map_or("", |(folder, _)| folder);
    if is_explicitly_relative(&place) {
        return at_path(folder, &place, Route::Relative, lookup);
    }
    for (base, route) in [(folder, Route::Relative), ("", Route::Root)] {
        if let Some(hits) = at_path(base, &place, route, lookup)? {
            return Ok(Some(hits));
        }
    }
    if let Some(hits) = by_tail(&place, lookup)? {
        return Ok(Some(hits));
    }
    let mut paths = lookup.by_alias(&key(target))?;
    paths.sort();
    paths.dedup();
    Ok((!paths.is_empty()).then_some(Hits { paths, route: Route::Alias, spelling: Spelling::Exact }))
}

fn is_explicitly_relative(place: &str) -> bool {
    place.starts_with("./") || place.starts_with("../")
}

fn at_path(base: &str, place: &str, route: Route, lookup: &dyn Lookup) -> Result<Option<Hits>> {
    let Some(path) = join(base, place) else { return Ok(None) };
    for written in with_extensions(path) {
        let found = lookup.by_path(&key(&written))?;
        if let Some(hits) = Hits::closest(&found, &written, route) {
            return Ok(Some(hits));
        }
    }
    Ok(None)
}

fn by_tail(place: &str, lookup: &dyn Lookup) -> Result<Option<Hits>> {
    if place.split('/').any(|part| part == "..") {
        return Ok(None);
    }
    let Some(tail) = join("", place) else { return Ok(None) };
    for written in with_extensions(tail) {
        let name = written.rsplit('/').next().unwrap_or(&written);
        let found = lookup.by_name(&key(name))?;
        if let Some(hits) = Hits::closest(&found, &written, Route::Tail) {
            return Ok(Some(hits));
        }
    }
    Ok(None)
}

/// 去掉 `.` 和 `..`。越过了根、指的是文件夹、什么都不剩，都是 `None`。
fn join(base: &str, place: &str) -> Option<String> {
    let mut parts: Vec<&str> = base.split('/').filter(|part| !part.is_empty()).collect();
    if matches!(place.rsplit('/').next(), None | Some("" | "." | "..")) {
        return None;
    }
    for part in place.split('/') {
        match part {
            "" | "." => {}
            ".." => {
                parts.pop()?;
            }
            _ => parts.push(part),
        }
    }
    Some(parts.join("/"))
}

fn with_extensions(path: String) -> impl Iterator<Item = String> {
    let has_one = path.rsplit_once('.').is_some_and(|(_, end)| EXTENSIONS.iter().any(|e| e.eq_ignore_ascii_case(end)));
    let more: Vec<_> = match has_one {
        true => Vec::new(),
        false => EXTENSIONS.iter().map(|extension| format!("{path}.{extension}")).collect(),
    };
    std::iter::once(path).chain(more)
}

/// 路径的最后 `count` 段；没有那么多段是 `None`。
fn tail(path: &str, count: usize) -> Option<&str> {
    let parts = path.split('/').count();
    match parts.checked_sub(count)? {
        0 => Some(path),
        skipped => path.match_indices('/').nth(skipped - 1).map(|(at, _)| &path[at + 1..]),
    }
}

/// 从一篇走到另一篇要进出几层文件夹。
fn distance(from: &RelPath, to: &RelPath) -> usize {
    let (from, to): (Vec<_>, Vec<_>) = (from.segments().collect(), to.segments().collect());
    let shared = from.iter().zip(&to).take_while(|(a, b)| a == b).count();
    from.len() + to.len() - 2 * shared
}

#[cfg(test)]
mod tests;
