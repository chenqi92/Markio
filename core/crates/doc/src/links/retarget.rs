//! 改名、移动以后，链接要跟着怎么改。

use std::collections::HashMap;

use markio_base::{RelPath, Result};

use super::{Hits, Lookup, Route, find, is_explicitly_relative, key, write};
use crate::edit::Edit;
use crate::syntax::url::has_scheme;
use crate::{Link, LinkKind};

/// 一次改名或移动：一个文件，或者一个文件夹连同里面的一切。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Rename {
    pub from: RelPath,
    pub to: RelPath,
}

impl Rename {
    pub fn new(from: RelPath, to: RelPath) -> Self {
        Self { from, to }
    }

    /// `path` 改名以后在哪里。没受影响的原样返回。
    pub fn apply(&self, path: &RelPath) -> Result<RelPath> {
        match path.as_str().strip_prefix(self.from.as_str()) {
            Some("") => Ok(self.to.clone()),
            Some(rest) if rest.starts_with('/') => RelPath::parse(&format!("{}{rest}", self.to)),
            _ => Ok(path.clone()),
        }
    }

    fn moves(&self, path: &RelPath) -> bool {
        path.as_str().strip_prefix(self.from.as_str()).is_some_and(|rest| rest.is_empty() || rest.starts_with('/'))
    }
}

/// 改名以后，`at` 这篇里哪些链接要改、改成什么。
///
/// `text`、它的全部链接 `links`、位置 `at` 和清单 `before` 都是改名之前的。要给两种文档算：被移动的（它自己写的相对路径会变），
/// 和链接到被移动文件的。给没受影响的文档算也可以，结果是空的。
///
/// 改名前后指向同一个文件的不动；原来就找不到或有歧义的也不动，猜错了比断着更糟。
/// 新写法照原来的风格：相对还是从根算起、带不带扩展名、有没有编码。照原来的风格会指错时，
/// 才加长路径，最后退到 `/` 开头的完整路径。
pub fn retarget(text: &str, links: &[Link], at: &RelPath, rename: &Rename, before: &dyn Lookup) -> Result<Vec<Edit>> {
    let after = After { before, rename };
    let moved_at = rename.apply(at)?;
    let mut wanted = HashMap::new();
    for link in links {
        if link.is_external() || link.target_span.is_empty() || wanted.contains_key(&link.target_span) {
            continue;
        }
        let Some(old) = find(&link.target, at, before)? else { continue };
        let Some(path) = old.only() else { continue };
        let job = Job { link, old: &old, path, want: rename.apply(path)?, at: &moved_at, after: &after };
        if !job.reaches(&link.target)? {
            wanted.insert(link.target_span, job.rewrite()?);
        }
    }
    if wanted.is_empty() { Ok(Vec::new()) } else { write::retarget(text, links, &wanted) }
}

/// 改名以后的文件清单，从改名之前的推出来。
struct After<'a> {
    before: &'a dyn Lookup,
    rename: &'a Rename,
}

impl After<'_> {
    fn moved(&self, paths: Vec<RelPath>) -> Result<Vec<RelPath>> {
        paths.iter().map(|path| self.rename.apply(path)).collect()
    }
}

impl Lookup for After<'_> {
    fn by_path(&self, path: &str) -> Result<Vec<RelPath>> {
        let mut found = self.before.by_path(path)?;
        found.retain(|path| !self.rename.moves(path));
        // 新位置上的文件，要到老位置去查。
        let rest =
            path.strip_prefix(&key(self.rename.to.as_str())).filter(|rest| rest.is_empty() || rest.starts_with('/'));
        if let Some(rest) = rest {
            let mut old = self.before.by_path(&format!("{}{rest}", key(self.rename.from.as_str())))?;
            old.retain(|path| self.rename.moves(path));
            found.extend(self.moved(old)?);
        }
        Ok(found)
    }

    fn by_name(&self, name: &str) -> Result<Vec<RelPath>> {
        let mut found = self.moved(self.before.by_name(name)?)?;
        // 文件自己改了名字：按老名字查到的已经不叫这个，按新名字查又查不到。
        found.retain(|path| key(path.name()) == name);
        let Rename { from, to } = self.rename;
        if key(to.name()) == name && !found.contains(to) && self.before.by_path(&key(from.as_str()))?.contains(from) {
            found.push(to.clone());
        }
        Ok(found)
    }

    fn by_alias(&self, alias: &str) -> Result<Vec<RelPath>> {
        self.moved(self.before.by_alias(alias)?)
    }
}

