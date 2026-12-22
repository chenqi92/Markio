//! 网址里的那一段，和语言的写法。

use markio_base::{DocId, RelPath};

const LONGEST: usize = 80;
/// 自己推出来的不要太长，留给人改。
const GUESS: usize = 60;
/// 编号末尾取几位。每位有 32 种，同一个站点里撞不上。
const TAIL: usize = 8;
/// 帮助中心自己要用，或者以后可能要用的。
const RESERVED: &[&str] = &[
    "a", "api", "ask", "assets", "feed", "files", "index", "link", "robots", "search", "site", "sitemap", "static",
    "talks", "w", "widget",
];

/// 能不能当网址，不能就说明原因。外面那台机器遇到一个不合格的会拒收整个站点，所以这里先挡住。
pub(super) fn trouble(slug: &str) -> Option<String> {
    let fits = |b: u8| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-';
    if slug.is_empty() || slug.len() > LONGEST || !slug.bytes().all(fits) {
        return Some(format!("网址只能用小写字母、数字和连字符，最多 {LONGEST} 个：{slug}"));
    }
    if slug.starts_with('-') || slug.ends_with('-') {
        return Some(format!("网址不能用连字符开头或结尾：{slug}"));
    }
    RESERVED.contains(&slug).then(|| format!("这个网址帮助中心自己要用，换一个：{slug}"))
}

/// 没有写网址时，从题目或者文件名里的英文数字推一个；推不出来就用文档编号的末尾。
///
/// 同一篇每次推出来的都一样：点头的人看到的是哪个，公开出去就得是哪个。
pub(super) fn guess(title: &str, path: &RelPath, doc: DocId) -> String {
    let sources = match (translation(path), path.stem().rsplit_once('.')) {
        // 译文的题目和原文不是一种语言，文件名才和原文一样。
        (Some(_), Some((stem, _))) => [stem, title],
        _ => [title, path.stem()],
    };
    let id = doc.to_string().to_ascii_lowercase();
    let tail = &id[id.len().saturating_sub(TAIL)..];
    let found = sources.into_iter().map(latin).find(|slug| is_telling(slug));
    match found {
        Some(slug) if RESERVED.contains(&slug.as_str()) => format!("{slug}-{tail}"),
        Some(slug) => slug,
        None => tail.to_owned(),
    }
}

/// `同步.en.md` 中间那一段是不是语言。三个字母的太像别的东西，例如 `.old`，不算。
pub(super) fn translation(path: &RelPath) -> Option<String> {
    let (_, end) = path.stem().rsplit_once('.')?;
    let is_short = end.split(['-', '_']).next().is_some_and(|language| language.len() == 2);
    locale(end).filter(|_| is_short)
}

/// 里面的英文数字，用连字符接起来。
fn latin(text: &str) -> String {
    let mut slug = String::new();
    let lower = text.to_ascii_lowercase();
    for word in lower.split(|c: char| !c.is_ascii_alphanumeric()).filter(|word| !word.is_empty()) {
        if slug.len() + word.len() >= GUESS {
            break;
        }
        if !slug.is_empty() {
            slug.push('-');
        }
        slug.push_str(word);
    }
    slug
}

/// “第 3 步”里的 3 说明不了这是哪一篇，年份那么长的数字还行。
fn is_telling(slug: &str) -> bool {
    slug.contains(|c: char| c.is_ascii_lowercase()) || slug.len() >= 4
}

/// 语言写成统一的样子：`en`、`pt-BR`、`zh-Hans`。认不出是 `None`。
///
/// 中文只按简体繁体分。`zh`、`zh-CN` 和 `zh-Hans` 当成三种的话，访客搜的时候会漏掉另外两种。
pub(super) fn locale(text: &str) -> Option<String> {
    let mut parts = text.trim().split(['-', '_']);
    let language = parts.next().filter(|part| matches!(part.len(), 2 | 3) && is_letters(part))?.to_ascii_lowercase();
    let mut written = language.clone();
    let mut traditional = false;
    for part in parts {
        let part = match part.len() {
            4 if is_letters(part) => format!("{}{}", part[..1].to_ascii_uppercase(), part[1..].to_ascii_lowercase()),
            2 if is_letters(part) => part.to_ascii_uppercase(),
            3 if part.bytes().all(|b| b.is_ascii_digit()) => part.to_owned(),
            _ => return None,
        };
        traditional |= matches!(part.as_str(), "Hant" | "TW" | "HK" | "MO");
        written = format!("{written}-{part}");
    }
    match language.as_str() {
        "zh" => Some(if traditional { "zh-Hant" } else { "zh-Hans" }.to_owned()),
        _ => Some(written),
    }
}

