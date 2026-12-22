//! 哪些名字归远端来源管。
//!
//! 规矩和本机文件夹一致。两边看法不同的话，会出现一边当新增传上去、另一边看不见
//! 又当成被删的怪事。用户自己写的排除规则由本机那一侧执行，这里不管。

use markio_base::RelPath;

use crate::local::IGNORE_FILE;

pub(crate) fn in_scope(path: &RelPath) -> bool {
    path.as_str() == IGNORE_FILE || !path.segments().any(is_noise)
}

/// 探测服务器时用的临时文件。平时写完就删，断电之类的意外可能会留下一个。
pub(crate) const PROBE_PREFIX: &str = "markio-probe-";

/// 再近一点的，可能是别的设备正在探测。
const LITTER_SECONDS: i64 = 60 * 60;
/// 探测只写很短的一句话。
const LITTER_SIZE: u64 = 64;
/// 只有试断线的那个文件大一些。太小的话，中间的代理会攒齐了再转交，看不出后面怎么收。
pub(crate) const TORN_SIZE: usize = 256 * 1024;
const TORN_END: &str = "-d";

/// 是不是以前探测时没收拾掉的临时文件。名字、大小、年纪全都对得上才敢去删。
pub(crate) fn is_litter(name: &str, size: Option<u64>, age_seconds: Option<i64>) -> bool {
    let core = name.strip_prefix('.').unwrap_or(name).strip_prefix(PROBE_PREFIX);
    let token = core.and_then(|n| n.strip_suffix(".tmp")).unwrap_or_default();
    let most = if token.ends_with(TORN_END) { TORN_SIZE as u64 } else { LITTER_SIZE };
    token.len() >= 16
        && token.bytes().all(|b| b.is_ascii_hexdigit() || b == b'-')
        && size.is_some_and(|s| s <= most)
        && age_seconds.is_some_and(|age| age > LITTER_SECONDS)
}

/// 系统和别的软件留下的零碎，也包括我们自己的临时文件。既不同步也不提示。
fn is_noise(name: &str) -> bool {
    name.starts_with('.')
        || name.starts_with("~$")
        || name.starts_with(PROBE_PREFIX)
        || matches!(name.to_ascii_lowercase().as_str(), "thumbs.db" | "desktop.ini" | "@eadir" | "#recycle")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 零碎不归来源管() {
        let ok = |text: &str| in_scope(&RelPath::parse(text).unwrap());
        for name in ["茶.md", "读书/茶.md", "图/a.png", ".markioignore"] {
            assert!(ok(name), "{name}");
        }
        for name in [
            ".git/config",
            "a/.DS_Store",
            "@eaDir/x.md",
            "a/~$b.docx",
            "a/Thumbs.db",
            "#recycle/a.md",
            "a/.markioignore",
            "markio-probe-1.tmp",
        ] {
            assert!(!ok(name), "{name}");
        }
    }

    #[test]
    fn 样样对得上才算没收拾掉的临时文件() {
        let (size, age) = (Some(14), Some(7200));
        for name in [".markio-probe-0123456789abcdef.tmp", "markio-probe-0123456789abcdef-b.tmp"] {
            assert!(is_litter(name, size, age), "{name}");
            assert!(!in_scope(&RelPath::parse(name).unwrap()), "{name}");
            assert!(!is_litter(name, size, Some(3000)), "别的设备可能正在用");
            assert!(!is_litter(name, size, None) && !is_litter(name, None, age), "说不清的不动");
            assert!(!is_litter(name, Some(9000), age), "这么大，不是我们写的");
        }
        let torn = ".markio-probe-0123456789abcdef-d.tmp";
        assert!(is_litter(torn, Some(128 * 1024), age), "试断线时留下的半截");
        assert!(!is_litter(torn, Some(TORN_SIZE as u64 + 1), age));
        for name in ["markio-probe-.tmp", "markio-probe-笔记.tmp", "markio-probe-0123456789abcdef.md", ".tmp", "茶.md"]
        {
            assert!(!is_litter(name, size, age), "{name}");
        }
    }
}