/// 一个链接怎么改。
struct Job<'a> {
    link: &'a Link,
    /// 改名之前是怎么找到的。
    old: &'a Hits,
    path: &'a RelPath,
    /// 改名以后应当指向这里。
    want: RelPath,
    /// 链接所在的文档改名以后的位置。
    at: &'a RelPath,
    after: &'a After<'a>,
}

impl Job<'_> {
    fn is_wiki(&self) -> bool {
        matches!(self.link.kind, LinkKind::Wiki | LinkKind::Embed)
    }

    /// 改名以后写成 `target` 还能不能找到同一个文件，而且不比原来找得更勉强。
    ///
    /// `[文字](图/1.png)` 是按相对路径找到的，文档搬走以后靠全库搜索也许还找得到，但
    /// 别的软件里图已经断了，所以要改。双链本来就是按名字找，不计较这个。
    fn reaches(&self, target: &str) -> Result<bool> {
        let Some(hits) = find(target, self.at, self.after)? else { return Ok(false) };
        Ok(hits.only() == Some(&self.want)
            && hits.spelling <= self.old.spelling
            && (self.is_wiki() || hits.route <= self.old.route))
    }

    fn rewrite(&self) -> Result<String> {
        for place in self.places() {
            for target in self.with_or_without_extension(place) {
                // `[x](说明:1.md)` 会被当成网址。
                let reads_as_url = !self.is_wiki() && has_scheme(&target);
                if !reads_as_url && self.reaches(&target)? {
                    return Ok(target);
                }
            }
        }
        Ok(format!("/{}", self.want))
    }

    /// 照原来的风格可以写成什么，最像的在前面。
    fn places(&self) -> Vec<String> {
        let written = self.link.target.replace('\\', "/");
        let full = self.want.as_str();
        if written.starts_with('/') {
            return vec![format!("/{full}")];
        }
        let relative = relative(self.at, &self.want);
        if is_explicitly_relative(&written) {
            let dotted = written.starts_with("./") && !relative.starts_with("../");
            return vec![if dotted { format!("./{relative}") } else { relative }];
        }
        let count = written.split('/').count();
        match self.old.route {
            Route::Relative if !self.is_wiki() => vec![relative],
            // 双链里的 `../` 别的软件不认，写成从根算起的。
            Route::Relative if count > 1 && !relative.starts_with("../") => vec![relative, full.to_owned()],
            Route::Relative | Route::Root if count > 1 || !self.is_wiki() => vec![full.to_owned()],
            _ => tails(full, count),
        }
    }

    fn with_or_without_extension(&self, place: String) -> Vec<String> {
        let written = self.link.target.rsplit(['/', '\\']).next().unwrap_or_default();
        let had_extension = key(written) == key(self.path.name());
        match self.want.extension().filter(|_| self.want.is_markdown() && !had_extension) {
            Some(extension) => vec![place[..place.len() - extension.len() - 1].to_owned(), place],
            None => vec![place],
        }
    }
}

/// 从 `at` 所在的文件夹到 `to` 怎么走。
pub fn relative(at: &RelPath, to: &RelPath) -> String {
    let folder: Vec<_> = at.segments().rev().skip(1).collect::<Vec<_>>().into_iter().rev().collect();
    let to: Vec<_> = to.segments().collect();
    let shared = folder.iter().zip(&to[..to.len() - 1]).take_while(|(a, b)| a == b).count();
    let mut parts = vec![".."; folder.len() - shared];
    parts.extend(&to[shared..]);
    parts.join("/")
}