fn is_letters(text: &str) -> bool {
    text.bytes().all(|b| b.is_ascii_alphabetic())
}

#[cfg(test)]
mod tests {
    use super::*;

    const DOC: &str = "01JFMARK0TESTD0C7X2K9M4QPZ";

    fn guessed(title: &str, path: &str) -> String {
        guess(title, &path.parse().unwrap(), DOC.parse().unwrap())
    }

    #[test]
    fn 哪些网址能用() {
        for good in ["jianguoyun-sync", "a1", "2026", "x", &"a".repeat(80)] {
            assert_eq!(trouble(good), None, "{good}");
        }
        for bad in ["", "Sync", "坚果云", "a b", "a/b", "-a", "a-", "a_b", "a.b", "é", &"a".repeat(81)] {
            assert!(trouble(bad).is_some(), "{bad}");
        }
        for word in ["files", "api", "a", "w", "search", "widget"] {
            assert!(trouble(word).unwrap().contains("自己要用"), "{word}");
        }
    }

    #[test]
    fn 没写网址就从题目和文件名里推() {
        assert_eq!(guessed("How often does Markio sync?", "a.md"), "how-often-does-markio-sync");
        assert_eq!(guessed("Markio 2.0 新功能", "x.md"), "markio-2-0");
        assert_eq!(guessed("坚果云多久同步一次", "帮助/jianguoyun_sync.md"), "jianguoyun-sync");
        assert_eq!(guessed("第 3 步", "怎么开始.md"), "2k9m4qpz", "一个数字说明不了是哪一篇");
        assert_eq!(guessed("2026 年总结", "总结.md"), "2026");
        assert_eq!(guessed("Search", "a.md"), "search-2k9m4qpz", "保留的词不能直接用");
        let long = guessed(&"word ".repeat(40), "a.md");
        assert!(long.len() <= 60 && !long.ends_with('-') && trouble(&long).is_none(), "{long}");
        for (title, path) in [("", "。.md"), ("！", "a.md"), ("A/B", "b.md"), ("İ", "ı.md")] {
            assert_eq!(trouble(&guessed(title, path)).filter(|why| !why.contains("自己要用")), None, "{title} {path}");
        }
    }

    #[test]
    fn 译文和原文推出同一个网址() {
        assert_eq!(guessed("坚果云多久同步一次", "jianguoyun-sync.md"), "jianguoyun-sync");
        assert_eq!(guessed("How often does it sync", "jianguoyun-sync.en.md"), "jianguoyun-sync");
        for path in ["v1.2.md", "sync.old.md"] {
            assert_eq!(guessed("How often does it sync", path), "how-often-does-it-sync", "{path} 不是译文");
        }
    }

    #[test]
    fn 语言写成统一的样子() {
        for (written, wanted) in [
            ("en", "en"),
            ("EN_us", "en-US"),
            ("pt-br", "pt-BR"),
            ("es-419", "es-419"),
            ("yue", "yue"),
            ("zh", "zh-Hans"),
            ("zh-CN", "zh-Hans"),
            ("ZH-HANS", "zh-Hans"),
            ("zh-Hant-HK", "zh-Hant"),
            ("zh_TW", "zh-Hant"),
        ] {
            assert_eq!(locale(written).as_deref(), Some(wanted), "{written}");
        }
        for bad in ["", "中文", "e", "english", "en-", "en--US", "zh-简体", "en-US-posix-x"] {
            assert_eq!(locale(bad), None, "{bad}");
        }
    }
}