/// 路径的结尾，从 `count` 段开始一段一段加长。
fn tails(path: &str, count: usize) -> Vec<String> {
    let parts: Vec<_> = path.split('/').collect();
    let first = count.min(parts.len());
    (first..=parts.len()).map(|count| parts[parts.len() - count..].join("/")).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::edit::apply;
    use crate::links::Catalog;
    use crate::{analyze, links};

    fn p(path: &str) -> RelPath {
        RelPath::parse(path).unwrap()
    }

    /// `files` 用空格隔开。返回改名以后 `at` 这篇的内容。
    fn renamed(files: &str, at: &str, text: &str, from: &str, to: &str) -> String {
        let catalog: Catalog = files.split(' ').map(p).collect();
        renamed_in(&catalog, at, text, from, to)
    }

    fn renamed_in(catalog: &Catalog, at: &str, text: &str, from: &str, to: &str) -> String {
        let rename = Rename::new(p(from), p(to));
        apply(text, &retarget(text, &analyze(text).links, &p(at), &rename, catalog).unwrap()).unwrap()
    }

    #[test]
    fn 双链跟着改名() {
        let files = "读书/茶.md 读书/水.md 笔记.md 图/a.png";
        let to = |text: &str, to: &str| renamed(files, "笔记.md", text, "读书/茶.md", to);
        assert_eq!(to("[[茶]] [[茶#源|x]] [[茶.md]]", "读书/绿茶.md"), "[[绿茶]] [[绿茶#源|x]] [[绿茶.md]]");
        assert_eq!(to("[[读书/茶]] [[/读书/茶]]", "读书/绿茶.md"), "[[读书/绿茶]] [[/读书/绿茶]]");
        assert_eq!(to("[[./读书/茶]] [[读书\\茶.md]]", "喝/茶.md"), "[[./喝/茶]] [[喝/茶.md]]");
        assert_eq!(to("[[茶]] [[没有]]", "喝/茶.md"), "[[茶]] [[没有]]", "只写名字的，搬了家也还找得到");
        assert_eq!(to("[[茶]]", "读书/水/茶.txt"), "[[茶.txt]]", "不再是文档，扩展名就不能省");
    }

    #[test]
    fn 双链改名以后重名就加长() {
        let files = "读书/茶.md 喝/绿茶.md 笔记.md";
        assert_eq!(renamed(files, "笔记.md", "[[茶]]", "读书/茶.md", "读书/绿茶.md"), "[[读书/绿茶]]");
        assert_eq!(
            renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "读书/绿茶.md"),
            "[[喝/绿茶]]",
            "没改名的也要写清楚"
        );
        assert_eq!(renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "绿茶.md"), "[[喝/绿茶]]", "不能被新来的顶掉");
        let files = "a/x/茶.md a/笔记.md x/绿茶.md";
        assert_eq!(renamed(files, "a/笔记.md", "[[茶]]", "a/x/茶.md", "x/茶.md"), "[[茶]]");
    }

    #[test]
    fn 普通链接照相对路径改() {
        let files = "读书/茶.md 读书/笔记.md 图/a.png 笔记.md";
        let text = "[x](茶.md#源) ![](../图/a.png \"题\") [y](./茶.md) [z](/读书/茶.md) [w](茶)";
        assert_eq!(
            renamed(files, "读书/笔记.md", text, "读书/茶.md", "喝/绿 茶.md"),
            "[x](../喝/绿%20茶.md#源) ![](../图/a.png \"题\") [y](../喝/绿%20茶.md) [z](/喝/绿%20茶.md) [w](../喝/绿%20茶)"
        );
        assert_eq!(
            renamed(files, "读书/笔记.md", text, "图", "读书/图"),
            text.replace("../图", "图"),
            "整个文件夹搬走"
        );
    }

    #[test]
    fn 文档自己搬家_相对路径也要改() {
        let files = "读书/茶.md 读书/笔记.md 图/a.png 读书/图/b.png";
        let text = "[x](茶.md) ![](../图/a.png) <img src=\"图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)";
        assert_eq!(
            renamed(files, "读书/笔记.md", text, "读书/笔记.md", "草稿/2026/笔记.md"),
            "[x](../../读书/茶.md) ![](../../图/a.png) <img src=\"../../读书/图/b.png\"> [[茶]] [[图/b.png]] \
             [y](/图/a.png) [站外](https://a.com/茶.md)"
        );
        assert_eq!(renamed(files, "读书/笔记.md", text, "读书", "旧/读书"), text.replace("](../图", "](../../图"));
    }

    #[test]
    fn 编码和括号照原样() {
        let files = "读书/茶.md 笔记.md";
        let to = |text: &str| renamed(files, "笔记.md", text, "读书/茶.md", "读书/水 (1.md");
        assert_eq!(to("[x](%E8%AF%BB%E4%B9%A6/%E8%8C%B6.md)"), "[x](%E8%AF%BB%E4%B9%A6/%E6%B0%B4%20%281.md)");
        assert_eq!(to("[x](<读书/茶.md>)"), "[x](<读书/水 %281.md>)");
        assert_eq!(to("[a][r] [b][r]\n\n[r]: 读书/茶.md 't'\n"), "[a][r] [b][r]\n\n[r]: 读书/水%20%281.md 't'\n");
    }

    #[test]
    fn 名字里有特殊字符也指得回去() {
        let mut catalog: Catalog = ["a/茶.md", "b/笔记.md"].into_iter().map(p).collect();
        catalog.add_alias("别名", p("a/茶.md"));
        for name in
            ["C# 入门.md", "a|b.md", "100%25.md", "[x].md", "说明:1.md", "a&lt;b.md", "什么?.md", "a`$.md", " x .md"]
        {
            for to in [format!("a/{name}"), format!("b/{name}"), name.to_owned()] {
                for text in [
                    "[[茶]]",
                    "[[a/茶.md]]",
                    "[x](../a/茶.md)",
                    "[x](a/茶)",
                    "[x](<茶.md>)",
                    "| [[a/茶\\|x]] |\n| - |\n",
                ] {
                    let changed = renamed_in(&catalog, "b/笔记.md", text, "a/茶.md", &to);
                    let after: Catalog = [p(&to), p("b/笔记.md")].into_iter().collect();
                    let link = &analyze(&changed).links[0];
                    let found = links::resolve(&link.target, &p("b/笔记.md"), &after).unwrap();
                    assert_eq!(found, links::Resolution::Found(p(&to)), "{text} 改成了 {changed}");
                }
            }
        }
        assert_eq!(renamed_in(&catalog, "b/笔记.md", "[[别名]]", "a/茶.md", "a/水.md"), "[[别名]]");
        assert_eq!(renamed_in(&catalog, "b/笔记.md", "[[别名]]", "b/笔记.md", "别名.md"), "[[茶]]", "别名被真名顶掉了");
    }

    #[test]
    fn 只改大小写也跟着写对() {
        let files = "Tea.md 笔记.md";
        assert_eq!(
            renamed(files, "笔记.md", "[[Tea]] [x](Tea.md) [[tea]]", "Tea.md", "tea.md"),
            "[[tea]] [x](tea.md) [[tea]]"
        );
    }

    #[test]
    fn 有歧义和找不到的不动() {
        let files = "a/茶.md b/茶.md 笔记.md";
        for text in ["[[茶]]", "[x](没有.md)", "[[#标题]]", "[x](#标题)", "[x]()"] {
            assert_eq!(renamed(files, "笔记.md", text, "a/茶.md", "a/水.md"), text);
        }
    }

    #[test]
    fn 路径太长要报错() {
        let long = "长".repeat(80);
        let deep = vec![long.as_str(); 17].join("/");
        let rename = Rename::new(p("a"), p(&deep));
        assert!(rename.apply(&p(&format!("a/{long}"))).is_err());
        assert_eq!(rename.apply(&p("ab/c")).unwrap(), p("ab/c"));
    }
}
